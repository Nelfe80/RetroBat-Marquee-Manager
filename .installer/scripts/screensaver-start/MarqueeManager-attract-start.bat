@echo off
if exist "%~dp0..\MarqueeManager.attract.ready" del /q "%~dp0..\MarqueeManager.attract.ready"
> "%~dp0..\MarqueeManager.attract" echo active
exit /b 0
