[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Leaf })]
    [string] $BundlePath,

    [switch] $ConfirmSoftwareProviderRisk,
    [string] $PipeName = 'Faranou.Customer.Activation.v1',
    [int] $TimeoutMilliseconds = 15000
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run activation from an elevated local Administrator session.'
}
if ($TimeoutMilliseconds -lt 1000 -or $TimeoutMilliseconds -gt 120000) {
    throw 'TimeoutMilliseconds must be between 1000 and 120000.'
}

function Invoke-LocalActivationPipe([hashtable] $Request) {
    $requestJson = $Request | ConvertTo-Json -Compress -Depth 12
    $requestBytes = [Text.Encoding]::UTF8.GetBytes($requestJson)
    if ($requestBytes.Length -gt 1048576) { throw 'The activation message exceeds the 1 MiB limit.' }

    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Impersonation)
    try {
        $pipe.Connect($TimeoutMilliseconds)
        $length = [BitConverter]::GetBytes([int]$requestBytes.Length)
        $pipe.Write($length, 0, $length.Length)
        $pipe.Write($requestBytes, 0, $requestBytes.Length)
        $pipe.Flush()

        $responseLength = [byte[]]::new(4)
        $offset = 0
        while ($offset -lt 4) {
            $read = $pipe.Read($responseLength, $offset, 4 - $offset)
            if ($read -eq 0) { throw 'Activation service disconnected before returning a response.' }
            $offset += $read
        }
        $count = [BitConverter]::ToInt32($responseLength, 0)
        if ($count -lt 1 -or $count -gt 1048576) { throw 'Activation service returned an invalid response length.' }
        $responseBytes = [byte[]]::new($count)
        $offset = 0
        while ($offset -lt $count) {
            $read = $pipe.Read($responseBytes, $offset, $count - $offset)
            if ($read -eq 0) { throw 'Activation service disconnected while returning its response.' }
            $offset += $read
        }
        return [Text.Encoding]::UTF8.GetString($responseBytes) | ConvertFrom-Json
    }
    finally {
        $pipe.Dispose()
    }
}

$bundle = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $BundlePath).Path)
$bundleBytes = [Text.Encoding]::UTF8.GetBytes($bundle)
if ($bundleBytes.Length -gt 1048576) { throw 'The activation bundle exceeds the 1 MiB limit.' }
$requestId = [Guid]::NewGuid()

# The broker hashes the exact bundle bytes and binds a short-lived, single-use challenge to this
# request ID, the configured InstallationId and the impersonated caller SID.
$challenge = Invoke-LocalActivationPipe @{
    operation = 'challenge'
    requestId = $requestId
    bundleJson = $bundle
    confirmSoftwareProviderRisk = $false
}
if (-not $challenge.success -or $challenge.requestId -ne $requestId -or
    [string]::IsNullOrWhiteSpace($challenge.challengeToken) -or
    [DateTimeOffset]::UtcNow -ge [DateTimeOffset]$challenge.expiresAtUtc) {
    throw "Activation challenge was refused or expired: $($challenge.errorCode)"
}

$response = Invoke-LocalActivationPipe @{
    operation = 'activate'
    requestId = $requestId
    bundleJson = $bundle
    challengeToken = $challenge.challengeToken
    confirmSoftwareProviderRisk = [bool]$ConfirmSoftwareProviderRisk
}
$response
if (-not $response.success) { throw "Customer activation failed: $($response.errorCode)" }
