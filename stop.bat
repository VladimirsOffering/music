@echo off
title Volna Stop
taskkill /FI "WINDOWTITLE eq Volna Backend*" /T /F >nul 2>nul
taskkill /FI "WINDOWTITLE eq Volna Frontend*" /T /F >nul 2>nul
echo Volna Backend and Volna Frontend windows have been stopped.
timeout /t 1 /nobreak >nul
