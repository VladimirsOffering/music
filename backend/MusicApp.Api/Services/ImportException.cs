namespace MusicApp.Api.Services;

public sealed class ImportException : Exception
{
    public int StatusCode { get; }

    public ImportException(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }
}
