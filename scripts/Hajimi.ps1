[CmdletBinding()]
param(
    [ValidateSet('Run','Show','Refresh','Usage','Status','Exit','Build')]
    [string] $Action = 'Show',
    [string] $AgyPath,
    [string] $DataDir
)
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -ne 'Desktop') {
    $call = @('-NoLogo','-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass','-File',$PSCommandPath,'-Action',$Action)
    if ($AgyPath) { $call += @('-AgyPath',$AgyPath) }
    if ($DataDir) { $call += @('-DataDir',$DataDir) }
    & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" @call
    if ($LASTEXITCODE -ne 0) { throw '哈基米命令执行失败。' }
    return
}

. (Join-Path $PSScriptRoot 'Runtime.ps1')
$root = Split-Path -Parent $PSScriptRoot
$localFile = Join-Path $root 'local.json'
$config = $null
$fromInstall = (Test-Path -LiteralPath $localFile) -and -not $AgyPath -and -not $DataDir
if (Test-Path -LiteralPath $localFile) {
    $config = Get-Content -LiteralPath $localFile -Raw -Encoding UTF8 | ConvertFrom-Json
    if (-not $AgyPath) { $AgyPath = $config.cliPath }
    if (-not $DataDir) { $DataDir = $config.dataDir }
}
$data = Get-HajimiDataDirectory (Resolve-HajimiPath $root $DataDir)
$cli = if ($config.desktopOnly -or ($config -and -not $AgyPath)) {
    ''
} else {
    Resolve-HajimiCli (Resolve-HajimiPath $root $AgyPath)
}
$buildDir = if (Test-Path -LiteralPath $localFile) { $root } else { $data }
$exe = New-HajimiBinary -Source $root -Data $buildDir
if ($Action -eq 'Build') { return $exe }

[Reflection.Assembly]::LoadFrom($exe) | Out-Null
if ($Action -eq 'Usage') {
    $result = [Hajimi.Quota]::Query($cli, $data, [Threading.CancellationToken]::None)
    if ($result.Error) { throw $result.Error }
    return $result.Summary()
}
if ($Action -eq 'Status') {
    if ([Hajimi.Desktop]::Signal($data, 'Status')) { return '哈基米正在运行。' }
    return '哈基米未运行。'
}
if ($Action -eq 'Exit') {
    if ([Hajimi.Desktop]::Signal($data, 'Exit')) { return '已通知哈基米退出。' }
    return '哈基米未运行。'
}
if ($Action -eq 'Run') {
    # A source-only sidecar runs WPF on the existing STA thread. Installed
    # sidecars still start the native executable directly, without PowerShell.
    $code = [Hajimi.Desktop]::Main([string[]]@($root, $data, $cli))
    if ($code -ne 0) { throw "挂件退出码 $code" }
    return
}
if (-not [Hajimi.Desktop]::Signal($data, $Action)) {
    $launch = @{ FilePath = $exe; WorkingDirectory = $data; WindowStyle = 'Hidden'; PassThru = $true }
    if (-not $fromInstall) {
        $launch.ArgumentList = @('"{0}"' -f $root) + @('"{0}"' -f $data) + @('"{0}"' -f $cli)
    }
    $process = Start-Process @launch
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not [Hajimi.Desktop]::Signal($data, $Action)) {
        if ($watch.Elapsed.TotalSeconds -ge 8 -or $process.HasExited) { throw '挂件没有启动，请检查本机数据目录。' }
        Start-Sleep -Milliseconds 100
    }
}
if ($Action -eq 'Refresh') { return '已请求刷新 Gemini 额度。' }
return '哈基米已就绪，切换到 Antigravity 即可看到。'
