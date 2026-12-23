#requires -Version 5.1
# Historical signed-package regression. No network, real CLI, host, or signing key.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [string]$OtherDriveDirectory
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![Environment]::Is64BitProcess) {
    throw 'Run with 64-bit Windows PowerShell 5.1.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = (Get-Item -LiteralPath $ReleaseDirectory).FullName
$zipA = Join-Path $artifacts 'antigravity-hajimi-1.2.1.zip'
$zipB = Join-Path $artifacts 'antigravity-hajimi-1.2.2.zip'
$shaA = '99472126b828692d81e49f429d093880677dd707df9c621ec87866c9fd61809a'
$shaB = '7c4832d54a8d98ddf8a68137134a9868537ba49342af4dd9c46f25d38a840635'
$snapshotFile = Join-Path $PSScriptRoot 'fixtures\release-v1.2.2.json'
$snapshot = [IO.File]::ReadAllText($snapshotFile)
$static = [Reflection.BindingFlags]'NonPublic,Static'
$instance = [Reflection.BindingFlags]'NonPublic,Instance'
$parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$leaf = 'hj-' + [guid]::NewGuid().ToString('N')
$work = Join-Path $parent $leaf
$cross = $null
if ($OtherDriveDirectory) {
    $other = (Get-Item -LiteralPath $OtherDriveDirectory).FullName
    if ([IO.Path]::GetPathRoot($other) -eq [IO.Path]::GetPathRoot($parent)) {
        throw 'OtherDriveDirectory must be on a different volume from TEMP.'
    }
    $cross = Join-Path $other $leaf
}

function Assert-ReleaseCase($Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Get-ReleaseHash([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function Read-ReleaseJson([string]$Path) {
    [IO.File]::ReadAllText($Path) | ConvertFrom-Json
}
function Assert-ReleaseRejected([scriptblock]$Action, [type]$ErrorType) {
    try { $null = & $Action } catch {
        if (!$ErrorType.IsInstanceOfType($_.Exception.GetBaseException())) { throw }
        return
    }
    throw "Expected $ErrorType"
}
function Assert-ReleaseSnapshot($Hashes) {
    foreach ($key in $Hashes.Keys) {
        Assert-ReleaseCase ((Get-ReleaseHash $key) -ceq $Hashes[$key]) "Changed protected file $key"
    }
}
function Get-ReleaseConfig($Assembly,[string]$Root) {
    $Assembly.GetType('Hajimi.UpdatePackage').GetMethod('ConfigDirectory',$static).Invoke($null,@([string]$Root))
}
function Get-ReleaseOffer($Assembly,[string]$Json) {
    $type = $Assembly.GetType('Hajimi.ReleaseInfo')
    $version = $type.GetField('Current',$static).GetValue($null)
    $type.GetMethod('Parse',$static).Invoke($null,@([string]$Json,$version))
}
function Invoke-ReleaseApply($Offer,[byte[]]$Signature) {
    $script:applying = 0
    $callback = [Action]{ $script:applying++ }
    $file = [IO.File]::OpenRead($zipB)
    try {
        $method = $oldAssembly.GetType('Hajimi.UpdatePackage').GetMethod('Apply',$static)
        $method.Invoke($null,@([string]$root,$Offer,$file,$Signature,[Threading.CancellationToken]::None,$callback))
    } finally { $file.Dispose() }
}

function Test-ReleaseInstallPaths($Assembly,[string]$Root,[string]$Data,[string]$Cli) {
    $values = [object[]]@([string]$Root,$null,$null)
    $Assembly.GetType('Hajimi.Desktop').GetMethod('ReadInstall',$static).Invoke($null,$values)
    Assert-ReleaseCase ($values[1] -eq $Data) 'Data directory changed'
    if (!$Cli) {
        Assert-ReleaseCase ($values[2] -ceq '') 'Desktop-only unexpectedly acquired a CLI'
    } else {
        $target = Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($values[2])) -Force
        $dir = if ($target.LinkType -eq 'Junction') { @($target.Target)[0] } else { $target.FullName }
        Assert-ReleaseCase ((Join-Path $dir ([IO.Path]::GetFileName($values[2]))) -eq $Cli) 'CLI target changed'
    }
}
function Test-ReleaseDisk([string]$Version) {
    $meta = Read-ReleaseJson $manifest
    $entry = Read-ReleaseJson $side
    $events = (Read-ReleaseJson $hooks).'hajimi-reminders'
    Assert-ReleaseCase ($meta.name -ceq 'antigravity-hajimi' -and $meta.version -ceq $Version) 'Manifest mismatch'
    Assert-ReleaseCase ($entry.args -is [array] -and !$entry.args.Count) 'Unexpected sidecar arguments'
    Assert-ReleaseCase ($entry.restart_policy -ceq 'on-failure') 'Unexpected sidecar restart policy'
    if ($entry.command -cnotmatch '^\.\./\.\./bin/(Hajimi\.Desktop-[0-9A-F]{16}\.exe)$') { throw 'Unexpected sidecar path' }
    $exe = $Matches[1]
    $cmd = ".\bin\$exe --hook"
    Assert-ReleaseCase ($events.Stop[0].command -ceq $cmd -and
        $events.PreToolUse[0].hooks[0].command -ceq $cmd) 'Mismatched hooks'
    $path = Join-Path $root "bin\$exe"
    Assert-ReleaseCase ([Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString() -ceq "$Version.0" -and
        [Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion -ceq "$Version.0") 'Binary version mismatch'
    return $path
}

# Only remove links created in the temporary fixture. Never recurse through a link.
function Remove-ReleaseFixture([string]$Path,[string]$Parent) {
    $actual = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($actual).TrimEnd('\') -ne $Parent.TrimEnd('\') -or
        [IO.Path]::GetFileName($actual) -cne $leaf -or $leaf -cnotmatch '^hj-[a-f0-9]{32}$' -or
        ([IO.File]::GetAttributes($actual) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe cleanup path' }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($actual)
    while ($pending.Count) {
        foreach ($d in [IO.Directory]::GetDirectories($pending.Pop())) {
            if ([IO.File]::GetAttributes($d) -band [IO.FileAttributes]::ReparsePoint) {
                [IO.Directory]::Delete($d,$false)
            } else { $pending.Push($d) }
        }
    }
    [IO.Directory]::Delete($actual,$true)
}


# Updates.Run dispatches lookup and installation on worker threads without a
# PowerShell runspace. Use CLR delegates closed over A's own ReleaseInfo type.
function Invoke-OfflineReleaseRun([Reflection.Assembly]$Assembly, [string]$Root, [string]$Data,
    [string]$Json, [string]$Zip, [string]$Signature) {
    if (-not ('HajimiOfflineRelease' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

public static class HajimiOfflineRelease {
    public static string Run<T>(string root, string data, string json, string zip, string signature) {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic;
        var a = typeof(T).Assembly;
        var package = a.GetType("Hajimi.UpdatePackage", true);
        var updates = a.GetType("Hajimi.Updates", true);
        var prefs = Activator.CreateInstance(a.GetType("Hajimi.Preferences", true), true);
        var current = typeof(T).GetField("Current", Stat).GetValue(null);
        bool installed = package.GetMethod("ConfigDirectory", Stat).Invoke(null, new object[] { root }) != null;
        int checks = 0, installs = 0, prompts = 0;
        string attempted = null;
        Exception failure = null;
        Func<CancellationToken,T> lookup = stop => {
            checks++;
            return (T)typeof(T).GetMethod("Parse", Stat).Invoke(null, new[] { json, current });
        };
        Func<T,bool> confirm = item => { prompts++; return false; };
        Action<T,CancellationToken,Action> install = (item, stop, applying) => {
            installs++;
            try {
                attempted = File.ReadAllText(Path.Combine(data, "update-state.json"));
                using (var stream = File.OpenRead(zip))
                    package.GetMethod("Apply", Stat).Invoke(null, new object[] {
                        root, item, stream, File.ReadAllBytes(signature), stop, applying });
            } catch (Exception ex) { failure = ex; throw; }
        };
        using (var app = (IDisposable)Activator.CreateInstance(updates, Inst, null,
            new object[] { data, prefs, installed, lookup, install }, null)) {
            var run = updates.GetMethod("Run", Inst);
            for (int i = 0; i < 2; ++i)
                Task.Run(() => (Task)run.Invoke(app, new object[] { false, confirm })).GetAwaiter().GetResult();
            if (failure != null) throw failure.GetBaseException();
            if (checks != 1 || installs != 1 || prompts != 0 ||
                (bool)updates.GetProperty("Busy", Inst).GetValue(app) ||
                (bool)updates.GetProperty("CanStart", Inst).GetValue(app))
                throw new InvalidOperationException("Expected a single completed silent installation");
        }
        return attempted;
    }
}
'@
    }
    $statePath = Join-Path $Data 'update-state.json'
    Assert-ReleaseCase (-not [IO.File]::Exists($statePath)) 'Silent install needs fresh fixture state'
    $run = [HajimiOfflineRelease].GetMethod('Run').MakeGenericMethod($Assembly.GetType('Hajimi.ReleaseInfo', $true))
    $before = $run.Invoke($null, @([string]$Root,[string]$Data,[string]$Json,[string]$Zip,[string]$Signature))
    $state = $before | ConvertFrom-Json
    $digest = 'sha256:' + (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Assert-ReleaseCase ($state.Attempted -eq $true -and $state.CheckedUtc -gt 0 -and
        $state.Tag -ceq 'v1.2.2' -and $state.Announced -ceq $state.Tag -and
        $state.Digest -ceq $digest -and $state.Bytes -eq (Get-Item -LiteralPath $Zip).Length -and
        $before -ceq [IO.File]::ReadAllText($statePath)) 'Wrong persisted state before or after silent update'
}

function Test-ReleaseHandoff([string]$OldExe, [string]$NewExe, [string]$InstallRoot, [string]$Data,
    [string]$Build, [int]$ExpectedTimeoutExit) {
    # Both builds contend for the same isolated data directory. Only the test
    # script starts peers here, so this cannot verify Antigravity's retry policy.
    $sandbox = Join-Path $Data ('handoff-' + [guid]::NewGuid().ToString('N'))
    $runner = Join-Path $sandbox 'probe.ps1'
    $children = [Collections.Generic.List[Diagnostics.Process]]::new()
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    $a = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($OldExe)).GetType('Hajimi.Desktop')
    $b = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($NewExe)).GetType('Hajimi.Desktop')
    $liveA = $a.GetMethod('ReadyChannel',$flags).Invoke($null,@([string]$sandbox))
    $liveB = $b.GetMethod('ReadyChannel',$flags).Invoke($null,@([string]$sandbox))
    Assert-ReleaseCase ($liveA -ne $liveB) 'Expected build-specific ready events'

    # Run the unmodified Desktop.Main on its own STA. Hold the dispatcher before
    # the first overlay tick so no host window is shown or queried. Leave the
    # actual Acquire, ReadyChannel, Exit and window shutdown lifecycle intact.
    $worker = @'
param([string]$Exe, [string]$Root, [string]$Sandbox)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework
$desktop = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Exe)).GetType('Hajimi.Desktop')
$script:failed = $false
[void][Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke(
    [Windows.Threading.DispatcherPriority]::Send, [Action]{
        $window = [Windows.Application]::Current.MainWindow
        $quit = $window.GetType().GetField('exit',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($window)
        [IO.File]::WriteAllText((Join-Path $Sandbox "$PID.ready"),'')
        if ($window.IsVisible -or -not $quit.WaitOne(30000)) { $script:failed = $true }
        $window.Close()
    })
[IO.File]::WriteAllText((Join-Path $Sandbox "$PID.started"),'')
$code = $desktop::Main([string[]]@($Root,$Sandbox))
if ($script:failed) { exit 3 }
exit $code
'@

    function Test-ReleaseReady($Name) {
        $ev = $null
        if (-not [Threading.EventWaitHandle]::TryOpenExisting($Name,[ref]$ev)) { return $false }
        try { return $ev.WaitOne(0) } finally { $ev.Dispose() }
    }
    function Wait-ReleaseMarker($Child,$Suffix) {
        $path = Join-Path $sandbox ($Child.Id.ToString() + '.' + $Suffix)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (-not [IO.File]::Exists($path)) {
            Assert-ReleaseCase (!$Child.HasExited -and $clock.ElapsedMilliseconds -lt 15000) "No handoff marker $Suffix"
            Start-Sleep -Milliseconds 25
        }
    }
    function Start-ReleasePeer($Exe) {
        $info = [Diagnostics.ProcessStartInfo]::new()
        $info.FileName = Join-Path $PSHOME 'powershell.exe'
        $info.Arguments = '-NoProfile -NonInteractive -STA -ExecutionPolicy RemoteSigned -File "' +
            $runner + '" "' + $Exe + '" "' + $InstallRoot + '" "' + $sandbox + '"'
        $info.UseShellExecute = $false
        $info.CreateNoWindow = $true
        $info.WorkingDirectory = $sandbox
        $info.EnvironmentVariables.Remove('ANTIGRAVITY_LS_ADDRESS')
        $info.EnvironmentVariables.Remove('ANTIGRAVITY_CSRF_TOKEN')
        $child = [Diagnostics.Process]::Start($info)
        $children.Add($child)
        Wait-ReleaseMarker $child 'started'
        return $child
    }
    function Stop-ReleasePeer($Child,$Type) {
        Assert-ReleaseCase (!$Child.HasExited -and $Type::Signal($sandbox,'Exit')) 'Cannot signal test owner'
        Assert-ReleaseCase ($Child.WaitForExit(8000) -and $Child.ExitCode -eq 0) 'Test owner did not exit cleanly'
    }

    [void][IO.Directory]::CreateDirectory($sandbox)
    try {
        [IO.File]::WriteAllText($runner,$worker)
        [IO.File]::WriteAllText((Join-Path $sandbox 'settings.json'),'{"AutoCheckUpdates":false,"Reminders":false}')
        foreach ($mode in 'old-first','brief-overlap','timeout-manual-relaunch') {
            $old = Start-ReleasePeer $OldExe
            Wait-ReleaseMarker $old 'ready'
            Assert-ReleaseCase ((Test-ReleaseReady $liveA) -and !(Test-ReleaseReady $liveB)) 'Only A should be live'
            if ($mode -eq 'old-first') { Stop-ReleasePeer $old $a }
            $watch = [Diagnostics.Stopwatch]::StartNew()
            $new = Start-ReleasePeer $NewExe
            if ($mode -eq 'brief-overlap') {
                Start-Sleep -Milliseconds 300
                Assert-ReleaseCase (!$new.HasExited -and !(Test-ReleaseReady $liveB)) 'B should still be waiting'
                Stop-ReleasePeer $old $a
                $detail = 'waiting process became ready after the old build exited'
            } elseif ($mode -eq 'timeout-manual-relaunch') {
                Assert-ReleaseCase ($new.WaitForExit(8000) -and $watch.ElapsedMilliseconds -ge 2400) 'Expected handoff timeout'
                Assert-ReleaseCase ($new.ExitCode -eq $ExpectedTimeoutExit) "$Build timeout exited $($new.ExitCode), expected $ExpectedTimeoutExit"
                Assert-ReleaseCase ((Test-ReleaseReady $liveA) -and !(Test-ReleaseReady $liveB) -and
                    ![IO.File]::Exists((Join-Path $sandbox "$($new.Id).ready"))) 'B never became ready while A held the slot'
                $detail = "timeout exit $($new.ExitCode), script relaunched the new build and confirmed readiness"
                Stop-ReleasePeer $old $a
                $new = Start-ReleasePeer $NewExe
            }
            Wait-ReleaseMarker $new 'ready'
            Assert-ReleaseCase (!$new.HasExited -and (Test-ReleaseReady $liveB) -and !(Test-ReleaseReady $liveA)) 'B did not take over'
            if ($mode -eq 'old-first') {
                $duplicate = Start-ReleasePeer $NewExe
                Assert-ReleaseCase ($duplicate.WaitForExit(8000) -and $duplicate.ExitCode -eq 0 -and
                    ![IO.File]::Exists((Join-Path $sandbox "$($duplicate.Id).ready")) -and !$new.HasExited -and
                    (Test-ReleaseReady $liveB)) 'A duplicate must exit quietly without replacing the ready instance'
                $detail = 'duplicate exited 0, original instance stayed ready'
            }
            Stop-ReleasePeer $new $b
            Assert-ReleaseCase (!(Test-ReleaseReady $liveB)) 'B ready event outlived its window'
            Write-Output "PASS offline $Build handoff $mode ($detail)"
        }
    } finally {
        foreach ($child in $children) {
            if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
            $child.Dispose()
        }
    }
}

function Test-ReleaseUpgrade([string]$Mode) {
    $caseDir = Join-Path $work ("升级 " + $Mode)
    $config = Join-Path $caseDir 'config'
    $pluginParent = Join-Path $config 'plugins'
    $root = Join-Path $pluginParent 'antigravity-hajimi'
    $manifest = Join-Path $root 'plugin.json'
    $local = Join-Path $root 'local.json'
    $side = Join-Path $root 'sidecars\hajimi\sidecar.json'
    $hooks = Join-Path $root 'hooks.json'
    $storage = if ($Mode -eq 'cross') { $cross } else { $caseDir }
    $data = Join-Path $storage '个人 数据'
    $settings = Join-Path $data 'settings.json'
    $custom = Join-Path $data 'custom\keep.txt'
    $cfgPath = Join-Path $config 'config.json'
    $cli = ''
    [void][IO.Directory]::CreateDirectory($config)
    if ($Mode -eq 'parent') {
        $original = if ($cross) { Join-Path $cross 'relocated' } else { Join-Path $caseDir 'original' }
        [void][IO.Directory]::CreateDirectory($original)
        [void](New-Item -ItemType Junction -Path $pluginParent -Target $original)
    }
    [IO.File]::WriteAllText($cfgPath,'{"other":{"keep":true}}')
    $options = @{ ConfigDir=$config; DataDir=$data; NoStart=$true }
    if ($Mode -in 'relative','cross') {
        $tools = [IO.Directory]::CreateDirectory((Join-Path $storage 'local tools'))
        $cli = Join-Path $tools.FullName 'agy.exe'
        [IO.File]::Copy($stub,$cli)
        $options.AgyPath = $cli
    } else { $options.DesktopOnly = $true }
    $null = & $installA @options
    $oldExe = Test-ReleaseDisk '1.2.1'
    $oldAssembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($oldExe))
    Assert-ReleaseCase ((Get-ReleaseConfig $oldAssembly $root) -eq $config) 'A rejected its own installation'
    $offer = Get-ReleaseOffer $oldAssembly $snapshot
    Assert-ReleaseCase ($offer -and $offer.GetType().GetField('Digest',$instance).GetValue($offer) -ceq "sha256:$shaB") 'A cannot detect B'
    $paths = Read-ReleaseJson $local
    Assert-ReleaseCase (![IO.Path]::IsPathRooted($paths.dataDir) -and
        (!$cli -or ![IO.Path]::IsPathRooted($paths.cliPath))) 'Absolute local path'
    if ($Mode -eq 'cross') {
        Assert-ReleaseCase ($paths.cliPath.Contains('hajimi-links/') -and $paths.dataDir.Contains('hajimi-links/')) 'Missing cross-volume links'
    }
    Test-ReleaseInstallPaths $oldAssembly $root $data $cli
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $custom))
    [IO.File]::WriteAllText($custom,'custom test data')
    [IO.File]::WriteAllText($settings,'{"CharacterPercent":85,"SilentUpdates":true,"Reminders":false}')
    $protected = @{}
    foreach ($item in @($oldExe,$local,$cfgPath,$settings,$custom)) { $protected[$item] = Get-ReleaseHash $item }
    $initial = $protected.Clone()
    $originalFiles = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force)
    foreach ($item in $originalFiles) {
        $initial[$item.FullName] = Get-ReleaseHash $item.FullName
    }

    if ($Mode -eq 'parent') {
        Assert-ReleaseRejected { Invoke-ReleaseApply $offer $sigB } ([IO.IOException])
        Assert-ReleaseCase ($script:applying -eq 1 -and (Get-Item -LiteralPath $pluginParent -Force).LinkType -eq 'Junction') 'Did not reach the installer or lost the junction'
        Assert-ReleaseSnapshot $initial
        Assert-ReleaseCase (@(Get-ChildItem -LiteralPath $root -Recurse -File -Force).Count -eq $originalFiles.Count) 'Unexpected files after parent rejection'
        Write-Output 'PASS A accepts plugins junction, signed B refuses it without writes'
        # Contrast the historical rejection with the current installer.
        $null = & (Join-Path $repo 'scripts\Install.ps1') -ConfigDir $config -NoStart -UpgradeFrom '1.2.1'
        $version = (Read-ReleaseJson (Join-Path $repo 'plugin.json')).version
        $current = Test-ReleaseDisk $version
        $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($current))
        Test-ReleaseInstallPaths $assembly $root $data $cli
        Assert-ReleaseCase ((Get-ReleaseConfig $assembly $root) -eq $config) 'Relocated installation is not eligible'
        Assert-ReleaseSnapshot $protected
        Write-Output 'PASS current installer upgrades a relocated v1.2.1 without moving data'
        return
    }

    if ($Mode -eq 'desktop') {
        $publisher = $oldAssembly.GetType('Hajimi.Publisher').GetMethod('Verify',$static)
        foreach ($zip in @($zipA,$zipB)) {
            $hash = [Security.Cryptography.SHA256]::Create()
            $inputFile = [IO.File]::OpenRead($zip)
            try { $digest = $hash.ComputeHash($inputFile) } finally { $inputFile.Dispose(); $hash.Dispose() }
            Assert-ReleaseCase ($publisher.Invoke($null,@($digest,[IO.File]::ReadAllBytes($zip+'.sig')))) 'Publisher rejected signed archive'
        }
        $missing = Read-ReleaseJson $snapshotFile
        $missing.assets = @($missing.assets | Where-Object { !$_.name.EndsWith('.sig') })
        Assert-ReleaseRejected { Get-ReleaseOffer $oldAssembly ($missing | ConvertTo-Json -Depth 6) } ([IO.InvalidDataException])
        Assert-ReleaseRejected { Invoke-ReleaseApply $offer $null } ([IO.InvalidDataException])
        Assert-ReleaseCase ($script:applying -eq 0) 'Missing signature reached installer'
        $wrong = Get-ReleaseOffer $oldAssembly ($snapshot.Replace($shaB,('0' * 64)))
        Assert-ReleaseRejected { Invoke-ReleaseApply $wrong $sigB } ([IO.InvalidDataException])
        Assert-ReleaseCase ($script:applying -eq 0) 'Bad digest reached installer'
        $bad = $sigB.Clone()
        $bad[0] = $bad[0] -bxor 1
        Assert-ReleaseRejected { Invoke-ReleaseApply $offer $bad } ([IO.InvalidDataException])
        Assert-ReleaseCase ($script:applying -eq 0) 'Bad signature reached installer'
        Assert-ReleaseSnapshot $initial
        Assert-ReleaseCase (@(Get-ChildItem -LiteralPath $root -Recurse -File -Force).Count -eq $originalFiles.Count) 'Unexpected files after signature rejection'
        Write-Output 'PASS old publisher, both real signatures, missing and damaged signature, bad digest'

        # Only hold the sidecar. A changed manifest timestamp demonstrates an
        # actual replacement and restoration, rather than just preflight failure.
        $stamp = [datetime]::UtcNow.AddDays(-2)
        [IO.File]::SetLastWriteTimeUtc($manifest,$stamp)
        $stamp = [IO.File]::GetLastWriteTimeUtc($manifest)
        $lock = [IO.File]::Open($side,'Open','Read','Read')
        try { Assert-ReleaseRejected { Invoke-ReleaseApply $offer $sigB } ([IO.IOException]) }
        finally { $lock.Dispose() }
        Assert-ReleaseCase ($script:applying -eq 1 -and [IO.File]::GetLastWriteTimeUtc($manifest) -ne $stamp) 'Sidecar lock failed too early'
        Assert-ReleaseSnapshot $initial
        Assert-ReleaseCase ((Get-ReleaseConfig $oldAssembly $root) -eq $config) 'Rollback did not restore A'
        Write-Output 'PASS locked sidecar restored A, retrying same signed package'
    }

    if ($Mode -eq 'relative') {
        Invoke-OfflineReleaseRun $oldAssembly $root $data $snapshot $zipB ($zipB+'.sig')
    } else {
        Invoke-ReleaseApply $offer $sigB
        Assert-ReleaseCase ($script:applying -eq 1) 'Expected one installation'
    }
    $newExe = Test-ReleaseDisk '1.2.2'
    $newAssembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($newExe))
    Assert-ReleaseCase ($null -eq (Get-ReleaseConfig $oldAssembly $root) -and
        (Get-ReleaseConfig $newAssembly $root) -eq $config) 'Wrong version eligible after upgrade'
    Assert-ReleaseCase ($null -eq (Get-ReleaseOffer $newAssembly $snapshot)) 'B accepted itself'
    Test-ReleaseInstallPaths $newAssembly $root $data $cli
    Assert-ReleaseSnapshot $protected
    if ($Mode -eq 'relative') {
        $t = $newAssembly.GetType('Hajimi.UpdateSchedule')
        $saved = $t.GetConstructor($instance,$null,[type[]]@([string]),$null).Invoke(@([string]$data))
        Assert-ReleaseCase ($null -eq $t.GetProperty('Offer',$instance).GetValue($saved,$null)) 'B accepted the persisted offer'
        Write-Output 'PASS Updates.Run attempted once, B ignores cached v1.2.2'
    }
    Write-Output "PASS signed A -> B $Mode, entries, paths, user data and eligibility"
    if ($Mode -eq 'desktop') {
        Test-ReleaseHandoff $oldExe $newExe $root $data -Build 'v1.2.2 release' -ExpectedTimeoutExit 0
        # The historical ZIP must stay byte-for-byte unchanged. Test the new
        # startup behavior in a separate build, never a patched release binary.
        $candidate = New-HajimiBinary -Source $repo -Data (Join-Path $work 'candidate')
        Assert-HajimiVersion -Source $repo -Binary $candidate
        Test-ReleaseHandoff $oldExe $candidate $root $data -Build 'current source' -ExpectedTimeoutExit 1
    }
}

. (Join-Path $repo 'scripts\Runtime.ps1')
Add-Type -AssemblyName System.IO.Compression
Assert-ReleaseCase ((Get-ReleaseHash $zipA) -ceq $shaA -and (Get-ReleaseHash $zipB) -ceq $shaB) 'Wrong release ZIP'
Assert-ReleaseCase ((Get-ReleaseHash ($zipA+'.sig')) -ceq '61961a8031cb7f63e3c242291e9af1d59f80103e4adbe4ac253e770fa627d580' -and
    (Get-ReleaseHash ($zipB+'.sig')) -ceq '34b45dfdf6c3445a4a892df608cec97d1f41765a9062f863f7342800f426d312') 'Wrong release signature'
$sigB = [IO.File]::ReadAllBytes($zipB+'.sig')
Assert-ReleaseCase (!(Test-Path -LiteralPath $work) -and (!$cross -or !(Test-Path -LiteralPath $cross))) 'Existing fixture'
[void][IO.Directory]::CreateDirectory($work)
try {
    if ($cross) { [void][IO.Directory]::CreateDirectory($cross) }
    [IO.Compression.ZipFile]::ExtractToDirectory($zipA,$work)
    $installA = Join-Path $work 'antigravity-hajimi\scripts\Install.ps1'
    $stub = Join-Path $work 'stub.exe'
    Add-Type -OutputType ConsoleApplication -OutputAssembly $stub -TypeDefinition @'
public static class FixtureCli {
    public static int Main(string[] args) {
        return args.Length == 5 && args[0] == "plugin" && args[1] == "validate" &&
            args[2] == "--strict" && args[3] == "--json" ? 0 : 1;
    }
}
'@
    Test-ReleaseUpgrade desktop
    Test-ReleaseUpgrade relative
    if ($cross) { Test-ReleaseUpgrade cross }
    else { Write-Warning 'Cross-volume case skipped. Provide -OtherDriveDirectory on a different local volume.' }
    Test-ReleaseUpgrade parent
} finally {
    Remove-ReleaseFixture $work $parent
    if ($cross -and [IO.Directory]::Exists($cross)) { Remove-ReleaseFixture $cross $other }
}
