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

$bundle = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $BundlePath).Path)
$request = @{ bundleJson = $bundle; confirmSoftwareProviderRisk = [bool]$ConfirmSoftwareProviderRisk } |
    ConvertTo-Json -Compress -Depth 10
$bytes = [Text.Encoding]::UTF8.GetBytes($request)
if ($bytes.Length -gt 1048576) { throw 'The activation bundle exceeds the 1 MiB limit.' }

$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [IO.Pipes.PipeDirection]::InOut,
    [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Impersonation)
try {
    $pipe.Connect($TimeoutMilliseconds)
    $length = [BitConverter]::GetBytes([int]$bytes.Length)
    $pipe.Write($length, 0, $length.Length)
    $pipe.Write($bytes, 0, $bytes.Length)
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
    $response = [Text.Encoding]::UTF8.GetString($responseBytes) | ConvertFrom-Json
    $response
    if (-not $response.success) { throw "Customer activation failed: $($response.errorCode)" }
}
finally {
    $pipe.Dispose()
}
