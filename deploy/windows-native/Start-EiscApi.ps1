[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$CertificatePassword,
    [string]$AgencyId = 'EISC-LOCAL',
    [int]$Port = 8443,
    [ValidatePattern('^[a-z_][a-z0-9_]*$')] [string]$Database = 'eisc',
    # Serves the browser workspace with normal sign-in when supplied. Use the
    # same protected 32-byte key file as --provision-local-account.
    [string]$BrowserKeyPath,
    # Must be 'live' for a database labelled live, and only then.
    [ValidateSet('synthetic', 'live', 'unclassified')] [string]$DataMode = 'unclassified',
    [string]$ApiProject,
    [string]$CertificateDirectory
)

$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'EiscDatabase.psm1') -Force
if ($Database -match '^eisc_demo(_|$)') { throw "$Database is a demo database. Use Start-EiscDemo.ps1." }
# Set here, not in param(): Windows PowerShell leaves $PSScriptRoot empty there
# when a script is started with -File.
if (-not $ApiProject) { $ApiProject = Join-Path $PSScriptRoot '..\..\src\EI.Api\EI.Api.csproj' }
if (-not $CertificateDirectory) { $CertificateDirectory = Join-Path $PSScriptRoot 'runtime' }
if ([string]::IsNullOrWhiteSpace($CertificatePassword)) {
    $CertificatePassword = [Guid]::NewGuid().ToString('N')
}
$browserArguments = @()
if ($BrowserKeyPath) {
    $webRoot = Join-Path $PSScriptRoot '..\..\web\dist'
    if (-not (Test-Path -LiteralPath $BrowserKeyPath)) { throw "Browser authentication key was not found: $BrowserKeyPath" }
    if (-not (Test-Path -LiteralPath (Join-Path $webRoot 'index.html'))) {
        throw 'Browser assets are missing. Run: cd web; npm ci; npm run build'
    }
    $browserArguments = @(
        '--BrowserAuth:Enabled=true'
        "--BrowserAuth:Origin=https://localhost:$Port"
        "--BrowserAuth:KeyPath=$((Resolve-Path -LiteralPath $BrowserKeyPath).Path)"
        "--BrowserAuth:WebRoot=$((Resolve-Path -LiteralPath $webRoot).Path)"
    )
    Write-Output "Browser workspace: https://localhost:$Port/queue"
}
New-Item -ItemType Directory -Force -Path $CertificateDirectory | Out-Null
$pfxPath = Join-Path $CertificateDirectory 'eisc-local.pfx'
$bindingsPath = Join-Path $CertificateDirectory 'client-bindings.json'

$certificate = New-SelfSignedCertificate `
    -Subject "CN=EISC local API" `
    -DnsName 'localhost' `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -HashAlgorithm SHA256 `
    -NotAfter (Get-Date).AddYears(1) `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.1,1.3.6.1.5.5.7.3.2')

try {
    $secureCertificatePassword = ConvertTo-SecureString $CertificatePassword -AsPlainText -Force
    Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password $secureCertificatePassword | Out-Null
    $sha256 = $certificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
    $bindingJson = ConvertTo-Json -InputObject @{
        sha256 = $sha256
        actorId = 'LOCAL-OPERATOR-001'
    }
    Set-Content -LiteralPath $bindingsPath -Encoding utf8 -Value "[`r`n$bindingJson`r`n]"
}
finally {
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
}

$connection = "Host=127.0.0.1;Port=5432;Database=$Database;Username=eisc_app;Password=$RuntimePassword;Pooling=true"
$env:ASPNETCORE_ENVIRONMENT = 'Production'

dotnet run --project $ApiProject --no-launch-profile -- `
    "--ConnectionStrings:RuntimeDb=$connection" `
    "--Agency:Id=$AgencyId" `
    "--Api:ServerCertificatePath=$pfxPath" `
    "--Api:ServerCertificatePassword=$CertificatePassword" `
    "--Api:ClientBindingsPath=$bindingsPath" `
    '--Api:BindAddress=127.0.0.1' `
    "--Api:Port=$Port" `
    '--DemoMode=false' `
    "--BrowserAuth:DataMode=$DataMode" `
    '--Features:AiEnabled=false' `
    "--Blobs:RootPath=$(Get-EiscBlobRoot $Database)" `
    @browserArguments
