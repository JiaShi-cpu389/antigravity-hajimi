[CmdletBinding()]
param([Parameter(Mandatory)][string] $OutputDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\Runtime.ps1')
$output = Resolve-HajimiPath $root $OutputDirectory
$binary = New-HajimiBinary -Source $root -Data $output -Tests
& $binary $root $output
if ($LASTEXITCODE -ne 0) { throw '挂件离线测试失败。' }
