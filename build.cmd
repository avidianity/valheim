@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if not defined VALHEIM_DIR set "VALHEIM_DIR=%ProgramFiles(x86)%\Steam\steamapps\common\Valheim"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" ValheimQoL.csproj /nologo /v:minimal /t:Rebuild
