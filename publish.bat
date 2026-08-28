@echo off
REM Builds RightKeyboard for deployment.
REM
REM   publish.bat            framework-dependent, ~1 MB, needs the .NET Desktop Runtime 6 or later
REM   publish.bat standalone self-contained single file, ~70 MB, needs nothing installed

setlocal
cd /d "%~dp0"

if /i "%~1"=="standalone" (
    dotnet publish RightKeyboard\RightKeyboard.csproj -c Release -r win-x64 --self-contained true ^
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true ^
        -o publish
) else (
    dotnet publish RightKeyboard\RightKeyboard.csproj -c Release -r win-x64 --self-contained false ^
        -p:PublishSingleFile=true -o publish
)

echo.
echo Output: %~dp0publish\RightKeyboard.exe
endlocal
