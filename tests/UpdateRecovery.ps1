#requires -Version 5.1
# Standalone, offline Windows integration test. No changes to the real host,
# user configuration, release package, signing keys or production fault paths.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop' -or -not [Environment]::Is64BitProcess) {
    throw 'Run with 64-bit Windows PowerShell 5.1.'
}
$repo = Split-Path -Parent $PSScriptRoot
. (Join-Path $repo 'scripts\Runtime.ps1')
# Check the real source first. Rewriting fixture versions must not hide drift.
Assert-HajimiVersion -Source $repo
$parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$temp = Join-Path $parent ('hajimi-recovery-' + [guid]::NewGuid().ToString('N'))
$a = Join-Path $temp 'source A'
$b = Join-Path $temp 'source B'
$config = Join-Path $temp 'config'
$data = Join-Path $temp 'data'
$root = Join-Path $config 'plugins\antigravity-hajimi'
$manifest = Join-Path $root 'plugin.json'
$local = Join-Path $root 'local.json'
$side = Join-Path $root 'sidecars\hajimi\sidecar.json'
$hooks = Join-Path $root 'hooks.json'
$quotes = Join-Path $root 'assets\quotes.json'
$added = Join-Path $root 'src\RecoveryProbe.cs'
$marker = Join-Path $b 'fault.seen'
$gate = Join-Path $b 'continue'
$utf = [Text.UTF8Encoding]::new($true)
$old = '1.2.2'
$new = '1.2.3'

function Assert-Case($Condition, $Message) { if (-not $Condition) { throw $Message } }
function Read-JsonFile($Path) { [IO.File]::ReadAllText($Path) | ConvertFrom-Json }
function Get-Snapshot {
    $map = @{}
    foreach ($file in (Get-ChildItem -LiteralPath $config,$data -File -Recurse -Force)) {
        $map[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    $map
}
function Assert-Restored([string]$Except = '') {
    $now = Get-Snapshot
    foreach ($path in $before.Keys) {
        if ($path -ne $Except) { Assert-Case ($now[$path] -ceq $before[$path]) "Changed or missing $path" }
    }
    foreach ($path in $now.Keys) {
        if (-not $before.ContainsKey($path)) {
            Assert-Case ($path -eq $binaryB) "Unexpected file after rollback $path"
        }
    }
    Assert-Case (-not [IO.File]::Exists($added)) 'B-only runtime file survived rollback'
    Assert-Case ($probeA.Invoke($null,@([string]$root)) -eq $config) 'A no longer recognizes its installation'
}
function Get-VersionProbe($Binary) {
    # Load only code compiled in the fixture, never a command from JSON.
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Binary))
    $assembly.GetType('Hajimi.UpdatePackage').GetMethod('ConfigDirectory',[Reflection.BindingFlags]'NonPublic,Static')
}
function Assert-Installed($Version, $Binary) {
    $meta = Read-JsonFile $manifest
    $entry = Read-JsonFile $side
    $exe = [IO.Path]::GetFileName($Binary)
    $notify = (Read-JsonFile $hooks).'hajimi-reminders'
    $expected = '.\bin\' + $exe + ' --hook'
    Assert-Case ($meta.name -ceq 'antigravity-hajimi' -and $meta.version -ceq $Version) 'Incorrect plugin identity'
    Assert-Case ($entry.command -ceq ('../../bin/' + $exe) -and $entry.args -is [array] -and !$entry.args.Count) 'Wrong launch entry'
    Assert-Case ($entry.restart_policy -ceq 'on-failure') 'Wrong sidecar restart policy'
    Assert-Case ($notify.Stop[0].command -ceq $expected -and $notify.PreToolUse[0].hooks[0].command -ceq $expected) 'Divergent hooks'
    Assert-Case ([Diagnostics.FileVersionInfo]::GetVersionInfo($Binary).FileVersion -ceq "$Version.0") 'Incorrect binary version'
    Assert-HajimiVersion -Source $root -Binary $Binary
    if ($Version -ceq $new) {
        Assert-Case ($null -eq $probeA.Invoke($null,@([string]$root))) 'Old process accepted B'
        Assert-Case ($probeB.Invoke($null,@([string]$root)) -eq $config) 'B cannot update again'
        Assert-Case ([IO.File]::Exists($added)) 'B runtime incomplete'
        $now = Get-Snapshot
        foreach ($path in $protected) { Assert-Case ($now[$path] -ceq $before[$path]) "Protected file modified $path" }
    }
}

