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

    Connection strings are never parameters of this script and are never printed. Configure the application
    connection in appsettings.Production.json or environment variables. Give the schema login (Customer:
    ConnectionStrings__MigrationConnectionString, Vendor: FARANO_VENDOR_ConnectionStrings__VendorMigrationDb)
    only as an environment variable of the account that runs this script: never put it in the settings file,
    which the running service reads.

.PARAMETER BackupTo
    Path on the SQL Server where a copy-only backup is taken before the first change. It does not include
    the stored files folder (docs/FILE_STORAGE.md): copy that folder, with the service stopped, yourself.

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

# Correlation ID for this run only: printed on every failure path so the operator can hand it to support.
# A run that exits 0 prints nothing; the ID is never written to the manifest or the lock file.
$CorrelationId = [System.Guid]::NewGuid().ToString('N')

# Exit codes of the upgrade commands that guarantee the database was not changed.
$settings = @{
    Customer = @{ EntryPoint = 'Server.dll'; Command = '--upgrade'; Unchanged = @(3, 5, 6, 7, 8, 9) }
    Vendor   = @{ EntryPoint = 'Faranou.Vendor.Host.dll'; Command = 'upgrade-database'; Unchanged = @(2, 5, 6, 7, 9, 11) }
}[$Product]
$keptConfiguration = @('appsettings.Production.json')

function Get-FullPath([string]$Path) {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path).TrimEnd('\', '/')
}

if ([bool]$ServiceName -eq [bool]$NoServiceControl) {
    Write-Host "TrackingId: $CorrelationId"
    throw 'Give exactly one of -ServiceName, or -NoServiceControl after stopping every instance of the application.'
}
try {
    $null = Get-Command $DotnetPath -ErrorAction Stop
}
catch {
    Write-Host "TrackingId: $CorrelationId"
    throw
}

$package = Get-FullPath $PackageDirectory
$install = Get-FullPath $InstallDirectory
if (-not (Test-Path -LiteralPath (Join-Path $package $settings.EntryPoint) -PathType Leaf)) {
    Write-Host "TrackingId: $CorrelationId"
    throw "The package folder does not contain $($settings.EntryPoint): $package"
}
$separator = [IO.Path]::DirectorySeparatorChar
if (("$package$separator").StartsWith("$install$separator", [StringComparison]::OrdinalIgnoreCase) -or
    ("$install$separator").StartsWith("$package$separator", [StringComparison]::OrdinalIgnoreCase)) {
    Write-Host "TrackingId: $CorrelationId"
    throw 'The package folder and the installation folder must not contain each other.'
}
if ((Test-Path -LiteralPath $install) -and (Get-ChildItem -LiteralPath $install -Force | Select-Object -First 1) -and
    -not (Test-Path -LiteralPath (Join-Path $install $settings.EntryPoint))) {
    Write-Host "TrackingId: $CorrelationId"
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
        $document = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
        foreach ($entry in @($document.files.PSObject.Properties)) { $table[$entry.Name] = [string]$entry.Value }
    }
    catch {
        Write-Warning "The package manifest of the installed version could not be read ($manifestPath). Every file the new package does not ship is carried over."
        $table = @{}
    }
    return $table
}

