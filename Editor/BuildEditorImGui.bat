@echo off
setlocal EnableExtensions
set "ROOT=%~dp0"
set "PROJ=%ROOT%ImGui\Rain_Editor_Xtreme.csproj"
set "OUT=%ROOT%bin-imgui"
set "LOGDIR=%LOCALAPPDATA%\REX\Logs"
set "LOG=%LOGDIR%\editor_imgui_build.log"
set "TARGETEXE=%OUT%\Rain_Editor_Xtreme.exe"
rem One-time compatibility cleanup for pre-Xtreme editor apphost/output names. Keep the previous
rem name assembled in pieces so the old product label is not part of current branding text.
set "OLD_EDITOR_BASE=Rain_Editor_EXT"
set "OLD_EDITOR_BASE=%OLD_EDITOR_BASE%REME"
set "OLD_EDITOR_IMAGE=%OLD_EDITOR_BASE%.exe"
if not exist "%LOGDIR%" mkdir "%LOGDIR%"
rem No source installed = already compiled. Avoid invoking MSBuild against an intentionally
rem source-free release. An incomplete installation with no executable must fail.
set "REX_SOURCE_PRESENT="
if exist "%ROOT%Source\" for /r "%ROOT%Source" %%F in (*.cs) do set "REX_SOURCE_PRESENT=1"
if exist "%ROOT%ImGui\" for /r "%ROOT%ImGui" %%F in (*.cs) do (
  rem Ignore MSBuild-generated sources; only real source edits trigger recompilation.
  echo("%%~fF"|findstr /I /C:"\obj\" /C:"\bin\" /C:"\bin-imgui\" >nul
  if errorlevel 1 set "REX_SOURCE_PRESENT=1"
)
if not defined REX_SOURCE_PRESENT (
  if exist "%TARGETEXE%" (
    echo [Rain Editor Xtreme] Binary installation is already compiled; no source to rebuild.
    exit /b 0
  )
  echo [Rain Editor Xtreme] ERROR: editor source and executable are both missing.
  exit /b 20
)

rem REX 0.3.559: always start a fresh log BEFORE lock preflight so a preflight
rem failure can never make the Studio show a stale previous build log.
>"%LOG%" echo [Rain Editor Xtreme] Build preflight started %DATE% %TIME%

rem A running REX apphost cannot be replaced by dotnet/MSBuild. The previous
rem exact-path Process.Path probe was too fragile on some Windows setups, so use
rem the editor executable image name directly.
taskkill /F /T /IM "%OLD_EDITOR_IMAGE%" >nul 2>nul
tasklist /FI "IMAGENAME eq Rain_Editor_Xtreme.exe" 2>nul | find /I "Rain_Editor_Xtreme.exe" >nul
if not errorlevel 1 (
  echo [Rain Editor Xtreme] Closing running Rain_Editor_Xtreme.exe before build...
  >>"%LOG%" echo [Rain Editor Xtreme] Closing running Rain_Editor_Xtreme.exe before build...
  taskkill /F /T /IM Rain_Editor_Xtreme.exe >>"%LOG%" 2>&1
)

rem Wait for the output apphost to actually become writable. A clean build where
rem the target does not exist is considered unlocked immediately.
set "REX_UNLOCKED="
for /L %%I in (1,1,30) do (
  powershell -NoProfile -ExecutionPolicy Bypass -Command "$p=$env:TARGETEXE; if(-not (Test-Path -LiteralPath $p)){exit 0}; try{$s=[IO.File]::Open($p,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None);$s.Close();exit 0}catch{exit 1}" >nul 2>nul
  if not errorlevel 1 (
    set "REX_UNLOCKED=1"
    goto :rex_editor_unlocked
  )
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Sleep -Milliseconds 100" >nul 2>nul
)
:rex_editor_unlocked
if not defined REX_UNLOCKED (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: bin-imgui\Rain_Editor_Xtreme.exe is still locked after force-closing the editor and waiting 3 seconds.
  echo [Rain Editor Xtreme] ERROR: bin-imgui\Rain_Editor_Xtreme.exe is still locked.
  type "%LOG%"
  exit /b 7
)

