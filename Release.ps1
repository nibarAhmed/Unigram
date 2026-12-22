<#
.SYNOPSIS
    Builds the unpackaged app from develop and publishes it as a GitHub Release.

.DESCRIPTION
    The version is upstream's, from Telegram.Msix\Package.appxmanifest, with our own release number
    as the fourth part: 13.5.0.1, 13.5.0.2, then 13.5.1.1.

    The app looks for updates in a Telegram channel, not on GitHub, so the zip still has to be posted
    there by hand afterwards.

.EXAMPLE
    .\Release.ps1 -CheckOnly

.EXAMPLE
    .\Release.ps1
#>
[CmdletBinding()]
param(
    # Runs the checks and shows the version, without building or publishing.
    [switch] $CheckOnly
)

$ErrorActionPreference = 'Stop'

$repository = 'nibarAhmed/Unigram'

function Invoke-Native {
    param([string] $Command, [string[]] $Arguments)

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Push-Location $PSScriptRoot
try {
    Invoke-Native git @('fetch', '--quiet', '--no-tags', 'origin', '+refs/heads/develop:refs/remotes/origin/develop')

    $commit = Invoke-Native git @('rev-parse', 'HEAD')
    if ($commit -ne (Invoke-Native git @('rev-parse', 'refs/remotes/origin/develop'))) {
        throw 'This checkout is not at the latest develop on GitHub.'
    }

    # Bootstrap.ps1 patches TDLib in place, so its submodule always has changes inside.
    $changes = Invoke-Native git @('status', '--porcelain', '--ignore-submodules=dirty')
    if ($changes) {
        throw "There are uncommitted changes:`n$($changes -join "`n")"
    }

    $constants = Join-Path $PSScriptRoot 'Telegram\Constants.Secret.cs'
    if (-not (Test-Path $constants)) {
        throw "$constants is missing."
    }

    $secrets = Get-Content $constants -Raw
    if ($secrets -notmatch '(?m)^\s*AppChannel\s*=\s*"[^"]+"' -or $secrets -notmatch '(?m)^\s*UnpackagedUpdatesChatId\s*=\s*-100\d+') {
        throw 'AppChannel and UnpackagedUpdatesChatId must both be set in Constants.Secret.cs, or the app never finds an update.'
    }

    Invoke-Native gh @('auth', 'status') | Out-Null

    [xml] $manifest = Get-Content (Join-Path $PSScriptRoot 'Telegram.Msix\Package.appxmanifest') -Raw
    $upstream = ([version] $manifest.Package.Identity.Version).ToString(3)

    $revisions = @(Invoke-Native git @('ls-remote', '--tags', '--refs', 'origin', "refs/tags/v$upstream.*") |
        ForEach-Object { if ($_ -match "refs/tags/v$([regex]::Escape($upstream))\.(\d+)$") { [int] $Matches[1] } })
    $version = "$upstream.$(1 + ($revisions | Measure-Object -Maximum).Maximum)"
    $tag = "v$version"

    Write-Host "Version $version, from $commit" -ForegroundColor Cyan
    if ($CheckOnly) {
        return
    }

    $output = Join-Path $PSScriptRoot 'Telegram\bin\winui-unpackaged\x64\Release'
    $zip = Join-Path $output "Telegram-$version-x64.zip"
    $setup = Join-Path $output "Telegram-$version-x64-setup.exe"

    # A failed release leaves its files behind under the number the next attempt reuses.
    Remove-Item $zip, $setup -Force -ErrorAction SilentlyContinue

    & (Join-Path $PSScriptRoot 'Build.WinUI.ps1') -Unpackaged -Version $version

    foreach ($file in $zip, $setup) {
        if (-not (Test-Path $file)) {
            throw "The build did not produce $file."
        }
    }

    # The checkout is shared, and the build takes long enough for another session to move it.
    if ((Invoke-Native git @('rev-parse', 'HEAD')) -ne $commit -or (Invoke-Native git @('status', '--porcelain', '--ignore-submodules=dirty'))) {
        throw 'The checkout changed during the build, so nothing was published.'
    }

    Invoke-Native git @('push', 'origin', "${commit}:refs/tags/$tag")
    Invoke-Native gh @('release', 'create', $tag, $setup, $zip, '--repo', $repository, '--verify-tag', '--title', $tag, '--generate-notes')

    Write-Host ''
    Write-Host "Published $tag. To offer it as an update, post this file in the updates channel with #update in the caption, without renaming it:" -ForegroundColor Green
    Write-Host $zip
}
finally {
    Pop-Location
}