function Start-Fixture($Source, $From, $Target = $config) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = Join-Path $PSHOME 'powershell.exe'
    $info.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "' +
        (Join-Path $Source 'scripts\Install.ps1') + '" -ConfigDir "' + $Target + '" -NoStart'
    if ($From) { $info.Arguments += ' -UpgradeFrom ' + $From }
    else { $info.Arguments += ' -DesktopOnly -DataDir "' + $data + '"' }
    $info.WorkingDirectory = $Source
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardError = $true
    $info.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($info)
    @{ Process = $process; Out = $process.StandardOutput.ReadToEndAsync(); Err = $process.StandardError.ReadToEndAsync() }
}
function Stop-Fixture($Child) {
    if ($Child) {
        if (-not $Child.Process.HasExited) { $Child.Process.Kill(); $Child.Process.WaitForExit() }
        $Child.Process.Dispose()
    }
}
function Complete-Fixture($Child, [bool]$Success) {
    Assert-Case ($Child.Process.WaitForExit(45000)) 'Installer timed out'
    $script:diagnostic = $Child.Out.Result + $Child.Err.Result
    Assert-Case (($Child.Process.ExitCode -eq 0) -eq $Success) "Unexpected exit $($Child.Process.ExitCode) $diagnostic"
}
function Invoke-Fixture($Source, $From, [bool]$Success, $Target = $config) {
    $child = Start-Fixture $Source $From $Target
    try { Complete-Fixture $child $Success } finally { Stop-Fixture $child }
}
function Set-Fault($Mode) {
    [IO.File]::Delete($marker)
    [IO.File]::Delete($gate)
    [IO.File]::WriteAllText((Join-Path $b 'mode'),$Mode)
}
function Wait-Fault($Child) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not [IO.File]::Exists($marker)) {
        Assert-Case (-not $Child.Process.HasExited -and $timer.Elapsed.TotalSeconds -lt 30) 'Fault point not reached'
        Start-Sleep -Milliseconds 30
    }
}
function Assert-Mixed {
    $expected = $new + '|../../bin/' + [IO.Path]::GetFileName($binaryA)
    Assert-Case ([IO.File]::ReadAllText($marker) -ceq $expected) 'Missing B manifest / A sidecar window'
}

