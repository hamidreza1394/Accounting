[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string] $PackagePath,
    [Parameter(Mandatory = $true)][string] $RepositoryRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$name = 'FaranouCi' + ([Guid]::NewGuid().ToString('N').Substring(0, 12))
$install = Join-Path $env:RUNNER_TEMP "$name-app"
$data = Join-Path $env:RUNNER_TEMP "$name-data"
$installer = Join-Path $RepositoryRoot 'deploy/windows/Install-FaranouCustomer.ps1'
$pipeName = 'Faranou.Customer.Activation.v1'
$stage = 'installer-start'

function Send-PipeFrame([string] $Pipe, [hashtable] $Request) {
    $json = $Request | ConvertTo-Json -Compress -Depth 12
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $client = [IO.Pipes.NamedPipeClientStream]::new('.', $Pipe, [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Impersonation)
    try {
        $client.Connect(10000)
        $prefix = [BitConverter]::GetBytes([int]$bytes.Length)
        $client.Write($prefix, 0, 4); $client.Write($bytes, 0, $bytes.Length); $client.Flush()
        $readPrefix = [byte[]]::new(4); $offset = 0
        while ($offset -lt 4) { $read = $client.Read($readPrefix, $offset, 4 - $offset); if ($read -eq 0) { throw 'Pipe closed during header.' }; $offset += $read }
        $count = [BitConverter]::ToInt32($readPrefix, 0)
        if ($count -lt 1 -or $count -gt 1048576) { throw 'Invalid broker response frame.' }
        $response = [byte[]]::new($count); $offset = 0
        while ($offset -lt $count) { $read = $client.Read($response, $offset, $count - $offset); if ($read -eq 0) { throw 'Pipe closed during body.' }; $offset += $read }
        return [Text.Encoding]::UTF8.GetString($response) | ConvertFrom-Json
    }
    finally { $client.Dispose() }
}

try {
    $stage = 'initial-install'
    $diagnostics = Join-Path $data 'startup-diagnostics.log'
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
    $service = Get-Service -Name $name
    if ($service.Status -ne 'Running') { throw 'Newly installed service is not running.' }
    $serviceInfo = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if ($serviceInfo.StartName -ne "NT SERVICE\$name") { throw 'Service does not use the expected virtual account.' }
    $sid = (& sc.exe showsid $name 2>&1) -join "`n"
    if ($LASTEXITCODE -ne 0 -or $sid -notmatch 'S-1-5-80-(?:[0-9]+-){4}[0-9]+') { throw 'Service SID was not provisioned.' }

    $stage = 'installation-identity'
    $configPath = Join-Path $install 'appsettings.Production.json'
    $identityBefore = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId
    if ($identityBefore -notmatch '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$') {
        throw 'Installer did not persist a canonical InstallationId.'
    }

    # Re-running the installer is the upgrade/recovery smoke path: the service must stop and return,
    # and the identity/configuration must remain byte-for-byte stable.
    $stage = 'upgrade'
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
    $service = Get-Service -Name $name
    if ($service.Status -ne 'Running') { throw 'Service did not recover after the upgrade run.' }
    $serviceInfoAfter = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if ($serviceInfoAfter.StartName -ne "NT SERVICE\$name") { throw 'Upgrade changed the service identity away from its virtual account.' }
    $identityAfter = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId
    if ($identityAfter -cne $identityBefore) { throw 'Upgrade changed the InstallationId.' }

    # Database setup is intentionally absent in this isolated runner. A successful challenge response
    # proves the real service process owns the restricted local pipe; activation itself remains fail-closed.
    $stage = 'pipe-challenge'
    $bundle = '{"formatVersion":1,"licenseEnvelopeJson":"{}","revocationSnapshot":{"formatVersion":1,"keyId":"k","algorithm":"ECDSA-P256-SHA256","payloadJson":"{}","signatureBase64":"AA=="},"provisioningPackages":[]}'
    $requestId = [Guid]::NewGuid()
    $challenge = Send-PipeFrame $pipeName @{ operation = 'challenge'; requestId = $requestId; bundleJson = $bundle; confirmSoftwareProviderRisk = $false }
    if (-not $challenge.success -or $challenge.requestId -ne $requestId -or [string]::IsNullOrWhiteSpace($challenge.challengeToken)) {
        throw "Broker failed to issue a challenge: $($challenge.errorCode)"
    }
    $activation = Send-PipeFrame $pipeName @{ operation = 'activate'; requestId = $requestId; bundleJson = $bundle; challengeToken = $challenge.challengeToken; confirmSoftwareProviderRisk = $false }
    if ($activation.errorCode -ne 'activation_unavailable') {
        throw "Isolated setup unexpectedly reached activation service or returned an unrecognized response: $($activation.errorCode)"
    }
    $replay = Send-PipeFrame $pipeName @{ operation = 'activate'; requestId = $requestId; bundleJson = $bundle; challengeToken = $challenge.challengeToken; confirmSoftwareProviderRisk = $false }
    if ($replay.errorCode -ne 'activation_challenge_invalid') { throw 'Consumed challenge was accepted a second time.' }

    Write-Output 'Windows customer service install, upgrade identity, actual Named Pipe challenge, and replay rejection passed.'
}
catch {
    throw "Windows service smoke stage '$stage' failed: $($_.Exception.Message)"
}
finally {
    $installed = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($installed) {
        if ($installed.Status -ne 'Stopped') { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue }
        & sc.exe delete $name | Out-Null
    }
    # Only these unique RUNNER_TEMP paths created by this isolated workflow are removed.
    Remove-Item -LiteralPath $install, $data -Recurse -Force -ErrorAction SilentlyContinue
}
