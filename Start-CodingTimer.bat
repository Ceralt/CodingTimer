@echo off
setlocal
cd /d "%~dp0"
if exist "publish\CodingTimer.exe" (
  start "" "publish\CodingTimer.exe"
) else (
  dotnet run --project CodingTimer.csproj
)
endlocal
