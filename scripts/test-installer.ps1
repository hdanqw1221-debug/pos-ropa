[CmdletBinding()]
param([string]$PayloadDirectory = '')
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifactsRoot = Join-Path $workspaceRoot 'artifacts'
$releaseRoot = Join-Path $artifactsRoot 'release'
$packageVersion = [Version]([xml](Get-Content -LiteralPath (Join-Path $workspaceRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ([string]::IsNullOrWhiteSpace($PayloadDirectory)) { $PayloadDirectory = Join-Path $releaseRoot ("app-" + $packageVersion) }
$nextPackageVersion = [Version]::new($packageVersion.Major, $packageVersion.Minor, $packageVersion.Build + 1)
$runId = [Guid]::NewGuid().ToString('N')
$testRoot = [IO.Path]::GetFullPath((Join-Path $artifactsRoot ("install-test-$runId")))
$allowedRoot = [IO.Path]::GetFullPath($artifactsRoot) + [IO.Path]::DirectorySeparatorChar
if (-not $testRoot.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Directorio de ensayo fuera de artifacts.' }
[IO.Directory]::CreateDirectory($testRoot) | Out-Null
$installRoot = Join-Path $testRoot 'program'
$smokeRoot = Join-Path $testRoot 'smoke-initial'
$secondSmokeRoot = Join-Path $testRoot 'smoke-updated'
$appId = "PosRopa.Test.$runId"
$registryPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\${appId}_is1"
$alternateRegistryPath = "HKCU:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\${appId}_is1"
$checks = [Collections.Generic.List[string]]::new()
$completed = $false
$uninstaller = Join-Path $installRoot 'unins000.exe'

function Require-Test([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw "Fallo del ensayo: $Description" }
    $checks.Add($Description); Write-Host "OK: $Description"
}
function Invoke-TestProcess([string]$Path, [string[]]$Arguments, [int]$TimeoutSeconds = 180) {
    $taskProcess = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not $taskProcess.WaitForExit(1000)) { if ([DateTime]::UtcNow -gt $deadline) { throw "Proceso del ensayo pendiente PID $($taskProcess.Id): $Path" } }
    $taskProcess.Refresh()
    if ($taskProcess.ExitCode -ne 0) { throw "Proceso del ensayo termino con codigo $($taskProcess.ExitCode): $Path" }
}
function Read-PreservedHashes([string[]]$Paths) {
    $hashes = [ordered]@{}
    foreach ($path in $Paths) { $hashes[$path] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    return $hashes
}
function Confirm-Preserved($Hashes, [string]$Stage) {
    foreach ($path in $Hashes.Keys) { Require-Test ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq $Hashes[$path]) "$Stage conserva $([IO.Path]::GetFileName($path))" }
}
function Test-RegistryEntry { return (Test-Path -LiteralPath $registryPath) -or (Test-Path -LiteralPath $alternateRegistryPath) }

try {
    $firstName = "PosRopa-install-test-$runId-1"
    $secondName = "PosRopa-install-test-$runId-2"
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -Version $packageVersion.ToString() -AppId $appId -OutputName $firstName -PayloadDirectory $PayloadDirectory -SkipPublish
    & (Join-Path $PSScriptRoot 'build-installer.ps1') -Version $nextPackageVersion.ToString() -AppId $appId -OutputName $secondName -PayloadDirectory $PayloadDirectory -SkipPublish
    $firstInstaller = Join-Path $releaseRoot ($firstName + '.exe')
    $secondInstaller = Join-Path $releaseRoot ($secondName + '.exe')
    $installArguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/NOCLOSEAPPLICATIONS', '/NORESTARTAPPLICATIONS', ('/DIR="' + $installRoot + '"'))
    Invoke-TestProcess $firstInstaller ($installArguments + ('/LOG="' + (Join-Path $testRoot 'install.log') + '"'))
    $installedExe = Join-Path $installRoot 'PosRopa.exe'
    Require-Test (Test-Path -LiteralPath $installedExe) 'Instalacion aislada contiene PosRopa.exe'
    Require-Test (Test-RegistryEntry) 'Registro de desinstalacion usa AppId exclusivo del ensayo'
    Require-Test ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath (Join-Path $PayloadDirectory 'PosRopa.exe') -Algorithm SHA256).Hash) 'Ejecutable instalado coincide con el payload'
    Invoke-TestProcess $installedExe @('--data-dir', ('"' + (Join-Path $testRoot 'requested-data') + '"'), '--smoke-test', ('"' + $smokeRoot + '"'))
    $initialResultPath = Join-Path $smokeRoot 'resultado-ui.json'
    Require-Test (Test-Path -LiteralPath $initialResultPath) 'Ejecutable instalado completa el ensayo WPF sin SDK requerido por su runtime'
    $initialResult = Get-Content -LiteralPath $initialResultPath -Raw | ConvertFrom-Json
    Require-Test ($initialResult.Status -eq 'passed') 'Todos los controles del primer ensayo WPF pasaron'
    $databasePath = [IO.Path]::GetFullPath([string]$initialResult.Database)
    $allowedSmokeRoot = [IO.Path]::GetFullPath($smokeRoot) + [IO.Path]::DirectorySeparatorChar
    Require-Test ($databasePath.StartsWith($allowedSmokeRoot, [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $databasePath)) 'El ensayo WPF crea una base de datos propia fuera del directorio de programa'
    $backupDirectory = Join-Path $testRoot 'preserved-backup'
    [IO.Directory]::CreateDirectory($backupDirectory) | Out-Null
    $backupPath = Join-Path $backupDirectory 'closed-smoke-database.db'
    # La aplicacion del ensayo ya termino; esta copia verifica retencion del archivo cerrado.
    # Los respaldos en linea usan el servicio SQLite probado separadamente.
    Copy-Item -LiteralPath $databasePath -Destination $backupPath
    $hashes = Read-PreservedHashes @($databasePath, $backupPath, $initialResultPath)
    Invoke-TestProcess $secondInstaller ($installArguments + ('/LOG="' + (Join-Path $testRoot 'update.log') + '"'))
    Confirm-Preserved $hashes 'Actualizacion'
    $entryPath = if (Test-Path -LiteralPath $registryPath) { $registryPath } else { $alternateRegistryPath }
    Require-Test ((Get-ItemProperty -LiteralPath $entryPath).DisplayVersion -eq $nextPackageVersion.ToString()) 'La actualizacion registra la nueva version del paquete'
    Invoke-TestProcess $installedExe @('--smoke-test', ('"' + $secondSmokeRoot + '"'))
    Require-Test (Test-Path -LiteralPath (Join-Path $secondSmokeRoot 'resultado-ui.json')) 'Paquete actualizado completa un segundo ensayo WPF'
    Invoke-TestProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', ('/LOG="' + (Join-Path $testRoot 'uninstall.log') + '"'))
    # El desinstalador puede completar la eliminacion desde su proceso temporal.
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while ((Test-Path -LiteralPath $installedExe) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Require-Test (-not (Test-Path -LiteralPath $installedExe)) 'Desinstalacion retira el ejecutable del ensayo'
    Require-Test (-not (Test-RegistryEntry)) 'Desinstalacion retira exclusivamente el registro del ensayo'
    Confirm-Preserved $hashes 'Desinstalacion'
    $completed = $true
}
finally {
    [ordered]@{
        Completed = $completed; AppId = $appId; TestRoot = $testRoot; InstalledDirectory = $installRoot
        Checks = $checks.ToArray(); CheckCount = $checks.Count; VerifiedUtc = [DateTimeOffset]::UtcNow.ToString('O')
        UpdateScope = "Dos versiones del paquete ($packageVersion a $nextPackageVersion) con el mismo payload; migraciones se prueban en la suite de integracion."
        PhysicalHardwareVerified = $false; CleanWindowsMachineVerified = $false; RuntimeSelfContained = $true
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $testRoot 'installer-results.json') -Encoding UTF8
    if (-not $completed -and (Test-Path -LiteralPath $uninstaller)) {
        Write-Warning "El ensayo no termino. Conserva evidencia en $testRoot y usa solo su desinstalador para retirar esta instalacion: $uninstaller"
    }
}
Write-Host "Ensayo completo: $($checks.Count) verificaciones. Evidencia: $testRoot"
