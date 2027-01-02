@echo off
setlocal EnableExtensions DisableDelayedExpansion
pushd "%~dp0" || exit /b 1
set "SDK=dotnet"
if defined DOTNET_ROOT if exist "%DOTNET_ROOT%\dotnet.exe" set "SDK=%DOTNET_ROOT%\dotnet.exe"
if not "%~1"=="" set "SDK=%~1"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
if not exist "Codec\OCStudio.Media.dll" (
  echo Run bash Codec/build-media.sh in MSYS2 UCRT64 first. See README.md.
  popd
  exit /b 1
)
"%SDK%" --version || goto fail
"%SDK%" restore OCStudio.csproj --locked-mode || goto fail
"%SDK%" restore Tests\ArchiveChecks.csproj --locked-mode || goto fail
"%SDK%" run --project Tests\ArchiveChecks.csproj -c Release --no-restore || goto fail
"%SDK%" publish OCStudio.csproj -c Release --no-restore -p:StudioProbe=false || goto fail
echo OK: %~dp0bin\Release\net10.0-windows10.0.26100.0\win-x64\publish\OC Studio.exe
popd
exit /b 0
:fail
echo Build failed. Use .NET SDK 10 x64 on Windows.
popd
exit /b 1
