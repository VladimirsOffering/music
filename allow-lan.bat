@echo off
setlocal
title Volna Allow LAN
cd /d "%~dp0"

set "BASE_CONFIG=%~dp0backend\MusicApp.Api\appsettings.json"
set "LOCAL_CONFIG=%~dp0backend\MusicApp.Api\appsettings.Local.json"
for /f "usebackq tokens=1,2 delims=;" %%a in (`powershell -NoProfile -Command "$b = Get-Content -Raw -LiteralPath '%BASE_CONFIG%' | ConvertFrom-Json; $l = $null; if (Test-Path -LiteralPath '%LOCAL_CONFIG%') { $l = Get-Content -Raw -LiteralPath '%LOCAL_CONFIG%' | ConvertFrom-Json }; $p = if ($l -and $l.Server -and $l.Server.Port) { $l.Server.Port } else { $b.Server.Port }; $ip = if ($l -and $l.Server -and $l.Server.LanIp) { $l.Server.LanIp } else { $b.Server.LanIp }; Write-Output ($p + ';' + $ip)"`) do (
  set "SERVER_PORT=%%a"
  set "LAN_IP=%%b"
)
if not defined SERVER_PORT (
  echo [ERROR] Server.Port is not configured in %BASE_CONFIG%.
  pause
  exit /b 1
)
if not defined LAN_IP set "LAN_IP=<LAN_IP>"

net session >nul 2>&1
if not errorlevel 1 goto add_rule
powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b

:add_rule
netsh advfirewall firewall delete rule name="MusicApp.Api" >nul 2>nul
netsh advfirewall firewall delete rule name="Volna LAN %SERVER_PORT%" >nul 2>nul
netsh advfirewall firewall add rule name="Volna LAN %SERVER_PORT%" dir=in action=allow protocol=TCP localport=%SERVER_PORT% remoteip=localsubnet profile=any
if errorlevel 1 (
  echo [ERROR] Failed to add the firewall rule.
  pause
  exit /b 1
)
echo Firewall rule "Volna LAN %SERVER_PORT%" has been added for TCP port %SERVER_PORT%.
echo Local subnet devices can now connect to http://%LAN_IP%:%SERVER_PORT%
timeout /t 3 /nobreak >nul
exit /b 0
