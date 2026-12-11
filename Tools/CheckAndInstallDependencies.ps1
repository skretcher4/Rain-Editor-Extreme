# REX Studio: Windows dependency preflight. Direct PowerShell, no launcher BAT.
# CheckOnly and SimulateMissing NEVER install anything or alter the PATH.
[CmdletBinding()]
param(
    [string]$ResultPath = '',
    [string]$LogPath = '',
    [switch]$CheckOnly,
    [switch]$SimulateMissing
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$rexLocal = Join-Path $env:LOCALAPPDATA 'REX'
if (-not $ResultPath) { $ResultPath = Join-Path $rexLocal 'Logs\dependencies_result.ini' }
if (-not $LogPath) { $LogPath = Join-Path $rexLocal 'Logs\dependencies_setup.log' }
$dir = Split-Path -Parent $ResultPath
New-Item -ItemType Directory -Path $dir -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $LogPath) -Force | Out-Null
$ini = [ordered]@{ Status = 'Checking dependencies'; Outcome = 'RUNNING'; PythonState = 'Checking'; PythonVersion=''; PythonExe=''; DotnetState = 'Checking'; DotnetVersion=''; DotnetExe=''; DesktopState='Checking'; GitState = 'Checking'; GitVersion=''; Details='' }
function Save-State {
    $rows = @('[Dependencies]')
    foreach ($k in $ini.Keys) {
        $value = [string]$ini[$k]
        $value = $value.Replace("`r", ' ').Replace("`n", ' ').Replace(';', ',')
        $rows += "$k=$value"
    }
    [IO.File]::WriteAllText($ResultPath, ($rows -join "`r`n")+"`r`n", [Text.Encoding]::Unicode)
}
function Log([string]$text) {
    $line = ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date),$text)
    Add-Content -LiteralPath $LogPath -Value $line -Encoding UTF8
    if ($CheckOnly -or $SimulateMissing) { Write-Host $text }
}
function Phase([string]$message) { $ini.Status = $message; Save-State; Log $message }
function Path-Candidates([string[]]$commandNames) {
    $paths = New-Object 'System.Collections.Generic.List[string]'
    foreach ($c in $commandNames) {
        foreach ($cmd in @(Get-Command $c -All -ErrorAction SilentlyContinue)) {
            if ($cmd.Source -and (Test-Path -LiteralPath $cmd.Source -PathType Leaf)) { $paths.Add($cmd.Source) }
        }
    }
    return $paths
}
# PEP 514 registry, PATH, Python Install Manager/py launcher, and common per-user installers.
# A Python command or an Apps Execution Alias is not considered installed until
# it actually executes the version probe and identifies its real executable.
function Add-PythonCandidate($list, [string]$candidate) {
    if ([string]::IsNullOrWhiteSpace($candidate)) { return }
    $p = [Environment]::ExpandEnvironmentVariables($candidate.Trim().Trim('"'))
    if ($p -and -not [IO.Path]::IsPathRooted($p)) { return }
    if ($p -and (Test-Path -LiteralPath $p -PathType Leaf)) { $list.Add($p) }
}
function Test-PythonExecutable([string]$exe) {
    if (-not $exe -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) { return $null }
    $proc = $null
    try {
        # Timed, redirected subprocess: Store app-execution aliases must never
        # hang the whole Studio preflight or open the Microsoft Store.
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $exe
        $psi.Arguments = '-c "import sys; print(''REX_PYTHON_OK|%s|%s'' % (''.''.join(map(str,sys.version_info[:3])),sys.executable))"'
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $psi.RedirectStandardOutput = $true
        $psi.RedirectStandardError = $true
        $proc = New-Object System.Diagnostics.Process
        $proc.StartInfo = $psi
        if (-not $proc.Start()) { return $null }
        if (-not $proc.WaitForExit(7000)) {
            try { $proc.Kill() } catch { }
            Log "Python candidate timed out: $exe"
            return $null
        }
        if ($proc.ExitCode -ne 0) { return $null }
        $out = $proc.StandardOutput.ReadToEnd()
        foreach($line in ($out -split '[\r\n]+')) {
            if ($line -match '^REX_PYTHON_OK\|(3\.(\d+)\.(\d+))\|(.+)$') {
                $minor=[int]$Matches[2]
                if ($minor -lt 10) { Log "Ignoring Python 3.$minor (requires 3.10+): $exe"; return $null }
                $actual=$Matches[4].Trim()
                if (-not (Test-Path -LiteralPath $actual -PathType Leaf)) { $actual=$exe }
                return @{ Exe=$actual; Version=$Matches[1] }
            }
        }
    } catch { Log "Python candidate unavailable: $exe ($($_.Exception.Message))" }
    finally { if ($proc) { $proc.Dispose() } }
    return $null
}
function Python-Version([string]$exe) {
    $tested=Test-PythonExecutable $exe
    if ($tested) { return $tested.Version }
    return ''
}
function Registry-PythonCandidates($list) {
    # HKCU + HKLM + 32-bit registry reflection (PEP 514), including
    # private/non-Python.org runtimes that do not add themselves to PATH.
    foreach ($root in @('Registry::HKEY_CURRENT_USER\SOFTWARE\Python',
                        'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Python',
                        'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Python',
                        'Registry::HKEY_CURRENT_USER\SOFTWARE\WOW6432Node\Python')) {
        try {
            foreach ($vendor in @(Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue)) {
                foreach ($tag in @(Get-ChildItem -LiteralPath $vendor.PSPath -ErrorAction SilentlyContinue)) {
                    $install = Join-Path $tag.PSPath 'InstallPath'
                    try {
                        $k = Get-Item -LiteralPath $install -ErrorAction Stop
                        $exe = [string]$k.GetValue('ExecutablePath','')
                        if ($exe) { Add-PythonCandidate $list $exe }
                        $folder = [string]$k.GetValue('','')
                        if ($folder) { Add-PythonCandidate $list (Join-Path $folder 'python.exe') }
                    } catch { }
                }
            }
        } catch { }
    }
    foreach ($root in @('Registry::HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\python.exe',
                        'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\python.exe')) {
        try { Add-PythonCandidate $list ([string](Get-Item -LiteralPath $root -ErrorAction Stop).GetValue('','')) } catch { }
    }
}
function Py-LauncherCandidates($list) {
    $launchers = New-Object 'System.Collections.Generic.List[string]'
    foreach($p in @(Path-Candidates @('py.exe','py'))) { Add-PythonCandidate $launchers $p }
    foreach($p in @((Join-Path $env:LOCALAPPDATA 'Programs\Python\Launcher\py.exe'),
                   (Join-Path $env:WINDIR 'py.exe'),
                   (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\py.exe'))) {
        Add-PythonCandidate $launchers $p
    }
    foreach($launcher in $launchers) {
        try {
            # The launcher can select an interpreter absent from PATH. -0p lists
            # all registered versions, while -3 prefers a supported Python 3.
            $paths = @(& $launcher -0p 2>$null)
            foreach($line in $paths) {
                if ([string]$line -match '([A-Za-z]:\\[^\r\n]*?python(?:3(?:\.\d+)?)?\.exe)') {
                    Add-PythonCandidate $list $Matches[1]
                }
            }
        } catch { }
        try {
            $actual = (& $launcher -3 -c 'import sys;print(sys.executable)' 2>$null | Out-String).Trim()
            if ($LASTEXITCODE -eq 0) { Add-PythonCandidate $list $actual }
        } catch { }
    }
}
function Find-Python {
    $all = New-Object 'System.Collections.Generic.List[string]'
    Add-PythonCandidate $all (Join-Path $rexLocal 'Runtime\Python313\python.exe')
    foreach ($var in @('VIRTUAL_ENV','CONDA_PREFIX','PYTHONHOME','PYTHON_ROOT')) {
        $folder=[Environment]::GetEnvironmentVariable($var)
        if ($folder) {
            Add-PythonCandidate $all (Join-Path $folder 'python.exe')
            Add-PythonCandidate $all (Join-Path $folder 'Scripts\python.exe')
        }
    }
    foreach ($root in @((Join-Path $env:LOCALAPPDATA 'Programs\Python'),
                        (Join-Path $env:ProgramFiles 'Python'),
                        (Join-Path $env:USERPROFILE 'AppData\Local\Programs\Python'))) {
        try {
            foreach($sub in @(Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue)) {
                Add-PythonCandidate $all (Join-Path $sub.FullName 'python.exe')
            }
        } catch { }
    }
    foreach($root in @((Join-Path $env:USERPROFILE 'scoop\apps\python'),
                       (Join-Path $env:USERPROFILE 'scoop\apps\python313'),
                       (Join-Path $env:USERPROFILE 'scoop\apps\python312'))) {
        Add-PythonCandidate $all (Join-Path $root 'current\python.exe')
    }
    foreach($root in @((Join-Path $env:USERPROFILE 'anaconda3'),
                       (Join-Path $env:USERPROFILE 'miniconda3'),
                       (Join-Path $env:USERPROFILE 'miniforge3'),
                       (Join-Path $env:ProgramData 'Anaconda3'),
                       (Join-Path $env:ProgramData 'Miniconda3'))) {
        Add-PythonCandidate $all (Join-Path $root 'python.exe')
    }
    $pyenv=Join-Path $env:USERPROFILE '.pyenv\pyenv-win\versions'
    try { foreach($sub in @(Get-ChildItem -LiteralPath $pyenv -Directory -ErrorAction SilentlyContinue)) {
        Add-PythonCandidate $all (Join-Path $sub.FullName 'python.exe')
    } } catch { }
    Registry-PythonCandidates $all
    Py-LauncherCandidates $all
    foreach($candidate in @(Path-Candidates @('python.exe','python3.exe','python','python3'))) {
        Add-PythonCandidate $all $candidate
    }
    try { foreach($line in @(& where.exe python.exe 2>$null) + @(& where.exe python3.exe 2>$null)) {
        Add-PythonCandidate $all ([string]$line)
    } } catch { }
    foreach($name in @('Python314','Python313','Python312','Python311','Python310')) {
        if ($env:SystemDrive) { Add-PythonCandidate $all ($env:SystemDrive+'\'+$name+'\python.exe') }
    }
    $seen = @{}
    foreach($exe in $all) {
        if(!$exe -or $seen.ContainsKey($exe.ToLowerInvariant())) { continue }
        $seen[$exe.ToLowerInvariant()] = $true
        $result=Test-PythonExecutable $exe
        if($result) { Log "Existing Python verified: $($result.Version) ($($result.Exe)). Skipping Python installation."; return $result }
    }
    Log ('No compatible Python 3.10+ executable found after probing '+$seen.Count+' unique candidates.')
    return $null
}
function Dotnet-Info([string]$exe) {
    if (-not $exe -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) { return $null }
    try {
        $sdks = @(& $exe --list-sdks 2>$null)
        $runtimes = @(& $exe --list-runtimes 2>$null)
        if($LASTEXITCODE -ne 0) { return $null }
        $sdk8 = @($sdks | Where-Object { $_ -match '^8\.\d+\.\d+\s' })
        $core8 = @($runtimes | Where-Object { $_ -match '^Microsoft\.NETCore\.App 8\.' })
        $desktop8 = @($runtimes | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 8\.' })
        return @{ Exe=$exe; SDK=($sdk8.Count -gt 0); Core=($core8.Count -gt 0); Desktop=($desktop8.Count -gt 0); Version=if($sdk8.Count){ ([string]$sdk8[-1]).Split(' ')[0] }else{''} }
    } catch { return $null }
}
function Find-Dotnet {
    $all = New-Object 'System.Collections.Generic.List[string]'
    $all.Add((Join-Path $rexLocal 'Runtime\dotnet\dotnet.exe'))
    if ($env:DOTNET_ROOT) { $all.Add((Join-Path $env:DOTNET_ROOT 'dotnet.exe')) }
    $all.Add((Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'))
    if (${env:ProgramFiles(x86)}) { $all.Add((Join-Path ${env:ProgramFiles(x86)} 'dotnet\dotnet.exe')) }
    foreach($p in @(Path-Candidates @('dotnet.exe'))) { $all.Add($p) }
    $seen=@{}; $partial=$null
    foreach($exe in $all) {
        if(!$exe -or $seen.ContainsKey($exe.ToLowerInvariant())) { continue }
        $seen[$exe.ToLowerInvariant()]=$true
        $probe = Dotnet-Info $exe
        if ($probe) {
            if($probe.SDK -and $probe.Core -and $probe.Desktop) { return $probe }
            if(-not $partial) { $partial=$probe }
        }
    }
    return $partial
}
function Install-Python {
    if(Find-Python) { Log 'Python became available before install; skipping WinGet.'; return }
    Phase 'Installing Python 3.13 via WinGet...'
    $winget = (Get-Command winget.exe -ErrorAction SilentlyContinue).Source
    if(-not $winget) { throw 'WinGet not found. Install Python 3.13 manually from https://www.python.org/downloads/ and retry.' }
    & $winget install --id Python.Python.3.13 --exact --accept-source-agreements --accept-package-agreements 2>&1 | ForEach-Object { Log ([string]$_) }
    if($LASTEXITCODE -ne 0) { throw "WinGet Python exit code $LASTEXITCODE. Install manually from https://www.python.org/downloads/" }
    if(Find-Python) { return }
    throw 'WinGet finished but Python was not found. Install manually from https://www.python.org/downloads/'
}
function Install-Dotnet {
    Phase 'Installing .NET 8 SDK and Desktop runtime via WinGet...'
    $winget = (Get-Command winget.exe -ErrorAction SilentlyContinue).Source
    if(-not $winget) { throw 'WinGet not found. Install the .NET 8 SDK manually from https://dotnet.microsoft.com/download/dotnet/8.0 and retry.' }
    foreach($pkg in @('Microsoft.DotNet.SDK.8','Microsoft.DotNet.DesktopRuntime.8')) {
        & $winget install --id $pkg --exact --accept-source-agreements --accept-package-agreements 2>&1 | ForEach-Object { Log ([string]$_) }
        Log "WinGet $pkg exit code $LASTEXITCODE"
    }
    $check = Find-Dotnet
    if($check -and $check.SDK -and $check.Core -and $check.Desktop) { return }
    throw 'WinGet finished but .NET 8 SDK/runtime are missing. Install manually from https://dotnet.microsoft.com/download/dotnet/8.0'
}
function Find-Git {
    $candidates = New-Object 'System.Collections.Generic.List[string]'
    foreach ($p in @(Path-Candidates @('git.exe'))) { $candidates.Add($p) }
    $candidates.Add((Join-Path $env:ProgramFiles 'Git\cmd\git.exe'))
    if (${env:ProgramFiles(x86)}) { $candidates.Add((Join-Path ${env:ProgramFiles(x86)} 'Git\cmd\git.exe')) }
    $candidates.Add((Join-Path $env:LOCALAPPDATA 'Programs\Git\cmd\git.exe'))
    $seen = @{}
    foreach ($exe in $candidates) {
        if (-not $exe -or $seen.ContainsKey($exe.ToLowerInvariant())) { continue }
        $seen[$exe.ToLowerInvariant()] = $true
        if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
        try {
            $out = @(& $exe --version 2>$null)
            if ($LASTEXITCODE -eq 0 -and $out.Count -gt 0 -and ([string]$out[0]) -match 'git version ([0-9]+(?:\.[0-9]+)+)') { return @{ Exe=$exe; Version=$Matches[1] } }
        } catch { }
    }
    return $null
}
function Install-Git {
    if(Find-Git) { Log 'Git became available before install; skipping WinGet.'; return }
    Phase 'Installing Git via WinGet...'
    $winget = (Get-Command winget.exe -ErrorAction SilentlyContinue).Source
    if($winget) {
        $outLog = Join-Path $env:TEMP 'rex_winget_git_out.log'
        $errLog = Join-Path $env:TEMP 'rex_winget_git_err.log'
        $proc = Start-Process -FilePath $winget -ArgumentList @('install','--id','Git.Git','--exact','--accept-source-agreements','--accept-package-agreements') -NoNewWindow -PassThru -RedirectStandardOutput $outLog -RedirectStandardError $errLog
        if(-not $proc.WaitForExit(180000)) {
            Log 'WinGet timed out after 180 seconds; killing it and using the direct installer fallback.'
            try { $proc.Kill() } catch { }
            $proc.WaitForExit()
        }
        if(Test-Path $outLog) { Get-Content $outLog | ForEach-Object { Log ([string]$_) } }
        if(Test-Path $errLog) { Get-Content $errLog | ForEach-Object { Log ([string]$_) } }
        Log "WinGet Git exit code $($proc.ExitCode)"
        Phase 'Verifying Git installation...'
        if(Find-Git) { return }
        Log 'WinGet did not leave a usable git.exe; falling back to the official Git for Windows installer.'
    } else {
        Log 'WinGet not found; falling back to the official Git for Windows installer.'
    }
    Phase 'Downloading Git installer...'
    try {
        $release = Invoke-RestMethod -UseBasicParsing -Uri 'https://api.github.com/repos/git-for-windows/git/releases/latest' -Headers @{ 'User-Agent' = 'REX-Dependencies' }
        $asset = @($release.assets | Where-Object { $_.name -match '^Git-.*-64-bit\.exe$' }) | Select-Object -First 1
    } catch { $asset = $null }
    if(-not $asset) { throw 'Official Git installer asset not found. Install Git manually from https://git-scm.com/download/win' }
    $installer = Join-Path $env:TEMP $asset.name
    $curl = (Get-Command curl.exe -ErrorAction SilentlyContinue).Source
    if($curl) {
        & $curl -L --fail --silent --show-error -o $installer $asset.browser_download_url 2>&1 | ForEach-Object { Log ([string]$_) }
        if($LASTEXITCODE -ne 0) { throw 'Git installer download failed. Install Git manually from https://git-scm.com/download/win' }
    } else {
        Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $installer
    }
    if(-not (Test-Path -LiteralPath $installer)) { throw 'Git installer download failed. Install Git manually from https://git-scm.com/download/win' }
    Phase 'Installing Git...'
    $inst = Start-Process -FilePath $installer -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -Wait -PassThru
    Log "Git installer exit code $($inst.ExitCode)"
    Phase 'Verifying Git installation...'
    if(Find-Git) { return }
    throw 'Install finished but Git was not found. Install Git manually from https://git-scm.com/download/win'
}
Save-State
try {
    Phase 'Checking installed Python and .NET versions...'
    $python=Find-Python
    $dotnet=Find-Dotnet
    $git=Find-Git
    $ini.GitState=if($git){'PRESENT'}else{'MISSING'}
    $ini.GitVersion=if($git){$git.Version}else{''}
    $ini.PythonState=if($python){'PRESENT'}else{'MISSING'}
    $ini.PythonVersion=if($python){$python.Version}else{''}
    $ini.DotnetState=if($dotnet -and $dotnet.SDK){'PRESENT'}else{'MISSING'}
    $ini.DotnetVersion=if($dotnet){$dotnet.Version}else{''}
    $ini.DesktopState=if($dotnet -and $dotnet.Core -and $dotnet.Desktop){'PRESENT'}else{'MISSING'}
    Save-State
    if($SimulateMissing) {
        $ini.PythonState='SIMULATED MISSING'; $ini.DotnetState='SIMULATED MISSING'; $ini.DesktopState='SIMULATED MISSING'; $ini.GitState='SIMULATED MISSING'
        $ini.Details='Dry run only - no installation attempted'
        $ini.Status='Simulation complete'; $ini.Outcome='DRY_RUN'; Save-State
        Log 'Simulation: missing all dependencies; nothing downloaded or installed.'
        exit 0
    }
    $installedPython=$false; $installedDotnet=$false; $installedGit=$false
    if(-not $python -and -not $CheckOnly) { Install-Python; $installedPython=$true; $python=Find-Python }
    if((-not $dotnet -or -not ($dotnet.SDK -and $dotnet.Core -and $dotnet.Desktop)) -and -not $CheckOnly) {
        Install-Dotnet; $installedDotnet=$true; $dotnet=Find-Dotnet
    }
    if(-not $git -and -not $CheckOnly) { Install-Git; $installedGit=$true; $git=Find-Git }
    if($python) {
        $ini.PythonState=if($installedPython){'INSTALLED'}else{'PRESENT'}
        $ini.PythonVersion=$python.Version
        $ini.PythonExe=$python.Exe
    } else { $ini.PythonState='MISSING' }
    if($dotnet) {
        $ini.DotnetState=if($dotnet.SDK){if($installedDotnet){'INSTALLED'}else{'PRESENT'}}else{'MISSING SDK 8'}
        $ini.DotnetVersion=$dotnet.Version
        $ini.DotnetExe=$dotnet.Exe
        $ini.DesktopState=if($dotnet.Desktop -and $dotnet.Core){'PRESENT'}else{'MISSING RUNTIME 8'}
    }else{ $ini.DotnetState='MISSING'; $ini.DesktopState='MISSING' }
    if($git) {
        $ini.GitState=if($installedGit){'INSTALLED'}else{'PRESENT'}
        $ini.GitVersion=$git.Version
    } else { $ini.GitState='MISSING' }
    if($CheckOnly) {
        $ini.Outcome='CHECK_ONLY'; $ini.Status='Dependency check complete'
        $ini.Details='No installs were performed'
    } else {
        if(-not $python -or -not $dotnet -or -not($dotnet.SDK -and $dotnet.Core -and $dotnet.Desktop) -or -not $git) { throw 'Required dependencies are still missing after setup' }
        $ini.Outcome='OK'; $ini.Status='Dependencies ready'; $ini.Details='Verified executable versions before continuing to build'
    }
    Save-State
    Log ("Result: $($ini.PythonState) Python=$($ini.PythonVersion); $($ini.DotnetState) SDK=$($ini.DotnetVersion); Desktop=$($ini.DesktopState); Git=$($ini.GitState) $($ini.GitVersion)")
    exit 0
} catch {
    $ini.Outcome='ERROR'; $ini.Status='Automatic setup failed'; $ini.Details=$_.Exception.Message
    Save-State; Log "ERROR: $($_.Exception.Message)"; exit 1
}
