@echo off
title Ryadom - allow local network access
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Allow-Firewall.ps1"
if errorlevel 1 pause