# Wrap only the write helper in the temporary B installer. All actual file
# writes still use the real implementation, including the rollback path.
$wrapper = @'
$script:testMode = [IO.File]::ReadAllText((Join-Path $source 'mode'))
$script:testSeen = Join-Path $source 'fault.seen'
function Write-HajimiFile([string] $File, [byte[]] $Bytes) {
    $where = $File.Substring($folder.Length + 1)
    if (-not $UpgradeFrom -or [IO.File]::Exists($script:testSeen)) {
        if ($script:testMode -eq 'rollback' -and $where -eq 'hooks.json') { throw 'injected-rollback' }
        Write-FixtureOriginal $File $Bytes
        return
    }
    $atSide = $where -eq 'sidecars\hajimi\sidecar.json'
    $beforeSide = $atSide -and $script:testMode -in 'before','sharing','rollback','third','kill-before'
    if (-not $beforeSide) { Write-FixtureOriginal $File $Bytes }
    $hit = $beforeSide -or ($atSide -and $script:testMode -in 'after','validation','kill-after') -or
        ($where -eq 'assets\quotes.json' -and $script:testMode -in 'runtime','concurrent') -or
        ($where -eq 'hooks.json' -and $script:testMode -eq 'hooks')
    if (-not $hit) { return }
    $version = (Get-Content -LiteralPath (Join-Path $folder 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json).version
    $command = (Get-Content -LiteralPath (Join-Path $folder 'sidecars\hajimi\sidecar.json') -Raw -Encoding UTF8 | ConvertFrom-Json).command
    [IO.File]::WriteAllText($script:testSeen, ($version + '|' + $command))
    if ($script:testMode -in 'kill-before','kill-after','concurrent') {
        while (-not [IO.File]::Exists((Join-Path $source 'continue'))) { Start-Sleep -Milliseconds 30 }
        return
    }
    if ($script:testMode -eq 'sharing') { Write-FixtureOriginal $File $Bytes; return }
    if ($script:testMode -eq 'validation') {
        # A syntactically valid but stale hook must fail the final readback.
        [IO.File]::Copy((Join-Path $source 'old-hooks'), (Join-Path $folder 'hooks.json'), $true)
        return
    }
    if ($script:testMode -eq 'third') { [IO.File]::WriteAllText((Join-Path $folder 'assets\quotes.json'),'user edit') }
    throw 'injected-primary'
}
function Write-FixtureOriginal(
'@

Assert-Case (-not (Test-Path -LiteralPath $temp)) 'Unexpected existing test directory'
[void][IO.Directory]::CreateDirectory($temp)
try {
    foreach ($src in @($a,$b)) {
        [void][IO.Directory]::CreateDirectory($src)
        foreach ($part in @('LICENSE','NOTICE','plugin.json','scripts','src','assets','skills','sidecars')) {
            Copy-Item -LiteralPath (Join-Path $repo $part) -Destination $src -Recurse
        }
        $version = if ($src -eq $a) { $old } else { $new }
        foreach ($part in 'plugin.json','src\Desktop.cs','src\app.manifest') {
            $path = Join-Path $src $part
            $text = [IO.File]::ReadAllText($path)
            $pattern = switch ($part) {
                'plugin.json' { '(?<="version": ")\d+\.\d+\.\d+' }
                'src\Desktop.cs' { '(?<=Version\(")\d+\.\d+\.\d+' }
                'src\app.manifest' { '(?<=version=")\d+\.\d+\.\d+(?=\.0")' }
            }
            [IO.File]::WriteAllText($path, ($text -replace $pattern,$version),$utf)
        }
        Assert-HajimiVersion -Source $src
    }
    foreach ($field in 'AssemblyVersion','AssemblyFileVersion','app.manifest') {
        $isXml = $field -eq 'app.manifest'
        $part = if ($isXml) { 'src\app.manifest' } else { 'src\Desktop.cs' }
        $path = Join-Path $b $part
        $text = [IO.File]::ReadAllText($path)
        $prefix = if ($isXml) { 'version="' } else { $field + '("' }
        [IO.File]::WriteAllText($path, $text.Replace($prefix + $new + '.0', $prefix + $old + '.0'), $utf)
        $rejected = $false
        try { Assert-HajimiVersion -Source $b }
        catch { $rejected = $_.Exception.Message.Contains($field) }
        finally { [IO.File]::WriteAllText($path, $text, $utf) }
        Assert-Case $rejected "Did not detect stale $field"
    }
    Write-Output 'PASS plugin, assembly, file and Win32 manifest versions'
    # A relocated plugins folder is valid. Neither optional CLI validation
    # nor cosmetic Windows metadata should block setup or an in-place upgrade.
    $manual = Join-Path $temp 'manual'
    $relocated = Join-Path $temp 'relocated'
    $parentLink = Join-Path $manual 'plugins'
    $linkedRoot = Join-Path $parentLink 'antigravity-hajimi'
    $stub = Join-Path $temp 'unused-cli.ps1'
    [IO.File]::WriteAllText($stub, 'throw "Unexpected CLI launch"')
    [void][IO.Directory]::CreateDirectory($manual)
    [void][IO.Directory]::CreateDirectory($relocated)
    [void](New-Item -ItemType Junction -Path $parentLink -Target $relocated)
    $win32 = Join-Path $b 'src\app.manifest'
    $correct = [IO.File]::ReadAllBytes($win32)
    try {
        $null = & (Join-Path $a 'scripts\Install.ps1') -ConfigDir $manual -DataDir (Join-Path $temp 'manual data') -AgyPath $stub -NoStart
        $probe = Get-VersionProbe (Get-ChildItem -LiteralPath (Join-Path $linkedRoot 'bin') -File -Filter '*.exe').FullName
        Assert-Case ($probe.Invoke($null,@([string]$linkedRoot)) -eq $manual) 'Updater refused relocated plugins'
        $paths = Join-Path $linkedRoot 'local.json'
        $saved = [IO.File]::ReadAllText($paths)
        $pathsJson = $saved | ConvertFrom-Json
        Assert-Case ((Resolve-HajimiPath $linkedRoot $pathsJson.cliPath) -eq $stub -and
            (Resolve-HajimiPath $linkedRoot $pathsJson.dataDir) -eq (Join-Path $temp 'manual data')) 'Wrong relative paths'
        [IO.File]::Copy((Join-Path $a 'src\app.manifest'), $win32, $true)
        Invoke-Fixture $b $old $true $manual
        Assert-Case ((Read-JsonFile (Join-Path $relocated 'antigravity-hajimi\plugin.json')).version -ceq $new) 'Upgrade missed relocated folder'
        Assert-Case ([IO.File]::ReadAllText($paths) -ceq $saved) 'Upgrade changed local paths'
    } finally {
        [IO.File]::WriteAllBytes($win32,$correct)
        [IO.Directory]::Delete($parentLink,$false)
    }
    Write-Output 'PASS relocated plugins, no CLI launch, stale Windows label accepted'
    [IO.File]::AppendAllText((Join-Path $b 'assets\quotes.json'), ' ')
    [IO.File]::WriteAllText((Join-Path $b 'src\RecoveryProbe.cs'), '// B only')
    $installer = Join-Path $b 'scripts\Install.ps1'
    $plain = [IO.File]::ReadAllText($installer)
    $anchor = 'function Write-HajimiFile('
    Assert-Case (($plain.Split([string[]]@($anchor),[StringSplitOptions]::None)).Length -eq 2) 'Check test injection point'
    $injected = $plain.Replace($anchor,$wrapper)

    # A failed first install must not strand a manifest-less plugin folder.
    [IO.File]::WriteAllText($data,'occupied')
    Invoke-Fixture $a '' $false
    Assert-Case (-not [IO.Directory]::Exists($root)) 'Failed first install claimed the target'
    Assert-Case ([IO.File]::ReadAllText($data) -ceq 'occupied') 'Changed the blocking file'
    Assert-Case (-not [IO.File]::Exists((Join-Path $config 'config.json'))) 'Enabled an incomplete installation'
    Assert-Case (-not [IO.Directory]::GetFileSystemEntries((Join-Path $config 'plugins')).Count) 'Stranded staging directory'
    [IO.File]::Delete($data)
    $foreign = Join-Path $temp 'foreign'
    $unknown = Join-Path $foreign 'plugins\antigravity-hajimi'
    [void][IO.Directory]::CreateDirectory($unknown)
    [IO.File]::WriteAllText((Join-Path $unknown 'keep.txt'),'mine')
    Invoke-Fixture $a '' $false $foreign
    Assert-Case ([IO.Directory]::GetFileSystemEntries($unknown).Count -eq 1 -and
        [IO.File]::ReadAllText((Join-Path $unknown 'keep.txt')) -ceq 'mine') 'Took over an unknown directory'
    $nestedConfig = Join-Path $temp 'config[extra]'
    $nestedRoot = Join-Path $nestedConfig 'plugins\antigravity-hajimi'
    $nestedData = Join-Path $nestedRoot 'user data'
    $null = & (Join-Path $a 'scripts\Install.ps1') -ConfigDir $nestedConfig -DataDir $nestedData -DesktopOnly -NoStart
    $nestedLocal = Read-JsonFile (Join-Path $nestedRoot 'local.json')
    Assert-Case ([IO.Directory]::Exists($nestedData) -and $nestedLocal.dataDir -ceq 'user data') 'Staged data path leaked'
    Invoke-Fixture $a '' $true
    Write-Output 'PASS first install failure, retry and foreign directory preservation'
    $bin = Join-Path $root 'bin'
    $binaryA = (Get-ChildItem -LiteralPath $bin -File -Filter 'Hajimi.Desktop-*.exe').FullName
    Assert-Installed $old $binaryA
    $probeA = Get-VersionProbe $binaryA
    Assert-Case ($probeA.Invoke($null,@([string]$root)) -eq $config) 'Invalid initial A installation'
    [void][IO.Directory]::CreateDirectory((Join-Path $data 'custom'))
    $protected = @($local, (Join-Path $config 'config.json'), $binaryA)
    foreach ($part in 'custom\keep.txt','settings.json','update-state.json') {
        $path = Join-Path $data $part
        [IO.File]::WriteAllText($path,'{}')
        $protected += $path
    }
    $before = Get-Snapshot
    [IO.File]::Copy($hooks,(Join-Path $b 'old-hooks'))
    [IO.File]::WriteAllText($installer,$injected,$utf)

    Set-Fault 'before'
    Invoke-Fixture $b $old $false
    Assert-Mixed
    $binaryB = (Get-ChildItem -LiteralPath $bin -File -Filter 'Hajimi.Desktop-*.exe' |
        Where-Object { $_.FullName -ne $binaryA }).FullName
    $probeB = Get-VersionProbe $binaryB
    Assert-Restored
    Write-Output 'PASS B manifest / A sidecar reached, A restored byte for byte'

    foreach ($mode in 'runtime','hooks','after','validation','sharing','third','rollback') {
        Set-Fault $mode
        $handle = $null
        if ($mode -eq 'sharing') { $handle = [IO.File]::Open($side,'Open','Read','Read') }
        try { Invoke-Fixture $b $old $false } finally { if ($handle) { $handle.Dispose() } }
        Assert-Case ([IO.File]::Exists($marker)) "Missing fault $mode"
        if ($mode -eq 'sharing') { Assert-Mixed }
        if ($mode -eq 'third') {
            Assert-Case ([IO.File]::ReadAllText($quotes) -ceq 'user edit') 'Overwrote outside edit'
            Assert-Restored $quotes
            [IO.File]::Copy((Join-Path $a 'assets\quotes.json'),$quotes,$true)
        }
        if ($mode -eq 'rollback') {
            Assert-Case ($diagnostic -match 'injected-primary' -and $diagnostic -match 'injected-rollback') 'Incomplete failure details'
            Assert-Case ((Get-FileHash -LiteralPath $hooks).Hash -ne $before[$hooks]) 'Missed failed restoration'
            Assert-Restored $hooks
            [IO.File]::Copy((Join-Path $b 'old-hooks'),$hooks,$true)
        }
        Assert-Restored
        Write-Output "PASS $mode"
    }

    # Refuse stale prompts, downgrade, missing identity and redirected targets.
    Set-Fault 'none'
    Invoke-Fixture $a $old $false
    Invoke-Fixture $b $new $false
    $manifestBytes = [IO.File]::ReadAllBytes($manifest)
    foreach ($invalid in '{', '{"name":"wrong","version":"1.2.2"}', '{"name":"antigravity-hajimi","version":"1.2.4"}',
        '[{"name":"antigravity-hajimi","version":"1.2.2"}]', '{"name":"antigravity-hajimi","version":["1.2.2"]}') {
        [IO.File]::WriteAllText($manifest,$invalid)
        $from = if ($invalid.Contains('1.2.4')) { '1.2.4' } else { $old }
        Invoke-Fixture $b $from $false
        Assert-Case ([IO.File]::ReadAllText($manifest) -ceq $invalid) 'Overwrote invalid or newer installation'
    }
    [IO.File]::WriteAllBytes($manifest,$manifestBytes)
    [IO.File]::Move($local,($local+'.save'))
    Invoke-Fixture $b $old $false
    [IO.File]::Move(($local+'.save'),$local)
    $other = Join-Path $temp 'empty config'
    $link = Join-Path $other 'plugins\antigravity-hajimi'
    Invoke-Fixture $b $old $false $other
    Assert-Case (-not [IO.Directory]::Exists($link)) 'Recreated a removed plugin'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($link))
    [void](New-Item -ItemType Junction -Path $link -Target $root)
    try { Invoke-Fixture $b $old $false $other }
    finally { [IO.Directory]::Delete($link,$false) }
    Assert-Restored
    Write-Output 'PASS stale offer, version, invalid target, uninstall and reparse guards'

    # Omit the policy from B's source, so the plan and the written file agree.
    # Only the post-install check can detect the missing restart policy.
    [IO.File]::WriteAllText($installer,$plain,$utf)
    $sourceSide = Join-Path $b 'sidecars\hajimi\sidecar.json'
    $original = [IO.File]::ReadAllBytes($sourceSide)
    try {
        $entry = Read-JsonFile $sourceSide
        $entry.PSObject.Properties.Remove('restart_policy')
        [IO.File]::WriteAllText($sourceSide, ($entry | ConvertTo-Json -Depth 8), $utf)
        Invoke-Fixture $b $old $false
        Assert-Case ($diagnostic.Contains('restart_policy')) 'Expected the post-install policy check'
        Assert-Restored
    } finally { [IO.File]::WriteAllBytes($sourceSide,$original) }
    Write-Output 'PASS missing restart_policy rejected after writing, A restored'

    # Ordinary installs also replace an existing version. They must roll
    # back all runtime files even if a lock prevents the last replacement.
    $handle = [IO.File]::Open($side,'Open','Read','Read')
    try { Invoke-Fixture $b '' $false } finally { $handle.Dispose() }
    Assert-Restored
    $globalConfig = Join-Path $config 'config.json'
    $savedConfig = [IO.File]::ReadAllBytes($globalConfig)
    try {
        [IO.File]::WriteAllText($globalConfig,'{"untouched":1}')
        $handle = [IO.File]::Open($globalConfig,'Open','Read','Read')
        try { Invoke-Fixture $b '' $false } finally { $handle.Dispose() }
        Assert-Case ([IO.File]::ReadAllText($globalConfig) -ceq '{"untouched":1}') 'Changed user configuration'
        Assert-Restored $globalConfig
    } finally { [IO.File]::WriteAllBytes($globalConfig,$savedConfig) }
    Invoke-Fixture $b '' $true
    Assert-Installed $new $binaryB
    [IO.File]::Delete($added)
    [IO.File]::Delete($local)
    Invoke-Fixture $a '' $true
    Assert-Installed $old $binaryA
    Assert-Restored
    Write-Output 'PASS manual install rollback, retry and missing local.json repair'

    # A clean, uninstrumented installer must accept the very same A -> B offer.
    Invoke-Fixture $b $old $true
    Assert-Installed $new $binaryB
    Invoke-Fixture $b $old $false
    Assert-Installed $new $binaryB
    Write-Output 'PASS same-offer retry, new version accepted, old version rejected'

    foreach ($mode in 'kill-before','kill-after','concurrent') {
        # Use a clean A fixture for each forced interruption.
        [IO.File]::Delete($added)
        Invoke-Fixture $a '' $true
        Assert-Installed $old $binaryA
        Assert-Restored
        [IO.File]::WriteAllText($installer,$injected,$utf)
        Set-Fault $mode
        $first = Start-Fixture $b $old
        $second = $null
        try {
            Wait-Fault $first
            if ($mode -eq 'concurrent') {
                $second = Start-Fixture $b $old
                # The contender must be rejected before letting the first writer continue.
                Complete-Fixture $second $false
                Assert-Case ((Read-JsonFile $manifest).version -ceq $old) 'An installer wrote through the lock'
                [IO.File]::WriteAllText($gate,'go')
                Complete-Fixture $first $true
            } else {
                if ($mode -eq 'kill-before') { Assert-Mixed }
                else { Assert-Installed $new $binaryB }
                $first.Process.Kill()
                Complete-Fixture $first $false
                [IO.File]::WriteAllText($installer,$plain,$utf)
                Invoke-Fixture $b '' $true
            }
        } finally { Stop-Fixture $second; Stop-Fixture $first }
        Assert-Installed $new $binaryB
        Write-Output "PASS $mode"
    }
} finally {
    $actual = [IO.Path]::GetFullPath($temp)
    if ([IO.Path]::GetDirectoryName($actual) -cne $parent -or
        [IO.Path]::GetFileName($actual) -cnotmatch '^hajimi-recovery-[a-f0-9]{32}$' -or
        ([IO.File]::GetAttributes($actual) -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test cleanup path' }
    [IO.Directory]::Delete($actual,$true)
}
