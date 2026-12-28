@echo off
rem Builds the single-file program native\MusicBox.exe (C# 14, .NET 10, WPF).
rem Needs the .NET 10 SDK, from .tools\dotnet or from the PATH.
rem Optional extras are embedded when present: MusicBox.Audio\sounds.pack and native\fumo\*.png.
rem Line numbers are embedded (+0.2 MB) so that crash logs name the exact line, with paths relative to musicbox-next.
setlocal
cd /d "%~dp0.."

set "DOTNET=%~dp0..\.tools\dotnet\dotnet.exe"
if not exist "%DOTNET%" set "DOTNET=dotnet"

"%DOTNET%" publish "musicbox-next\MusicBox.App\MusicBox.App.csproj" ^
  -c Release -r win-x64 --self-contained false ^
  -p:PublishSingleFile=true ^
  -p:RuntimeFrameworkVersion=10.0.0 ^
  -p:RollForward=LatestMajor ^
  -p:DebugType=embedded -p:EnableSourceLink=false "-p:PathMap=%CD%\musicbox-next=." ^
  --nologo -v q

rem A missing SDK gives a negative code, which "if errorlevel 1" would not catch.
if not "%errorlevel%"=="0" (
  echo Build failed. It needs the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0
  exit /b 1
)

copy /Y "musicbox-next\MusicBox.App\bin\Release\net10.0-windows\win-x64\publish\MusicBox.App.exe" "native\MusicBox.exe" >nul
if errorlevel 1 (
  echo Failed to copy MusicBox.exe - file may be in use.
  exit /b 1
)
echo Built unified single-file executable: native\MusicBox.exe
