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
$lockPath = "$install.update-lock"
$manifestPath = "$install.package-manifest.json"

# A path below a root that always uses the native separator.
function Get-NativePath([string]$Root, [string]$Relative) {
    Join-Path $Root ($Relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
}

# Relative path with forward slashes, so a manifest written on one platform is readable on the other.
function Get-RelativePath([string]$Root, [string]$Path) {
    $rootTrimmed = $Root.TrimEnd('\', '/')
    $Path.Substring($rootTrimmed.Length).TrimStart('\', '/').Replace('\', '/')
}

# sha256 of every file below a folder, keyed by relative path. Used to know exactly what a package
# shipped, so operator data can be told apart from package files on the next update.
function Get-FileHashTable([string]$Root) {
    $table = @{}
    if (Test-Path -LiteralPath $Root) {
        foreach ($file in @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force)) {
            $table[(Get-RelativePath $Root $file.FullName)] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    return $table
}

# What the installed version shipped. Missing or unreadable means "unknown": then every file the new
# package does not ship counts as operator data and is carried over, so nothing is lost.
function Read-InstalledPackageManifest {
    $table = @{}
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        Write-Host "No package manifest of the installed version is known ($manifestPath); every file the new package does not ship counts as your data and is carried over."
        return $table
    }
    try {
        $document = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        foreach ($entry in @($document.files.PSObject.Properties)) { $table[$entry.Name] = [string]$entry.Value }
    }
    catch {
        Write-Warning "The package manifest of the installed version could not be read ($manifestPath). Every file the new package does not ship is carried over."
        $table = @{}
    }
    return $table
}

function Write-InstalledPackageManifest([hashtable]$PackageFiles) {
    $files = [ordered]@{}
    foreach ($name in ($PackageFiles.Keys | Sort-Object)) { $files[$name] = $PackageFiles[$name] }
    [ordered]@{
        schemaVersion = 1
        product       = $Product
        installedAt   = (Get-Date).ToUniversalTime().ToString('o')
        files         = $files
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
}

# Files and empty folders the operator created inside the installation (uploads, generated files) are
# carried into the staged package. A package file always wins and is never overwritten with operator
# content; a package file the operator changed is reported. A file the old package shipped and the new
# one retired is not brought back: the package decides its own files.
function Import-OperatorData([string]$FromRoot, [string]$ToRoot, [hashtable]$PreviousPackage) {
    $carried = [Collections.Generic.List[string]]::new()
    $changed = [Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $FromRoot)) {
        return @{ Carried = $carried; Changed = $changed }
    }

    $links = @(Get-ChildItem -LiteralPath $FromRoot -Recurse -Force -Attributes ReparsePoint)
    if ($links.Count -gt 0) {
        Write-Warning "Links inside wwwroot are not carried over; recreate them after the update: $(($links | ForEach-Object { Get-RelativePath $FromRoot $_.FullName }) -join ', ')"
    }

    foreach ($folder in @(Get-ChildItem -LiteralPath $FromRoot -Recurse -Directory -Force | Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })) {
        $target = Get-NativePath $ToRoot (Get-RelativePath $FromRoot $folder.FullName)
        if (-not (Test-Path -LiteralPath $target)) { $null = New-Item -ItemType Directory -Path $target -Force }
    }

    foreach ($file in @(Get-ChildItem -LiteralPath $FromRoot -Recurse -File -Force | Where-Object { -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) })) {
        $relative = Get-RelativePath $FromRoot $file.FullName
        $target = Get-NativePath $ToRoot $relative
        if (Test-Path -LiteralPath $target -PathType Leaf) {
            # The new package ships this path; it stays the package version.
            if ($PreviousPackage.ContainsKey($relative)) {
                $current = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
                if ($current -ne $PreviousPackage[$relative]) { $changed.Add($relative) }
            }
            continue
        }

        if ($PreviousPackage.ContainsKey($relative) -and
            (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -eq $PreviousPackage[$relative]) {
            # An untouched file of the previous package that this package no longer ships. A changed one is kept.
            continue
        }

        $parent = Split-Path -Parent $target
        if ($parent -and -not (Test-Path -LiteralPath $parent)) { $null = New-Item -ItemType Directory -Path $parent -Force }
        Copy-Item -LiteralPath $file.FullName -Destination $target
        $carried.Add($relative)
    }

    return @{ Carried = $carried; Changed = $changed }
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

# Exactly one update may own an installation: the lock is taken before anything is copied, stopped or
# changed, and it is held until the database upgrade and the activation are over. A lock that belongs
# to another run is never removed.
$lockStream = $null
$lockOwned = $false
try {
    $lockStream = [IO.File]::Open($lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $lockOwned = $true
    $identity = [Text.Encoding]::UTF8.GetBytes("pid=$PID product=$Product started=$((Get-Date).ToUniversalTime().ToString('o'))`n")
    $lockStream.Write($identity, 0, $identity.Length)
    $lockStream.Flush()
}
catch [IO.IOException] {
    throw "Another update already owns this installation (lock file: $lockPath). Wait for it to finish; delete that file only when no update is running. Nothing was staged, stopped or changed."
}
catch [UnauthorizedAccessException] {
    throw "The lock file could not be created ($lockPath). Run the script with an account that may write next to the installation. Nothing was staged, stopped or changed."
}

$code = 1
$launchError = $null
$databaseTouched = $false
$activated = $false
$stagedCreated = $false
$serviceStopped = $false
$previous = $null
$carried = @()
$changedPackageFiles = @()
$failure = $null
$finalExit = $null

# The lock stays held from here until the database upgrade AND the activation are finished.
try {
    try {
        if (Test-Path -LiteralPath $staged) {
            throw "A staging folder of an earlier run exists. Check it and remove it first: $staged"
        }

        Copy-Item -LiteralPath $package -Destination $staged -Recurse
        $stagedCreated = $true
        # Hashes of the new wwwroot exactly as it was published, before any operator file is added. The keys
        # are relative to wwwroot, like the operator files they are compared with.
        $newPackage = Get-FileHashTable (Join-Path $staged 'wwwroot')
        $previousPackage = Read-InstalledPackageManifest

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
            $serviceStopped = $true
        }

        # After the stop, so no upload arrives later; before the database changes, so a failure restarts the old version.
        $operatorData = Import-OperatorData -FromRoot (Join-Path $install 'wwwroot') -ToRoot (Join-Path $staged 'wwwroot') -PreviousPackage $previousPackage
        $carried = @($operatorData.Carried)
        $changedPackageFiles = @($operatorData.Changed)

        Write-Host "Upgrading the database with the new $Product package."
        Push-Location -LiteralPath $staged
        try {
            & $DotnetPath @arguments | Out-Host
            $code = $LASTEXITCODE
            $databaseTouched = $true
        }
        catch [System.Management.Automation.ApplicationFailedException] {
            # The runtime could not be launched, so the upgrade never reached the database.
            $launchError = $_.Exception.Message
            $code = 1
        }
        catch {
            # The command may have run in part: treat the database as possibly changed.
            Write-Warning "The upgrade command was interrupted: $($_.Exception.Message)"
            $databaseTouched = $true
            $code = 1
        }
        finally {
            Pop-Location
        }
    }
    catch {
        $failure = $_
    }

    if ($failure) {
        if ($serviceStopped) {
            if ($databaseTouched) {
                Write-Host 'The update failed after the upgrade command started: the service was left stopped on purpose. Do not start the old version; fix the cause and run this script again.'
            }
            else {
                Write-Host 'The update failed before the database was touched; the previous version is started again.'
                try { Start-IfItWasRunning } catch { Write-Warning "Service '$ServiceName' could not be started again: $($_.Exception.Message)" }
            }
        }
        throw $failure
    }
    elseif ($code -ne 0) {
        if ($launchError) {
            Write-Host "The upgrade command could not be started: $launchError"
            Write-Host 'Nothing was applied to the database; the previous version stays active.'
            try { Start-IfItWasRunning } catch { Write-Warning "Service '$ServiceName' could not be started again: $($_.Exception.Message)" }
            Write-Host 'Install a working .NET runtime (or give -DotnetPath) and run this script again.'
        }
        elseif ($settings.Unchanged -contains $code) {
            try { Start-IfItWasRunning } catch { Write-Warning "Service '$ServiceName' could not be started again: $($_.Exception.Message)" }
            Write-Host "Upgrade stopped (exit code $code) before any change. The previous version stays active."
        }
        else {
            Write-Host "Upgrade FAILED (exit code $code); whether the database changed is not guaranteed. The new version was NOT activated and the service is left stopped."
            Write-Host 'Read the output above, then restore the backup or fix the cause and run this script again with the same package.'
            if ($ServiceName) {
                Write-Host "After a successful retry start the service yourself: Start-Service -Name '$ServiceName'"
            }
            else {
                Write-Host 'After a successful retry start the service yourself (or your web server); this run does not control it.'
            }
        }
        $finalExit = $code
    }
    else {
        try {
            if (Test-Path -LiteralPath $install) {
                $target = '{0}.previous-{1:yyyyMMddHHmmss}' -f $install, (Get-Date)
                Move-Item -LiteralPath $install -Destination $target
                $previous = $target
            }
            Move-Item -LiteralPath $staged -Destination $install
            $activated = $true
        }
        catch {
            if ($previous -and -not (Test-Path -LiteralPath $install)) { Move-Item -LiteralPath $previous -Destination $install }
            # The new package stays in the staging folder on purpose: it is the version that must be activated.
            $stagedCreated = $false
            Write-Host 'The database was upgraded but the folders could not be swapped. Do NOT start the old version.'
            Write-Host "Close whatever holds files in $install, then move $staged into its place (or run again after removing $staged)."
            throw
        }

        # From the next update on, the package files of this version are known.
        try { Write-InstalledPackageManifest $newPackage }
        catch {
            # Without a manifest the next update carries more files, never fewer.
            Remove-Item -LiteralPath $manifestPath -Force -ErrorAction SilentlyContinue
            Write-Warning "The package manifest could not be written ($manifestPath): $($_.Exception.Message)"
        }

        try { Start-IfItWasRunning }
        catch {
            Write-Host "The new version is installed in $install, but the service could not be started: $($_.Exception.Message)"
            Write-Host "Start it yourself: Start-Service -Name '$ServiceName'"
            throw
        }

        Write-Host "The new version is installed in $install."
        if ($previous) { Write-Host "The previous version is kept in $previous (nothing of the old installation is deleted)." }
        if ($carried.Count -gt 0) {
            Write-Host "$($carried.Count) file(s) of your data were carried over into the new installation (for example: $($carried[0]))."
        }
        if ($changedPackageFiles.Count -gt 0) {
            Write-Warning "$($changedPackageFiles.Count) package file(s) were changed by the operator and are replaced by the new package: $($changedPackageFiles -join ', ')"
        }
    $finalExit = 0
    }
}
finally {
    # Only what this run created is removed: a staging folder or lock of another run is left alone.
    if (-not $activated -and $stagedCreated -and (Test-Path -LiteralPath $staged)) {
        Remove-Item -LiteralPath $staged -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($lockOwned) {
        if ($lockStream) { $lockStream.Dispose() }
        Remove-Item -LiteralPath $lockPath -Force -ErrorAction SilentlyContinue
    }
}

exit $finalExit
