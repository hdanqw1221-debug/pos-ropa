[CmdletBinding()]
param(
    [string]$Version = '',
    [ValidatePattern('^[A-Za-z0-9._-]{1,90}$')][string]$AppId = 'PosRopa.Desktop',
    [ValidatePattern('^[A-Za-z0-9._-]*$')][string]$OutputName = '',
    [string]$PayloadDirectory = '',
    [switch]$SkipPublish,
    [switch]$PrepareToolsOnly
)
$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$artifactsRoot = Join-Path $workspaceRoot 'artifacts'
$toolsRoot = Join-Path $artifactsRoot 'tools'
$releaseRoot = Join-Path $artifactsRoot 'release'
$compilerRoot = Join-Path $toolsRoot 'InnoSetup'
$compilerPath = Join-Path $compilerRoot 'ISCC.exe'
$innoVersion = '6.7.3'
$downloadUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe'
$expectedHash = '9C73C3BAE7ED48D44112A0F48E66742C00090BDB5BEF71D9D3C056C66E97B732'

function Confirm-ChildPath([string]$Path, [string]$Parent) {
    $absolutePath = [IO.Path]::GetFullPath($Path)
    $allowedPath = [IO.Path]::GetFullPath($Parent).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $absolutePath.StartsWith($allowedPath, [StringComparison]::OrdinalIgnoreCase)) { throw "Ruta fuera del directorio autorizado: $absolutePath" }
    return $absolutePath
}
function Invoke-Hidden([string]$Path, [string[]]$Arguments, [int]$TimeoutSeconds = 120) {
    $taskProcess = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not $taskProcess.WaitForExit(1000)) { if ([DateTime]::UtcNow -gt $deadline) { throw "Tiempo agotado; proceso propio pendiente: $($taskProcess.Id) ($Path)" } }
    $taskProcess.Refresh()
    if ($taskProcess.ExitCode -ne 0) { throw "El proceso termino con codigo $($taskProcess.ExitCode): $Path" }
}
function Invoke-DotNet([string[]]$Arguments) {
    $priorPreference = $ErrorActionPreference
    try { $ErrorActionPreference = 'Continue'; & dotnet @Arguments; $nativeExitCode = $LASTEXITCODE }
    finally { $ErrorActionPreference = $priorPreference }
    if ($nativeExitCode -ne 0) { throw "dotnet termino con codigo $nativeExitCode" }
}

