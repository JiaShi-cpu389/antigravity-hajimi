# Shared by the installer, launcher and offline tests. Windows PowerShell 5.1.
function Resolve-HajimiPath {
    param([string] $Root, [string] $Value)
    if (-not $Value) { return '' }
    # Explicit arguments and existing installations may still supply a full path.
    return [IO.Path]::GetFullPath([IO.Path]::Combine($Root, $Value))
}

function Resolve-HajimiCli {
    param([string] $AgyPath)
    if ($AgyPath) {
        $candidate = [IO.Path]::GetFullPath($AgyPath)
        if ([IO.File]::Exists($candidate)) { return $candidate }
        return ''
    }
    foreach ($candidate in @("$env:LOCALAPPDATA\agy\bin\agy.exe", "$HOME\.local\bin\agy.exe")) {
        if ([IO.File]::Exists($candidate)) { return $candidate }
    }
    $found = Get-Command agy.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($found) { return $found.Source }
    return ''
}

function Get-HajimiDataDirectory {
    param([string] $DataDir)
    if (-not $DataDir) { $DataDir = Join-Path $HOME '.gemini\antigravity\sidecar_data\antigravity-hajimi\hajimi\data' }
    $path = [IO.Path]::GetFullPath($DataDir)
    if ($path -eq [IO.Path]::GetPathRoot($path)) { return $path }
    return $path.TrimEnd('\')
}

# Packaging and tests check the source. The installer checks the compiled
# assembly directly, without depending on the formatting of Desktop.cs.
function Assert-HajimiVersion {
    param([Parameter(Mandatory)][string] $Source, [string] $Binary,
          $Plugin = ([IO.File]::ReadAllText((Join-Path $Source 'plugin.json')) | ConvertFrom-Json))
    if ($plugin.version -isnot [string] -or $plugin.version -notmatch '^\d+\.\d+\.\d+$') {
        throw 'plugin.json 的版本号应为三段数字。'
    }
    $expected = $plugin.version + '.0'
    $desktop = [IO.File]::ReadAllText((Join-Path $Source 'src\Desktop.cs'))
    foreach ($key in 'AssemblyVersion','AssemblyFileVersion') {
        $pattern = '(?m)^\s*\[assembly:\s*' + $key + '\s*\(\s*"([^"]+)"\s*\)\s*\]'
        $found = [regex]::Matches($desktop, $pattern)
        if ($found.Count -ne 1 -or $found[0].Groups[1].Value -cne $expected) {
            throw "Desktop.cs 的 $key 应与 plugin.json 一致，预期 $expected。"
        }
    }
    $xml = [Xml.XmlDocument]::new()
    $xml.XmlResolver = $null
    $xml.LoadXml([IO.File]::ReadAllText((Join-Path $Source 'src\app.manifest')))
    $ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('asm','urn:schemas-microsoft-com:asm.v1')
    $identity = $xml.SelectNodes('/asm:assembly/asm:assemblyIdentity', $ns)
    if ($identity.Count -ne 1 -or $identity[0].GetAttribute('version') -cne $expected) {
        throw "app.manifest 的版本应与 plugin.json 一致，预期 $expected。"
    }
    if ($Binary -and ([Diagnostics.FileVersionInfo]::GetVersionInfo($Binary).FileVersion -cne $expected -or
        [Reflection.AssemblyName]::GetAssemblyName($Binary).Version.ToString() -cne $expected)) {
        throw '安装包和程序版本不一致。'
    }
}

function New-HajimiBinary {
    param([string] $Source, [string] $Data, [switch] $Tests)
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {
        throw '需要 64 位 Windows 的 .NET Framework 4.8 和 WPF。'
    }
    $files = @(Get-ChildItem -LiteralPath (Join-Path $Source 'src') -Filter '*.cs' -File | Sort-Object Name)
    $manifest = Join-Path $Source 'src\app.manifest'
    $main = 'Hajimi.Desktop'
    $type = 'winexe'
    if ($Tests) {
        $files += Get-Item -LiteralPath (Join-Path $Source 'tests\Smoke.cs')
        $files += Get-Item -LiteralPath (Join-Path $Source 'tests\Updates.cs')
        $main = 'Hajimi.Smoke'
        $type = 'exe'
    }
    $paths = @($files.FullName)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        # Explorer and cmd.exe can pass a module search path without the
        # Windows PowerShell Get-FileHash module. Use the framework directly.
        $hashes = foreach ($item in ($paths + $manifest)) {
            [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($item))).Replace('-', '')
        }
        $id = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($hashes -join ':'))).Replace('-', '').Substring(0,16)
    } finally { $sha.Dispose() }
    $bin = Join-Path $Data 'bin'
    [IO.Directory]::CreateDirectory($bin) | Out-Null
    $binary = Join-Path $bin "$main-$id.exe"
    if ([IO.File]::Exists($binary)) { return $binary }
    $compile = @('/nologo','/optimize+','/codepage:65001',"/target:$type","/main:$main","/win32manifest:$manifest")
    foreach ($lib in 'System','System.Core','System.IO.Compression','System.Xaml','System.Web.Extensions','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') {
        $compile += "/reference:$framework\$lib.dll"
    }
    $temp = Join-Path $bin ([guid]::NewGuid().ToString('N') + '.exe')
    try {
        $report = & $compiler @compile "/out:$temp" @paths 2>&1
        if ($LASTEXITCODE -ne 0) { throw ($report -join [Environment]::NewLine) }
        try { [IO.File]::Move($temp, $binary) }
        catch [IO.IOException] { if (-not [IO.File]::Exists($binary)) { throw } }
    } finally {
        if ([IO.File]::Exists($temp)) { Remove-Item -LiteralPath $temp -Force }
    }
    return $binary
}
