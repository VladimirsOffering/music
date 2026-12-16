@echo off
setlocal
title Volna Allow Internet
cd /d "%~dp0"

set "BASE_CONFIG=%~dp0backend\MusicApp.Api\appsettings.json"
set "LOCAL_CONFIG=%~dp0backend\MusicApp.Api\appsettings.Local.json"
for /f "usebackq delims=" %%a in (`powershell -NoProfile -Command "$b = Get-Content -Raw -LiteralPath '%BASE_CONFIG%' | ConvertFrom-Json; $l = $null; if (Test-Path -LiteralPath '%LOCAL_CONFIG%') { $l = Get-Content -Raw -LiteralPath '%LOCAL_CONFIG%' | ConvertFrom-Json }; if ($l -and $l.Server -and $l.Server.Port) { $l.Server.Port } else { $b.Server.Port }"`) do set "SERVER_PORT=%%a"
if not defined SERVER_PORT (
  echo [ERROR] Server.Port is not configured in %BASE_CONFIG%.
  pause
  exit /b 1
)

net session >nul 2>&1
if not errorlevel 1 goto add_rule
powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b

:add_rule
netsh advfirewall firewall delete rule name="Volna Internet %SERVER_PORT%" >nul 2>nul
netsh advfirewall firewall add rule name="Volna Internet %SERVER_PORT%" dir=in action=allow protocol=TCP localport=%SERVER_PORT% remoteip=any profile=any
if errorlevel 1 (
  echo [ERROR] Failed to add the firewall rule.
  pause
  exit /b 1
)
echo Firewall rule "Volna Internet %SERVER_PORT%" has been added for TCP port %SERVER_PORT% (any remote address).
echo The app is now reachable from the internet at http://YOUR_EXTERNAL_IP:%SERVER_PORT%
timeout /t 3 /nobreak >nul
exit /b 0
