@echo off
rem Стенд разработки одной командой: Internal, Public и админка (подробности — tools\dev.mjs).
rem   dev.cmd              — собрать и запустить
rem   dev.cmd --no-build   — без dotnet build
rem   dev.cmd --whatsapp   — плюс шлюз WhatsApp
chcp 65001 >nul
cd /d "%~dp0"
node tools\dev.mjs %*
