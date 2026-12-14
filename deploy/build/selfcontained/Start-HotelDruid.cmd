@echo off
setlocal EnableExtensions
cd /d "%~dp0"

set "PORT=8080"
set "DATAROOT=%~dp0data"

:parse
if "%~1"=="" goto parsed
if /I "%~1"=="-Port" goto setport
if /I "%~1"=="--port" goto setport
if /I "%~1"=="-Data" goto setdata
if /I "%~1"=="--data" goto setdata
if /I "%~1"=="-?" goto usage
if /I "%~1"=="/?" goto usage
if /I "%~1"=="--help" goto usage
echo Unknown argument: %~1
goto usage

:setport
if "%~2"=="" (
  echo -Port needs a number.
  goto usage
)
set "PORT=%~2"
shift /1
shift /1
goto parse

:setdata
if "%~2"=="" (
  echo -Data needs a folder.
  goto usage
)
set "DATAROOT=%~2"
shift /1
shift /1
goto parse

:parsed
echo %PORT%| findstr /r "^[1-9][0-9]*$" >nul
if errorlevel 1 (
  echo Port must be a number from 1 to 65535.
  exit /b 1
)
if %PORT% GTR 65535 (
  echo Port must be a number from 1 to 65535.
  exit /b 1
)
if not exist "%~dp0HotelDruid.Api.exe" (
  echo HotelDruid.Api.exe was not found in this folder.
  exit /b 1
)

if not exist "%DATAROOT%" mkdir "%DATAROOT%"
if errorlevel 1 (
  echo Could not create the data folder %DATAROOT%
  exit /b 1
)
for %%I in ("%DATAROOT%") do set "DATAROOT=%%~fI"
for %%I in ("%DATAROOT%\..") do set "LOGDIR=%%~fI\logs"
if not exist "%LOGDIR%" mkdir "%LOGDIR%"

set "HOTELDRUID_DATAROOT=%DATAROOT%"
set "HOTELDRUID_LOGDIR=%LOGDIR%"
set "ASPNETCORE_ENVIRONMENT=Production"
set "ASPNETCORE_URLS=http://127.0.0.1:%PORT%"
echo HotelDruid is starting at http://127.0.0.1:%PORT%/
echo The hotel files are in %DATAROOT%
echo Close this window to stop the desk.
"%~dp0HotelDruid.Api.exe"
exit /b %ERRORLEVEL%

:usage
echo Usage: Start-HotelDruid.cmd [-Port 8080] [-Data folder]
echo.
echo -Port is the port on this computer. The address is http://127.0.0.1:that-port/
echo -Data is this hotel's folder. Logs are a logs folder next to it.
echo A second hotel is the same command with another port and another folder.
echo Example: Start-HotelDruid.cmd -Port 8081 -Data C:\Hotels\Second\data
exit /b 1
