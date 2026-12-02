@echo off
rem Traces the pine tree drawing (assets\textures-references\pine-tree.png) into the shapes the app
rem draws (src\PineArt.cs). Run build.cmd afterwards to see it.
setlocal
cd /d "%~dp0.."
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

"%CSC%" /nologo /optimize+ /out:tools\TraceTree.exe /r:System.Drawing.dll tools\TraceTree.cs tools\Tracing.cs || goto :fail
tools\TraceTree.exe assets\textures-references\pine-tree.png src\PineArt.cs || goto :fail
del tools\TraceTree.exe
echo.
echo Traced into src\PineArt.cs. Now run build.cmd.
exit /b 0

:fail
echo.
echo Tracing failed.
exit /b 1