# Strict JSON walk (ConvertFrom-Json keeps the last of two equal names, reads 1.0 as a number and, in
# PowerShell 7, accepts comments and trailing commas; Server.exe does none of that). Returns the raw top-level
# formatVersion token; $null when the text is not strict JSON or an object names a member twice (names are
# compared after decoding and without case, as the server's key ids are).
function Get-StrictFormatVersion([string] $Json) {
    $token = [regex]'\G[ \t\r\n]*(?:(?<s>"(?:[^"\\\x00-\x1f]|\\["\\/bfnrt]|\\u[0-9a-fA-F]{4})*")|(?<p>[{}\[\]:,])|(?<v>-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?|true|false|null))'
    $stack = New-Object System.Collections.Stack
    $state = 'value'
    $name = $null
    $version = ''
    $position = 0
    $length = $Json.TrimEnd([char[]]" `t`r`n").Length
    while ($position -lt $length) {
        $match = $token.Match($Json, $position)
        if (-not $match.Success) { return $null }
        $position += $match.Length
        $punct = $match.Groups['p'].Value
        $isString = $match.Groups['s'].Success
        $scalar = $isString -or $match.Groups['v'].Success
        if (($state -eq 'name' -or $state -eq 'nameOrClose') -and $isString) {
            $name = [regex]::Unescape($match.Groups['s'].Value.Substring(1, $match.Groups['s'].Length - 2))
            if (-not $stack.Peek().Names.Add($name)) { return $null }
            $state = 'colon'
        } elseif ($state -eq 'colon' -and $punct -ceq ':') {
            $state = 'value'
        } elseif (($state -eq 'value' -or $state -eq 'valueOrClose') -and ($punct -ceq '{' -or $punct -ceq '[')) {
            $stack.Push(@{ Object = ($punct -ceq '{'); Names = (New-Object System.Collections.Generic.HashSet[string] ([StringComparer]::OrdinalIgnoreCase)) })
            $state = if ($punct -ceq '{') { 'nameOrClose' } else { 'valueOrClose' }
        } elseif (($state -eq 'value' -or $state -eq 'valueOrClose') -and $scalar) {
            if ($stack.Count -eq 1 -and $name -ceq 'formatVersion') { $version = $match.Value.Trim() }
            $state = 'commaOrClose'
        } elseif ($state -eq 'commaOrClose' -and $punct -ceq ',' -and $stack.Count -gt 0) {
            $state = if ($stack.Peek().Object) { 'name' } else { 'value' }
        } elseif (($state -eq 'commaOrClose' -or $state -eq 'nameOrClose' -or $state -eq 'valueOrClose') -and $stack.Count -gt 0 -and
            (($punct -ceq '}' -and $stack.Peek().Object) -or ($punct -ceq ']' -and -not $stack.Peek().Object))) {
            $null = $stack.Pop()
            $state = 'commaOrClose'
        } else {
            return $null
        }
    }
    if ($state -ne 'commaOrClose' -or $stack.Count -ne 0) { return $null }
    return $version
}

# The packaged vendor-trust.json has to pass the SAME strict rules Server.exe applies at start
# (Server/Infrastructure/Licensing/VendorTrustFile.Parse; mirrored by scripts/lib/VendorTrustFile.ps1), so a file
# that would stop the installed service is refused before anything is copied, stopped or replaced. A package
# without the file is allowed (the installed one is kept). Windows PowerShell 5.1 and PowerShell 7.
function Assert-VendorTrustFileValid([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return }
    $refused = "The package vendor-trust.json was refused: "
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -gt 65536) { throw ($refused + 'it is too large. Nothing was changed.') }
    $text = [IO.File]::ReadAllText($file.FullName)
    if ($text -match '(?i)PRIVATE') { throw ($refused + 'it must contain public keys only. Nothing was changed.') }
    $json = $text.TrimStart([char]0xFEFF)
    if ($json.TrimStart() -notlike '{*') { throw ($refused + 'unknown format. Nothing was changed.') }
    $versionToken = Get-StrictFormatVersion $json
    if ($null -eq $versionToken) { throw ($refused + 'it is not strict JSON or uses a name twice. Nothing was changed.') }
    try { $trust = ConvertFrom-Json -InputObject $json -ErrorAction Stop }
    catch { throw ($refused + 'it is not valid JSON. Nothing was changed.') }

    $purposes = 'licenseKeys', 'provisioningKeys', 'revocationKeys'
    foreach ($property in $trust.PSObject.Properties) {
        if ($property.Name -cne 'formatVersion' -and $purposes -cnotcontains $property.Name) {
            throw ($refused + 'unknown format. Nothing was changed.')
        }
    }
    $version = $trust.PSObject.Properties['formatVersion']
    if (-not $version -or -not ($version.Value -is [int] -or $version.Value -is [long]) -or $version.Value -ne 1 -or
        $versionToken -cne '1') {
        throw ($refused + 'unknown format. Nothing was changed.')
    }
    foreach ($purpose in $purposes) {
        $keys = $trust.PSObject.Properties[$purpose]
        if (-not $keys -or $null -eq $keys.Value -or $keys.Value -isnot [System.Management.Automation.PSCustomObject] -or
            @($keys.Value.PSObject.Properties).Count -eq 0) {
            throw ($refused + 'a key purpose is missing. Nothing was changed.')
        }
        foreach ($key in $keys.Value.PSObject.Properties) {
            if ($key.Name -cnotmatch '^[A-Za-z0-9_-]{1,128}$' -or $key.Value -isnot [string] -or
                -not (Test-P256PublicKey ([string]$key.Value))) {
                throw ($refused + "the $purpose entry '$($key.Name)' is not an ECDSA P-256 public key. Nothing was changed.")
            }
        }
    }
}

