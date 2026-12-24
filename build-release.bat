@echo off
setlocal
cd /d "%~dp0"
echo Building caffero TurboFox...
dotnet restore
if errorlevel 1 goto failed
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "publish"
if errorlevel 1 goto failed
echo.
echo Build complete. App: publish\caffero-TurboFox.exe
pause
exit /b 0
:failed
echo Build failed. Install .NET 10 SDK and try again.
pause
exit /b 1
