@echo off
rem Turns a piece of a world built in Minecraft (Java Edition) into a land that the living wallpaper can
rem show: a layout file in assets\lands, named after the world. In the game, stand where the picture is to
rem be taken from, look the way it is to look, then Save and Quit, and run this. With no name it takes the
rem world played last. The world itself is only read: nothing in it is changed. The land can then be picked
rem in Mundaiis' menu, under Living wallpaper, and build.cmd packs the lands of assets\lands into Mundaiis.exe.
rem   import-world.cmd [world's name] [list] [tilt=degrees] [facing=north, east, south or west]
rem                    [x=n y=n z=n] [out=file.land] [saves=folder] [show=no]
rem What each of these does is told at the top of tools\ImportWorld.cs.
setlocal
cd /d "%~dp0.."
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

"%CSC%" /nologo /optimize+ /unsafe /out:tools\ImportWorld.exe tools\ImportWorld.cs src\Blockland.cs src\BlockArt.cs || goto :fail
tools\ImportWorld.exe %*
set "RESULT=%ERRORLEVEL%"
del tools\ImportWorld.exe
rem The tool answers 0 (done) or 1 (not done), and 16 more when this window was opened for this run alone
rem (started with a double click): the window then stays until a key is pressed, so what it says can be read.
set "OWN="
if %RESULT% geq 16 set "OWN=1" & set /a "RESULT-=16"
if not "%RESULT%"=="0" echo.&echo Importing failed.
if defined OWN echo.&pause
exit /b %RESULT%

:fail
if exist tools\ImportWorld.exe del tools\ImportWorld.exe
echo.
echo Importing failed.
exit /b 1
