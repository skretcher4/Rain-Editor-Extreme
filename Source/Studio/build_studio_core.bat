@echo off
setlocal EnableExtensions
cd /d "%~dp0"
where clang-cl.exe >nul 2>nul || (echo ERROR: clang-cl.exe not found.& exit /b 1)
where lld-link.exe >nul 2>nul || (echo ERROR: lld-link.exe not found.& exit /b 1)

rem Keep the StudioCore executable icon bound to the canonical REXStudio.ico.
rem Prefer rebuilding the resource when the Windows SDK resource compiler is available;
rem otherwise use the checked-in StudioIcon.res fallback already shipped with the project.
where rc.exe >nul 2>nul
if not errorlevel 1 (
    rc.exe /nologo /fo StudioIcon.res StudioIcon.rc
    if errorlevel 1 exit /b 1
)
if not exist StudioIcon.res (echo ERROR: StudioIcon.res missing.& exit /b 1)

rem IMPORTANT: do NOT disable stack probing with a huge /Gs value.
rem MainProc and updater paths can use >4 KB stack frames. clang emits __chkstk,
rem and chkstk.S provides the Windows x64 page-by-page stack probe.
clang-cl.exe /nologo /c /O2 /std:c++17 /GS- /GR- /EHs-c- /Zl /Fo:REXStudioCore.obj Rain_Editor_Xtreme_Studio.cpp
if errorlevel 1 exit /b 1
clang-cl.exe /nologo /c /Fo:chkstk.obj chkstk.S
if errorlevel 1 exit /b 1
lld-link.exe /nologo /subsystem:windows /entry:WinMainCRTStartup /nodefaultlib /out:"..\..\REXStudioCore.exe" REXStudioCore.obj chkstk.obj StudioIcon.res kernel32.lib user32.lib gdi32.lib shell32.lib comdlg32.lib ole32.lib gdiplus.lib opengl32.lib
if errorlevel 1 exit /b 1
del /q REXStudioCore.obj chkstk.obj >nul 2>nul
echo Built: ..\..\REXStudioCore.exe
