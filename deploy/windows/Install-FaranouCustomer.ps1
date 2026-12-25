[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [ValidateScript({ Test-Path -LiteralPath $_ -PathType Container })]
    [string] $PackagePath,

    [string] $InstallPath = "$env:ProgramFiles\Faranou\Customer",
    [string] $DataPath = "$env:ProgramData\Faranou\Customer",
    [string] $ServiceName = 'FaranouCustomer',
    [string] $DisplayName = 'Faranou Customer Service',
    [string] $InstallationId,
    [string] $StartupDiagnosticsPath,
    # How long the browser first-activation page stays open after a fresh install.
    [ValidateRange(1, 90)]
    [int] $FirstActivationDays = 14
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

function Ensure-FaranouEventSource {
    $source = 'FaranouCustomerServer'
    $requiredLog = 'Application'
    try {
        if ([System.Diagnostics.EventLog]::SourceExists($source)) {
            $existingLog = [System.Diagnostics.EventLog]::LogNameFromSourceName($source, '.')
            if ($existingLog -cne $requiredLog) {
                Write-Warning "Event source '$source' is already registered to '$existingLog', not '$requiredLog'. It was left untouched; the service will use its protected file fallback."
                return $false
            }
            return $true
        }
        [System.Diagnostics.EventLog]::CreateEventSource($source, $requiredLog)
        $registeredLog = [System.Diagnostics.EventLog]::LogNameFromSourceName($source, '.')
        if ($registeredLog -cne $requiredLog) {
            Write-Warning "Event source '$source' resolved to '$registeredLog' after registration; it was not moved or removed."
            return $false
        }
        return $true
    }
    catch {
        # A concurrent installer may have registered it. Re-read; never delete or reassign a source.
        try {
            if ([System.Diagnostics.EventLog]::SourceExists($source)) {
                $existingLog = [System.Diagnostics.EventLog]::LogNameFromSourceName($source, '.')
                if ($existingLog -ceq $requiredLog) { return $true }
                Write-Warning "Event source '$source' is registered to '$existingLog'; it was left untouched. The service will use its protected file fallback."
                return $false
            }
        } catch {}
        Write-Warning "Could not prepare Event Log source '$source'. The service will use its protected file fallback. Details: $($_.Exception.Message)"
        return $false
    }
}

# A missing section or value is a normal configuration; StrictMode would throw on direct property access.
function Get-InstallationIdValue($Configuration) {
    if ($null -eq $Configuration) { throw 'The configuration file is empty.' }
    $section = $Configuration.PSObject.Properties['Provisioning']
    if (-not $section -or $null -eq $section.Value) { return '' }
    $property = $section.Value.PSObject.Properties['InstallationId']
    if (-not $property) { return '' }
    return [string]$property.Value
}

function Get-Section($Parent, [string] $Name) {
    if (-not $Parent.PSObject.Properties[$Name] -or $null -eq $Parent.$Name) {
        $Parent | Add-Member -NotePropertyName $Name -NotePropertyValue ([pscustomobject]@{}) -Force
    }
    return $Parent.$Name
}

function Set-Missing($Section, [string] $Name, $Value) {
    if (-not $Section.PSObject.Properties[$Name]) {
        $Section | Add-Member -NotePropertyName $Name -NotePropertyValue $Value
    }
}

# Adds or replaces an absent or blank text value; an operator's value is never overwritten.
function Set-Blank($Section, [string] $Name, [string] $Value) {
    $property = $Section.PSObject.Properties[$Name]
    if ($property -and -not [string]::IsNullOrWhiteSpace([string]$property.Value)) { return $false }
    $Section | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
    return $true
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

# The identity a first activation stored in the data directory. Only files that do not exist count as absent.
function Get-BoundInstallationId([string] $Directory) {
    $primary = [IO.Path]::Combine($Directory, 'installation-binding.json')
    $present = $false
    foreach ($candidate in $primary, "$primary.bak") {
        try {
            $text = [IO.File]::ReadAllText($candidate)
        } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            continue
        } catch {
            $present = $true
            continue
        }
        $present = $true
        try {
            $binding = $text | ConvertFrom-Json
            $version = $binding.PSObject.Properties['formatVersion']
            $identity = $binding.PSObject.Properties['installationId']
            if ($version -and $version.Value -eq 1 -and $identity -and
                -not [string]::IsNullOrWhiteSpace([string]$identity.Value)) {
                return [string]$identity.Value
            }
        } catch {}
    }
    if ($present) {
        throw "The installation binding file exists but cannot be read: $primary. Restore it from a backup of the data directory; nothing was changed."
    }
    return ''
}

# A trailing separator would break every "beneath this directory" comparison, so it is removed; a drive root
# keeps its own.
function Get-NormalizedFullPath([string] $Path) {
    $full = [IO.Path]::GetFullPath($Path)
    if ($full.Length -gt [IO.Path]::GetPathRoot($full).Length) {
        $full = $full.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
        # A space or dot before that separator survives the first pass, but Windows drops it when icacls opens the path.
        $full = [IO.Path]::GetFullPath($full.TrimEnd(' ', '.'))
    }
    return $full
}

# True when Path is Directory itself or anything beneath it. Both are normalized full paths.
function Test-PathWithin([string] $Path, [string] $Directory) {
    $prefix = $Directory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    return ($Path.TrimEnd('\', '/') -ieq $Directory.TrimEnd('\', '/')) -or
        $Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
}

# The installer takes ownership of the whole data tree and resets its permissions (icacls /T), so a directory
# that holds more than this application's data is refused.
function Assert-SafeDataDirectory([string] $DataDirectory, [string] $InstallDirectory) {
    $refused = "DataPath '$DataDirectory' was refused: "
    $advice = ' Use a folder dedicated to Faranou such as C:\ProgramData\Faranou\Customer. Nothing was changed.'
    if ($DataDirectory -match '^[\\/]{2}[?.][\\/]') { throw ($refused + 'device paths are not supported.' + $advice) }
    if ($DataDirectory.TrimEnd('\', '/') -ieq ([string][IO.Path]::GetPathRoot($DataDirectory)).TrimEnd('\', '/')) {
        throw ($refused + 'it is the root of a drive or network share.' + $advice)
    }
    if (Test-PathWithin $InstallDirectory $DataDirectory) {
        throw ($refused + 'the application directory is inside it.' + $advice)
    }
    $usersRoots = @()
    if ($env:PUBLIC) {
        # PUBLIC moved directly under a drive root does not make every folder of that drive a profile.
        $publicParent = [IO.Path]::GetDirectoryName((Get-NormalizedFullPath $env:PUBLIC))
        if ($publicParent -and $publicParent -ine [IO.Path]::GetPathRoot($publicParent)) { $usersRoots += $publicParent }
    }
    if ($env:SystemDrive) { $usersRoots += Get-NormalizedFullPath ($env:SystemDrive + [IO.Path]::DirectorySeparatorChar + 'Users') }
    $shared = @($env:SystemRoot, $env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramW6432, $env:ProgramData,
        $env:PUBLIC, $env:USERPROFILE) + $usersRoots
    foreach ($directory in $shared) {
        if ([string]::IsNullOrWhiteSpace($directory)) { continue }
        # The directory itself or one of its ancestors; a dedicated folder below it is allowed.
        if (Test-PathWithin (Get-NormalizedFullPath $directory) $DataDirectory) {
            throw ($refused + "it is, or contains, the shared system folder '$directory'." + $advice)
        }
    }
    foreach ($usersRoot in $usersRoots) {
        if ([IO.Path]::GetDirectoryName($DataDirectory) -ieq $usersRoot) {
            throw ($refused + 'it is a user profile folder.' + $advice)
        }
    }
    if ($env:SystemRoot -and (Test-PathWithin $DataDirectory (Get-NormalizedFullPath $env:SystemRoot))) {
        throw ($refused + 'it is inside the Windows directory.' + $advice)
    }
}

# The service resolves a relative Licensing:DataDirectory against its own working directory, not the installer's:
# only a fully qualified one means the same directory to both, so anything else is refused before any change.
function Get-DataDirectoryValue($Configuration) {
    $section = if ($Configuration) { $Configuration.PSObject.Properties['Licensing'] }
    if (-not $section -or $null -eq $section.Value) { return '' }
    $property = $section.Value.PSObject.Properties['DataDirectory']
    if (-not $property) { return '' }
    $value = [string]$property.Value
    $qualified = if ([IO.Path]::DirectorySeparatorChar -eq '/') { $value.StartsWith('/') } else { $value -match '^(?:[A-Za-z]:[\\/]|\\\\)' }
    if (-not [string]::IsNullOrWhiteSpace($value) -and -not $qualified) {
        throw "Licensing:DataDirectory '$value' is not a fully qualified path. Set it to a full path such as C:\ProgramData\Faranou\Customer; nothing was changed."
    }
    return $value
}

Assert-Elevated
Assert-SafeServiceName $ServiceName
$resolvedPackage = (Resolve-Path -LiteralPath $PackagePath).Path
$entryPoint = Join-Path $resolvedPackage 'Server.exe'
if (-not (Test-Path -LiteralPath $entryPoint -PathType Leaf)) {
    throw "The package must contain the published Windows apphost Server.exe: $entryPoint"
}
$installFull = Get-NormalizedFullPath $InstallPath
$dataFull = Get-NormalizedFullPath $DataPath
$configPath = Join-Path $installFull 'appsettings.Production.json'
$requestedInstallationId = $InstallationId
# The same shape Vendor signs into the license (its installation code).
$installationIdPattern = '\A[A-Za-z0-9._-]{8,64}\z'
$packageConfigPath = Join-Path $resolvedPackage 'appsettings.Production.json'
if (-not (Test-Path -LiteralPath $configPath -PathType Leaf) -and
    (Test-Path -LiteralPath $packageConfigPath -PathType Leaf)) {
    try {
        $packageConfig = Get-Content -LiteralPath $packageConfigPath -Raw | ConvertFrom-Json
        $packageInstallationId = Get-InstallationIdValue $packageConfig
    } catch {
        throw "Package production configuration is invalid; refusing to install an unverified installation identity. Details: $($_.Exception.Message)"
    }
    if (-not [string]::IsNullOrWhiteSpace($packageInstallationId)) {
        if ($packageInstallationId -cnotmatch $installationIdPattern) {
            throw 'Package appsettings.Production.json has an invalid Provisioning.InstallationId.'
        }
        if (-not [string]::IsNullOrWhiteSpace($requestedInstallationId) -and
            $requestedInstallationId -cne $packageInstallationId) {
            throw 'The package InstallationId differs from the requested identity; refusing to install a mismatched license identity.'
        }
        $InstallationId = $packageInstallationId
    }
}
if (Test-Path -LiteralPath $configPath -PathType Leaf) {
    try {
        $existingConfig = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        $existingInstallationId = Get-InstallationIdValue $existingConfig
    } catch {
        throw "Existing production configuration is invalid; refusing to generate a replacement installation identity. Details: $($_.Exception.Message)"
    }
    # The installed service keeps its data where its configuration says (Licensing:DataDirectory). An update
    # follows that directory: it never points the service at a second one while the binding, logs and
    # diagnostics stay behind. Moving the data directory is a separate reviewed procedure.
    $configuredDataDirectory = Get-DataDirectoryValue $existingConfig
    if (-not [string]::IsNullOrWhiteSpace($configuredDataDirectory)) {
        $configuredDataFull = Get-NormalizedFullPath $configuredDataDirectory
        if ($PSBoundParameters.ContainsKey('DataPath') -and
            $configuredDataFull.TrimEnd('\', '/') -ine $dataFull.TrimEnd('\', '/')) {
            throw "The installed service keeps its data in '$configuredDataFull' (Licensing:DataDirectory) and the requested DataPath differs; pass that directory, or move the data with a separate reviewed procedure. Nothing was changed."
        }
        $dataFull = $configuredDataFull
    }
    # An installation without a configured ID takes its identity from its first activation file.
    # A blank installed ID takes the requested one; a set one is never rotated.
    if (-not [string]::IsNullOrWhiteSpace($existingInstallationId)) {
        if (-not [string]::IsNullOrWhiteSpace($requestedInstallationId) -and $requestedInstallationId -cne $existingInstallationId) {
            throw 'The requested InstallationId differs from the installed identity; identity rotation requires a separate reviewed procedure.'
        }
        $InstallationId = $existingInstallationId
    }
}
# No identity is ever invented here: a server without one adopts it from the first signed activation file.
if (-not [string]::IsNullOrWhiteSpace($InstallationId) -and $InstallationId -cnotmatch $installationIdPattern) {
    throw 'InstallationId must be the installation code shown in Vendor (8 to 64 characters: letters, digits, dot, underscore or hyphen).'
}
if (Test-PathWithin $dataFull $installFull) {
    throw 'DataPath must be separate from and outside the application directory. Nothing was changed.'
}
Assert-SafeDataDirectory $dataFull $installFull
$diagnosticsFull = if (-not [string]::IsNullOrWhiteSpace($StartupDiagnosticsPath)) {
    [IO.Path]::GetFullPath($StartupDiagnosticsPath)
} else {
    Join-Path $dataFull 'startup-diagnostics.log'
}
if (-not $diagnosticsFull.StartsWith($dataFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
    $diagnosticsFull -match '[\\/]$' -or $diagnosticsFull.Contains('"')) {
    throw 'Startup diagnostics must be a file beneath DataPath. Nothing was changed.'
}
$defaultDataPath = "$env:ProgramData\Faranou\Customer"
# An installation may hold the identity it adopted in installation-binding.json. It is read where the
# installed service will read it after this run, and it stays there: it is never rotated or copied into the
# configuration. The service resolves that directory as Licensing:DataDirectory, else ProgramData; an update
# of a configuration without Licensing:DataDirectory therefore reads the binding in DataPath (which the
# configuration rewrite below records), not in a directory the service will no longer use.
$identityFromBinding = $false
$configuredIdentity = ''
$bindingDirectory = $dataFull
# The directory the service read before this run when the update moves the data directory from the
# ProgramData default to DataPath: a binding found only there is carried over before the service restarts.
$previousBindingDirectory = ''
if (Test-Path -LiteralPath $configPath -PathType Leaf) {
    $configuredIdentity = $existingInstallationId
    if ([string]::IsNullOrWhiteSpace((Get-DataDirectoryValue $existingConfig)) -and
        $dataFull.TrimEnd('\', '/') -ine $defaultDataPath) {
        $previousBindingDirectory = $defaultDataPath
    }
} elseif (Test-Path -LiteralPath $packageConfigPath -PathType Leaf) {
    $packagedDirectory = Get-DataDirectoryValue $packageConfig
    if (-not [string]::IsNullOrWhiteSpace($packagedDirectory)) { $bindingDirectory = $packagedDirectory }
}
$bindingToCarry = ''
$boundInstallationId = Get-BoundInstallationId $bindingDirectory
if ($previousBindingDirectory) {
    $previousBoundInstallationId = Get-BoundInstallationId $previousBindingDirectory
    if ($previousBoundInstallationId) {
        if ($boundInstallationId -and $boundInstallationId -cne $previousBoundInstallationId) {
            throw "Both '$previousBindingDirectory' and '$bindingDirectory' hold an installation-binding.json with different identities; refusing to choose one. Nothing was changed."
        }
        if (-not $boundInstallationId) {
            $boundInstallationId = $previousBoundInstallationId
            $bindingToCarry = $previousBindingDirectory
        }
    }
}
if ([string]::IsNullOrWhiteSpace($configuredIdentity)) {
    if ($boundInstallationId) {
        if (-not [string]::IsNullOrWhiteSpace($InstallationId) -and $InstallationId -cne $boundInstallationId) {
            throw 'The requested InstallationId differs from the identity this server adopted (installation-binding.json); identity rotation requires a separate reviewed procedure.'
        }
        $identityFromBinding = $true
    }
}
Assert-VendorTrustFileValid (Join-Path $resolvedPackage 'vendor-trust.json')
Assert-VendorTrustPreserved (Join-Path $installFull 'vendor-trust.json') (Join-Path $resolvedPackage 'vendor-trust.json')
if ((Test-Path -LiteralPath $dataFull) -and
    ((Get-Item -LiteralPath $dataFull -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'DataPath must be a real folder, not a link.'
}
$serviceAccount = "NT SERVICE\$ServiceName"
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
# Capture the pre-upgrade state before Stop-Service changes the service status.
$originalServiceWasRunning = $service -and $service.Status -ne 'Stopped'
if ($originalServiceWasRunning) {
    if ($PSCmdlet.ShouldProcess($ServiceName, 'Stop existing service before updating')) {
        Stop-Service -Name $ServiceName -Force
        $service.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
    }
}

$installPathExisted = Test-Path -LiteralPath $installFull -PathType Container
$dataPathExisted = Test-Path -LiteralPath $dataFull -PathType Container
# The previous application directory is parked beside the install path for the duration of the update.
# A failure anywhere in this block therefore restores the exact previous install instead of leaving a
# half-copied mixture of old and new binaries behind. Customer data (DataPath) is never touched.
$installBackup = $null
$installCompleted = $false
if ($PSCmdlet.ShouldProcess($installFull, 'Install/update signed Faranou Customer package')) {
    try {
    New-Item -ItemType Directory -Path $dataFull -Force | Out-Null
    if ($bindingToCarry) {
        # From now on the service reads its data directory from DataPath: the adopted identity travels with
        # it before the configuration changes. The original files stay behind as a backup, so a rolled-back
        # update (previous configuration, ProgramData directory) still finds them.
        foreach ($bindingFile in 'installation-binding.json', 'installation-binding.json.bak') {
            $bindingSource = Join-Path $bindingToCarry $bindingFile
            if (Test-Path -LiteralPath $bindingSource -PathType Leaf) {
                Copy-Item -LiteralPath $bindingSource -Destination (Join-Path $dataFull $bindingFile) -ErrorAction Stop
            }
        }
        if ((Get-BoundInstallationId $dataFull) -cne $boundInstallationId) {
            throw "The installation binding could not be carried over from '$bindingToCarry' to '$dataFull'; nothing else was changed."
        }
    }
    if ($installPathExisted) {
        $installBackup = $installFull.TrimEnd([IO.Path]::DirectorySeparatorChar) + '.previous-' +
            [Guid]::NewGuid().ToString('N').Substring(0, 8)
        Move-Item -LiteralPath $installFull -Destination $installBackup -ErrorAction Stop
    }
    New-Item -ItemType Directory -Path $installFull -Force | Out-Null
    Copy-Item -Path (Join-Path $resolvedPackage '*') -Destination $installFull -Recurse -Force
    if (-not (Test-Path -LiteralPath (Join-Path $installFull 'Server.exe') -PathType Leaf)) {
        throw 'The copied package does not contain Server.exe; the previous installation is restored.'
    }

    # The persisted production configuration (its InstallationId and every deployment setting the
    # operator wrote) belongs to the customer installation, not to the package: carry it over so an
    # upgrade can never rotate the identity or drop production settings.
    if ($installBackup) {
        $previousConfig = Join-Path $installBackup 'appsettings.Production.json'
        if (Test-Path -LiteralPath $previousConfig -PathType Leaf) {
            Copy-Item -LiteralPath $previousConfig -Destination $configPath -Force
        }
        $previousTrust = Join-Path $installBackup 'vendor-trust.json'
        $newTrust = Join-Path $installFull 'vendor-trust.json'
        if ((Test-Path -LiteralPath $previousTrust -PathType Leaf) -and -not (Test-Path -LiteralPath $newTrust)) {
            Copy-Item -LiteralPath $previousTrust -Destination $newTrust
        }
    }

    # Keep the local activation transport client beside the service when installed from the
    # deployment source tree. It uses only the restricted Named Pipe; no browser/TCP credentials.
    $activationClientSource = Join-Path $PSScriptRoot 'Invoke-FaranouCustomerActivation.ps1'
    if (Test-Path -LiteralPath $activationClientSource -PathType Leaf) {
        Copy-Item -LiteralPath $activationClientSource -Destination (Join-Path $installFull 'Invoke-FaranouCustomerActivation.ps1') -Force
    }

    # ASP.NET Core loads appsettings.Production.json by default. Keep it beside the app and never
    # replace it on update, so a stable installation ID cannot silently change between installs.
    $configPath = Join-Path $installFull 'appsettings.Production.json'
    $carriedOver = $installBackup -and
        (Test-Path -LiteralPath (Join-Path $installBackup 'appsettings.Production.json') -PathType Leaf)
    if (-not $carriedOver) {
        # Fresh configuration: keep what the package ships and add only what is missing.
        $configuration = if (Test-Path -LiteralPath $configPath -PathType Leaf) {
            Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        } else {
            [pscustomobject]@{}
        }
        if (-not $identityFromBinding -and -not [string]::IsNullOrWhiteSpace($InstallationId)) {
            Set-Missing (Get-Section $configuration 'Provisioning') 'InstallationId' $InstallationId
        }
        $licensing = Get-Section $configuration 'Licensing'
        Set-Missing $licensing 'DataDirectory' $dataFull
        $firstActivation = Get-Section $licensing 'FirstActivation'
        Set-Missing $firstActivation 'Enabled' $true
        Set-Missing $firstActivation 'EnabledUntilUtc' ([DateTime]::UtcNow.AddDays($FirstActivationDays).ToString('o'))
        [IO.File]::WriteAllText($configPath, ($configuration | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
    } else {
        # Carried-over configuration: rewritten only when something the service needs is absent.
        $configuration = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
        $changed = $false
        if (-not $identityFromBinding -and -not [string]::IsNullOrWhiteSpace($InstallationId) -and
            [string]::IsNullOrWhiteSpace((Get-InstallationIdValue $configuration))) {
            $changed = Set-Blank (Get-Section $configuration 'Provisioning') 'InstallationId' $InstallationId
        }
        # The service may only write below DataPath; without this a custom DataPath would not be used.
        if ($dataFull.TrimEnd('\', '/') -ine $defaultDataPath) {
            if (Set-Blank (Get-Section $configuration 'Licensing') 'DataDirectory' $dataFull) { $changed = $true }
        }
        if ($changed) {
            [IO.File]::WriteAllText($configPath, ($configuration | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
        }
    }

    # Register/configure the service first: Windows materializes its Service SID only after this.
    $binaryPath = '"' + (Join-Path $installFull 'Server.exe') + '" --windows-service-name=' + $ServiceName
    $binaryPath += ' --startup-diagnostics-file="' + $diagnosticsFull + '"'
    if ($service) {
        $serviceCommandOutput = & sc.exe config $ServiceName 'binPath=' $binaryPath 'obj=' $serviceAccount 'start=' 'auto' 'DisplayName=' $DisplayName 2>&1
    } else {
        $serviceCommandOutput = & sc.exe create $ServiceName 'binPath=' $binaryPath 'obj=' $serviceAccount 'start=' 'auto' 'DisplayName=' $DisplayName 2>&1
    }
    if ($LASTEXITCODE -ne 0) { throw "Windows Service registration failed (sc.exe exit $LASTEXITCODE): $($serviceCommandOutput -join ' ')" }
    & sc.exe sidtype $ServiceName unrestricted | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not enable the service SID (sc.exe exit $LASTEXITCODE)." }
    $serviceSidOutput = & sc.exe showsid $ServiceName 2>&1
    $serviceSidMatch = [regex]::Match(($serviceSidOutput -join "`n"), '(?<![A-Za-z0-9-])S-1-5-80-(?:[0-9]+-){4}[0-9]+(?![0-9-])')
    if ($LASTEXITCODE -ne 0 -or -not $serviceSidMatch.Success) {
        throw 'Windows did not return a valid service SID; refusing to start a service without the expected identity.'
    }
    $serviceSid = [Security.Principal.SecurityIdentifier]::new($serviceSidMatch.Value)
    $sidTypeOutput = & sc.exe qsidtype $ServiceName 2>&1
    if ($LASTEXITCODE -ne 0 -or ($sidTypeOutput -join "`n") -notmatch '(?i)unrestricted') {
        throw 'The service SID type is not confirmed as unrestricted; refusing to continue.'
    }

    # Grant ACLs using the verified SID, avoiding account-name resolution (which fails with
    # ERROR_NONE_MAPPED on clean Windows runners). Preserve the minimum SYSTEM/Admin/service rights.
    # Explicit entries or an owner somebody set before must not survive: own the tree, reset it, then grant.
    # /L acts on a link itself and never on its target.
    & icacls.exe $dataFull /setowner "*S-1-5-32-544" /T /L /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set the data-directory owner (icacls exit $LASTEXITCODE)." }
    & icacls.exe $dataFull /reset /T /L /Q | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to reset the data-directory ACL (icacls exit $LASTEXITCODE)." }
    & icacls.exe $dataFull /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*$($serviceSid.Value):(OI)(CI)M" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set restricted data-directory ACL (icacls exit $LASTEXITCODE)." }
    & icacls.exe $installFull /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*$($serviceSid.Value):(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to set application-directory ACL (icacls exit $LASTEXITCODE)." }

    foreach ($aclPath in @($dataFull, $installFull)) {
        $acl = Get-Acl -LiteralPath $aclPath
        $sidRules = @($acl.Access | Where-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -eq $serviceSid.Value })
        if ($sidRules.Count -eq 0 -or $acl.AreAccessRulesProtected -ne $true) {
            throw "ACL verification failed for ${aclPath}: service SID ACE or protected inheritance is missing."
        }
    }
    function Assert-AclGrant([string] $Path, [string] $ExpectedSid, [Security.AccessControl.FileSystemRights] $Rights) {
        $matchingRules = @((Get-Acl -LiteralPath $Path).Access | Where-Object {
            $_.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and
            $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -eq $ExpectedSid -and
            ($_.FileSystemRights -band $Rights) -eq $Rights
        })
        if ($matchingRules.Count -eq 0) { throw "ACL on $Path lacks required $Rights grant for $ExpectedSid." }
    }
    $fullControl = [Security.AccessControl.FileSystemRights]::FullControl
    $dataModify = [Security.AccessControl.FileSystemRights]::Modify
    $readExecute = [Security.AccessControl.FileSystemRights]::ReadAndExecute
    foreach ($aclPath in @($dataFull, $installFull)) {
        Assert-AclGrant $aclPath 'S-1-5-18' $fullControl
        Assert-AclGrant $aclPath 'S-1-5-32-544' $fullControl
    }
    $dataAcl = Get-Acl -LiteralPath $dataFull
    if ($dataAcl.GetOwner([Security.Principal.SecurityIdentifier]).Value -ne 'S-1-5-32-544') {
        throw 'The data directory is not owned by Administrators.'
    }
    $unexpectedRules = @($dataAcl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier]) |
        Where-Object { $_.IdentityReference.Value -notin @('S-1-5-18', 'S-1-5-32-544', $serviceSid.Value) })
    if ($unexpectedRules.Count -gt 0) { throw 'The data directory ACL still grants access to another account.' }
    Assert-AclGrant $dataFull $serviceSid.Value $dataModify
    Assert-AclGrant $installFull $serviceSid.Value $readExecute

    & sc.exe failure $ServiceName 'reset=' '86400' 'actions=' 'restart/5000/restart/15000/restart/60000' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery (sc.exe exit $LASTEXITCODE)." }
    & sc.exe config $ServiceName 'start=' 'delayed-auto' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not configure delayed automatic startup (sc.exe exit $LASTEXITCODE)." }
    # Event Sources are machine-wide. Create/verify them only from this elevated installer,
    # never from the restricted NT SERVICE account. A conflicting existing source is left alone.
    $null = Ensure-FaranouEventSource
    try {
        Start-Service -Name $ServiceName
    } catch {
        $startError = $_.Exception.Message
        $serviceStatus = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
        $since = (Get-Date).AddMinutes(-3)
        $recentServiceEvents = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $since } -ErrorAction SilentlyContinue |
            Where-Object { $_.Message -like "*$ServiceName*" } | Select-Object -First 5 -ExpandProperty Message
        $recentApplicationEvents = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since } -ErrorAction SilentlyContinue |
            Where-Object { $_.ProviderName -in @('.NET Runtime', 'Application Error', 'Windows Error Reporting', 'Faranou Customer', 'Server') -or $_.Message -like '*Server.exe*' } |
            Select-Object -First 10 | ForEach-Object { "[$($_.ProviderName) $($_.Id)] $($_.Message)" }
        $serviceQuery = (& sc.exe queryex $ServiceName 2>&1) -join ' '
        $safeApplicationEvents = @($recentApplicationEvents | ForEach-Object {
            $_ -replace '(?i)(password|pwd|user\s*id|uid|data\s*source|server|initial\s*catalog|connection\s*string)\s*=\s*[^;\r\n]+', '$1=[REDACTED]'
        })
        $serviceCommand = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue).PathName
        $startupTrace = if (-not [string]::IsNullOrWhiteSpace($StartupDiagnosticsPath) -and (Test-Path -LiteralPath $StartupDiagnosticsPath -PathType Leaf)) {
            Get-Content -LiteralPath $StartupDiagnosticsPath -Raw
        } else { '(no application startup trace was written)' }
        throw "Service start failed: $startError; StartupTrace=$startupTrace; Win32ExitCode=$($serviceStatus.ExitCode); ServiceSpecificExitCode=$($serviceStatus.ServiceSpecificExitCode); ServiceImagePath=$serviceCommand; ServiceState=$serviceQuery; Recent SCM events=$($recentServiceEvents -join ' | '); Recent application events=$($safeApplicationEvents -join ' | ')"
    }
    $runningService = Get-Service -Name $ServiceName
    if ($runningService.Status -ne 'Running') { throw 'Service did not reach Running state after installation.' }
    $runningIdentity = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").StartName
    if ($runningIdentity -cne $serviceAccount) { throw 'Running service does not use its expected virtual service account.' }
    $installCompleted = $true
    } catch {
        $failure = $_
        $rollbackFailure = $null
        $currentService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        try {
            if ($currentService -and $currentService.Status -ne 'Stopped') {
                Stop-Service -Name $ServiceName -Force -ErrorAction Stop
                (Get-Service -Name $ServiceName).WaitForStatus(
                    [ServiceProcess.ServiceControllerStatus]::Stopped,
                    [TimeSpan]::FromSeconds(30))
            }
            if ($installBackup -and (Test-Path -LiteralPath $installBackup -PathType Container)) {
                # Restore the previous binaries before asking SCM to start the service again.
                if (Test-Path -LiteralPath $installFull) {
                    Remove-Item -LiteralPath $installFull -Recurse -Force -ErrorAction Stop
                }
                Move-Item -LiteralPath $installBackup -Destination $installFull -ErrorAction Stop
            } elseif (-not $installPathExisted -and (Test-Path -LiteralPath $installFull)) {
                Remove-Item -LiteralPath $installFull -Recurse -Force -ErrorAction Stop
            }
        } catch {
            $rollbackFailure = $_
            $backupState = if ($installBackup -and (Test-Path -LiteralPath $installBackup -PathType Container)) {
                " Previous installation backup retained at '$installBackup'."
            } else {
                ''
            }
            Write-Error -ErrorAction Continue -Message ("Rollback failed: {0}.{1} Original installation failure: {2}" -f
                $rollbackFailure.Exception.Message, $backupState, $failure.Exception.Message)
        }

        # Never restart the service or remove recovery data when restoration did not complete.
        if (-not $rollbackFailure) {
            if (-not $service -and $currentService) {
                & sc.exe delete $ServiceName | Out-Null
                if ($LASTEXITCODE -ne 0) {
                    $cleanupFailure = "Could not remove the service created by the failed installation (sc.exe exit $LASTEXITCODE)."
                    Write-Error -ErrorAction Continue -Message $cleanupFailure
                }
            } elseif ($service -and $originalServiceWasRunning) {
                try {
                    Start-Service -Name $ServiceName -ErrorAction Stop
                    (Get-Service -Name $ServiceName).WaitForStatus(
                        [ServiceProcess.ServiceControllerStatus]::Running,
                        [TimeSpan]::FromSeconds(30))
                } catch {
                    Write-Error -ErrorAction Continue -Message ("The previous installation was restored, but its service could not be restarted: {0}" -f $_.Exception.Message)
                }
            }

            if (-not $dataPathExisted -and (Test-Path -LiteralPath $dataFull)) {
                try {
                    Remove-Item -LiteralPath $dataFull -Recurse -Force -ErrorAction Stop
                } catch {
                    Write-Error -ErrorAction Continue -Message ("Could not remove newly created DataPath '$dataFull': {0}" -f $_.Exception.Message)
                }
            }
        }
        # Preserve the original startup/install error as the terminating failure.
        throw $failure
    }
    finally {
        # Only a successful update removes the parked copy; the catch block has already restored it.
        if ($installCompleted -and $installBackup -and (Test-Path -LiteralPath $installBackup -PathType Container)) {
            Remove-Item -LiteralPath $installBackup -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

[pscustomobject]@{
    ServiceName = $ServiceName
    ServiceAccount = $serviceAccount
    InstallationId = $InstallationId
    InstallPath = $installFull
    DataPath = $dataFull
    ConfigurationPath = $configPath
    Note = 'Windows service and local configuration provisioned. Database setup and TPM key ceremony require their dedicated validated steps.'
}
