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
$folder = Join-Path $ConfigDir "plugins\$name"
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
    if ([IO.Path]::GetPathRoot($Target) -ne [IO.Path]::GetPathRoot($folder)) {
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
    $baseParts = $folder.TrimEnd('\').Split('\')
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

if ($UpgradeFrom) {
    # Never use an outstanding update prompt to recreate a removed plugin
    # or downgrade an installation that has since changed.
    $existing = Get-Content -LiteralPath (Join-Path $folder 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $incoming = Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not [IO.File]::Exists($localFile) -or $existing.version -cne $UpgradeFrom -or
        [version]$incoming.version -le [version]$UpgradeFrom) { throw '已安装的版本发生变化，请重新打开反重力。' }
}
if ([IO.Directory]::Exists($folder)) {
    $present = Get-Item -LiteralPath $folder -Force
    if ($present.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "目标目录是链接，未覆盖 $folder" }
    $manifest = Join-Path $folder 'plugin.json'
    if (-not [IO.File]::Exists($manifest) -or (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json).name -ne $name) {
        throw "目标文件夹已有其他内容，未覆盖 $folder"
    }
    if ([IO.File]::Exists($localFile)) {
        $previous = Get-Content -LiteralPath $localFile -Raw -Encoding UTF8 | ConvertFrom-Json
        if (-not $UpgradeFrom -and -not $AgyPath -and -not $DesktopOnly) {
            if ($previous.desktopOnly) { $DesktopOnly = $true }
            elseif ($previous.cliPath) {
                $oldTool = Resolve-HajimiPath $folder $previous.cliPath
                if ([IO.File]::Exists($oldTool)) { $AgyPath = $oldTool }
            }
        }
        if (-not $DataDir) { $DataDir = Resolve-HajimiPath $folder $previous.dataDir }
    }
}
if ($source -eq $folder) { throw '请从解压后的独立源码目录运行安装程序。' }
$cli = if ($DesktopOnly -or $UpgradeFrom) { '' } else { Resolve-HajimiCli $AgyPath }
$data = Get-HajimiDataDirectory $DataDir
$before = if ([IO.File]::Exists($settings)) { [IO.File]::ReadAllText($settings) } else { '{}' }
$after = if ($UpgradeFrom) { $before } else { Get-HajimiConfig $before }
function Test-HajimiPlugin([string] $Root) {
    $meta = Get-Content -LiteralPath (Join-Path $Root 'plugin.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $launch = Get-Content -LiteralPath (Join-Path $Root 'sidecars\hajimi\sidecar.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($meta.name -ne $name -or -not $launch.command) { throw '插件名称或启动入口不完整。' }
    if ($cli) {
        $validation = & $cli plugin validate --strict --json $Root
        if ($LASTEXITCODE -ne 0) { throw "插件校验失败 $validation" }
    }
}
Test-HajimiPlugin $source

# Only the runtime files are installed. Local paths stay out of the source tree.
$files = @('LICENSE','NOTICE','skills\hajimi\SKILL.md','scripts\Hajimi.ps1','scripts\Runtime.ps1',
    'assets\hajimi.png','assets\gemini.png','assets\quotes.json','assets\ToneDown.wav','assets\ToneUp.wav',
    'assets\DuckDown.wav','assets\DuckUp.wav','src\app.manifest')
$files += Get-ChildItem -LiteralPath (Join-Path $source 'src') -File -Filter '*.cs' | ForEach-Object { "src\$($_.Name)" }
foreach ($relative in ($files + @('sidecars\hajimi\sidecar.json'))) {
    $file = Join-Path $source $relative
    if (-not [IO.File]::Exists($file)) { throw "缺少 $relative" }
    $part = [IO.Path]::GetDirectoryName((Join-Path $folder $relative))
    while ($part -ne $folder) {
        if ([IO.Directory]::Exists($part) -and ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint)) {
            throw "安装子目录是链接，未覆盖 $part"
        }
        $part = [IO.Path]::GetDirectoryName($part)
    }
}
if ([IO.Directory]::Exists((Join-Path $folder 'bin')) -and
    ([IO.File]::GetAttributes((Join-Path $folder 'bin')) -band [IO.FileAttributes]::ReparsePoint)) {
    throw '安装目录 bin 是链接，未覆盖。'
}
$binary = New-HajimiBinary -Source $source -Data $folder
if ($UpgradeFrom -and [Diagnostics.FileVersionInfo]::GetVersionInfo($binary).FileVersion -ne ($incoming.version + '.0')) {
    throw '安装包和程序版本不一致。'
}
[IO.Directory]::CreateDirectory($data) | Out-Null
if (-not $UpgradeFrom) {
    $paths = [ordered]@{
        cliPath = if ($cli) { Get-HajimiRelativePath $cli 'cli' } else { '' }
        dataDir = Get-HajimiRelativePath $data 'data'
    }
    if ($DesktopOnly) { $paths['desktopOnly'] = $true }
    $local = $paths | ConvertTo-Json
}
foreach ($relative in $files) {
    Write-HajimiFile (Join-Path $folder $relative) ([IO.File]::ReadAllBytes((Join-Path $source $relative)))
}
if (-not $UpgradeFrom) { Write-HajimiFile $localFile ($utf8.GetBytes($local)) }
$sidecar = 'sidecars\hajimi\sidecar.json'
$entry = Get-Content -LiteralPath (Join-Path $source $sidecar) -Raw -Encoding UTF8 | ConvertFrom-Json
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
Write-HajimiFile (Join-Path $folder 'hooks.json') ($utf8.GetBytes(($hooks | ConvertTo-Json -Depth 8)))
Write-HajimiFile (Join-Path $folder 'plugin.json') ([IO.File]::ReadAllBytes((Join-Path $source 'plugin.json')))
# Switch the App to the new binary only once the other files are ready.
Write-HajimiFile (Join-Path $folder $sidecar) ($utf8.GetBytes(($entry | ConvertTo-Json -Depth 8)))
Test-HajimiPlugin $folder

if ($before -cne $after) {
    $current = if ([IO.File]::Exists($settings)) { [IO.File]::ReadAllText($settings) } else { '{}' }
    if ($current -cne $before) { throw 'Antigravity 设置刚刚发生变动，请再运行一次安装程序。' }
    Write-HajimiFile $settings ($utf8.GetBytes($after))
}
Remove-HajimiLegacySound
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
        & (Join-Path $folder 'scripts\Hajimi.ps1') -Action Show
    }
}
Write-Output '下次启动 Antigravity 时，客户端会自动加载挂件。'
