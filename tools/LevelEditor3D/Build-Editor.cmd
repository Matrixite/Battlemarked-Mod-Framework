@echo off
setlocal
cd /d "%~dp0"
echo Building BMF 3D Level Editor with the .NET 8 Windows SDK...
dotnet build BMF.LevelEditor.csproj -c Release --disable-build-servers -p:UseSharedCompilation=false -nr:false
if errorlevel 1 (
    echo Build failed. Install the .NET 8 SDK for Windows and see the errors above.
    pause
    exit /b 1
)
start "" "%~dp0bin\Release\net8.0-windows\BMF.LevelEditor.exe"
