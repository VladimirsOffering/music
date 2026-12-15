@echo off
setlocal
title Volna Allow LAN
net session >nul 2>&1
if not errorlevel 1 goto add_rule
powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
exit /b

:add_rule
netsh advfirewall firewall delete rule name="MusicApp.Api" >nul 2>nul
netsh advfirewall firewall delete rule name="Volna LAN 5080" >nul 2>nul
netsh advfirewall firewall add rule name="Volna LAN 5080" dir=in action=allow protocol=TCP localport=5080 remoteip=localsubnet profile=any
if errorlevel 1 (
  echo [ERROR] Failed to add the firewall rule.
  pause
  exit /b 1
)
echo Firewall rule "Volna LAN 5080" has been added for TCP port 5080.
echo Local subnet devices can now connect to http://192.168.3.8:5080
ping -n 4 127.0.0.1 >nul
exit /b 0
