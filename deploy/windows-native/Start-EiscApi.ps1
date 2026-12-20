[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string]$RuntimePassword,
    [string]$AgencyId = 'EISC-LOCAL',
    [int]$Port = 8443,
    [string]$ApiProject = (Join-Path $PSScriptRoot '..\..\src\EI.Api\EI.Api.csproj'),
    [string]$CertificateDirectory = (Join-Path $PSScriptRoot 'runtime')
)

$ErrorActionPreference = 'Stop'
$certificatePassword = [Guid]::NewGuid().ToString('N')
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
    $secureCertificatePassword = ConvertTo-SecureString $certificatePassword -AsPlainText -Force
    Export-PfxCertificate -Cert $certificate -FilePath $pfxPath -Password $secureCertificatePassword | Out-Null
    $sha256 = $certificate.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256)
    Set-Content -LiteralPath $bindingsPath -Encoding utf8 -Value (@(
        @{ sha256 = $sha256; actorId = 'LOCAL-OPERATOR-001' }
    ) | ConvertTo-Json)
}
finally {
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force -ErrorAction SilentlyContinue
}

$connection = "Host=127.0.0.1;Port=5432;Database=eisc;Username=eisc_app;Password=$RuntimePassword;Pooling=true"
$env:ASPNETCORE_ENVIRONMENT = 'Production'

dotnet run --project $ApiProject --no-launch-profile -- `
    "--ConnectionStrings:RuntimeDb=$connection" `
    "--Agency:Id=$AgencyId" `
    "--Api:ServerCertificatePath=$pfxPath" `
    "--Api:ServerCertificatePassword=$certificatePassword" `
    "--Api:ClientBindingsPath=$bindingsPath" `
    '--Api:BindAddress=127.0.0.1' `
    "--Api:Port=$Port" `
    '--Features:AiEnabled=false' `
    '--Blobs:RootPath=data\blobs'
