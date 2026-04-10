@echo off
setlocal

set "SCRIPT_DIR=%~dp0"
for %%I in ("%SCRIPT_DIR%..") do set "REPO_ROOT=%%~fI"
set "PROJECT_FILE=%REPO_ROOT%\DefLoadCache.csproj"
set "BUILD_DIR=%REPO_ROOT%\artifacts\DefLoadCache"

if not exist "%PROJECT_FILE%" (
    echo Project file not found: "%PROJECT_FILE%"
    exit /b 1
)

where dotnet >nul 2>nul
if errorlevel 1 (
    echo dotnet SDK was not found in PATH.
    exit /b 1
)

dotnet build "%PROJECT_FILE%" -c Release
if errorlevel 1 exit /b %errorlevel%

echo.
echo Build output is ready in:
echo "%BUILD_DIR%"

exit /b 0