# The base64 SubjectPublicKeyInfo of an ECDSA P-256 public key (uncompressed point, 91 bytes).
function Test-P256PublicKey([string] $Base64) {
    $compact = $Base64 -replace '[ \t\r\n]', ''
    if ($compact -cnotmatch '^[A-Za-z0-9+/]+={0,2}$' -or ($compact.Length % 4) -ne 0) { return $false }
    try { $bytes = [Convert]::FromBase64String($compact) } catch { return $false }
    if ($bytes.Length -ne 91) { return $false }
    $head = [BitConverter]::ToString($bytes, 0, 27).Replace('-', '').ToLowerInvariant()
    if ($head -cne '3059301306072a8648ce3d020106082a8648ce3d03010703420004') { return $false }
    # Where the runtime knows the curve (.NET Framework 4.7+, PowerShell 7) the point is imported as well, so an
    # off-curve point is refused exactly as the server's import refuses it; byte arrays only (no Span binding).
    $curve = $null
    try { $curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256 } catch { $curve = $null }
    if ($null -eq $curve) { return $false }
    $point = New-Object System.Security.Cryptography.ECPoint
    $point.X = [byte[]]$bytes[27..58]
    $point.Y = [byte[]]$bytes[59..90]
    $parameters = New-Object System.Security.Cryptography.ECParameters
    $parameters.Curve = $curve
    $parameters.Q = $point
    # Any failure to import (off-curve point, unsupported curve, provider error) refuses the key.
    $ecdsa = $null
    try {
        $ecdsa = [System.Security.Cryptography.ECDsa]::Create()
        $ecdsa.ImportParameters($parameters)
        return ($ecdsa.KeySize -eq 256)
    }
    catch { return $false }
    finally { if ($ecdsa) { $ecdsa.Dispose() } }
}

# An upgrade must never lose a packaged trust anchor: every key the installed vendor-trust.json names has to be
# in the new one with the same value. A package without the file keeps the installed one.
function Assert-VendorTrustPreserved([string] $InstalledPath, [string] $PackagedPath) {
    if (-not (Test-Path -LiteralPath $InstalledPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $PackagedPath -PathType Leaf)) { return }
    $installed = Get-Content -LiteralPath $InstalledPath -Raw | ConvertFrom-Json
    $packaged = Get-Content -LiteralPath $PackagedPath -Raw | ConvertFrom-Json
    foreach ($purpose in 'licenseKeys', 'provisioningKeys', 'revocationKeys') {
        $old = $installed.PSObject.Properties[$purpose]
        if (-not $old) { continue }
        $new = $packaged.PSObject.Properties[$purpose]
        foreach ($key in $old.Value.PSObject.Properties) {
            $replacement = if ($new) { $new.Value.PSObject.Properties[$key.Name] } else { $null }
            if (-not $replacement -or [string]$replacement.Value -cne [string]$key.Value) {
                throw "The package vendor-trust.json lacks or changes the installed $purpose entry '$($key.Name)'. Publish it with every previously packaged key; nothing was changed."
            }
        }
    }
}

function Test-IsWindows { $PSVersionTable.PSEdition -ne 'Core' -or $IsWindows }

