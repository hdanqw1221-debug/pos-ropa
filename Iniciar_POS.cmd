@echo off
if exist "%~dp0artifacts\release\app\PosRopa.exe" (
    start "POS Ropa" "%~dp0artifacts\release\app\PosRopa.exe" %*
    exit /b
)
dotnet run --project "%~dp0src\PosRopa.Desktop\PosRopa.Desktop.csproj" --configuration Release --artifacts-path "%~dp0artifacts\run" -- %*
if errorlevel 1 pause
