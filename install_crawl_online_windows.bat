@echo off
setlocal
title Crawl Online Mod Installer / Updater
echo Downloading latest Crawl Online installer from GitHub...
powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; $t = [DateTime]::UtcNow.Ticks; $p = Join-Path $env:TEMP ('crawl_online_install_' + [Guid]::NewGuid().ToString('N') + '.ps1'); try { Invoke-WebRequest -Uri ('https://raw.githubusercontent.com/fubarberry/CrawlOnlineMod/main/install_crawl_online_windows.ps1?t=' + $t) -OutFile $p -UseBasicParsing; & $p } finally { if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue } }"
echo.
pause
