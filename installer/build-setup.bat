@echo off
rem Builds publish\setup\Starmetry-Setup-<version>.exe with Inno Setup (ISCC.exe).
rem Before: Claude puts the program files into publish\win-x64\ (scripts/build.sh publish).
setlocal
cd /d "%~dp0.."

for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "([xml](Get-Content 'Directory.Build.props')).Project.PropertyGroup.Version"`) do set "VER=%%v"
if not defined VER (
  echo Version not found in Directory.Build.props.
  goto fail
)

if not exist "publish\win-x64\Starmetry.exe" (
  echo publish\win-x64\Starmetry.exe is missing - the program files have to be published first.
  goto fail
)

set "ISCC="
for %%p in ("%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" "%ProgramFiles%\Inno Setup 6\ISCC.exe" "%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe" "%ProgramFiles(x86)%\Inno Setup 7\ISCC.exe" "%ProgramFiles%\Inno Setup 7\ISCC.exe") do (
  if exist %%p set "ISCC=%%~p"
)
if not defined ISCC for %%i in (ISCC.exe) do set "ISCC=%%~$PATH:i"
if not defined ISCC (
  echo ISCC.exe not found - is Inno Setup installed?
  goto fail
)

echo Starmetry %VER% - %ISCC%
"%ISCC%" /DMyAppVersion=%VER% "installer\Starmetry.iss"
if errorlevel 1 goto fail

echo.
echo Done: publish\setup\Starmetry-Setup-%VER%.exe
pause
exit /b 0

:fail
echo.
echo FAILED
pause
exit /b 1
