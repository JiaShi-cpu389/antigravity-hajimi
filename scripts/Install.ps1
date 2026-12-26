[CmdletBinding()]
param(
    [string] $AgyPath,
    [string] $DataDir,
    [string] $ConfigDir = (Join-Path $HOME '.gemini\config'),
    [switch] $DesktopOnly,
    [switch] $NoStart,
    [string] $UpgradeFrom
)
$ErrorActionPreference = 'Stop'
if ($DesktopOnly -and $AgyPath) { throw '仅桌面端模式无需指定 -AgyPath，请选择其中一项。' }
if ($UpgradeFrom -and ($AgyPath -or $DataDir -or $DesktopOnly -or -not $NoStart)) {
    throw '挂件内升级会保留当前安装配置。'
}
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    $call = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-ConfigDir',$ConfigDir)
    if ($AgyPath) { $call += @('-AgyPath',$AgyPath) }
    if ($DataDir) { $call += @('-DataDir',$DataDir) }
    if ($DesktopOnly) { $call += '-DesktopOnly' }
    if ($NoStart) { $call += '-NoStart' }
    if ($UpgradeFrom) { $call += @('-UpgradeFrom',$UpgradeFrom) }
    & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" @call
    if ($LASTEXITCODE -ne 0) { throw '安装未完成。' }
    return
}

. (Join-Path $PSScriptRoot 'Runtime.ps1')
$source = Split-Path -Parent $PSScriptRoot
$name = 'antigravity-hajimi'
$ConfigDir = Resolve-HajimiPath $source $ConfigDir
$AgyPath = Resolve-HajimiPath $source $AgyPath
if ($AgyPath -and -not [IO.File]::Exists($AgyPath)) { throw '没有找到指定的 Antigravity CLI。' }
$DataDir = Resolve-HajimiPath $source $DataDir
$plugins = Join-Path $ConfigDir 'plugins'
$hostFolder = Join-Path $plugins $name
# Keep relative paths based on the host's view. Pin an existing junction for
# the entire write/rollback and share its lock with installs via the real path.
if ([IO.Directory]::Exists($plugins)) {
    $parent = Get-Item -LiteralPath $plugins -Force
    if ($parent.LinkType -eq 'Junction' -and [IO.Directory]::Exists(@($parent.Target)[0])) {
        $plugins = [IO.Path]::GetFullPath(@($parent.Target)[0])
    }
}
$pluginParent = [IO.Path]::GetDirectoryName($plugins)
$folder = Join-Path $plugins $name
$settings = Join-Path $ConfigDir 'config.json'
$localFile = Join-Path $folder 'local.json'
$utf8 = [Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.Web.Extensions
$json = [System.Web.Script.Serialization.JavaScriptSerializer]::new()

function Write-HajimiFile([string] $File, [byte[]] $Bytes) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($File)) | Out-Null
    if ([IO.File]::Exists($File)) {
        if ([IO.File]::GetAttributes($File) -band [IO.FileAttributes]::ReparsePoint) {
            throw "安装文件是链接，未覆盖 $File"
        }
        $previousBytes = [IO.File]::ReadAllBytes($File)
        if ([Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($previousBytes, $Bytes)) { return }
    }
    $temp = $File + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllBytes($temp, $Bytes)
        if ([IO.File]::Exists($File)) { [IO.File]::Replace($temp, $File, [NullString]::Value) }
        else { [IO.File]::Move($temp, $File) }
    } finally {
        if ([IO.File]::Exists($temp)) { Remove-Item -LiteralPath $temp -Force }
    }
}

function Remove-HajimiLegacySound {
    # Retire only the exact sample shipped with older builds. Leave user
    # replacements, links and the entire personal sound library alone.
    $legacy = Join-Path $folder 'assets\Nya1.wav'
    if (-not [IO.File]::Exists($legacy)) { return }
    try {
        $item = Get-Item -LiteralPath $legacy -Force
        if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $item.Length -ne 71520) { return }
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            $digest = [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($legacy))).Replace('-', '')
        } finally { $sha.Dispose() }
        if ($digest -eq 'BE33D264F8B0575FFD8B2FBE42E982D593E804EF00FC662806FB4391E61C14A8') {
            Remove-Item -LiteralPath $legacy
        }
    } catch {
        Write-Warning '旧版内置音效暂时无法清理，退出旧挂件后重新安装即可。'
    }
}

