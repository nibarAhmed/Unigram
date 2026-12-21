param(
    [string]$Ssh = 'asc@ASC-NVDA.mshome.net',
    [string]$Platform = 'x64',
    [string]$Configuration = 'Debug',
    [switch]$SkipBuild,
    [string]$MockScenarioDir = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$xamlDir = Join-Path $repoRoot "Libraries\winui\$Platform"
$rid = "win-$($Platform.ToLowerInvariant())"

function Find-MSBuild {
    $candidates = @(
        "$env:ProgramFiles\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\amd64\MSBuild.exe",
        "$env:ProgramFiles\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\amd64\MSBuild.exe",
        "$env:ProgramFiles\Microsoft Visual Studio\18\Enterprise\MSBuild\Current\Bin\amd64\MSBuild.exe",
        "$env:ProgramFiles\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\amd64\MSBuild.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) { return $candidate }
    }
    $cmd = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'MSBuild.exe not found.'
}

Push-Location $repoRoot
try {
    if (-not $SkipBuild) {
        $msbuild = Find-MSBuild
        & $msbuild Telegram.WinUI.slnx -restore -p:RestorePackagesConfig=true -m "-p:Configuration=$Configuration" "-p:Platform=$Platform" -p:Unpackaged=true "-p:TelegramXaml=$xamlDir" -v:minimal
        if ($LASTEXITCODE -ne 0) { throw "MSBuild failed with exit code $LASTEXITCODE." }
    }

    $outBase = Join-Path $repoRoot "Telegram\bin\winui\$Platform\$Configuration"
    $exeFile = Get-ChildItem -Path $outBase -Recurse -Filter 'Telegram.exe' | Where-Object { $_.FullName -like "*\$rid\Telegram.exe" } | Select-Object -First 1
    if (-not $exeFile) {
        throw "Could not find built Telegram.exe under $outBase for $rid."
    }
    $payloadDir = $exeFile.DirectoryName
    $stageDir = Join-Path $env:TEMP "Unigram-dev-stage-$Platform"
    if (Test-Path $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    $runtime = 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140d.dll', 'vcruntime140d.dll', 'vcruntime140_1d.dll', 'ucrtbased.dll'
    robocopy $payloadDir $stageDir /E /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE." }
    foreach ($name in $runtime) {
        $dst = Join-Path $stageDir $name
        if (-not (Test-Path $dst)) {
            $src = Join-Path $env:WINDIR "System32\$name"
            if (Test-Path $src) {
                Copy-Item -LiteralPath $src -Destination $dst -Force
            }
        }
    }

    $archive = Join-Path $env:TEMP "Unigram-dev-$Platform.tgz"
    if (Test-Path $archive) { Remove-Item -LiteralPath $archive -Force }

    tar.exe -czf $archive -C $stageDir .
    if ($LASTEXITCODE -ne 0) { throw "tar.exe failed with exit code $LASTEXITCODE." }

    scp -q -o BatchMode=yes $archive "${Ssh}:Unigram-dev.tgz"
    if ($LASTEXITCODE -ne 0) { throw "scp payload failed with exit code $LASTEXITCODE." }

    $useMock = $false
    if ($MockScenarioDir) {
        $resolvedMock = Resolve-Path $MockScenarioDir
        $mockArchive = Join-Path $env:TEMP "Unigram-mock.tgz"
        if (Test-Path $mockArchive) { Remove-Item -LiteralPath $mockArchive -Force }
        tar.exe -czf $mockArchive -C $resolvedMock .
        if ($LASTEXITCODE -ne 0) { throw "tar.exe mock archive failed with exit code $LASTEXITCODE." }
        scp -q -o BatchMode=yes $mockArchive "${Ssh}:Unigram-mock.tgz"
        if ($LASTEXITCODE -ne 0) { throw "scp mock archive failed with exit code $LASTEXITCODE." }
        $useMock = $true
    }
} finally {
    Pop-Location
}

$mockFlag = if ($useMock) { '$true' } else { '$false' }

# Programs started directly from ssh have no interactive desktop, so Unigram is launched
# via a Scheduled Task in the signed-in user session.
$remote = @'
$ProgressPreference = 'SilentlyContinue'
$ErrorActionPreference = 'Stop'
$dir = Join-Path $HOME 'Unigram-dev'
$archive = Join-Path $HOME 'Unigram-dev.tgz'
$exe = Join-Path $dir 'Telegram.exe'
$useMock = __USE_MOCK__

Get-Process Telegram -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | Stop-Process -Force -PassThru | Wait-Process -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dir | Out-Null

foreach ($try in 1..20) {
    tar.exe -xzf $archive -C $dir
    if (-not $LASTEXITCODE) { break }
    if ($try -eq 20) { throw "tar couldn't unpack $archive" }
    Start-Sleep -Milliseconds 250
}
Remove-Item -LiteralPath $archive -Force

$mockEnvPrefix = ''
if ($useMock) {
    $mockDir = Join-Path $env:LOCALAPPDATA 'TelegramFZ-LLC.Windows.Debug\LocalState\mock'
    if (Test-Path $mockDir) { Remove-Item -LiteralPath $mockDir -Recurse -Force }
    New-Item -ItemType Directory -Force $mockDir | Out-Null
    $mockArchive = Join-Path $HOME 'Unigram-mock.tgz'
    tar.exe -xzf $mockArchive -C $mockDir
    if ($LASTEXITCODE) { throw "tar couldn't unpack $mockArchive" }
    Remove-Item -LiteralPath $mockArchive -Force
    $mockEnvPrefix = '$env:UNIGRAM_MOCK_SCENARIO = "1"; '
}

$launcher = Join-Path $dir 'launch-dev.ps1'
Set-Content -LiteralPath $launcher -Encoding UTF8 -Value "${mockEnvPrefix}& `"$exe`""

$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit 0
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$launcher`""
Register-ScheduledTask -TaskName 'Unigram-dev' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName 'Unigram-dev'
'@.Replace('__USE_MOCK__', $mockFlag)

$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($remote))
ssh -o BatchMode=yes $Ssh "powershell -NoProfile -OutputFormat Text -EncodedCommand $encoded"
if ($LASTEXITCODE -ne 0) { throw "Remote launch failed with exit code $LASTEXITCODE." }

Write-Host "Started Unigram WinUI ($Configuration|$Platform) on $Ssh"
