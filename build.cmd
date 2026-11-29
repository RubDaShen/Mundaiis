@echo off
rem Builds Mundaiis.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "OPTS=/nologo /codepage:65001 /target:winexe /optimize+ /unsafe /platform:anycpu /win32manifest:app.manifest /r:System.Windows.Forms.dll /r:System.Drawing.dll"

rem Stop a running copy so the .exe can be replaced.
if exist Mundaiis.exe (
  start "" /wait Mundaiis.exe --exit
  ping -n 2 127.0.0.1 >nul
)

"%CSC%" %OPTS% /out:Mundaiis.exe src\*.cs || goto :fail
start "" /wait Mundaiis.exe --write-icon snow.ico || goto :fail
"%CSC%" %OPTS% /win32icon:snow.ico /out:Mundaiis.exe src\*.cs || goto :fail
echo.
echo Built %~dp0Mundaiis.exe
exit /b 0

:fail
echo.
echo Build failed.
exit /b 1
