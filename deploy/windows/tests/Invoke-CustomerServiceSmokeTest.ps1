[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string] $PackagePath,
    [Parameter(Mandatory = $true)][string] $RepositoryRoot,
    [string] $DiagnosticsPath = (Join-Path $env:RUNNER_TEMP 'customer-service-smoke-diagnostics.json'),
    [switch] $SimulateStartupFailure
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$name = 'FaranouCi' + ([Guid]::NewGuid().ToString('N').Substring(0, 12))
$install = Join-Path $env:RUNNER_TEMP "$name-app"
$data = Join-Path $env:RUNNER_TEMP "$name-data"
$installer = Join-Path $RepositoryRoot 'deploy/windows/Install-FaranouCustomer.ps1'
$pipeName = 'Faranou.Customer.Activation.v1'
$stage = 'installer-start'
$primaryFailure = $null
$simulatedFailure = $false
$eventSourceCreatedBySmoke = $false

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
    if ($SimulateStartupFailure) {
        $stage = 'simulated-startup-failure'
        $simulatedFailure = $true
        throw [InvalidOperationException]::new('Controlled startup failure used to verify diagnostic persistence.')
    }
    $diagnostics = Join-Path $data 'startup-diagnostics.log'
    $eventSourceExistedBeforeInstall = [System.Diagnostics.EventLog]::SourceExists('FaranouCustomerServer')
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
    $eventSourceCreatedBySmoke = -not $eventSourceExistedBeforeInstall
    $service = Get-Service -Name $name
    if ($service.Status -ne 'Running') { throw 'Newly installed service is not running.' }
    if (-not [System.Diagnostics.EventLog]::SourceExists('FaranouCustomerServer') -or
        [System.Diagnostics.EventLog]::LogNameFromSourceName('FaranouCustomerServer', '.') -cne 'Application') {
        throw 'The Faranou Event Log source is not registered to the Application log.'
    }
    $startupEvent = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'FaranouCustomerServer'; StartTime = (Get-Date).AddMinutes(-3) } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -like '*first-run database setup*' } | Select-Object -First 1
    if (-not $startupEvent) { throw 'Expected first-run Database Setup warning was not written through the Faranou Event Log source.' }
    $serviceInfo = Get-CimInstance Win32_Service -Filter "Name='$name'"
    $setupListener = $null
    for ($attempt = 0; $attempt -lt 30 -and -not $setupListener; $attempt++) {
        try {
            $setupListener = Get-NetTCPConnection -State Listen -OwningProcess $serviceInfo.ProcessId -ErrorAction Stop |
                Where-Object { $_.LocalAddress -in @('127.0.0.1', '0.0.0.0', '::1', '::') } | Select-Object -First 1
        } catch {}
        if (-not $setupListener) { Start-Sleep -Seconds 1 }
    }
    if (-not $setupListener) { throw 'Customer service started without exposing its HTTP listener for Database Setup.' }
    $setupResponse = Invoke-WebRequest -Uri "http://127.0.0.1:$($setupListener.LocalPort)/DatabaseSetup" -TimeoutSec 10 -SkipHttpErrorCheck
    if ($setupResponse.StatusCode -ne 200 -or $setupResponse.Content -notmatch 'Database Setup|DatabaseSetup|database') {
        throw 'First-run Database Setup page was not available from the running Windows service.'
    }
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

    # On a clean runner we own the source we created, so safely exercise a conflicting existing
    # registration. Installer must leave it in System and the service must continue via file fallback.
    if ($eventSourceCreatedBySmoke) {
        $stage = 'event-log-conflict-fallback'
        Stop-Service -Name $name -Force
        (Get-Service -Name $name).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(20))
        Remove-Item -LiteralPath (Join-Path $data 'customer-service.log') -Force -ErrorAction SilentlyContinue
        [System.Diagnostics.EventLog]::DeleteEventSource('FaranouCustomerServer')
        New-EventLog -LogName System -Source 'FaranouCustomerServer' -ErrorAction Stop
        & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
        $service = Get-Service -Name $name
        if ($service.Status -ne 'Running') { throw 'Service stopped when its Event Log source was registered to the wrong log.' }
        if ([System.Diagnostics.EventLog]::LogNameFromSourceName('FaranouCustomerServer', '.') -cne 'System') {
            throw 'Installer changed or moved the intentionally conflicting Event Log source.'
        }
        if (-not (Test-Path -LiteralPath (Join-Path $data 'customer-service.log') -PathType Leaf)) {
            throw 'Logging did not use the protected data-folder fallback after Event Log source conflict.'
        }
    }

    Write-Output 'Windows customer service install, upgrade identity, actual Named Pipe challenge, and replay rejection passed.'
}
catch {
    $primaryFailure = $_
    if ($SimulateStartupFailure) {
        Write-Output 'Controlled startup failure was captured as expected.'
    } else {
        Write-Error "Windows service smoke stage '$stage' failed: $($_.Exception.Message)" -ErrorAction Continue
    }
}
finally {
    # Capture evidence outside install/data: installer rollback and final cleanup may remove those trees.
    $serviceInfo = $null
    $serviceState = $null
    $serviceProcess = $null
    try { $serviceInfo = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction Stop } catch {}
    try { $serviceState = (& sc.exe queryex $name 2>&1 | Out-String).Trim() } catch {}
    if ($serviceInfo -and $serviceInfo.ProcessId -gt 0) {
        try { $serviceProcess = Get-Process -Id $serviceInfo.ProcessId -ErrorAction Stop | Select-Object Id, Path, StartTime } catch {}
    }
    $since = (Get-Date).AddMinutes(-5)
    $applicationEvents = @()
    $scmEvents = @()
    try {
        $applicationEvents = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since } -ErrorAction Stop |
            Where-Object { $_.ProviderName -in @('.NET Runtime', 'Application Error', 'Windows Error Reporting', 'Server') -or $_.Message -like '*Server.exe*' } |
            Select-Object -First 30 TimeCreated, ProviderName, Id, LevelDisplayName, Message)
    } catch {}
    try {
        $scmEvents = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $since } -ErrorAction Stop |
            Where-Object { $_.Message -like "*$name*" } |
            Select-Object -First 30 TimeCreated, ProviderName, Id, LevelDisplayName, Message)
    } catch {}
    $startupTrace = $null
    if (Test-Path -LiteralPath $data -PathType Container) {
        $tracePath = Join-Path $data 'startup-diagnostics.log'
        if (Test-Path -LiteralPath $tracePath -PathType Leaf) { try { $startupTrace = Get-Content -LiteralPath $tracePath -Raw } catch {} }
    }
    if (-not $startupTrace -and $primaryFailure) {
        # The installer includes the trace in its terminating error before rollback removes a fresh data directory.
        $startupTraceMatch = [regex]::Match($primaryFailure.Exception.ToString(), '(?s)StartupTrace=(.*?)(?:; Win32ExitCode=|$)')
        if ($startupTraceMatch.Success) { $startupTrace = $startupTraceMatch.Groups[1].Value }
    }
    $lastStartupStage = $null
    if ($startupTrace) {
        $startupStageMatch = [regex]::Matches($startupTrace, '(?:^|\s)(process-entry|builder-created|before-host-build|host-built|before-host-run|host-run-returned|process-exit|unhandled-startup-exception)(?:\s|$)')
        if ($startupStageMatch.Count -gt 0) { $lastStartupStage = $startupStageMatch[$startupStageMatch.Count - 1].Groups[1].Value }
    }
    $exceptionInfo = $null
    if ($primaryFailure) {
        $exceptionInfo = [ordered]@{ Type = $primaryFailure.Exception.GetType().FullName; Message = $primaryFailure.Exception.Message; InnerException = $primaryFailure.Exception.InnerException?.ToString(); StackTrace = $primaryFailure.ScriptStackTrace }
    }
    $processExitCode = $null
    if ($startupTrace -match 'process-exit\s+stage=[^\s]+\s+exit-code=(-?\d+)') { $processExitCode = [int]$Matches[1] }
    $serviceSid = $null
    try { $serviceSid = (& sc.exe showsid $name 2>&1 | Out-String).Trim() } catch {}
    try {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $report = [ordered]@{
        GeneratedUtc = [DateTimeOffset]::UtcNow.ToString('O'); Stage = $stage; LastStartupStage = $lastStartupStage; SimulatedFailure = $simulatedFailure
        SmokeException = $exceptionInfo; StartupTrace = $startupTrace
        ProcessExitCode = $processExitCode
        ProcessExitCodeSource = if ($null -ne $processExitCode) { 'ProcessExit diagnostic written by the service process.' } else { 'No ProcessExit diagnostic was emitted; see SCM service exit codes and Windows event logs.' }
        Service = if ($serviceInfo) { [ordered]@{ Name = $name; State = $serviceInfo.State; StartName = $serviceInfo.StartName; ProcessId = $serviceInfo.ProcessId; Win32ExitCode = $serviceInfo.ExitCode; ServiceSpecificExitCode = $serviceInfo.ServiceSpecificExitCode; PathName = $serviceInfo.PathName; ServiceSid = $serviceSid; ScQuery = $serviceState } } else { [ordered]@{ Name = $name; ScQuery = $serviceState } }
        Process = $serviceProcess
        Paths = [ordered]@{ Executable = Join-Path $install 'Server.exe'; AppBase = $install; ContentRoot = $install; WorkingDirectory = [Environment]::CurrentDirectory; StartupDiagnostics = (Join-Path $data 'startup-diagnostics.log') }
        RunnerIdentity = [ordered]@{ Name = $identity.Name; Sid = $identity.User.Value; IsSystem = $identity.IsSystem; IsAdministrator = ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
        Access = [ordered]@{ InstallPathExists = (Test-Path -LiteralPath $install); DataPathExists = (Test-Path -LiteralPath $data); InstallAcl = if (Test-Path -LiteralPath $install) { (Get-Acl -LiteralPath $install).Sddl } else { $null }; DataAcl = if (Test-Path -LiteralPath $data) { (Get-Acl -LiteralPath $data).Sddl } else { $null } }
        ApplicationEvents = $applicationEvents; ServiceControlManagerEvents = $scmEvents
    }
    $json = ConvertTo-Json -InputObject $report -Depth 12
    $json = [regex]::Replace($json, '(?i)(password|pwd|user\s*id|uid|data\s*source|initial\s*catalog|connection\s*string|token|secret|privatekey)\s*[:=]\s*[^,;\r\n"]+', '$1=[REDACTED]')
    [IO.File]::WriteAllText($DiagnosticsPath, $json, [Text.UTF8Encoding]::new($false))
    } catch { Write-Error "Smoke diagnostic collection failed without replacing the original smoke error: $($_.Exception.Message)" -ErrorAction Continue }
    $installed = Get-Service -Name $name -ErrorAction SilentlyContinue
    if ($installed) {
        if ($installed.Status -ne 'Stopped') { Stop-Service -Name $name -Force -ErrorAction SilentlyContinue }
        & sc.exe delete $name | Out-Null
    }
    if ($eventSourceCreatedBySmoke) {
        try { [System.Diagnostics.EventLog]::DeleteEventSource('FaranouCustomerServer') } catch {}
    }
    Remove-Item -LiteralPath $install, $data -Recurse -Force -ErrorAction SilentlyContinue
}
if ($primaryFailure -and -not $SimulateStartupFailure) { throw "Windows service smoke stage '$stage' failed: $($primaryFailure.Exception.Message)" }
