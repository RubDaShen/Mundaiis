@echo off
rem Traces the Christmas lights drawings (assets\textures-references\christmas-lights.png, for a window's
rem top-left corner, christmas-lights-2.png, for its top-right one, and christmas-lights-3.png, for its top
rem edge in between) into the shapes the app draws (src\LightsArt.cs). Run build.cmd afterwards to see them.
setlocal
cd /d "%~dp0.."
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "ART=assets\textures-references"

"%CSC%" /nologo /optimize+ /out:tools\TraceLights.exe /r:System.Drawing.dll tools\TraceLights.cs tools\Tracing.cs || goto :fail
tools\TraceLights.exe src\LightsArt.cs %ART%\christmas-lights.png %ART%\christmas-lights-2.png %ART%\christmas-lights-3.png || goto :fail
del tools\TraceLights.exe
echo.
echo Traced into src\LightsArt.cs. Now run build.cmd.
exit /b 0

:fail
echo.
echo Tracing failed.
exit /b 1
