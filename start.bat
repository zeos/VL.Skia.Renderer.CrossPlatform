@echo off
rem Builds VL.Skia.CrossPlatform and opens help\HowTo_Skia3D.vl (or the given .vl) in vvvv gamma with this repo as a
rem source package. Usage: start.bat [nobuild] [patch.vl]
rem vvvv.exe comes from the VVVV environment variable, otherwise the latest vvvv gamma under C:\Program Files\vvvv\.
rem On Windows the node shows VL.Skia's renderer window in the editor; set VL_SKIA_WINDOWS=native first for our own window.
setlocal EnableDelayedExpansion
set "REPO=%~dp0"
set "REPO=%REPO:~0,-1%"
cd /d "%REPO%"

set "PATCH=%REPO%\help\HowTo_Skia3D.vl"
if /i "%~1"=="nobuild" (
  if not "%~2"=="" set "PATCH=%~f2"
) else (
  if not "%~1"=="" set "PATCH=%~f1"
  rem vvvv keeps lib\net10.0\VL.Skia.CrossPlatform.dll open: close vvvv before building
  dotnet build src\VL.Skia.CrossPlatform.csproj -c Debug -nologo -v quiet
  if errorlevel 1 (
    echo.
    echo BUILD FAILED ^(is vvvv still running? it locks lib\net10.0\VL.Skia.CrossPlatform.dll^). vvvv was not started.
    exit /b 1
  )
)
if not exist "%PATCH%" (echo No patch %PATCH% & exit /b 1)

set "VVVVEXE="
if defined VVVV (
  if exist "%VVVV%\vvvv.exe" (set "VVVVEXE=%VVVV%\vvvv.exe") else set "VVVVEXE=%VVVV%"
) else (
  rem The latest installed vvvv gamma: folder names sort by version
  for /f "delims=" %%d in ('dir /b /ad /o:-n "%ProgramFiles%\vvvv\vvvv_gamma_*" 2^>nul') do (
    if not defined VVVVEXE if exist "%ProgramFiles%\vvvv\%%d\vvvv.exe" set "VVVVEXE=%ProgramFiles%\vvvv\%%d\vvvv.exe"
  )
)
if not exist "%VVVVEXE%" (echo No vvvv gamma found. Set VVVV to vvvv.exe or its folder. & exit /b 1)

rem vvvv treats every subfolder of a package repository as a source package. The parent of this repo holds other
rem repos, so a folder with a single junction to this repo is the package repository instead. NuGet packages such as
rem VL.Skia3d come from the NuGet cache as usual.
set "PKGREPO=%LOCALAPPDATA%\VL.Skia.CrossPlatform\package-repository"
if not exist "%PKGREPO%" mkdir "%PKGREPO%"
if exist "%PKGREPO%\VL.Skia.CrossPlatform" rmdir "%PKGREPO%\VL.Skia.CrossPlatform"
mklink /J "%PKGREPO%\VL.Skia.CrossPlatform" "%REPO%" >nul || (echo Could not create the junction in "%PKGREPO%". & exit /b 1)

echo Starting %VVVVEXE%
rem The document goes first: --package-repositories takes a list and would swallow it.
start "" "%VVVVEXE%" "%PATCH%" --package-repositories "%PKGREPO%"
