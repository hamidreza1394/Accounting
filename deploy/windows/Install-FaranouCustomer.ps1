[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Container })]
    [string] $PackagePath,

    [string] $InstallPath = "$env:ProgramFiles\Faranou\Customer",
    [string] $DataPath = "$env:ProgramData\Faranou\Customer",
    [string] $ServiceName = 'FaranouCustomer',
    [string] $DisplayName = 'Faranou Customer Service',
    [string] $InstallationId
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-Elevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run the Faranou Customer installer from an elevated PowerShell session.'
    }
}

function Assert-SafeServiceName([string] $Name) {
    if ($Name -notmatch '^[A-Za-z][A-Za-z0-9_-]{2,63}$') {
        throw 'ServiceName must be 3-64 ASCII letters, digits, underscore or hyphen, beginning with a letter.'
    }
}

Assert-Elevated
Assert-SafeServiceName $ServiceName
$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$entryPoint = Join-Path $resolvedPackage 'Server.exe'
if (-not (Test-Path -LiteralPath $entryPoint -PathType Leaf)) {
    throw "The package must contain the published Windows apphost Server.exe: $entryPoint"
}
$installFull = [IO.Path]::GetFullPath($InstallPath)
$dataFull = [IO.Path]::GetFullPath($DataPath)
$configPath = Join-Path $installFull 'appsettings.Production.json'
$requestedInstallationId = $InstallationId
if (Test-Path -LiteralPath $configPath -PathType Leaf) {
    try {
        $existingConfig = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        $existingInstallationId = [string]$existingConfig.Provisioning.InstallationId
    } catch {
        throw "Existing production configuration is invalid; refusing to generate a replacement installation identity. Details: $($_.Exception.Message)"
    }
    if ([string]::IsNullOrWhiteSpace($existingInstallationId)) {
        throw 'Existing production configuration has no InstallationId; refusing to silently create a new installation identity.'
    }
    if (-not [string]::IsNullOrWhiteSpace($requestedInstallationId) -and $requestedInstallationId -cne $existingInstallationId) {
        throw 'The requested InstallationId differs from the installed identity; identity rotation requires a separate reviewed procedure.'
    }
    $InstallationId = $existingInstallationId
}
if ([string]::IsNullOrWhiteSpace($InstallationId)) {
    # Vendor licensing contracts bind installations by the canonical GUID representation.
    $InstallationId = [Guid]::NewGuid().ToString('D')
}
$parsedInstallationId = [Guid]::Empty
if (-not [Guid]::TryParseExact($InstallationId, 'D', [ref]$parsedInstallationId) -or
    $parsedInstallationId -eq [Guid]::Empty) {
    throw 'InstallationId must be a non-empty canonical GUID in D format so Vendor and Customer bind the same installation.'
}
if ($installFull -eq $dataFull -or $dataFull.StartsWith($installFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'DataPath must be separate from and outside the application directory.'
}
$serviceAccount = "NT SERVICE\$ServiceName"
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service -and $service.Status -ne 'Stopped') {
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Stop existing service before updating')) {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
    }
}

if ($PSCmdlet.ShouldProcess($installFull, 'Install/update signed Faranou Customer package')) {
    New-Item -ItemType Directory -Path $installFull -Force | Out-Null
    New-Item -ItemType Directory -Path $dataFull -Force | Out-Null
    # Copy/update package files without deleting the existing installation directory or customer data.
    Copy-Item -Path (Join-Path $resolvedPackage '*') -Destination $installFull -Recurse -Force

    # Keep the local activation transport client beside the service when installed from the
    # deployment source tree. It uses only the restricted Named Pipe; no browser/TCP credentials.
    $activationClientSource = Join-Path $PSScriptRoot 'Invoke-FaranouCustomerActivation.ps1'
    if (Test-Path -LiteralPath $activationClientSource -PathType Leaf) {
        Copy-Item -LiteralPath $activationClientSource -Destination (Join-Path $installFull 'Invoke-FaranouCustomerActivation.ps1') -Force
    }

    # ASP.NET Core loads appsettings.Production.json by default. Keep it beside the app and never
    # replace it on update, so a stable installation ID cannot silently change between installs.
    $configPath = Join-Path $installFull 'appsettings.Production.json'
    if (-not (Test-Path -LiteralPath $configPath)) {
        $configuration = @{ Provisioning = @{ InstallationId = $InstallationId } } | ConvertTo-Json -Depth 8
        [IO.File]::WriteAllText($configPath, $configuration, [Text.UTF8Encoding]::new($false))
    }

    & icacls.exe $dataFull /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "BUILTIN\Administrators:(OI)(CI)F" "$serviceAccount`:(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set restricted data-directory ACL (icacls exit $LASTEXITCODE)." }
    & icacls.exe $installFull /inheritance:r /grant:r "SYSTEM:(OI)(CI)F" "BUILTIN\Administrators:(OI)(CI)F" "$serviceAccount`:(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set application-directory ACL (icacls exit $LASTEXITCODE)." }

    $binaryPath = '"' + (Join-Path $installFull 'Server.exe') + '"'
    if ($service) {
        & sc.exe config $ServiceName "binPath= $binaryPath" "obj= $serviceAccount" 'password= ' "start= auto" "DisplayName= $DisplayName" | Out-Null
    } else {
        & sc.exe create $ServiceName "binPath= $binaryPath" "obj= $serviceAccount" 'password= ' "start= auto" "DisplayName= $DisplayName" | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw "Windows Service registration failed (sc.exe exit $LASTEXITCODE)." }
    & sc.exe sidtype $ServiceName unrestricted | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not enable the service SID (sc.exe exit $LASTEXITCODE)." }
    $serviceSidOutput = & sc.exe showsid $ServiceName 2>&1
    if ($LASTEXITCODE -ne 0 -or ($serviceSidOutput -join "`n") -notmatch 'S-1-5-80-(?:[0-9]+-){4}[0-9]+') {
        throw 'Windows did not return a valid service SID; refusing to start a service without the expected identity.'
    }
    $sidTypeOutput = & sc.exe qsidtype $ServiceName 2>&1
    if ($LASTEXITCODE -ne 0 -or ($sidTypeOutput -join "`n") -notmatch '(?i)unrestricted') {
        throw 'The service SID type is not confirmed as unrestricted; refusing to continue.'
    }
    & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery (sc.exe exit $LASTEXITCODE)." }
    & sc.exe config $ServiceName "start= delayed-auto" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure delayed automatic startup (sc.exe exit $LASTEXITCODE)." }
    Start-Service -Name $ServiceName
}

[pscustomobject]@{
    ServiceName = $ServiceName
    ServiceAccount = $serviceAccount
    InstallationId = $InstallationId
    InstallPath = $installFull
    DataPath = $dataFull
    ConfigurationPath = Join-Path $dataFull 'appsettings.Customer.json'
    Note = 'Windows service and local configuration provisioned. Database setup and TPM key ceremony require their dedicated validated steps.'
}
