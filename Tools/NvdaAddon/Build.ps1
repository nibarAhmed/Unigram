<#
.SYNOPSIS
    Packs the NVDA add-on. Open the resulting file on a PC with NVDA to install it.
#>
[CmdletBinding()]
param(
    [string] $OutputFolder = (Join-Path $PSScriptRoot 'bin')
)

$ErrorActionPreference = 'Stop'

$source = Join-Path $PSScriptRoot 'addon'
$version = (Select-String -LiteralPath (Join-Path $source 'manifest.ini') -Pattern '^version = (.+)$').Matches[0].Groups[1].Value
$package = Join-Path (New-Item -ItemType Directory -Force $OutputFolder).FullName "unigramVirtualBuffer-$version.nvda-addon"

if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($source, $package)

Write-Host "Created $package"
