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

.PARAMETER DatabaseServer
.PARAMETER DatabaseName
    Server and database exactly as the installation's connection string names them. The upgrade refuses any
    other target, so the settings of the operator account cannot redirect it.

.PARAMETER ServiceName
    Windows service to stop and start.

.PARAMETER NoServiceControl
    The operator has already stopped every instance of the application (for example IIS) and starts it again.

.EXAMPLE
    .\Update-FaranoInstallation.ps1 -Product Customer -PackageDirectory D:\release\farano -InstallDirectory 'C:\Program Files\Farano' -ServiceName 'Farano Customer' -DatabaseServer 'SQL01' -DatabaseName 'Farano' -BackupTo 'D:\Backup\farano-before-upgrade.bak'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Customer', 'Vendor')][string]$Product,
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$InstallDirectory,
    [Parameter(Mandatory)][string]$DatabaseServer,
    [Parameter(Mandatory)][string]$DatabaseName,
    [string]$ServiceName = '',
    [switch]$NoServiceControl,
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

if ([bool]$ServiceName -eq [bool]$NoServiceControl) {
    throw 'Give exactly one of -ServiceName, or -NoServiceControl after stopping every instance of the application.'
}
$null = Get-Command $DotnetPath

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
$service = $null
$wasRunning = $false
if ($ServiceName) {
    $service = Get-Service -Name $ServiceName
    $wasRunning = $service.Status -ne 'Stopped'
}

function Start-IfItWasRunning {
    if ($wasRunning) { Start-Service -Name $ServiceName }
    elseif ($ServiceName) { Write-Host "Service '$ServiceName' was not running and is left stopped." }
}

$arguments = @($settings.EntryPoint, $settings.Command, "--expect-server=$DatabaseServer", "--expect-database=$DatabaseName")
if ($BackupTo) { $arguments += "--backup-to=$BackupTo" }
if ($BackupConfirmed) { $arguments += '--backup-confirmed' }
if ($InitializeEmpty -and $Product -eq 'Vendor') { $arguments += '--initialize-empty' }

$code = 1
$started = $false
try {
    Copy-Item -LiteralPath $package -Destination $staged -Recurse
    foreach ($name in $keptConfiguration) {
        $existing = Join-Path $install $name
        if (Test-Path -LiteralPath $existing) { Copy-Item -LiteralPath $existing -Destination (Join-Path $staged $name) -Force }
    }
    $oldWeb = Join-Path $install 'web.config'
    $newWeb = Join-Path $staged 'web.config'
    if ((Test-Path -LiteralPath $oldWeb) -and (Test-Path -LiteralPath $newWeb) -and
        (Get-FileHash -LiteralPath $oldWeb).Hash -ne (Get-FileHash -LiteralPath $newWeb).Hash) {
        Write-Warning 'web.config differs from the package. The package file is installed; re-apply your changes from the previous folder.'
    }

    if ($wasRunning) {
        Write-Host "Stopping service '$ServiceName'."
        Stop-Service -Name $ServiceName
        $service.WaitForStatus('Stopped', [TimeSpan]::FromMinutes(2))
    }

    Write-Host "Upgrading the database with the new $Product package."
    Push-Location -LiteralPath $staged
    try {
        $started = $true
        & $DotnetPath @arguments | Out-Host
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }
}
finally {
    # Nothing ran against the database: leave no staging folder and put the old version back.
    if (-not $started) {
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Recurse -Force }
        # A failing restart (for example a service still stopping) must not hide the original error.
        try { Start-IfItWasRunning }
        catch { Write-Warning "Service '$ServiceName' could not be started again: $($_.Exception.Message)" }
    }
}

if ($code -ne 0) {
    Remove-Item -LiteralPath $staged -Recurse -Force
    if ($settings.Unchanged -contains $code) {
        Start-IfItWasRunning
        Write-Host "Upgrade stopped (exit code $code) before any change. The previous version stays active."
    }
    else {
        Write-Host "Upgrade FAILED (exit code $code); whether the database changed is not guaranteed. The new version was NOT activated and the service was left stopped."
        Write-Host 'Read the output above, then restore the backup or fix the cause and run this script again.'
    }
    exit $code
}

$previous = $null
try {
    if (Test-Path -LiteralPath $install) {
        $target = '{0}.previous-{1:yyyyMMddHHmmss}' -f $install, (Get-Date)
        Move-Item -LiteralPath $install -Destination $target
        $previous = $target
    }
    Move-Item -LiteralPath $staged -Destination $install
}
catch {
    if ($previous -and -not (Test-Path -LiteralPath $install)) { Move-Item -LiteralPath $previous -Destination $install }
    Write-Host "The database was upgraded but the folders could not be swapped. Do NOT start the old version."
    Write-Host "Close whatever holds files in $install, then move $staged into its place (or run again after removing $staged)."
    throw
}
Start-IfItWasRunning

Write-Host "The new version is installed in $install."
if ($previous) {
    Write-Host "The previous version is kept in $previous."
    # Files an earlier version created inside wwwroot (for example uploads through the admin file
    # manager) are never deleted: they stay in the previous folder. Say so instead of losing them silently.
    $oldWeb = Join-Path $previous 'wwwroot'
    $newWeb = Join-Path $install 'wwwroot'
    if (Test-Path -LiteralPath $oldWeb) {
        $notInPackage = @(Get-ChildItem -LiteralPath $oldWeb -Recurse -File | ForEach-Object {
            $relative = $_.FullName.Substring($oldWeb.Length).TrimStart('\', '/')
            if (-not (Test-Path -LiteralPath (Join-Path $newWeb $relative))) { $relative }
        })
        if ($notInPackage.Count -gt 0) {
            Write-Warning ("$($notInPackage.Count) file(s) of the previous installation are not part of the new package and remain in $previous (for example: $($notInPackage[0])). If they are runtime data (uploads, generated files), move them into $newWeb before the application needs them.")
        }
    }
}
exit 0
