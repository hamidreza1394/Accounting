<#
.SYNOPSIS
    Official install/upgrade of a published Farano package (Customer or Vendor): the database is upgraded by
    the NEW package before that package is activated.

.DESCRIPTION
    Order: validate the package -> stage it beside the installation (keeping the operator's
    appsettings.Production.json) -> stop the service -> run the database upgrade of the staged package ->
    only on success swap the folders and start the service.

    When the upgrade stops before changing anything, the previous version is started again. When it fails
    after it may have changed the database, the service stays stopped and nothing is activated: restore the
    backup or fix forward (docs/DEPLOYMENT.md). The previous installation folder is never deleted.

    Connection strings are never parameters of this script and are never printed. Configure them in
    appsettings.Production.json or environment variables of the account that runs the script. The schema
    login (Customer: ConnectionStrings__MigrationConnectionString, Vendor:
    FARANO_VENDOR_ConnectionStrings__VendorMigrationDb) is needed only here, not by the running service.

.PARAMETER BackupTo
    Path on the SQL Server where a copy-only backup is taken before the first change.

.PARAMETER BackupConfirmed
    The operator has taken and verified a backup.

.PARAMETER InitializeEmpty
    Vendor only: first installation on a database without any table.

.PARAMETER ServiceName
    Windows service to stop and start. Empty: no service control (the operator starts the application).

.EXAMPLE
    .\Update-FaranoInstallation.ps1 -Product Customer -PackageDirectory D:\release\farano -InstallDirectory 'C:\Program Files\Farano' -ServiceName 'Farano Customer' -BackupTo 'D:\Backup\farano-before-upgrade.bak'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Customer', 'Vendor')][string]$Product,
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [string]$ServiceName = '',
    [string]$BackupTo = '',
    [switch]$BackupConfirmed,
    [switch]$InitializeEmpty,
    [string]$DotnetPath = 'dotnet'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Exit codes of the upgrade commands that guarantee the database was not changed.
$settings = @{
    Customer = @{ EntryPoint = 'Server.dll'; Command = '--upgrade'; Unchanged = @(5, 6, 7, 8, 9) }
    Vendor   = @{ EntryPoint = 'Faranou.Vendor.Host.dll'; Command = 'upgrade-database'; Unchanged = @(2, 5, 6, 7, 9, 11) }
}[$Product]
$keptConfiguration = @('appsettings.Production.json')

function Get-FullPath([string]$Path) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path).TrimEnd('\', '/')
}

$package = Get-FullPath $PackageDirectory
$install = Get-FullPath $InstallDirectory
if (-not (Test-Path -LiteralPath (Join-Path $package $settings.EntryPoint) -PathType Leaf)) {
    throw "The package folder does not contain $($settings.EntryPoint): $package"
}
$separator = [IO.Path]::DirectorySeparatorChar
if (("$package$separator").StartsWith("$install$separator", [StringComparison]::OrdinalIgnoreCase) -or
    ("$install$separator").StartsWith("$package$separator", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The package folder and the installation folder must not contain each other.'
}
if ((Test-Path -LiteralPath $install) -and (Get-ChildItem -LiteralPath $install -Force | Select-Object -First 1) -and
    -not (Test-Path -LiteralPath (Join-Path $install $settings.EntryPoint))) {
    throw "The installation folder is not empty and is not a $Product installation: $install"
}

$staged = "$install.staged"
if (Test-Path -LiteralPath $staged) {
    throw "A staging folder of an earlier run exists. Check it and remove it first: $staged"
}
Copy-Item -LiteralPath $package -Destination $staged -Recurse
foreach ($name in $keptConfiguration) {
    $existing = Join-Path $install $name
    if (Test-Path -LiteralPath $existing) { Copy-Item -LiteralPath $existing -Destination (Join-Path $staged $name) -Force }
}

$service = $null
if ($ServiceName) {
    $service = Get-Service -Name $ServiceName
    if ($service.Status -ne 'Stopped') {
        Write-Host "Stopping service '$ServiceName'."
        Stop-Service -Name $ServiceName
        $service.WaitForStatus('Stopped', [TimeSpan]::FromMinutes(2))
    }
}

$arguments = @($settings.EntryPoint, $settings.Command)
if ($BackupTo) { $arguments += "--backup-to=$BackupTo" }
if ($BackupConfirmed) { $arguments += '--backup-confirmed' }
if ($InitializeEmpty -and $Product -eq 'Vendor') { $arguments += '--initialize-empty' }

Write-Host "Upgrading the database with the new $Product package."
$code = 1
Push-Location -LiteralPath $staged
try {
    & $DotnetPath @arguments | Out-Host
    $code = $LASTEXITCODE
}
finally {
    Pop-Location
}

if ($code -ne 0) {
    Remove-Item -LiteralPath $staged -Recurse -Force
    if ($settings.Unchanged -contains $code) {
        if ($service) { Start-Service -Name $ServiceName }
        Write-Host "Upgrade stopped (exit code $code) before any change. The previous version stays active."
    }
    else {
        Write-Host "Upgrade FAILED (exit code $code). The new version was NOT activated and the service was left stopped."
        Write-Host 'Read the output above, then restore the backup or fix the cause and run this script again.'
    }
    exit $code
}

$previous = $null
if (Test-Path -LiteralPath $install) {
    $previous = '{0}.previous-{1:yyyyMMddHHmmss}' -f $install, (Get-Date)
    Move-Item -LiteralPath $install -Destination $previous
}
Move-Item -LiteralPath $staged -Destination $install
if ($service) { Start-Service -Name $ServiceName }

Write-Host "The new version is installed in $install."
if ($previous) { Write-Host "The previous version is kept in $previous." }
exit 0
