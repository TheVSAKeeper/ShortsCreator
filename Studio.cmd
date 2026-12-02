@echo off
cd /d "%~dp0"
dotnet run --project ShortsCreator.Wpf\ShortsCreator.Wpf.csproj --configuration Release
if errorlevel 1 pause
