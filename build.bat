@echo off
setlocal
cd /d "%~dp0"
dotnet build Swapperino\Swapperino.csproj -c Release
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)
copy /y "Swapperino\bin\Release\Swapperino.dll" "Swapperino.dll" >nul
copy /y "Swapperino\bin\Release\Swapperino.json" "Swapperino.json" >nul
copy /y "Swapperino\bin\Release\Swapperino.deps.json" "Swapperino.deps.json" >nul
echo.
echo Build succeeded! Output is in:
echo   %~dp0Swapperino.dll
echo.
echo To load in FFXIV: Dalamud Settings ^> Experimental ^> Dev Plugin Locations ^> add %~dp0Swapperino.dll
endlocal