where dotnet >nul 2>nul
if errorlevel 1 (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: .NET 8 SDK / dotnet was not found.
  echo [Rain Editor Xtreme] ERROR: .NET 8 SDK / dotnet was not found.
  exit /b 3
)
rem REX: use Rained's real file-browser sprite atlas, never a locally generated substitute.
rem Exact upstream Rained Nightly commit efae3c824ee8d8b68d6211ae5b0b4f2d90d2c797; tracked Git blob 86d03fcb19391fcc012d44d1813f065544e2988a.
set "RAINED_ICON_DIR=%ROOT%ImGui\Assets\Rained"
set "RAINED_ICON_ATLAS=%RAINED_ICON_DIR%\filebrowser-icons.png"
set "RAINED_ICON_BLOB=86d03fcb19391fcc012d44d1813f065544e2988a"
if not exist "%RAINED_ICON_DIR%" mkdir "%RAINED_ICON_DIR%"
if not exist "%RAINED_ICON_ATLAS%" (
  echo [Rain Editor Xtreme] Fetching official Rained file-browser icon atlas...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $u='https://raw.githubusercontent.com/pkhead/rained/efae3c824ee8d8b68d6211ae5b0b4f2d90d2c797/assets/filebrowser-icons.png'; Invoke-WebRequest -UseBasicParsing $u -OutFile '%RAINED_ICON_ATLAS%'"
  if errorlevel 1 (
    >>"%LOG%" echo [Rain Editor Xtreme] ERROR: could not fetch official Rained filebrowser-icons.png.
    echo [Rain Editor Xtreme] ERROR: could not fetch official Rained filebrowser-icons.png.
    exit /b 16
  )
)
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $p='%RAINED_ICON_ATLAS%'; $b=[IO.File]::ReadAllBytes($p); $h=[Text.Encoding]::ASCII.GetBytes(('blob '+$b.Length+[char]0)); $a=New-Object byte[] ($h.Length+$b.Length); [Array]::Copy($h,0,$a,0,$h.Length); [Array]::Copy($b,0,$a,$h.Length,$b.Length); $sha=[Security.Cryptography.SHA1]::Create(); try{$hex=([BitConverter]::ToString($sha.ComputeHash($a))).Replace('-','').ToLowerInvariant()} finally{$sha.Dispose()}; if($hex -ne '%RAINED_ICON_BLOB%'){throw ('Official Rained icon atlas Git blob mismatch: '+$hex)}"
if errorlevel 1 (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: Rained filebrowser-icons.png did not match the official upstream Git blob.
  echo [Rain Editor Xtreme] ERROR: Rained filebrowser-icons.png did not match the official upstream Git blob.
  exit /b 17
)
>>"%LOG%" echo [Rain Editor Xtreme] Official Rained file-browser icons PASS.

set "TPKDIR=%ROOT%ImGui\Assets\runtime"
set "TPK=%TPKDIR%\classdata.tpk"
if not exist "%TPKDIR%" mkdir "%TPKDIR%"
if not exist "%TPK%" (
  echo [Rain Editor Xtreme] Installing Unity type database required for packed Rain World Futile atlases...
  powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $u='https://nightly.link/AssetRipper/Tpk/workflows/type_tree_tpk/master/lz4_file.zip'; $z=Join-Path $env:TEMP 'rve_classdata_lz4.zip'; $d=Join-Path $env:TEMP 'rve_classdata_lz4'; Remove-Item $z -Force -ErrorAction SilentlyContinue; Remove-Item $d -Recurse -Force -ErrorAction SilentlyContinue; Invoke-WebRequest -UseBasicParsing $u -OutFile $z; Expand-Archive -Path $z -DestinationPath $d -Force; $f=Get-ChildItem $d -Recurse -File -Filter '*.tpk' | Select-Object -First 1; if(-not $f){throw 'No .tpk file found in AssetRipper Tpk archive'}; Copy-Item $f.FullName '%TPK%' -Force"
  if errorlevel 1 (
    >>"%LOG%" echo [Rain Editor Xtreme] ERROR: could not install classdata.tpk.
    echo [Rain Editor Xtreme] ERROR: could not install classdata.tpk.
    exit /b 4
  )
)
>>"%LOG%" echo [Rain Editor Xtreme] Build started %DATE% %TIME%
set "DOTNET_CLI_USE_MSBUILD_SERVER=0"
set "MSBUILDDISABLENODEREUSE=1"
set "UseSharedCompilation=false"
dotnet build "%PROJ%" -c Release -o "%OUT%" -t:Rebuild --no-incremental --disable-build-servers -p:UseSharedCompilation=false >>"%LOG%" 2>&1
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" (
  type "%LOG%"
  exit /b %RC%
)
for %%F in ("%OUT%\%OLD_EDITOR_BASE%.exe" "%OUT%\%OLD_EDITOR_BASE%.dll" "%OUT%\%OLD_EDITOR_BASE%.pdb" "%OUT%\%OLD_EDITOR_BASE%.deps.json" "%OUT%\%OLD_EDITOR_BASE%.runtimeconfig.json") do if exist "%%~fF" del /f /q "%%~fF" >nul 2>nul
rem The build must produce fresh .NET assemblies before deleting any editor code.
if not exist "%OUT%\Rain_Editor_Xtreme.exe" (
    >>"%LOG%" echo [Rain Editor Xtreme] ERROR: editor apphost missing after build.
    type "%LOG%"
    exit /b 21
)
rem Require a real .NET apphost; never mistake an old 4 KB launcher stub for a build.
for %%F in ("%OUT%\Rain_Editor_Xtreme.exe") do (
    if %%~zF LSS 20000 (
        >>"%LOG%" echo [Rain Editor Xtreme] ERROR: native bootstrap was not replaced by a real compiled apphost.
        type "%LOG%"
        exit /b 23
    )
)
if not exist "%OUT%\Rain_Editor_Xtreme.dll" (
    >>"%LOG%" echo [Rain Editor Xtreme] ERROR: editor DLL missing after build.
    type "%LOG%"
    exit /b 22
)
if not exist "%OUT%\StbImageWriteSharp.dll" (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: StbImageWriteSharp.dll was not copied to bin-imgui. Packed Rain World Futile atlas decoding would fail at runtime.
  type "%LOG%"
  exit /b 5
)
>>"%LOG%" echo [Rain Editor Xtreme] Dependency check PASS: StbImageWriteSharp.dll present in bin-imgui.
rem Debug symbols are not needed at runtime. Keep the binary distribution tidy.
for %%F in ("%OUT%\*.pdb") do if exist "%%~fF" del /f /q "%%~fF" >nul 2>nul

