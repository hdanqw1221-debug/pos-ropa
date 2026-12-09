@echo off
setlocal
set "POS_ROPA_ROOT=%~dp0"
for /f "delims=" %%V in ('powershell -NoProfile -Command "([xml](Get-Content -LiteralPath (Join-Path $env:POS_ROPA_ROOT 'Directory.Build.props'))).Project.PropertyGroup.Version"') do set "POS_ROPA_VERSION=%%V"
if exist "%~dp0artifacts\release\app-%POS_ROPA_VERSION%\PosRopa.exe" (
    start "POS Ropa" "%~dp0artifacts\release\app-%POS_ROPA_VERSION%\PosRopa.exe" %*
    exit /b
)
dotnet run --project "%~dp0src\PosRopa.Desktop\PosRopa.Desktop.csproj" --configuration Release --artifacts-path "%~dp0artifacts\run" -- %*
if errorlevel 1 pause