# Access rules (including disabled inheritance) of a path of the old installation, applied to its new copy.
# A folder swap would otherwise leave only what the parent folder grants, for example on the settings file.
function Copy-AccessRules([string]$From, [string]$To) {
    if (-not (Test-IsWindows) -or -not (Test-Path -LiteralPath $From) -or -not (Test-Path -LiteralPath $To)) { return }
    $source = Get-Acl -LiteralPath $From
    if (-not $source.AreAccessRulesProtected -and
        @($source.GetAccessRules($true, $false, [Security.Principal.SecurityIdentifier])).Count -eq 0) { return }
    $target = Get-Acl -LiteralPath $To
    $sections = [Security.AccessControl.AccessControlSections]::Access
    $target.SetSecurityDescriptorSddlForm($source.GetSecurityDescriptorSddlForm($sections), $sections)
    Set-Acl -LiteralPath $To -AclObject $target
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

    # Walked by hand: links are never entered (Windows PowerShell would follow them). Other reparse points,
    # for example deduplicated files, are ordinary data.
    $folders = [Collections.Generic.List[object]]::new()
    $files = [Collections.Generic.List[object]]::new()
    $links = [Collections.Generic.List[string]]::new()
    $queue = [Collections.Generic.Queue[string]]::new()
    $queue.Enqueue($FromRoot)
    while ($queue.Count -gt 0) {
        foreach ($item in @(Get-ChildItem -LiteralPath $queue.Dequeue() -Force)) {
            if ($item.LinkType -eq 'SymbolicLink' -or $item.LinkType -eq 'Junction') {
                $links.Add((Get-RelativePath $FromRoot $item.FullName))
            }
            elseif ($item.PSIsContainer) {
                $folders.Add($item)
                $queue.Enqueue($item.FullName)
            }
            else { $files.Add($item) }
        }
    }
    if ($links.Count -gt 0) {
        Write-Warning "Links inside wwwroot are not carried over; recreate them after the update: $($links -join ', ')"
    }

    foreach ($folder in $folders) {
        $target = Get-NativePath $ToRoot (Get-RelativePath $FromRoot $folder.FullName)
        if (-not (Test-Path -LiteralPath $target)) { $null = New-Item -ItemType Directory -Path $target -Force }
    }

    foreach ($file in $files) {
        $relative = Get-RelativePath $FromRoot $file.FullName
        $target = Get-NativePath $ToRoot $relative
        if (Test-Path -LiteralPath $target -PathType Container) {
            # The package has a folder here; copying would write into it.
            $changed.Add($relative)
            continue
        }
        if (Test-Path -LiteralPath $target) {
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
$parent = Split-Path -Parent $install
try {
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        $null = New-Item -ItemType Directory -Path $parent -Force -ErrorAction Stop
    }
}
catch {
    Write-Host "TrackingId: $CorrelationId"
    throw
}
try {
    $lockStream = [IO.File]::Open($lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $lockOwned = $true
    $identity = [Text.Encoding]::UTF8.GetBytes("pid=$PID product=$Product started=$((Get-Date).ToUniversalTime().ToString('o'))`n")
    $lockStream.Write($identity, 0, $identity.Length)
    $lockStream.Flush()
}
catch [IO.IOException] {
    Write-Host "TrackingId: $CorrelationId"
    if ($lockOwned) {
        $lockStream.Dispose()
        Remove-Item -LiteralPath $lockPath -Force -ErrorAction SilentlyContinue
        throw
    }
    if (-not (Test-Path -LiteralPath $lockPath)) { throw }
    throw "Another update already owns this installation (lock file: $lockPath). Wait for it to finish; delete that file only when no update is running. Nothing was staged, stopped or changed."
}
catch [UnauthorizedAccessException] {
    Write-Host "TrackingId: $CorrelationId"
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
        # Read under the lock: another run must not have stopped the service after it was looked at.
        if ($ServiceName) {
            $service = Get-Service -Name $ServiceName
            $wasRunning = $service.Status -ne 'Stopped'
        }

        # Before anything is copied or stopped.
        $installedTrust = Join-Path $install 'vendor-trust.json'
        Assert-VendorTrustFileValid (Join-Path $package 'vendor-trust.json')
        Assert-VendorTrustPreserved $installedTrust (Join-Path $package 'vendor-trust.json')

        # Set first: a copy that fails half way is this run's folder too.
        $stagedCreated = $true
        Copy-Item -LiteralPath $package -Destination $staged -Recurse
        Copy-AccessRules $install $staged
        # Hashes of the new wwwroot exactly as it was published, before any operator file is added. The keys
        # are relative to wwwroot, like the operator files they are compared with.
        $newPackage = Get-FileHashTable (Join-Path $staged 'wwwroot')
        $previousPackage = Read-InstalledPackageManifest

        foreach ($name in $keptConfiguration) {
            $existing = Join-Path $install $name
            if (Test-Path -LiteralPath $existing) {
                Copy-Item -LiteralPath $existing -Destination (Join-Path $staged $name) -Force
                Copy-AccessRules $existing (Join-Path $staged $name)
            }
        }

        $stagedTrust = Join-Path $staged 'vendor-trust.json'
        if ((Test-Path -LiteralPath $installedTrust -PathType Leaf) -and -not (Test-Path -LiteralPath $stagedTrust)) {
            Copy-Item -LiteralPath $installedTrust -Destination $stagedTrust
            Copy-AccessRules $installedTrust $stagedTrust
        }

        $oldWeb = Join-Path $install 'web.config'
        $newWeb = Join-Path $staged 'web.config'
        if ((Test-Path -LiteralPath $oldWeb) -and (Test-Path -LiteralPath $newWeb) -and
            (Get-FileHash -LiteralPath $oldWeb).Hash -ne (Get-FileHash -LiteralPath $newWeb).Hash) {
            Write-Warning 'web.config differs from the package. The package file is installed; re-apply your changes from the previous folder.'
        }

        if ($wasRunning) {
            Write-Host "Stopping service '$ServiceName'."
            # Set first: a stop that times out must still lead to a restart attempt.
            $serviceStopped = $true
            Stop-Service -Name $ServiceName
            $service.WaitForStatus('Stopped', [TimeSpan]::FromMinutes(2))
        }

        # After the stop, so no upload arrives later; before the database changes, so a failure restarts the old version.
        $operatorData = Import-OperatorData -FromRoot (Join-Path $install 'wwwroot') -ToRoot (Join-Path $staged 'wwwroot') -PreviousPackage $previousPackage
        $carried = @($operatorData.Carried)
        $changedPackageFiles = @($operatorData.Changed)
        # Folders with their own rules, for example a writable upload folder.
        $oldRoot = Join-Path $install 'wwwroot'
        if ((Test-IsWindows) -and (Test-Path -LiteralPath $oldRoot)) {
            foreach ($folder in @(Get-Item -LiteralPath $oldRoot) + @(Get-ChildItem -LiteralPath $oldRoot -Recurse -Directory -Force)) {
                Copy-AccessRules $folder.FullName (Join-Path $staged ('wwwroot' + $folder.FullName.Substring($oldRoot.Length)))
            }
        }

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
        Write-Host "TrackingId: $CorrelationId"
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
        Write-Host "TrackingId: $CorrelationId"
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
            # The new package stays in the staging folder on purpose: it is the version that must be activated.
            $stagedCreated = $false
            Write-Host 'The database was upgraded but the folders could not be swapped. Do NOT start the old version.'
            if ($previous -and -not (Test-Path -LiteralPath $install)) {
                try { Move-Item -LiteralPath $previous -Destination $install; $previous = $null }
                catch { Write-Warning "The old folder could not be moved back. Your installation and data are in $previous." }
            }
            Write-Host "Close whatever holds files, move $install aside if it exists, copy its wwwroot data into $staged if missing, then move $staged to $install."
            Write-Host "TrackingId: $CorrelationId"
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
            Write-Host "TrackingId: $CorrelationId"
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
