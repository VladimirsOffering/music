@echo off
setlocal EnableExtensions
title Volna Launcher
cd /d "%~dp0"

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

call :is_up "http://localhost:5080/api/health"
if not errorlevel 1 (
  echo Volna is already running at http://localhost:5080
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

echo [3/3] Starting backend on http://0.0.0.0:5080 ...
start "Volna Backend" /D "%~dp0" cmd /k dotnet run --project backend\MusicApp.Api\MusicApp.Api.csproj
set /a attempts=0
:wait_backend
set /a attempts+=1
call :is_up "http://localhost:5080/api/health"
if not errorlevel 1 goto open_app
if %attempts% geq 120 (
  echo [ERROR] Backend did not respond in 120 seconds. Check the "Volna Backend" window.
  pause
  exit /b 1
)
ping -n 2 127.0.0.1 >nul
goto wait_backend

:open_app
echo.
echo ============================================================
echo  Volna is running: http://localhost:5080
echo  Local network:    http://YOUR_LAN_IP:5080
echo  Keep the "Volna Backend" window open.
echo  To stop the app, close that window or run stop.bat.
echo ============================================================
echo.
if /i "%~1"=="--no-browser" goto skip_browser
start "" "http://localhost:5080"
:skip_browser
ping -n 3 127.0.0.1 >nul
exit /b 0

:is_up
curl.exe -s -f -o nul --max-time 2 "%~1" >nul 2>nul
exit /b %errorlevel%