[IO.Directory]::CreateDirectory($toolsRoot) | Out-Null
[IO.Directory]::CreateDirectory($releaseRoot) | Out-Null
$downloadPath = Confirm-ChildPath (Join-Path $toolsRoot "innosetup-$innoVersion.exe") $toolsRoot
if (-not (Test-Path -LiteralPath $downloadPath)) {
    Write-Host "Descargando Inno Setup $innoVersion desde su publicacion oficial."
    Invoke-WebRequest -UseBasicParsing -Uri $downloadUrl -OutFile $downloadPath
}
$actualHash = (Get-FileHash -LiteralPath $downloadPath -Algorithm SHA256).Hash
if ($actualHash -ne $expectedHash) { throw 'La descarga de Inno Setup no coincide con el SHA256 fijado. No se ejecutara.' }
$signature = Get-AuthenticodeSignature -LiteralPath $downloadPath
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Pyrsys B\.V\.') {
    throw 'No se pudo validar la firma Authenticode de Pyrsys B.V. del compilador.'
}
if (-not (Test-Path -LiteralPath $compilerPath)) {
    $compilerRoot = Confirm-ChildPath $compilerRoot $toolsRoot
    Invoke-Hidden $downloadPath @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', '/NOICONS', ('/DIR="' + $compilerRoot + '"'))
    if (-not (Test-Path -LiteralPath $compilerPath)) { throw 'No se encontro ISCC.exe despues de instalar la herramienta.' }
}
$toolEvidence = [ordered]@{
    Version = $innoVersion; Source = $downloadUrl; Sha256 = $actualHash
    Signature = $signature.Status.ToString(); Publisher = $signature.SignerCertificate.Subject
    CompilerPath = $compilerPath
}
$toolEvidence | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $toolsRoot 'inno-setup.json') -Encoding UTF8
if ($PrepareToolsOnly) { Write-Host "Compilador disponible: $compilerPath"; return }

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$buildProperties = Get-Content -LiteralPath (Join-Path $workspaceRoot 'Directory.Build.props') -Raw
    $Version = [string]$buildProperties.Project.PropertyGroup.Version
}
if ($Version -notmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}(\.\d{1,5})?$' -or ($Version.Split('.') | Where-Object { [int]$_ -gt 65535 })) { throw 'Version debe tener tres o cuatro numeros entre 0 y 65535.' }
if ([string]::IsNullOrWhiteSpace($PayloadDirectory)) { $PayloadDirectory = Join-Path $releaseRoot ("app-" + $Version) }
$PayloadDirectory = Confirm-ChildPath $PayloadDirectory $artifactsRoot
if (-not $SkipPublish) {
    # El payload se reconstruye de cero para que una DLL retirada no permanezca en el instalador.
    if (Test-Path -LiteralPath $PayloadDirectory) {
        $verifiedPayload = Confirm-ChildPath $PayloadDirectory $releaseRoot
        foreach ($operatorProcess in @(Get-Process -Name PosRopa -ErrorAction SilentlyContinue)) {
            try {
                $loadedHere = @($operatorProcess.Modules | Where-Object { $_.FileName.StartsWith($verifiedPayload + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) })
                if ($loadedHere.Count) { throw "La publicacion esta en uso (PID $($operatorProcess.Id)). Usa otro -PayloadDirectory dentro de artifacts/release; no cierres la aplicacion del operador." }
            }
            catch [System.ComponentModel.Win32Exception] { throw 'No se pudo comprobar si la publicacion esta en uso; elige otro -PayloadDirectory.' }
        }
        Remove-Item -LiteralPath $verifiedPayload -Recurse -Force
    }
    $lockBackups = @{}
    foreach ($lockFile in Get-ChildItem -LiteralPath (Join-Path $workspaceRoot 'src') -Filter 'packages.lock.json' -Recurse) {
        $lockBackups[$lockFile.FullName] = [IO.File]::ReadAllBytes($lockFile.FullName)
    }
    try {
        Invoke-DotNet @('publish', (Join-Path $workspaceRoot 'src/PosRopa.Desktop/PosRopa.Desktop.csproj'), '--configuration', 'Release',
            '--runtime', 'win-x64', '--self-contained', 'true', '--artifacts-path', (Join-Path $artifactsRoot 'build-installer'),
            '--output', $PayloadDirectory, '-p:PublishSingleFile=false', '-p:PublishTrimmed=false', '-p:RuntimeFrameworkVersion=10.0.11')
    }
    finally {
        foreach ($entry in $lockBackups.GetEnumerator()) { [IO.File]::WriteAllBytes($entry.Key, $entry.Value) }
    }
}
foreach ($requiredFile in @('PosRopa.exe', 'coreclr.dll', 'PresentationFramework.dll', 'PosRopa.runtimeconfig.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory $requiredFile))) { throw "Payload incompleto: falta $requiredFile" }
}
$runtimeConfiguration = Get-Content -LiteralPath (Join-Path $PayloadDirectory 'PosRopa.runtimeconfig.json') -Raw | ConvertFrom-Json
foreach ($frameworkName in @('Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App')) {
    if (-not @($runtimeConfiguration.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq $frameworkName -and $_.version -eq '10.0.11' }).Count) {
        throw "El payload debe incluir $frameworkName 10.0.11 de forma autocontenida."
    }
}
if ([string]::IsNullOrWhiteSpace($OutputName)) { $OutputName = "PosRopa-$Version-win-x64-Setup" }
$compilerArguments = @('/Qp', "/DAppVersion=$Version", "/DAppId=$AppId", "/DAppSource=$PayloadDirectory", "/DOutputRoot=$releaseRoot", "/DOutputName=$OutputName", (Join-Path $workspaceRoot 'installer/PosRopa.iss'))
Write-Host "Compilando instalador $Version ($AppId)."
& $compilerPath @compilerArguments
if ($LASTEXITCODE -ne 0) { throw "ISCC termino con codigo $LASTEXITCODE" }
$installerPath = Join-Path $releaseRoot ($OutputName + '.exe')
if (-not (Test-Path -LiteralPath $installerPath)) { throw 'El compilador no produjo el instalador esperado.' }
$evidence = [ordered]@{
    Version = $Version; AppId = $AppId; Runtime = 'win-x64'; SelfContained = $true; RuntimeVersion = '10.0.11'
    Payload = $PayloadDirectory; Installer = $installerPath; Sha256 = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash
    AppSha256 = (Get-FileHash -LiteralPath (Join-Path $PayloadDirectory 'PosRopa.exe') -Algorithm SHA256).Hash
    AppAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $PayloadDirectory 'PosRopa.dll') -Algorithm SHA256).Hash
    BusinessAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $PayloadDirectory 'PosRopa.Application.dll') -Algorithm SHA256).Hash
    BuiltUtc = [DateTimeOffset]::UtcNow.ToString('O'); Toolchain = $toolEvidence; AuthenticodeSigned = $false
}
$evidence | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $releaseRoot ($OutputName + '.json')) -Encoding UTF8
Write-Host "Instalador creado: $installerPath"