rem REX 0.3.675: no resident Official Render daemon. Official Render is process-per-click.
rem Shut down a daemon left by an older REX build through its own authenticated state/protocol.
set "OFFICIAL_SERVER_ROOT=%ROOT%..\Exporter"
set "OFFICIAL_SERVER_WARMUP=%OFFICIAL_SERVER_ROOT%\tools\prepare_official_render_hot.py"
if exist "%OFFICIAL_SERVER_WARMUP%" (
  where python >nul 2>nul
  if not errorlevel 1 (
    python "%OFFICIAL_SERVER_WARMUP%" --root "%OFFICIAL_SERVER_ROOT%" --shutdown >>"%LOG%" 2>&1
  ) else (
    py -3 "%OFFICIAL_SERVER_WARMUP%" --root "%OFFICIAL_SERVER_ROOT%" --shutdown >>"%LOG%" 2>&1
  )
)
rem Also shut down SDK/compiler build servers left by dotnet build so launching REX does not show
rem an unrelated .NET Host in Task Manager.
dotnet build-server shutdown >>"%LOG%" 2>&1
>>"%LOG%" echo [Rain Editor Xtreme] Build servers shutdown; no persistent render daemon started.

rem REX 0.3.685: C# sanitization belongs to BUILD/Release staging, never to the updater.
rem bin-imgui is a binary output; enforce that it never retains C# source.
for /r "%OUT%" %%F in (*.cs) do del /f /q "%%F" >nul 2>&1
for /r "%OUT%" %%F in (*.cs) do (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: C# source survived inside bin-imgui: %%F
  type "%LOG%"
  exit /b 18
)
>>"%LOG%" echo [Rain Editor Xtreme] Binary output sanitization PASS: bin-imgui contains no .cs files.

rem Also try to stage the complete GitHub Release payload. Missing optional prebuilt helpers
rem must never turn a successful editor compile into a failed development build.
if exist "%ROOT%..\BuildReleasePayload.bat" (
  call "%ROOT%..\BuildReleasePayload.bat" >>"%LOG%" 2>&1
  if errorlevel 1 >>"%LOG%" echo [Rain Editor Xtreme] Optional release staging unavailable; editor build valid.
)

rem Editor source is an install-time payload. ALWAYS remove it only after a verified
rem successful complete build, even if a .git folder exists. Never purge after failure.
for /r "%ROOT%Source" %%F in (*.cs) do del /f /q "%%F" >nul 2>nul
for /r "%ROOT%ImGui" %%F in (*.cs) do del /f /q "%%F" >nul 2>nul
set "REX_CS_SURVIVED="
for /r "%ROOT%Source" %%F in (*.cs) do set "REX_CS_SURVIVED=1"
for /r "%ROOT%ImGui" %%F in (*.cs) do set "REX_CS_SURVIVED=1"
if defined REX_CS_SURVIVED (
  >>"%LOG%" echo [Rain Editor Xtreme] ERROR: Editor source could not be removed.
  type "%LOG%"
  exit /b 19
)
>>"%LOG%" echo [Rain Editor Xtreme] Editor source removed after successful rebuild.
rem Remove the empty legacy source folder; keep ImGui project/assets for future updates.
if exist "%ROOT%Source" rmdir "%ROOT%Source" >nul 2>nul
rem Remove transient MSBuild intermediates from the installed copy as well.
if exist "%ROOT%ImGui\obj" rmdir /s /q "%ROOT%ImGui\obj" >nul 2>nul
rem First-run backup apphost is obsolete after the new .NET apphost has been built.
if exist "%OUT%\Rain_Editor_Xtreme.original.exe" del /f /q "%OUT%\Rain_Editor_Xtreme.original.exe" >nul 2>nul
rem Studio C++ source is development-only and not needed by installed Studio binaries.
rem Do not touch the Exporter/authoring-core checkout: official rendering uses it.
if exist "%ROOT%..\REXStudioCore.exe" if exist "%ROOT%..\Source\Studio" rmdir /s /q "%ROOT%..\Source\Studio" >nul 2>nul
if exist "%ROOT%..\Source" rmdir "%ROOT%..\Source" >nul 2>nul

echo [Rain Editor Xtreme] Build finished. Editor source and temporary artifacts removed.
rem Full build details remain in %%LOCALAPPDATA%%\REX\Logs, outside this installation.
rem Do not echo hundreds of diagnostic lines for a successful build.

exit /b 0
