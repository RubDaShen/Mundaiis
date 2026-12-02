@echo off
rem Traces the Christmas lights drawing (assets\textures-references\christmas-lights.png) into the shapes
rem the app draws (src\LightsArt.cs). Run build.cmd afterwards to see it.
setlocal
cd /d "%~dp0.."
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

"%CSC%" /nologo /optimize+ /out:tools\TraceLights.exe /r:System.Drawing.dll tools\TraceLights.cs tools\Tracing.cs || goto :fail
tools\TraceLights.exe assets\textures-references\christmas-lights.png src\LightsArt.cs || goto :fail
del tools\TraceLights.exe
echo.
echo Traced into src\LightsArt.cs. Now run build.cmd.
exit /b 0

:fail
echo.
echo Tracing failed.
exit /b 1
