@echo off
setlocal
cd /d "%~dp0"

for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content Charon.csproj)).Project.PropertyGroup.Version"`) do set VERSION=%%v
if "%VERSION%"=="" set VERSION=dev
set NAME=Charon-%VERSION%-win-x64
set OUT=release\%NAME%

echo Building %NAME% (self-contained, no .NET needed on the target PC)...
if exist release rmdir /s /q release

dotnet publish -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true ^
  -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=none -p:DebugSymbols=false ^
  -o "%OUT%" || goto :fail

copy /y "packaging\README.txt" "%OUT%\README.txt" >nul || goto :fail

powershell -NoProfile -Command "Compress-Archive -Path '%OUT%\*' -DestinationPath 'release\%NAME%.zip' -Force" || goto :fail
powershell -NoProfile -Command "'SHA-256: ' + (Get-FileHash 'release\%NAME%.zip').Hash" 

echo.
echo Done: release\%NAME%.zip
explorer release
pause
exit /b 0

:fail
echo Build failed - send the output above to Claude.
pause
exit /b 1
