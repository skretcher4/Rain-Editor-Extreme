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
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$rexLocal = Join-Path $env:LOCALAPPDATA 'REX'
if (-not $ResultPath) { $ResultPath = Join-Path $rexLocal 'Logs\dependencies_result.ini' }
if (-not $LogPath) { $LogPath = Join-Path $rexLocal 'Logs\dependencies_setup.log' }
$dir = Split-Path -Parent $ResultPath
New-Item -ItemType Directory -Path $dir -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $LogPath) -Force | Out-Null
$ini = [ordered]@{ Status = 'Checking dependencies'; Outcome = 'RUNNING'; PythonState = 'Checking'; PythonVersion=''; PythonExe=''; DotnetState = 'Checking'; DotnetVersion=''; DotnetExe=''; DesktopState='Checking'; Details='' }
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
function Download-Official([string]$url,[string]$destination) {
    if (-not ($url -match '^https://(www\.python\.org|dot\.net|dotnet\.microsoft\.com)/')) { throw "Unapproved download URL: $url" }
    $attempts = @('Invoke-WebRequest','BITS','curl.exe','WebClient')
    foreach($method in $attempts) {
        try {
            Remove-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
            Log "Download method: $method"
            if ($method -eq 'Invoke-WebRequest') {
                Invoke-WebRequest -Uri $url -OutFile $destination -UseBasicParsing -TimeoutSec 180
            } elseif($method -eq 'BITS') {
                Import-Module BitsTransfer -ErrorAction Stop
                Start-BitsTransfer -Source $url -Destination $destination -ErrorAction Stop
            } elseif($method -eq 'curl.exe') {
                $curl = (Get-Command curl.exe -ErrorAction Stop).Source
                & $curl -f -L --retry 2 --connect-timeout 20 --max-time 240 -o $destination $url | Out-Null
                if ($LASTEXITCODE -ne 0) { throw 'curl download failed' }
            } else {
                $client = New-Object Net.WebClient
                try { $client.DownloadFile($url,$destination) } finally { $client.Dispose() }
            }
            if((Get-Item -LiteralPath $destination).Length -lt 10000) { throw 'Download is unexpectedly small' }
            return
        } catch { Log "Download $method failed: $($_.Exception.Message)" }
    }
    throw 'All four official download methods failed. Verify internet, proxy and TLS.'
}
function Install-Python {
    if(Find-Python) { Log 'Python became available before install; skipping all installers.'; return }
    Phase 'Installing Python 3.13...'
    $temp = Join-Path $rexLocal 'InstallCache'
    New-Item -ItemType Directory -Path $temp -Force | Out-Null
    $installer = Join-Path $temp 'python-3.13.17-amd64.exe'
    $expectedHash = '5DA012101BA2E17113A9A1CD901E9CE1441086F2B7ECB5DE06EC94163899A190'
    $errors = @()
    try {
        Download-Official 'https://www.python.org/ftp/python/3.13.17/python-3.13.17-amd64.exe' $installer
        $hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToUpperInvariant()
        if ($hash -ne $expectedHash) { throw 'Python installer SHA-256 did not match Python.org' }
        $sig = Get-AuthenticodeSignature -LiteralPath $installer
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Python Software Foundation') { throw 'Python installer did not pass publisher signature verification' }
        $target = Join-Path $rexLocal 'Runtime\Python313'
        $proc = Start-Process -FilePath $installer -ArgumentList @('/quiet','InstallAllUsers=0','PrependPath=1','Include_test=0',('TargetDir=\"'+$target+'\"')) -Wait -PassThru
        if ($proc.ExitCode -notin @(0,3010)) { throw "Python setup exit code: $($proc.ExitCode)" }
        if (Python-Version (Join-Path $target 'python.exe')) { return }
        throw 'Python installer finished but executable was not found'
    } catch { $errors += $_.Exception.Message; Log "Python.org installation failed: $($_.Exception.Message)" }
    if(Find-Python) { Log 'Detected existing Python after the Python.org install attempt; WinGet skipped.'; return }
    Phase 'Trying WinGet for Python...'
    try {
        $winget=(Get-Command winget.exe -ErrorAction Stop).Source
        $proc=Start-Process -FilePath $winget -ArgumentList @('install','--id','Python.Python.3.13','--exact','--silent','--accept-source-agreements','--accept-package-agreements') -Wait -PassThru -WindowStyle Hidden
        if($proc.ExitCode -ne 0) { throw "WinGet exit code $($proc.ExitCode)" }
        if(Find-Python) { return }
        throw 'WinGet finished but Python was not found'
    } catch { $errors += $_.Exception.Message }
    throw ('Python could not be installed automatically: '+($errors -join ' | '))
}
function Install-Dotnet {
    Phase 'Installing .NET 8 SDK and Windows Desktop runtime...'
    $target = Join-Path $rexLocal 'Runtime\dotnet'
    $temp = Join-Path $rexLocal 'InstallCache'
    New-Item -ItemType Directory -Path $temp -Force | Out-Null
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    $installer = Join-Path $temp 'dotnet-install.ps1'
    $errors=@()
    try {
        Download-Official 'https://dot.net/v1/dotnet-install.ps1' $installer
        # The script is fetched only from Microsoft's documented HTTPS endpoint.
        & $installer -Channel '8.0' -Architecture 'x64' -InstallDir $target -NoPath 2>&1 | ForEach-Object { Log ([string]$_) }
        if (-not (Dotnet-Info (Join-Path $target 'dotnet.exe')).SDK) { throw 'SDK 8 was not installed' }
        & $installer -Channel '8.0' -Runtime 'windowsdesktop' -Architecture 'x64' -InstallDir $target -NoPath 2>&1 | ForEach-Object { Log ([string]$_) }
        $check=Dotnet-Info (Join-Path $target 'dotnet.exe')
        if($check -and $check.SDK -and $check.Core -and $check.Desktop) { return }
        throw 'Windows Desktop runtime 8 was not installed'
    } catch { $errors += $_.Exception.Message; Log "Microsoft dotnet-install failed: $($_.Exception.Message)" }
    Phase 'Trying WinGet for .NET 8...'
    try {
        $winget = (Get-Command winget.exe -ErrorAction Stop).Source
        foreach($pkg in @('Microsoft.DotNet.SDK.8','Microsoft.DotNet.DesktopRuntime.8')) {
            $proc=Start-Process -FilePath $winget -ArgumentList @('install','--id',$pkg,'--exact','--silent','--accept-source-agreements','--accept-package-agreements') -Wait -PassThru -WindowStyle Hidden
            Log "WinGet $pkg exit code $($proc.ExitCode)"
        }
        $check=Find-Dotnet
        if($check -and $check.SDK -and $check.Core -and $check.Desktop) { return }
        throw 'WinGet finished but the required SDK/runtime are missing'
    } catch { $errors += $_.Exception.Message }
    throw ('.NET 8 could not be installed automatically: '+($errors -join ' | '))
}
Save-State
try {
    Phase 'Checking installed Python and .NET versions...'
    $python=Find-Python
    $dotnet=Find-Dotnet
    $ini.PythonState=if($python){'PRESENT'}else{'MISSING'}
    $ini.PythonVersion=if($python){$python.Version}else{''}
    $ini.DotnetState=if($dotnet -and $dotnet.SDK){'PRESENT'}else{'MISSING'}
    $ini.DotnetVersion=if($dotnet){$dotnet.Version}else{''}
    $ini.DesktopState=if($dotnet -and $dotnet.Core -and $dotnet.Desktop){'PRESENT'}else{'MISSING'}
    Save-State
    if($SimulateMissing) {
        $ini.PythonState='SIMULATED MISSING'; $ini.DotnetState='SIMULATED MISSING'; $ini.DesktopState='SIMULATED MISSING'
        $ini.Details='Dry run only - no installation attempted'
        $ini.Status='Simulation complete'; $ini.Outcome='DRY_RUN'; Save-State
        Log 'Simulation: missing both dependencies; nothing downloaded or installed.'
        exit 0
    }
    $installedPython=$false; $installedDotnet=$false
    if(-not $python -and -not $CheckOnly) { Install-Python; $installedPython=$true; $python=Find-Python }
    if((-not $dotnet -or -not ($dotnet.SDK -and $dotnet.Core -and $dotnet.Desktop)) -and -not $CheckOnly) {
        Install-Dotnet; $installedDotnet=$true; $dotnet=Find-Dotnet
    }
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
    if($CheckOnly) {
        $ini.Outcome='CHECK_ONLY'; $ini.Status='Dependency check complete'
        $ini.Details='No installs were performed'
    } else {
        if(-not $python -or -not $dotnet -or -not($dotnet.SDK -and $dotnet.Core -and $dotnet.Desktop)) { throw 'Required dependencies are still missing after setup' }
        $ini.Outcome='OK'; $ini.Status='Dependencies ready'; $ini.Details='Verified executable versions before continuing to build'
    }
    Save-State
    Log ("Result: $($ini.PythonState) Python=$($ini.PythonVersion); $($ini.DotnetState) SDK=$($ini.DotnetVersion); Desktop=$($ini.DesktopState)")
    exit 0
} catch {
    $ini.Outcome='ERROR'; $ini.Status='Automatic setup failed'; $ini.Details=$_.Exception.Message
    Save-State; Log "ERROR: $($_.Exception.Message)"; exit 1
}
