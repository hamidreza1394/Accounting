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
    [string] $StartupDiagnosticsPath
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
# The same shape Vendor signs into the license (its installation code).
$installationIdPattern = '\A[A-Za-z0-9._-]{8,64}\z'
$packageConfigPath = Join-Path $resolvedPackage 'appsettings.Production.json'
if (-not (Test-Path -LiteralPath $configPath -PathType Leaf) -and
    (Test-Path -LiteralPath $packageConfigPath -PathType Leaf)) {
    try {
        $packageConfig = Get-Content -LiteralPath $packageConfigPath -Raw | ConvertFrom-Json
        $packageInstallationId = [string]$packageConfig.Provisioning.InstallationId
    } catch {
        throw "Package production configuration is invalid; refusing to install an unverified installation identity. Details: $($_.Exception.Message)"
    }
    if ($packageInstallationId -cnotmatch $installationIdPattern) {
        throw 'Package appsettings.Production.json must contain a valid Provisioning.InstallationId.'
    }
    if (-not [string]::IsNullOrWhiteSpace($requestedInstallationId) -and
        $requestedInstallationId -cne $packageInstallationId) {
        throw 'The package InstallationId differs from the requested identity; refusing to install a mismatched license identity.'
    }
    $InstallationId = $packageInstallationId
}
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
    Write-Warning 'No InstallationId was given. A random identity is saved, and a license issued by Vendor will not match it. Stop now and re-run with -InstallationId set to the installation code shown in Vendor (if already installed, remove appsettings.Production.json first).'
    $InstallationId = [Guid]::NewGuid().ToString('D')
}
if ($InstallationId -cnotmatch $installationIdPattern) {
    throw 'InstallationId must be the installation code shown in Vendor (8 to 64 characters: letters, digits, dot, underscore or hyphen).'
}
if ($installFull -eq $dataFull -or $dataFull.StartsWith($installFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'DataPath must be separate from and outside the application directory.'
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
    if (-not (Test-Path -LiteralPath $configPath)) {
        $configuration = @{ Provisioning = @{ InstallationId = $InstallationId } } | ConvertTo-Json -Depth 8
        [IO.File]::WriteAllText($configPath, $configuration, [Text.UTF8Encoding]::new($false))
    }

    # Register/configure the service first: Windows materializes its Service SID only after this.
    $binaryPath = '"' + (Join-Path $installFull 'Server.exe') + '" --windows-service-name=' + $ServiceName
    $diagnosticsFull = if (-not [string]::IsNullOrWhiteSpace($StartupDiagnosticsPath)) {
        [IO.Path]::GetFullPath($StartupDiagnosticsPath)
    } else {
        Join-Path $dataFull 'startup-diagnostics.log'
    }
    if (-not $diagnosticsFull.StartsWith($dataFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        $diagnosticsFull.Contains('"')) {
        throw 'Startup diagnostics must be a file beneath DataPath.'
    }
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
