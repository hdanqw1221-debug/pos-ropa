param([string]$OutputDirectory = "")
$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $workspace 'artifacts\advanced-final' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
$project = Join-Path $workspace 'tests\PosRopa.AdvancedUiSmoke\PosRopa.AdvancedUiSmoke.csproj'
$build = Join-Path $OutputDirectory 'build'
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
& dotnet restore $project --locked-mode
$restoreExit = $LASTEXITCODE
$ErrorActionPreference = $previousPreference
if ($restoreExit -ne 0) { throw 'Advanced UI restore failed.' }
$ErrorActionPreference = 'Continue'
& dotnet build $project --configuration Release --output $build --no-restore
$buildExit = $LASTEXITCODE
$ErrorActionPreference = $previousPreference
if ($buildExit -ne 0) { throw 'Advanced UI build failed.' }
$executable = Join-Path $build 'PosRopa.AdvancedUiSmoke.exe'
$argument = '"' + $OutputDirectory + '" "' + $workspace + '"'
$process = Start-Process -FilePath $executable -ArgumentList $argument -WindowStyle Hidden -PassThru
if (-not $process.WaitForExit(45000)) {
    $process.Kill()
    throw 'Advanced UI smoke exceeded 45 seconds.'
}
if ($process.ExitCode -ne 0) {
    $errorFile = Join-Path $OutputDirectory 'error.txt'
    if (Test-Path -LiteralPath $errorFile) { Get-Content -LiteralPath $errorFile }
    throw 'Advanced UI smoke failed.'
}
Get-Content -LiteralPath (Join-Path $OutputDirectory 'resultado.json')
