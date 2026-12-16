using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using MusicApp.Api.Configuration;

namespace MusicApp.Api.Sources;

public sealed class EdgeYouTubeGateway : IDisposable
{
    private const string ClearExpression = "(() => { window.ytInitialData = null; return true; })()";
    private const string EvaluateExpression =
        "(() => { const d = window.ytInitialData; return d ? JSON.stringify(d) : null; })()";

    private static readonly string[] CandidatePaths =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Edge", "Application", "msedge.exe")
    ];

    private readonly ILogger<EdgeYouTubeGateway> _logger;
    private readonly string? _edgePath;
    private readonly HttpClient _localHttp;
    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private readonly SemaphoreSlim _tabGate;
    private readonly Queue<EdgeTab> _tabs = new();
    private readonly object _tabsLock = new();
    private readonly int _tabPoolSize;
    private readonly int _startupTimeoutSeconds;
    private readonly int _browserPollIntervalMs;
    private readonly int _navigationTimeoutSeconds;
    private readonly int _oEmbedNavigationTimeoutSeconds;
    private readonly int _connectTimeoutSeconds;
    private readonly int _commandTimeoutSeconds;
    private readonly int _pollIntervalMs;
    private readonly int _oEmbedPollIntervalMs;
    private readonly int _keepAliveSeconds;

    private Process? _browser;
    private int _port;
    private string? _profileDirectory;
    private bool _disposed;

    public EdgeYouTubeGateway(ILogger<EdgeYouTubeGateway> logger, IConfiguration configuration)
    {
        _logger = logger;
        var enabled = configuration.GetBool("YouTube:Edge:Enabled", true);
        var configuredPath = configuration["YouTube:Edge:ExecutablePath"];
        _edgePath = enabled
            ? (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)
                ? configuredPath
                : CandidatePaths.FirstOrDefault(File.Exists))
            : null;
        _tabPoolSize = Math.Max(1, configuration.GetInt("YouTube:Edge:TabPoolSize", 8));
        _startupTimeoutSeconds = configuration.GetInt("YouTube:Edge:StartupTimeoutSeconds", 20);
        _browserPollIntervalMs = configuration.GetInt("YouTube:Edge:BrowserPollIntervalMilliseconds", 200);
        _navigationTimeoutSeconds = configuration.GetInt("YouTube:Edge:NavigationTimeoutSeconds", 20);
        _oEmbedNavigationTimeoutSeconds = configuration.GetInt("YouTube:Edge:OEmbedNavigationTimeoutSeconds", 10);
        _connectTimeoutSeconds = configuration.GetInt("YouTube:Edge:ConnectTimeoutSeconds", 10);
        _commandTimeoutSeconds = configuration.GetInt("YouTube:Edge:CommandTimeoutSeconds", 10);
        _pollIntervalMs = configuration.GetInt("YouTube:Edge:PollIntervalMilliseconds", 100);
        _oEmbedPollIntervalMs = configuration.GetInt("YouTube:Edge:OEmbedPollIntervalMilliseconds", 50);
        _keepAliveSeconds = configuration.GetInt("YouTube:Edge:KeepAliveSeconds", 15);
        _tabGate = new SemaphoreSlim(_tabPoolSize, _tabPoolSize);
        _localHttp = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(configuration.GetDouble("YouTube:Edge:LocalHttpTimeoutSeconds", 5))
        };
    }

    public bool IsAvailable => _edgePath is not null;

    public async Task<string> SearchInitialDataAsync(string query, CancellationToken cancellationToken)
    {
        if (_edgePath is null)
        {
            throw new InvalidOperationException("Microsoft Edge не найден.");
        }

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(EdgeYouTubeGateway));
        }

        await _tabGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        EdgeTab? tab = null;
        var reusable = false;
        try
        {
            await EnsureBrowserAsync(cancellationToken).ConfigureAwait(false);
            tab = await AcquireTabAsync(cancellationToken).ConfigureAwait(false);
            var url = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}&sp=EgIQAQ%3D%3D&hl=ru&gl=RU";
            var data = await NavigateAndReadAsync(tab, url, cancellationToken).ConfigureAwait(false);
            reusable = true;
            return data;
        }
        finally
        {
            if (tab is not null)
            {
                if (reusable)
                {
                    ReleaseTab(tab);
                }
                else
                {
                    await CloseTabAsync(tab.Id).ConfigureAwait(false);
                }
            }

            _tabGate.Release();
        }
    }

    public async Task<bool> CheckEmbeddableAsync(string videoId, CancellationToken cancellationToken)
    {
        if (_edgePath is null)
        {
            throw new InvalidOperationException("Microsoft Edge не найден.");
        }

        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(EdgeYouTubeGateway));
        }

        await _tabGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        EdgeTab? tab = null;
        var reusable = false;
        try
        {
            await EnsureBrowserAsync(cancellationToken).ConfigureAwait(false);
            tab = await AcquireTabAsync(cancellationToken).ConfigureAwait(false);
            var watchUrl = Uri.EscapeDataString($"https://www.youtube.com/watch?v={videoId}");
            var url = $"https://www.youtube.com/oembed?url={watchUrl}&format=json";
            var body = await NavigateAndReadBodyAsync(tab, url, cancellationToken).ConfigureAwait(false);
            reusable = true;
            return !string.IsNullOrWhiteSpace(body) &&
                   body.Contains("\"title\"", StringComparison.Ordinal) &&
                   body.Contains("\"thumbnail_url\"", StringComparison.Ordinal);
        }
        finally
        {
            if (tab is not null)
            {
                if (reusable)
                {
                    ReleaseTab(tab);
                }
                else
                {
                    await CloseTabAsync(tab.Id).ConfigureAwait(false);
                }
            }

            _tabGate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopBrowser();
        _localHttp.Dispose();
        _browserLock.Dispose();
        _tabGate.Dispose();
    }

    private async Task EnsureBrowserAsync(CancellationToken cancellationToken)
    {
        if (_browser is { HasExited: false } && _port > 0)
        {
            return;
        }

        await _browserLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_browser is { HasExited: false } && _port > 0)
            {
                return;
            }

            StopBrowser();
            if (_edgePath is null)
            {
                throw new InvalidOperationException("Microsoft Edge не найден.");
            }

            _port = FindFreePort();
            _profileDirectory = Path.Combine(
                Path.GetTempPath(),
                "Volna",
                $"edge-{Environment.ProcessId}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_profileDirectory);

            var startInfo = new ProcessStartInfo
            {
                FileName = _edgePath,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in new[]
                     {
                         "--headless=new",
                         "--disable-gpu",
                         "--no-first-run",
                         "--no-default-browser-check",
                         "--mute-audio",
                         $"--user-data-dir={_profileDirectory}",
                         $"--remote-debugging-port={_port}",
                         "--window-size=1280,900",
                         "about:blank"
                     })
            {
                startInfo.ArgumentList.Add(argument);
            }

            _browser = Process.Start(startInfo)
                       ?? throw new InvalidOperationException("Не удалось запустить Microsoft Edge.");

            var deadline = DateTime.UtcNow.AddSeconds(_startupTimeoutSeconds);
            var ready = false;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_browser.HasExited)
                {
                    throw new InvalidOperationException("Microsoft Edge завершился сразу после запуска.");
                }

                try
                {
                    using var response = await _localHttp
                        .GetAsync($"http://127.0.0.1:{_port}/json/version", cancellationToken)
                        .ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        ready = true;
                        break;
                    }
                }
                catch (HttpRequestException)
                {
                }
                catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }

                await Task.Delay(_browserPollIntervalMs, cancellationToken).ConfigureAwait(false);
            }

            if (!ready)
            {
                throw new TimeoutException($"Microsoft Edge не запустился за {_startupTimeoutSeconds} секунд.");
            }

            await InitializeTabPoolAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            StopBrowser();
            throw;
        }
        finally
        {
            _browserLock.Release();
        }
    }

    private async Task InitializeTabPoolAsync(CancellationToken cancellationToken)
    {
        var pages = await GetPageTabsAsync(cancellationToken).ConfigureAwait(false);
        var pool = new List<EdgeTab>();
        if (pages.Count > 0)
        {
            pool.Add(pages[0]);
        }

        while (pool.Count < _tabPoolSize)
        {
            pool.Add(await CreateBlankTabAsync(cancellationToken).ConfigureAwait(false));
        }

        lock (_tabsLock)
        {
            _tabs.Clear();
            foreach (var tab in pool)
            {
                _tabs.Enqueue(tab);
            }
        }
    }

    private async Task<EdgeTab> AcquireTabAsync(CancellationToken cancellationToken)
    {
        lock (_tabsLock)
        {
            if (_tabs.Count > 0)
            {
                return _tabs.Dequeue();
            }
        }

        return await CreateBlankTabAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ReleaseTab(EdgeTab tab)
    {
        lock (_tabsLock)
        {
            if (_tabs.Count < _tabPoolSize)
            {
                _tabs.Enqueue(tab);
                return;
            }
        }

        _ = CloseTabAsync(tab.Id);
    }

    private async Task<IReadOnlyList<EdgeTab>> GetPageTabsAsync(CancellationToken cancellationToken)
    {
        using var response = await _localHttp
            .GetAsync($"http://127.0.0.1:{_port}/json", cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<EdgeTab>();
        foreach (var target in document.RootElement.EnumerateArray())
        {
            if (!target.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != "page")
            {
                continue;
            }

            var id = target.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
            var webSocketUrl = target.TryGetProperty("webSocketDebuggerUrl", out var webSocketElement)
                ? webSocketElement.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(webSocketUrl))
            {
                result.Add(new EdgeTab(id, webSocketUrl));
            }
        }

        return result;
    }

    private async Task<EdgeTab> CreateBlankTabAsync(CancellationToken cancellationToken)
    {
        var endpoint = $"http://127.0.0.1:{_port}/json/new?about:blank";
        using var request = new HttpRequestMessage(HttpMethod.Put, endpoint);
        using var response = await _localHttp.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return ParseTab(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }

        using var fallback = await _localHttp.GetAsync(endpoint, cancellationToken).ConfigureAwait(false);
        if (!fallback.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Edge DevTools вернул {(int)fallback.StatusCode} при открытии вкладки.");
        }

        return ParseTab(await fallback.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    private static EdgeTab ParseTab(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var id = root.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
        var webSocketUrl = root.TryGetProperty("webSocketDebuggerUrl", out var webSocketElement)
            ? webSocketElement.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(webSocketUrl))
        {
            throw new InvalidOperationException("Edge не вернул WebSocket-адрес вкладки.");
        }

        return new EdgeTab(id, webSocketUrl);
    }

    private async Task CloseTabAsync(string id)
    {
        if (_port <= 0 || string.IsNullOrEmpty(id))
        {
            return;
        }

        try
        {
            using var response = await _localHttp
                .GetAsync($"http://127.0.0.1:{_port}/json/close/{Uri.EscapeDataString(id)}", CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Failed to close Edge YouTube tab {TabId}", id);
        }
    }

    private async Task<string> NavigateAndReadAsync(
        EdgeTab tab,
        string url,
        CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(_keepAliveSeconds);
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(_connectTimeoutSeconds));
            await socket.ConnectAsync(new Uri(tab.WebSocketUrl), connectCts.Token).ConfigureAwait(false);
        }

        var requestId = 1;
        await SendCommandAsync(socket, requestId++, "Page.enable", new Dictionary<string, object?>(), cancellationToken)
            .ConfigureAwait(false);
        var cleared = await SendCommandAsync(
                socket,
                requestId++,
                "Runtime.evaluate",
                new Dictionary<string, object?>
                {
                    ["expression"] = ClearExpression,
                    ["returnByValue"] = true
                },
                cancellationToken)
            .ConfigureAwait(false);
        if (cleared is null)
        {
            throw new InvalidOperationException("Не удалось сбросить состояние вкладки Edge.");
        }

        var navigation = await SendCommandAsync(
                socket,
                requestId++,
                "Page.navigate",
                new Dictionary<string, object?> { ["url"] = url },
                cancellationToken)
            .ConfigureAwait(false);
        if (navigation is null)
        {
            throw new InvalidOperationException("Edge не смог начать загрузку страницы YouTube.");
        }

        var deadline = DateTime.UtcNow.AddSeconds(_navigationTimeoutSeconds);
        string? lastData = null;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (socket.State != WebSocketState.Open)
            {
                break;
            }

            string? value;
            try
            {
                value = await EvaluateAsync(socket, requestId++, EvaluateExpression, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is WebSocketException or JsonException or InvalidOperationException or IOException)
            {
                await Task.Delay(_pollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!string.IsNullOrEmpty(value))
            {
                lastData = value;
                if (value.Contains("videoRenderer", StringComparison.Ordinal) ||
                    value.Contains("messageRenderer", StringComparison.Ordinal))
                {
                    return value;
                }
            }

            await Task.Delay(_pollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        if (lastData is not null)
        {
            return lastData;
        }

        throw new TimeoutException("Edge не дождался результатов поиска YouTube.");
    }

    private async Task<string> NavigateAndReadBodyAsync(
        EdgeTab tab,
        string url,
        CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(_keepAliveSeconds);
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(_connectTimeoutSeconds));
            await socket.ConnectAsync(new Uri(tab.WebSocketUrl), connectCts.Token).ConfigureAwait(false);
        }

        var requestId = 1;
        await SendCommandAsync(socket, requestId++, "Page.enable", new Dictionary<string, object?>(), cancellationToken)
            .ConfigureAwait(false);
        var navigation = await SendCommandAsync(
                socket,
                requestId++,
                "Page.navigate",
                new Dictionary<string, object?> { ["url"] = url },
                cancellationToken)
            .ConfigureAwait(false);
        if (navigation is null)
        {
            throw new InvalidOperationException("Edge не смог открыть страницу проверки YouTube.");
        }

        const string expression =
            "JSON.stringify({ url: location.href, ready: document.readyState, body: document.body ? document.body.innerText : '' })";
        var deadline = DateTime.UtcNow.AddSeconds(_oEmbedNavigationTimeoutSeconds);

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (socket.State != WebSocketState.Open)
            {
                break;
            }

            string? raw;
            try
            {
                raw = await EvaluateAsync(socket, requestId++, expression, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is WebSocketException or JsonException or InvalidOperationException or IOException)
            {
                await Task.Delay(_oEmbedPollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!string.IsNullOrEmpty(raw))
            {
                try
                {
                    using var document = JsonDocument.Parse(raw);
                    var root = document.RootElement;
                    var currentUrl = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? string.Empty : string.Empty;
                    var ready = root.TryGetProperty("ready", out var readyElement) ? readyElement.GetString() ?? string.Empty : string.Empty;
                    var body = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() ?? string.Empty : string.Empty;

                    if (currentUrl.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase))
                    {
                        return string.Empty;
                    }

                    if (ready == "complete" &&
                        currentUrl.Contains("youtube.com/oembed", StringComparison.OrdinalIgnoreCase))
                    {
                        return body;
                    }
                }
                catch (JsonException)
                {
                }
            }

            await Task.Delay(_oEmbedPollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        return string.Empty;
    }

    private async Task<string?> EvaluateAsync(
        ClientWebSocket socket,
        int requestId,
        string expression,
        CancellationToken cancellationToken)
    {
        var resultElement = await SendCommandAsync(
                socket,
                requestId,
                "Runtime.evaluate",
                new Dictionary<string, object?>
                {
                    ["expression"] = expression,
                    ["returnByValue"] = true,
                    ["awaitPromise"] = true
                },
                cancellationToken)
            .ConfigureAwait(false);

        if (resultElement is null || resultElement.Value.TryGetProperty("exceptionDetails", out _))
        {
            return null;
        }

        if (resultElement.Value.TryGetProperty("result", out var remoteObject) &&
            remoteObject.TryGetProperty("value", out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private async Task<JsonElement?> SendCommandAsync(
        ClientWebSocket socket,
        int requestId,
        string method,
        IReadOnlyDictionary<string, object?> parameters,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = requestId,
            ["method"] = method,
            ["params"] = parameters
        });

        var bytes = Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken)
            .ConfigureAwait(false);

        var buffer = new byte[64 * 1024];
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_commandTimeoutSeconds));

        while (true)
        {
            using var stream = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), timeoutCts.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    throw new WebSocketException("WebSocket вкладки Edge закрыт.");
                }

                stream.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            using var document = JsonDocument.Parse(stream.ToArray());
            var root = document.RootElement;
            if (!root.TryGetProperty("id", out var idElement) ||
                !idElement.TryGetInt32(out var responseId) ||
                responseId != requestId)
            {
                continue;
            }

            if (root.TryGetProperty("error", out _) ||
                !root.TryGetProperty("result", out var resultElement))
            {
                return null;
            }

            return resultElement.Clone();
        }
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private void StopBrowser()
    {
        try
        {
            if (_browser is { HasExited: false })
            {
                _browser.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            _logger.LogDebug(ex, "Failed to stop Edge YouTube gateway process");
        }

        _browser?.Dispose();
        _browser = null;
        _port = 0;

        lock (_tabsLock)
        {
            _tabs.Clear();
        }

        if (_profileDirectory is not null)
        {
            try
            {
                if (Directory.Exists(_profileDirectory))
                {
                    Directory.Delete(_profileDirectory, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug(ex, "Failed to delete Edge YouTube gateway profile {ProfileDirectory}", _profileDirectory);
            }

            _profileDirectory = null;
        }
    }

    private sealed record EdgeTab(string Id, string WebSocketUrl);
}
