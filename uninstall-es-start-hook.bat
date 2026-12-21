@echo off
setlocal EnableExtensions DisableDelayedExpansion

rem Removes only the MarqueeManager EmulationStation start hook.
rem RetroBat's updatestores.bat is never modified.

set "PLUGIN_DIR=%~dp0"
for %%I in ("%PLUGIN_DIR%..\..") do set "RETROBAT_ROOT=%%~fI"

set "TARGET=%RETROBAT_ROOT%\emulationstation\.emulationstation\scripts\start\MarqueeManager-start.bat"

set "SCRIPTS=%RETROBAT_ROOT%\emulationstation\.emulationstation\scripts"
for %%A in (start stop) do if exist "%SCRIPTS%\screensaver-%%A\MarqueeManager-attract-%%A.bat" del "%SCRIPTS%\screensaver-%%A\MarqueeManager-attract-%%A.bat"
for %%A in (MarqueeManager.attract MarqueeManager.attract.ready) do if exist "%SCRIPTS%\%%A" del "%SCRIPTS%\%%A"
if exist "%TARGET%" (
  del "%TARGET%"
  echo Removed MarqueeManager ES start hook:
  echo   %TARGET%
) else (
  echo MarqueeManager ES start hook was not installed:
  echo   %TARGET%
)

echo.
echo RetroBat's updatestores.bat was not modified.
pause
exit /b 0
