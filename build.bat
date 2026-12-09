@echo off
setlocal EnableExtensions
cd /d "%~dp0"
title REX Studio - Build
rem One-click build of the main interface (REXStudioCore.exe).
rem Finds LLVM automatically when it is installed but not on PATH.
if exist "C:\Program Files\LLVM\bin\clang-cl.exe" set "PATH=C:\Program Files\LLVM\bin;%PATH%"
where clang-cl.exe >nul 2>nul
if errorlevel 1 goto missing_tools
where lld-link.exe >nul 2>nul
if errorlevel 1 goto missing_tools
call "Source\Studio\build_studio_core.bat"
if errorlevel 1 goto failed
echo.
echo ========================================
echo  BUILD OK - REXStudioCore.exe
echo ========================================
pause
exit /b 0
:missing_tools
echo ERROR: clang-cl / lld-link not found.
echo Install LLVM from https://llvm.org/builds/ and keep the default path,
echo or add the LLVM bin folder to the PATH environment variable.
pause
exit /b 1
:failed
echo.
echo BUILD FAILED - see the errors above.
pause
exit /b 1
