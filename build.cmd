@echo off
setlocal
cd /d "%~dp0"
if exist dist\BepInEx (echo Move dist\BepInEx aside before rebuilding. & exit /b 1)
if not exist dist mkdir dist
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:dist\Build.exe /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll Build.cs || exit /b 1
dist\Build.exe
