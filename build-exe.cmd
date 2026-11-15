@echo off
cd /d "%~dp0"
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
echo.
echo Done: %~dp0dist\Charon.exe
pause
