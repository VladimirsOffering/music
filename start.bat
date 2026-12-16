@echo off
setlocal EnableExtensions
title Volna Launcher
cd /d "%~dp0"

set "BASE_CONFIG=%~dp0backend\MusicApp.Api\appsettings.json"
set "LOCAL_CONFIG=%~dp0backend\MusicApp.Api\appsettings.Local.json"
for /f "usebackq tokens=1,2,3 delims=;" %%a in (`powershell -NoProfile -Command "$b = Get-Content -Raw -LiteralPath '%BASE_CONFIG%' | ConvertFrom-Json; $l = $null; if (Test-Path -LiteralPath '%LOCAL_CONFIG%') { $l = Get-Content -Raw -LiteralPath '%LOCAL_CONFIG%' | ConvertFrom-Json }; $h = if ($l -and $l.Server -and $l.Server.Host) { $l.Server.Host } else { $b.Server.Host }; $p = if ($l -and $l.Server -and $l.Server.Port) { $l.Server.Port } else { $b.Server.Port }; $ip = if ($l -and $l.Server -and $l.Server.LanIp) { $l.Server.LanIp } else { $b.Server.LanIp }; Write-Output ($h + ';' + $p + ';' + $ip)"`) do (
  set "SERVER_HOST=%%a"
  set "SERVER_PORT=%%b"
  set "LAN_IP=%%c"
)

if not defined SERVER_HOST (
  echo [ERROR] Server.Host is not configured in %BASE_CONFIG%.
  pause
  exit /b 1
)
if not defined SERVER_PORT (
  echo [ERROR] Server.Port is not configured in %BASE_CONFIG%.
  pause
  exit /b 1
)
if not defined LAN_IP set "LAN_IP=YOUR_LAN_IP"

set "LOCAL_HOST=%SERVER_HOST%"
if "%SERVER_HOST%"=="0.0.0.0" set "LOCAL_HOST=localhost"
if "%SERVER_HOST%"=="::" set "LOCAL_HOST=localhost"
if "%SERVER_HOST%"=="*" set "LOCAL_HOST=localhost"
if "%SERVER_HOST%"=="+" set "LOCAL_HOST=localhost"
set "LOCAL_URL=http://%LOCAL_HOST%:%SERVER_PORT%"
set "HEALTH_URL=%LOCAL_URL%/api/health"

where dotnet >nul 2>nul
if errorlevel 1 (
  echo [ERROR] dotnet was not found. Install .NET SDK 9: https://dotnet.microsoft.com/download
  pause
  exit /b 1
)

where npm.cmd >nul 2>nul
if errorlevel 1 (
  echo [ERROR] npm.cmd was not found. Install Node.js 20+ and restart the terminal.
  pause
  exit /b 1
)

where curl.exe >nul 2>nul
if errorlevel 1 (
  echo [ERROR] curl.exe was not found. It is included in Windows 10 and 11.
  pause
  exit /b 1
)

call :is_up "%HEALTH_URL%"
if not errorlevel 1 (
  echo Volna is already running at %LOCAL_URL%
  goto open_app
)

if not exist "frontend\node_modules" (
  echo [1/3] Installing frontend dependencies...
  pushd frontend
  call npm.cmd install --no-audit --no-fund
  if errorlevel 1 (
    popd
    echo [ERROR] Failed to install frontend dependencies.
    pause
    exit /b 1
  )
  popd
)

echo [2/3] Building frontend...
pushd frontend
call npm.cmd run build
if errorlevel 1 (
  popd
  echo [ERROR] Frontend build failed.
  pause
  exit /b 1
)
popd

echo [3/3] Starting backend on http://%SERVER_HOST%:%SERVER_PORT% ...
start "Volna Backend" /D "%~dp0" cmd /k dotnet run --project backend\MusicApp.Api\MusicApp.Api.csproj
set /a attempts=0
:wait_backend
set /a attempts+=1
call :is_up "%HEALTH_URL%"
if not errorlevel 1 goto open_app
if %attempts% geq 120 (
  echo [ERROR] Backend did not respond in 120 seconds. Check the "Volna Backend" window.
  pause
  exit /b 1
)
timeout /t 1 /nobreak >nul
goto wait_backend

:open_app
echo.
echo ============================================================
echo  Volna is running: %LOCAL_URL%
echo  Local network:    http://%LAN_IP%:%SERVER_PORT%
echo  Keep the "Volna Backend" window open.
echo  To stop the app, close that window or run stop.bat.
echo ============================================================
echo.
if /i "%~1"=="--no-browser" goto skip_browser
start "" "%LOCAL_URL%"
:skip_browser
timeout /t 2 /nobreak >nul
exit /b 0

:is_up
curl.exe -s -f -o nul --max-time 2 "%~1" >nul 2>nul
exit /b %errorlevel%
