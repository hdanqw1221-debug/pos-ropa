param(
    [switch]$IncludeUi,
    [switch]$IncludeNetwork,
    [switch]$IncludePerformance,
    [string]$ArtifactsPath = 'artifacts/verify'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $projectRoot
try {
    function Invoke-Dotnet {
        param([string[]]$Arguments)
        $previousPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & dotnet @Arguments
            $commandExitCode = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $previousPreference }
        if ($commandExitCode -ne 0) { throw "dotnet falló con código $commandExitCode" }
    }
    function Invoke-Hidden {
        param([string]$Executable, [string[]]$Arguments, [int]$TimeoutSeconds = 120)
        $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WindowStyle Hidden -PassThru
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while (-not $process.WaitForExit(1000)) {
            if ([DateTime]::UtcNow -gt $deadline) { throw "Ensayo pendiente (PID propio $($process.Id)); revisa su evidencia." }
        }
        $process.Refresh()
        if ($process.ExitCode -ne 0) { throw "Ensayo falló con código $($process.ExitCode). Revisa la carpeta de evidencia." }
    }
    $buildRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot $ArtifactsPath))
    Invoke-Dotnet -Arguments @('restore', 'PosRopa.sln', '--locked-mode', '--artifacts-path', $buildRoot)
    Invoke-Dotnet -Arguments @('build', 'PosRopa.sln', '-c', 'Release', '--no-restore', '--artifacts-path', $buildRoot)
    Invoke-Dotnet -Arguments @('test', 'tests/PosRopa.Tests/PosRopa.Tests.csproj', '-c', 'Release', '--no-build', '--no-restore', '--artifacts-path', $buildRoot, '--logger', 'trx;LogFileName=final.trx', '--results-directory', 'artifacts/test-results')
    $executable = Join-Path $buildRoot 'bin/PosRopa.Desktop/release/PosRopa.exe'
    if ($IncludeUi) {
        $evidenceDirectory = Join-Path $projectRoot 'artifacts/ui-final'
        Invoke-Hidden -Executable $executable -Arguments @('--smoke-test', ('"{0}"' -f $evidenceDirectory))
        Get-Content -LiteralPath (Join-Path $evidenceDirectory 'resultado-ui.json') -Encoding UTF8
        $advancedProject = Join-Path $projectRoot 'tests/PosRopa.AdvancedUiSmoke/PosRopa.AdvancedUiSmoke.csproj'
        if (Test-Path -LiteralPath $advancedProject) {
            $advancedExecutable = Join-Path $buildRoot 'bin/PosRopa.AdvancedUiSmoke/release/PosRopa.AdvancedUiSmoke.exe'
            if (Test-Path -LiteralPath $advancedExecutable) {
                $advancedEvidence = Join-Path $projectRoot 'artifacts/advanced-final-verify'
                Invoke-Hidden -Executable $advancedExecutable -Arguments @(('"{0}"' -f $advancedEvidence), ('"{0}"' -f $projectRoot))
                Get-Content -LiteralPath (Join-Path $advancedEvidence 'resultado.json') -Encoding UTF8
            }
        }
    }
    if ($IncludeNetwork) {
        $networkRun = Join-Path $projectRoot ('artifacts/network-final/run-' + [Guid]::NewGuid().ToString('N'))
        $serverDll = Join-Path $buildRoot 'bin/PosRopa.Server/release/PosRopa.Server.dll'
        $networkDll = Join-Path $buildRoot 'bin/PosRopa.NetworkSmoke/release/PosRopa.NetworkSmoke.dll'
        Invoke-Dotnet -Arguments @($networkDll, '--server-dll', $serverDll, '--output', $networkRun)
        if ($IncludeUi) {
            $remoteExecutable = Join-Path $buildRoot 'bin/PosRopa.AdvancedUiSmoke/release/PosRopa.AdvancedUiSmoke.exe'
            $remoteEvidence = Join-Path $projectRoot 'artifacts/remote-workspace-final'
            Invoke-Hidden -Executable $remoteExecutable -Arguments @('--remote', '--server-dll', ('"{0}"' -f $serverDll), ('"{0}"' -f $remoteEvidence), ('"{0}"' -f $projectRoot)) -TimeoutSeconds 240
            Get-Content -LiteralPath (Join-Path $remoteEvidence 'resultado.json') -Encoding UTF8
        }
    }
    if ($IncludePerformance) {
        $performanceDirectory = Join-Path $projectRoot 'artifacts/performance-final'
        Invoke-Hidden -Executable $executable -Arguments @('--benchmark', ('"{0}"' -f $performanceDirectory)) -TimeoutSeconds 300
        Get-Content -LiteralPath (Join-Path $performanceDirectory 'rendimiento.json') -Encoding UTF8
    }
}
finally { Pop-Location }
