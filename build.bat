@echo off
setlocal
echo === Building MyDesktopWife ===
set "ROOT=%~dp0"
if "%ROOT:~-1%"=="\" set "ROOT=%ROOT:~0,-1%"
set "STAGE=%TEMP%\MyDesktopWife_publish_stage"

if exist "%STAGE%" rmdir /s /q "%STAGE%"
if exist "%ROOT%\src\bin" rmdir /s /q "%ROOT%\src\bin"
if exist "%ROOT%\src\obj" rmdir /s /q "%ROOT%\src\obj"

dotnet publish "%ROOT%\src\MyDesktopWife.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:DebugType=none -p:DebugSymbols=false -o "%STAGE%"
if errorlevel 1 (
    echo Build failed!
    pause
    exit /b 1
)

copy /y "%STAGE%\MyDesktopWife.exe" "%ROOT%\MyDesktopWife.exe" >nul
rmdir /s /q "%STAGE%" 2>nul
rmdir /s /q "%ROOT%\src\bin" 2>nul
rmdir /s /q "%ROOT%\src\obj" 2>nul

echo === Done! Run MyDesktopWife.exe ===
endlocal
