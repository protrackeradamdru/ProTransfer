@echo off
title ProTransfer
cd /d "%~dp0"
echo Building ProTransfer. Please wait...
set DOTNET_CLI_TELEMETRY_OPTOUT=1
set DOTNET_NOLOGO=1
"%ProgramFiles%\dotnet\dotnet.exe" build "src\ProTransfer.csproj" -c Release -o "App" -v minimal > "build-log.txt" 2>&1
if errorlevel 1 goto failed
start "" "App\ProTransfer.exe"
exit /b 0
:failed
echo.
echo It did not build. Tell Claude. You do not need to read anything.
pause