function Get-HajimiRelativePath([string] $Target, [string] $Kind) {
    # Use a local directory junction only when a drive boundary prevents a
    # relative path. Keep it outside the plugin so it is never packaged with it.
    if ([IO.Path]::GetPathRoot($Target) -ne [IO.Path]::GetPathRoot($hostFolder)) {
        $dir = if ($Kind -eq 'cli') { [IO.Path]::GetDirectoryName($Target) } else { $Target }
        if ($dir.StartsWith('\\') -or $dir -eq [IO.Path]::GetPathRoot($dir)) {
            throw '跨盘时请选择本地子目录，不能使用网络路径或整个盘符。'
        }
        $links = Join-Path $ConfigDir 'hajimi-links'
        [IO.Directory]::CreateDirectory($links) | Out-Null
        if ([IO.File]::GetAttributes($links) -band [IO.FileAttributes]::ReparsePoint) {
            throw '挂件的路径目录已被重定向，安装中止。'
        }
        $hash = [Security.Cryptography.SHA256]::Create()
        try {
            $key = [BitConverter]::ToString($hash.ComputeHash($utf8.GetBytes($dir.ToUpperInvariant()))).Replace('-', '').Substring(0,16)
        } finally { $hash.Dispose() }
        $link = Join-Path $links "$Kind-$key"
        if (-not (Test-Path -LiteralPath $link)) {
            New-Item -ItemType Junction -Path $link -Target $dir -ErrorAction Stop | Out-Null
        }
        $item = Get-Item -LiteralPath $link -Force
        if ($item.LinkType -ne 'Junction' -or @($item.Target)[0] -ne $dir) {
            throw '目录联接指向其他位置，未覆盖。'
        }
        $Target = if ($Kind -eq 'cli') { Join-Path $link ([IO.Path]::GetFileName($Target)) } else { $link }
    }
    $baseParts = $hostFolder.TrimEnd('\').Split('\')
    $parts = $Target.TrimEnd('\').Split('\')
    $common = 0
    while ($common -lt $baseParts.Length -and $common -lt $parts.Length -and
           $baseParts[$common] -eq $parts[$common]) { $common++ }
    $relative = @('..') * ($baseParts.Length - $common)
    for ($i = $common; $i -lt $parts.Length; $i++) { $relative += $parts[$i] }
    if ($relative.Count -eq 0) { return '.' }
    return $relative -join '/'
}

function Get-HajimiConfig([string] $Original) {
    # Preserve unrelated configuration, including other plugins and sidecars.
    $cfg = $json.DeserializeObject($Original)
    if ($cfg -isnot [Collections.IDictionary]) { throw 'config.json 必须是 JSON 对象。' }
    $targets = [ordered]@{ plugins = $name; sidecars = "$name/hajimi" }
    $candidate = $Original
    $changed = $false
    $preserve = $true
    foreach ($section in $targets.Keys) {
        $key = $targets[$section]
        if (-not $cfg.ContainsKey($section)) { $cfg[$section] = @{}; $preserve = $false }
        $map = $cfg[$section]
        if ($map -isnot [Collections.IDictionary]) { throw "config.json 的 $section 格式异常，已停止安装。" }
        if (-not $map.ContainsKey($key)) {
            $pattern = '(?m)^([ \t]*)"' + $section + '"[ \t]*:[ \t]*\{'
            $found = [regex]::Matches($candidate, $pattern)
            if ($found.Count -eq 1) {
                $at = $found[0].Index + $found[0].Length
                $indent = $found[0].Groups[1].Value + '  '
                $insert = [Environment]::NewLine + $indent + '"' + $key + '": { "enabled": true }'
                if ($map.Count) { $insert += ',' }
                $candidate = $candidate.Insert($at, $insert)
            } else { $preserve = $false }
            $map[$key] = @{}
        } else {
            if ($map[$key] -isnot [Collections.IDictionary]) { throw "config.json 的 $key 格式异常。" }
            if ($map[$key]['enabled'] -is [bool] -and $map[$key]['enabled']) { continue }
            $preserve = $false
        }
        $map[$key]['enabled'] = $true
        $changed = $true
    }
    if (-not $changed) { return $Original }
    if ($preserve) {
        $check = $json.DeserializeObject($candidate)
        if ($check['plugins'][$name]['enabled'] -and $check['sidecars']["$name/hajimi"]['enabled']) {
            return $candidate
        }
    }
    return $json.Serialize($cfg)
}

# Users may relocate their entire plugins directory. The plugin itself and
# files under it must still belong to this installation during rollback.
function Assert-HajimiTarget([string] $Path) {
    $part = [IO.Path]::GetFullPath($Path)
    if (-not $part.StartsWith($folder + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw '安装文件不在指定的插件目录内。'
    }
    while ($part -and $part -ne $pluginParent) {
        if (([IO.Directory]::Exists($part) -or [IO.File]::Exists($part)) -and
            ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "安装路径是链接，未覆盖 $part"
        }
        $part = [IO.Path]::GetDirectoryName($part)
    }
}

function Assert-HajimiInstalled {
    $meta = $json.DeserializeObject([IO.File]::ReadAllText((Join-Path $folder 'plugin.json')))
    $launch = $json.DeserializeObject([IO.File]::ReadAllText((Join-Path $folder $sidecar)))
    $events = $json.DeserializeObject([IO.File]::ReadAllText((Join-Path $folder 'hooks.json')))['hajimi-reminders']
    $exe = [IO.Path]::GetFileName($binary)
    $command = '.\bin\' + $exe + ' --hook'
    Assert-HajimiTarget $binary
    if ($launch['restart_policy'] -isnot [string] -or $launch['restart_policy'] -cne 'on-failure') {
        throw '安装后的 sidecar.json 中 restart_policy 应为 on-failure。'
    }
    if ($meta['name'] -cne $name -or $meta['version'] -cne $incoming.version -or
        $launch['command'] -cne ('../../bin/' + $exe) -or
        $launch['args'] -isnot [array] -or $launch['args'].Length -ne 0 -or
        $events['PreToolUse'].Length -ne 1 -or $events['PreToolUse'][0]['hooks'].Length -ne 1 -or
        $events['PreToolUse'][0]['hooks'][0]['command'] -cne $command -or
        $events['Stop'].Length -ne 1 -or $events['Stop'][0]['command'] -cne $command -or
        -not [IO.File]::Exists($binary)) {
        throw '安装后的清单、启动入口或提醒命令不一致。'
    }
}

function Get-HajimiCurrentBytes([string] $Path) {
    Assert-HajimiTarget $Path
    if ([IO.Directory]::Exists($Path)) { throw "安装文件位置被目录占用 $Path" }
    if ([IO.File]::Exists($Path)) { return ,([IO.File]::ReadAllBytes($Path)) }
    return $null
}

function Write-HajimiConfig {
    if ($before -ceq $after) { return }
    $current = if ([IO.File]::Exists($settings)) { [IO.File]::ReadAllText($settings) } else { '{}' }
    if ($current -cne $before) { throw 'Antigravity 设置刚刚发生变动，请再运行一次安装程序。' }
    Write-HajimiFile $settings ($utf8.GetBytes($after))
}

function Install-HajimiFiles($Plan) {
    $equal = [Collections.StructuralComparisons]::StructuralEqualityComparer
    $changes = [Collections.Generic.List[object]]::new()
    foreach ($relative in $Plan.Keys) {
        $path = Join-Path $folder $relative
        $old = Get-HajimiCurrentBytes $path
        if (-not $equal.Equals($old, $Plan[$relative])) {
            $changes.Add([pscustomobject]@{ Path=$path; Before=$old; After=$Plan[$relative] })
        }
    }

    # The snapshot is complete before the first replacement. A write that
    # throws after replacing its file must participate in rollback too.
    $attempted = 0
    try {
        foreach ($change in $changes) {
            if (-not $equal.Equals((Get-HajimiCurrentBytes $change.Path), $change.Before) -or
                ($UpgradeFrom -and -not [IO.File]::Exists($localFile))) { throw "安装期间文件发生变化 $($change.Path)" }
            $attempted++
            Write-HajimiFile $change.Path $change.After
        }
        foreach ($relative in $Plan.Keys) {
            if (-not $equal.Equals((Get-HajimiCurrentBytes (Join-Path $folder $relative)), $Plan[$relative])) {
                throw "安装文件校验失败 $relative"
            }
        }
        Assert-HajimiInstalled
        if (-not $UpgradeFrom) { Write-HajimiConfig }
    } catch {
        $cause = $_
        $problems = [Collections.Generic.List[string]]::new()
        for ($i = $attempted - 1; $i -ge 0; $i--) {
            $change = $changes[$i]
            try {
                $current = Get-HajimiCurrentBytes $change.Path
                if ($equal.Equals($current, $change.Before)) { continue }
                if (-not $equal.Equals($current, $change.After)) { throw '文件已被外部更改或移除，保留现状。' }
                if ($null -eq $change.Before) {
                    [IO.File]::Delete($change.Path)
                } else {
                    Write-HajimiFile $change.Path $change.Before
                }
            } catch { $problems.Add("$($change.Path) $($_.Exception.Message)") }
        }
        foreach ($change in $changes) {
            try {
                if (-not $equal.Equals((Get-HajimiCurrentBytes $change.Path), $change.Before)) {
                    throw '未能恢复原文件。'
                }
            } catch { $problems.Add("$($change.Path) $($_.Exception.Message)") }
        }
        if ($problems.Count) {
            throw [InvalidOperationException]::new(
                ($cause.Exception.Message + [Environment]::NewLine + '升级回滚未完成，请从独立安装包修复。' +
                    [Environment]::NewLine + ($problems -join [Environment]::NewLine)), $cause.Exception)
        }
        throw
    }
}

# Use the same target lock for normal installs, independent repairs and
# upgrades. An abandoned mutex is acquired by the next installer.
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $identity = [BitConverter]::ToString($sha.ComputeHash($utf8.GetBytes($folder.ToUpperInvariant()))).Replace('-', '')
} finally { $sha.Dispose() }
$mutex = [Threading.Mutex]::new($false, 'Global\HajimiInstall-' + $identity)
$locked = $false
$staging = $null
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { throw '另一个安装程序正在更新该挂件，请稍后重试。' }
    if ($source -in $folder,$hostFolder) { throw '请从解压后的独立源码目录运行安装程序。' }
    $manifest = Join-Path $folder 'plugin.json'
    Assert-HajimiTarget $manifest
    Assert-HajimiTarget $localFile
    $manifestBytes = [IO.File]::ReadAllBytes((Join-Path $source 'plugin.json'))
    $incoming = $json.DeserializeObject($utf8.GetString($manifestBytes).TrimStart([char]0xFEFF))
    if ($incoming -isnot [Collections.IDictionary] -or $incoming.name -isnot [string] -or
        $incoming.name -cne $name -or $incoming.version -isnot [string] -or
        $incoming.version -notmatch '^\d+\.\d+\.\d+$') { throw '安装包名称或版本不正确。' }
    $firstInstall = -not [IO.Directory]::Exists($folder)
    if (-not $firstInstall) {
        if (-not [IO.File]::Exists($manifest)) { throw "目标文件夹已有其他内容，未覆盖 $folder" }
        $existing = $json.DeserializeObject([IO.File]::ReadAllText($manifest))
        if ($existing -isnot [Collections.IDictionary] -or $existing.name -isnot [string] -or
            $existing.name -cne $name) { throw "目标文件夹已有其他内容，未覆盖 $folder" }
    }
    if ($UpgradeFrom) {
        if (-not [IO.File]::Exists($localFile) -or $existing.version -isnot [string] -or $existing.version -cne $UpgradeFrom -or
            [version]$incoming.version -le [version]$UpgradeFrom) { throw '已安装的版本发生变化，请重新打开反重力。' }
        if ($json.DeserializeObject([IO.File]::ReadAllText($localFile)) -isnot [Collections.IDictionary]) {
            throw '本地配置格式异常，升级中止。'
        }
    } elseif ([IO.File]::Exists($localFile)) {
        $previous = Get-Content -LiteralPath $localFile -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $AgyPath -and -not $DesktopOnly) {
            if ($previous.desktopOnly) { $DesktopOnly = $true }
            elseif ($previous.cliPath) {
                $oldTool = Resolve-HajimiPath $hostFolder $previous.cliPath
                if ([IO.File]::Exists($oldTool)) { $AgyPath = $oldTool }
            }
        }
        if (-not $DataDir) { $DataDir = Resolve-HajimiPath $hostFolder $previous.dataDir }
    }
    $cli = if ($DesktopOnly -or $UpgradeFrom) { '' } else { Resolve-HajimiCli $AgyPath }
    if (-not $UpgradeFrom) {
        $data = Get-HajimiDataDirectory $DataDir
        $before = if ([IO.File]::Exists($settings)) { [IO.File]::ReadAllText($settings) } else { '{}' }
        $after = Get-HajimiConfig $before
    }
    $sidecar = 'sidecars\hajimi\sidecar.json'
    $entry = Get-Content -LiteralPath (Join-Path $source $sidecar) -Raw -Encoding UTF8 | ConvertFrom-Json

    # Only the runtime files are installed. Local paths stay out of the source tree.
    $files = @('LICENSE','NOTICE','skills\hajimi\SKILL.md','scripts\Hajimi.ps1','scripts\Runtime.ps1',
        'assets\hajimi.png','assets\gemini.png','assets\quotes.json','assets\ToneDown.wav','assets\ToneUp.wav',
        'assets\DuckDown.wav','assets\DuckUp.wav','assets\JellyPaw.wav','assets\PuddingMallet.wav',
        'assets\Stardust.wav','assets\TwinBell.wav','assets\MagicSlide.wav','assets\AfternoonChord.wav',
        'assets\CuriousMeow.wav','assets\SweetMeow.wav','src\app.manifest')
    $files += Get-ChildItem -LiteralPath (Join-Path $source 'src') -File -Filter '*.cs' | ForEach-Object { "src\$($_.Name)" }
    $plan = [ordered]@{}
    foreach ($relative in $files) {
        Assert-HajimiTarget (Join-Path $folder $relative)
        $plan[$relative] = [IO.File]::ReadAllBytes((Join-Path $source $relative))
    }
    Assert-HajimiTarget (Join-Path $folder $sidecar)
    Assert-HajimiTarget (Join-Path $folder 'hooks.json')
    Assert-HajimiTarget (Join-Path $folder 'bin')
    if ($firstInstall) {
        # Compile and validate outside the live directory. Keep the staging
        # parent free of plugin.json so the host cannot discover it as a plugin.
        $destination = $folder
        [void][IO.Directory]::CreateDirectory($plugins)
        $scratch = '.' + [IO.Path]::GetRandomFileName()
        $staging = (New-Item -ItemType Directory -Path (Join-Path $plugins $scratch)).FullName
        $folder = Join-Path $staging 'new'
    }
    $binary = New-HajimiBinary -Source $source -Data $folder
    Assert-HajimiTarget $binary
    # Match the three parts ReleaseInfo.Current actually uses. Windows display
    # metadata is checked when packaging and does not block a local install.
    if ([Reflection.AssemblyName]::GetAssemblyName($binary).Version.ToString(3) -cne $incoming.version) {
        throw '挂件程序和 plugin.json 的版本不一致。'
    }

    if (-not $UpgradeFrom) {
        # An explicitly selected in-plugin data directory moves with the install.
        $create = $data
        if ($firstInstall) {
            foreach ($base in @($hostFolder, $destination)) {
                if ($data -eq $base -or $data.StartsWith($base + '\', [StringComparison]::OrdinalIgnoreCase)) {
                    $create = $folder + $data.Substring($base.Length)
                    $data = $hostFolder + $data.Substring($base.Length)
                    break
                }
            }
        }
        [IO.Directory]::CreateDirectory($create) | Out-Null
        $paths = [ordered]@{
            cliPath = if ($cli) { Get-HajimiRelativePath $cli 'cli' } else { '' }
            dataDir = Get-HajimiRelativePath $data 'data'
        }
        if ($DesktopOnly) { $paths['desktopOnly'] = $true }
        $plan['local.json'] = $utf8.GetBytes(($paths | ConvertTo-Json))
    }
    $entry.command = '../../bin/' + [IO.Path]::GetFileName($binary)
    $entry.args = @()
    # Native plugin hooks run in the plugin root. Use the installed GUI binary
    # directly so the notification needs neither a script host nor a console.
    $notify = [ordered]@{ type = 'command'; command = ('.\bin\' + [IO.Path]::GetFileName($binary) + ' --hook'); timeout = 3 }
    $hooks = [ordered]@{
        'hajimi-reminders' = [ordered]@{
            PreToolUse = @(@{ matcher = '^ask_question$'; hooks = @($notify) })
            Stop = @($notify)
        }
    }
    $plan['hooks.json'] = $utf8.GetBytes(($hooks | ConvertTo-Json -Depth 8))
    $plan['plugin.json'] = $manifestBytes
    # Switch the App to the new binary only once the other files are ready.
    $plan[$sidecar] = $utf8.GetBytes(($entry | ConvertTo-Json -Depth 8))
    if ($firstInstall) {
        foreach ($relative in $plan.Keys) { Write-HajimiFile (Join-Path $folder $relative) $plan[$relative] }
        Assert-HajimiInstalled
        # Same-volume rename fails safely if another directory appeared.
        [IO.Directory]::Move($folder, $destination)
        $folder = $destination
        $binary = Join-Path (Join-Path $folder 'bin') ([IO.Path]::GetFileName($binary))
        Write-HajimiConfig
    } else {
        # Archive installs and in-app upgrades share the same rollback path.
        Install-HajimiFiles $plan
    }
    Remove-HajimiLegacySound
} finally {
    if ($staging) {
        try {
            if ([IO.Path]::GetDirectoryName($staging) -eq $plugins -and
                [IO.Path]::GetFileName($staging) -ceq $scratch -and
                -not ([IO.File]::GetAttributes($staging) -band [IO.FileAttributes]::ReparsePoint)) {
                [IO.Directory]::Delete($staging, $true)
            }
        } catch { Write-Warning "临时安装目录未能清理 $staging" }
    }
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
Write-Output "已安装哈基米额度挂件 $folder"
if (-not $NoStart -and (Get-Process -Name Antigravity -ErrorAction SilentlyContinue)) {
    # Give the desktop client time to discover and own its sidecar before
    # falling back to launching it directly for an already open window.
    [Reflection.Assembly]::LoadFrom($binary) | Out-Null
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt 5) {
        $live = Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($binary)) -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -eq $binary }
        if ($live -and [Hajimi.Desktop]::Signal($data, 'Status')) { break }
        Start-Sleep -Milliseconds 180
    }
    if ($live -or $cli -or $env:ANTIGRAVITY_LS_ADDRESS) {
        & (Join-Path $hostFolder 'scripts\Hajimi.ps1') -Action Show
    }
}
Write-Output '下次启动 Antigravity 时，客户端会自动加载挂件。'
