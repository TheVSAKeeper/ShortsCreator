@echo off
setlocal
cd /d "%~dp0"
dotnet run --project ShortsCreator.Wpf\ShortsCreator.Wpf.csproj --configuration Release -- %*
set "STUDIO_EXIT_CODE=%errorlevel%"
if not "%STUDIO_EXIT_CODE%"=="0" if "%~1"=="" pause
exit /b %STUDIO_EXIT_CODE%
