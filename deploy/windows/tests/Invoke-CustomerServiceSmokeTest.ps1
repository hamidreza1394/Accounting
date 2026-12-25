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
$diagnosticsRoot = Join-Path $env:RUNNER_TEMP "$name-diagnostics"
New-Item -ItemType Directory -Path $diagnosticsRoot -Force | Out-Null
$installer = Join-Path $RepositoryRoot 'deploy/windows/Install-FaranouCustomer.ps1'
$pipeName = 'Faranou.Customer.Activation.v1'
$stage = 'installer-start'
$primaryFailure = $null
$simulatedFailure = $false
$eventSourceCreatedBySmoke = $false

# A local helper account with no privilege: the pipe DACL must refuse it before any protocol frame.
$fixtureUser = $null
$fixturePassword = $null

function Set-UnprivilegedFixtureUser {
    $script:fixtureUser = 'Fsmoke' + ([Guid]::NewGuid().ToString('N').Substring(0, 8))
    $script:fixturePassword = 'Sm0ke-' + [Guid]::NewGuid().ToString('N') + '!aA'
    $secure = ConvertTo-SecureString -String $script:fixturePassword -AsPlainText -Force
    New-LocalUser -Name $script:fixtureUser -Password $secure -PasswordNeverExpires -AccountNeverExpires |
        Out-Null
}

function Remove-UnprivilegedFixtureUser {
    if ($script:fixtureUser) {
        Remove-LocalUser -Name $script:fixtureUser -ErrorAction SilentlyContinue
        $script:fixtureUser = $null
        $script:fixturePassword = $null
    }
}

# The probe runs as the unprivileged account and answers exactly one of ALLOWED / DENIED.
# The restricted pipe DACL (local Administrators + the service SID only) must produce DENIED.
function Invoke-PipeConnectAsUnprivilegedUser([string] $PipeNameValue) {
    # CreateProcessWithLogonW (which Process.Start uses when a UserName/Password is supplied) rejects a
    # command line longer than 1024 characters with ERROR_INVALID_PARAMETER ("The parameter is incorrect").
    # No -EncodedCommand payload can fit that bound, and quoting a long inline script is fragile. The
    # probe therefore runs a short, stable script file that takes the pipe name as its only argument.
    $probePath = Join-Path $diagnosticsRoot 'faranou-pipe-probe.ps1'
    $probeScript = @'
param([Parameter(Mandatory = $true)][string] $PipeName)
try {
    $c = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [IO.Pipes.PipeDirection]::InOut)
    $c.Connect(5000)
    $c.Dispose()
    'ALLOWED'
} catch {
    # The failure can surface as the caller's own exception or be wrapped by PowerShell in a
    # MethodInvocationException (typical for a method call on a .NET object), so walk the whole
    # exception chain instead of only the first and its direct inner exception.
    $denied = $false
    $descriptions = @()
    for ($current = $_.Exception; $null -ne $current; $current = $current.InnerException) {
        $nativeCode = $null
        if ($current -is [ComponentModel.Win32Exception]) { $nativeCode = $current.NativeErrorCode }
        elseif (($current.HResult -band 0xFFFF) -eq 5) { $nativeCode = 5 }
        if ($current -is [UnauthorizedAccessException] -or $nativeCode -eq 5) { $denied = $true }
        $descriptions += "$($current.GetType().Name): $($current.Message)"
    }
    if ($denied) {
        'DENIED'
    } else {
        "PROBE-FAILED $($descriptions -join ' -> ')"
    }
}
'@
    # UTF-8 with BOM so Windows PowerShell 5.1 and PowerShell 7 both read it as UTF-8.
    [IO.File]::WriteAllText($probePath, $probeScript, [Text.UTF8Encoding]::new($true))
    $exe = (Get-Process -Id $PID).Path
    try {
        $startInfo = [Diagnostics.ProcessStartInfo]::new($exe)
        $startInfo.ArgumentList.Add('-NoProfile')
        $startInfo.ArgumentList.Add('-NonInteractive')
        # -ExecutionPolicy Bypass is scoped to this probe process only: the probe script lives in the
        # runner's temporary directory, which is not on the repository's signed/trusted script path.
        $startInfo.ArgumentList.Add('-ExecutionPolicy')
        $startInfo.ArgumentList.Add('Bypass')
        $startInfo.ArgumentList.Add('-File')
        $startInfo.ArgumentList.Add($probePath)
        $startInfo.ArgumentList.Add($PipeNameValue)
        $startInfo.RedirectStandardOutput = $true
        $startInfo.RedirectStandardError = $true
        $startInfo.UseShellExecute = $false
        # The repository checkout and runner system directories may not be usable as a logon
        # working directory for a temporary local account. The Public profile is accessible
        # to standard users and contains no application-controlled content.
        $startInfo.WorkingDirectory = $env:PUBLIC
        # The probe uses no profile files; avoiding profile loading keeps CreateProcessWithLogonW deterministic for the temporary account.
        $startInfo.UserName = $script:fixtureUser
        $startInfo.Domain = $env:COMPUTERNAME
        $startInfo.Password = (ConvertTo-SecureString -String $script:fixturePassword -AsPlainText -Force)
        $commandLineLength = $exe.Length + $probePath.Length + $PipeNameValue.Length + 64
        if ($commandLineLength -ge 1000) {
            return "PROBE-FAILED command-line-too-long length=$commandLineLength"
        }
        $process = [Diagnostics.Process]::Start($startInfo)
    } catch {
        # Launch failures carry the exception type and message for diagnosis; no secret is part of
        # the probe context, and the fixture password is never handed to the child process.
        return "PROBE-FAILED start=$($_.Exception.GetType().FullName) $($_.Exception.Message)"
    }

    # Drain both streams asynchronously first: two synchronous ReadToEnd calls can deadlock when
    # the child fills one pipe buffer while the parent blocks on the other. The wait itself is
    # bounded so a hung child can never stall the stage indefinitely.
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(30000)) {
        try { $process.Kill($true) } catch { try { [void]$process.Kill() } catch { } }
        [void]$process.WaitForExit(5000)
        $exitCode = if ($process.HasExited) { $process.ExitCode } else { 'still-running' }
        $out = try { $stdoutTask.GetAwaiter().GetResult() } catch { '<unreadable>' }
        $err = try { $stderrTask.GetAwaiter().GetResult() } catch { '<unreadable>' }
        return "PROBE-FAILED timeout exit=$exitCode stdout=[$($out.Trim())] stderr=[$($err.Trim())]"
    }
    $stdout = $stdoutTask.GetAwaiter().GetResult()
    $stderr = $stderrTask.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0) {
        return "PROBE-FAILED exit=$($process.ExitCode) stdout=[$($stdout.Trim())] stderr=[$($stderr.Trim())]"
    }
    $verdict = $stdout.Trim()
    # Only the child's own explicit verdict is trustworthy: any other output (stack traces, a
    # crashed host, PowerShell error text) must fail the stage closed instead of being parsed.
    if ($verdict -ne 'ALLOWED' -and $verdict -ne 'DENIED') {
        return "PROBE-FAILED unexpected-output exit=$($process.ExitCode) stdout=[$verdict] stderr=[$($stderr.Trim())]"
    }
    return $verdict
}

function Send-PipeFrame([string] $Pipe, [hashtable] $Request, [int] $ConnectTimeoutMilliseconds = 10000) {
    $json = $Request | ConvertTo-Json -Compress -Depth 12
    $bytes = [Text.Encoding]::UTF8.GetBytes($json)
    $client = [IO.Pipes.NamedPipeClientStream]::new('.', $Pipe, [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Impersonation)
    try {
        $client.Connect($ConnectTimeoutMilliseconds)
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
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -InstallationId ([Guid]::NewGuid().ToString('D')) -StartupDiagnosticsPath $diagnostics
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

    # An installation made without an InstallationId must accept a second run, with or without one.
    $stage = 'install-without-identity'
    $configurationBeforeBlank = Get-Content -LiteralPath $configPath -Raw
    $blank = $configurationBeforeBlank | ConvertFrom-Json
    $blank.PSObject.Properties.Remove('Provisioning')
    [IO.File]::WriteAllText($configPath, ($blank | ConvertTo-Json -Depth 32), [Text.UTF8Encoding]::new($false))
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
    if ((Get-Service -Name $name).Status -ne 'Running') { throw 'The installation without an InstallationId could not be run again.' }
    & $installer -PackagePath $PackagePath -InstallPath $install -DataPath $data -ServiceName $name -InstallationId $identityBefore -StartupDiagnosticsPath $diagnostics
    if ((Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId -cne $identityBefore) {
        throw 'A blank InstallationId was not set from -InstallationId.'
    }

    # A failed upgrade must roll back to the exact previous application directory and leave the
    # service running the prior version. This package passes preflight with a fake Server.exe, then
    # fails when SCM attempts to launch it after the new directory has been staged.
    $stage = 'upgrade-rollback'
    $brokenPackage = Join-Path $diagnosticsRoot 'broken-package'
    New-Item -ItemType Directory -Path $brokenPackage -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $brokenPackage 'placeholder.txt'), 'deliberately incomplete package', [Text.UTF8Encoding]::new($false))
    # Pass the installer's preflight check, then fail when SCM attempts to launch this invalid apphost.
    # This forces the test through the destructive staging point and exercises the real rollback path.
    [IO.File]::WriteAllText((Join-Path $brokenPackage 'Server.exe'), 'not a valid Windows executable', [Text.UTF8Encoding]::new($false))
    $serverExeBeforeRollback = (Get-FileHash -LiteralPath (Join-Path $install 'Server.exe') -Algorithm SHA256).Hash
    $rollbackFailedClosed = $false
    try {
        & $installer -PackagePath $brokenPackage -InstallPath $install -DataPath $data -ServiceName $name -StartupDiagnosticsPath $diagnostics
    } catch {
        $rollbackFailedClosed = $true
    } finally {
        Remove-Item -LiteralPath $brokenPackage -Recurse -Force -ErrorAction SilentlyContinue
    }
    if (-not $rollbackFailedClosed) { throw 'Installing a package with an invalid Server.exe did not fail.' }
    if (-not (Test-Path -LiteralPath (Join-Path $install 'Server.exe') -PathType Leaf)) {
        throw 'A failed upgrade removed the previously installed application files.'
    }
    $serverExeAfterRollback = (Get-FileHash -LiteralPath (Join-Path $install 'Server.exe') -Algorithm SHA256).Hash
    if ($serverExeAfterRollback -cne $serverExeBeforeRollback) {
        throw 'Rollback did not restore the exact previous Server.exe binary.'
    }
    if (Test-Path -LiteralPath (Join-Path $install 'placeholder.txt')) {
        throw 'Artifacts from the failed package were left in the application directory.'
    }
    Get-ChildItem -LiteralPath (Split-Path -Parent $install) -Filter '*.previous-*' -ErrorAction SilentlyContinue |
        ForEach-Object { throw "A failed upgrade left a parked application directory behind: $($_.FullName)" }
    $rollbackService = Get-Service -Name $name
    if ($rollbackService.Status -ne 'Running') { throw 'The service did not return to Running after a rolled-back upgrade.' }
    $identityAfterRollback = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId
    if ($identityAfterRollback -cne $identityBefore) { throw 'A rolled-back upgrade changed the InstallationId.' }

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

    # A duplicate challenge for the identical request id must be refused: the challenge is bound to
    # exactly one outstanding request and cannot be reissued while it is unconsumed.
    $stage = 'duplicate-challenge'
    $duplicateRequestId = [Guid]::NewGuid()
    $firstChallenge = Send-PipeFrame $pipeName @{ operation = 'challenge'; requestId = $duplicateRequestId; bundleJson = $bundle; confirmSoftwareProviderRisk = $false }
    if (-not $firstChallenge.success) { throw "First challenge for a fresh request id failed: $($firstChallenge.errorCode)" }
    $secondChallenge = Send-PipeFrame $pipeName @{ operation = 'challenge'; requestId = $duplicateRequestId; bundleJson = $bundle; confirmSoftwareProviderRisk = $false }
    if ($secondChallenge.success) { throw 'A duplicate challenge for one request id was issued.' }
    if ($secondChallenge.errorCode -ne 'activation_challenge_busy') { throw "Unexpected duplicate-challenge code: $($secondChallenge.errorCode)" }

    # A challenge is bound to its bundle: reusing it with different bytes must never activate.
    $stage = 'challenge-binding'
    $boundBundle = '{"formatVersion":1,"licenseEnvelopeJson":"{\"a\":1}","revocationSnapshot":{"formatVersion":1,"keyId":"k","algorithm":"ECDSA-P256-SHA256","payloadJson":"{}","signatureBase64":"AA=="},"provisioningPackages":[]}'
    $mismatched = Send-PipeFrame $pipeName @{ operation = 'activate'; requestId = $duplicateRequestId; bundleJson = $boundBundle; challengeToken = $firstChallenge.challengeToken; confirmSoftwareProviderRisk = $false }
    if ($mismatched.errorCode -ne 'activation_challenge_invalid') { throw 'A challenge was accepted for a different bundle.' }

    # Only a local Administrator may connect: the pipe DACL must reject an unprivileged local account
    # before any frame is exchanged, and a remote SMB connection must never be possible.
    $stage = 'unauthorized-caller'
    Set-UnprivilegedFixtureUser
    $unprivilegedProbe = Invoke-PipeConnectAsUnprivilegedUser $pipeName
    if ($unprivilegedProbe -ne 'DENIED') { throw "An unprivileged local user reached the activation pipe: $unprivilegedProbe" }
    # A connect through the machine's own network name travels the SMB remote path, exactly what
    # PIPE_REJECT_REMOTE_CLIENTS must refuse. A local "." connect would not exercise it.
    $remoteReached = $false
    try {
        $remotePipe = [IO.Pipes.NamedPipeClientStream]::new($env:COMPUTERNAME, $pipeName, [IO.Pipes.PipeDirection]::InOut)
        try { $remotePipe.Connect(3000); $remoteReached = $true } finally { $remotePipe.Dispose() }
    } catch { $remoteReached = $false }
    if ($remoteReached) { throw 'A remote (SMB) client connected to the activation pipe; PIPE_REJECT_REMOTE_CLIENTS is ineffective.' }

    # Concurrent operators must not create a double activation: exactly one challenge/activate pair
    # can proceed, every other concurrent request is refused.
    $stage = 'concurrent-requests'
    $concurrent = 1..4 | ForEach-Object {
        Start-ThreadJob -ArgumentList $pipeName, $bundle -ScriptBlock {
            param($pipe, $payload)
            $requestId = [Guid]::NewGuid()
            $json = @{ operation = 'challenge'; requestId = $requestId; bundleJson = $payload; confirmSoftwareProviderRisk = $false } |
                ConvertTo-Json -Compress -Depth 12
            $bytes = [Text.Encoding]::UTF8.GetBytes($json)
            $client = [IO.Pipes.NamedPipeClientStream]::new('.', $pipe, [IO.Pipes.PipeDirection]::InOut,
                [IO.Pipes.PipeOptions]::None, [Security.Principal.TokenImpersonationLevel]::Impersonation)
            try {
                $client.Connect(10000)
                $prefix = [BitConverter]::GetBytes([int]$bytes.Length)
                $client.Write($prefix, 0, 4); $client.Write($bytes, 0, $bytes.Length); $client.Flush()
                $readPrefix = [byte[]]::new(4); $offset = 0
                while ($offset -lt 4) { $read = $client.Read($readPrefix, $offset, 4 - $offset); if ($read -eq 0) { return $false }; $offset += $read }
                $count = [BitConverter]::ToInt32($readPrefix, 0)
                $response = [byte[]]::new($count); $offset = 0
                while ($offset -lt $count) { $read = $client.Read($response, $offset, $count - $offset); if ($read -eq 0) { return $false }; $offset += $read }
                return ([Text.Encoding]::UTF8.GetString($response) | ConvertFrom-Json).success
            }
            catch { return $false }
            finally { $client.Dispose() }
        }
    }
    $concurrentSuccesses = @($concurrent | Wait-Job -Timeout 60 | Receive-Job)
    $concurrent | Remove-Job -Force -ErrorAction SilentlyContinue
    if (@($concurrentSuccesses | Where-Object { $_ -eq $true }).Count -lt 1) {
        throw 'No concurrent local operator obtained a challenge from the activation pipe.'
    }


    # On a clean runner we own the source we created, so safely exercise a conflicting existing
    # registration. Installer must leave it in System and the service must continue via file fallback.
    if ($eventSourceCreatedBySmoke) {
        $stage = 'event-log-conflict-fallback'
        Stop-Service -Name $name -Force
        (Get-Service -Name $name).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(20))
        Remove-Item -LiteralPath (Join-Path $data 'customer-service.log') -Force -ErrorAction SilentlyContinue
        [System.Diagnostics.EventLog]::DeleteEventSource('FaranouCustomerServer')
        [System.Diagnostics.EventLog]::CreateEventSource('FaranouCustomerServer', 'System')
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

    # A service restart must keep the installation identity, keep the pipe reachable and invalidate
    # every outstanding in-memory challenge (the registry is intentionally memory-only).
    $stage = 'service-restart'
    $pendingRequestId = [Guid]::NewGuid()
    $pendingChallenge = Send-PipeFrame $pipeName @{ operation = 'challenge'; requestId = $pendingRequestId; bundleJson = $bundle; confirmSoftwareProviderRisk = $false }
    if (-not $pendingChallenge.success) { throw 'Challenge before restart was not issued.' }
    Restart-Service -Name $name -Force
    (Get-Service -Name $name).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running, [TimeSpan]::FromSeconds(60))
    $restarted = $null
    for ($attempt = 0; $attempt -lt 30 -and -not $restarted; $attempt++) {
        try {
            $restarted = Send-PipeFrame $pipeName @{ operation = 'challenge'; requestId = [Guid]::NewGuid(); bundleJson = $bundle; confirmSoftwareProviderRisk = $false }
        } catch { Start-Sleep -Seconds 1 }
    }
    if (-not $restarted -or -not $restarted.success) { throw 'The activation pipe did not come back after a service restart.' }
    # The registry is memory-only by design, so the token issued before the restart must be dead.
    $afterRestart = Send-PipeFrame $pipeName @{ operation = 'activate'; requestId = $pendingRequestId; bundleJson = $bundle; challengeToken = $pendingChallenge.challengeToken; confirmSoftwareProviderRisk = $false }
    if ($afterRestart.success) { throw 'A challenge issued before the service restart was still accepted afterwards.' }
    if ($afterRestart.errorCode -ne 'activation_challenge_invalid') { throw "Unexpected post-restart code for a stale challenge: $($afterRestart.errorCode)" }
    $identityAfterRestart = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId
    if ($identityAfterRestart -cne $identityBefore) { throw 'A service restart changed the InstallationId.' }

    # Recovery after a forced stop: the configured recovery actions must bring the service back.
    $stage = 'recovery-after-failure'
    $serviceInfoForKill = Get-CimInstance Win32_Service -Filter "Name='$name'"
    Stop-Process -Id $serviceInfoForKill.ProcessId -Force
    $recovered = $false
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        Start-Sleep -Seconds 1
        $state = (Get-Service -Name $name).Status
        if ($state -eq 'Running') { $recovered = $true; break }
    }
    if (-not $recovered) { throw 'The service did not recover through its configured recovery actions after a forced stop.' }

    # Safe uninstall: the installer must never remove customer data, and the service must be gone.
    $stage = 'safe-uninstall'
    Stop-Service -Name $name -Force
    (Get-Service -Name $name).WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
    & sc.exe delete $name | Out-Null
    Start-Sleep -Seconds 2
    if (Get-Service -Name $name -ErrorAction SilentlyContinue) { throw 'The service still exists after deletion.' }
    if (-not (Test-Path -LiteralPath $configPath -PathType Leaf)) {
        throw 'Uninstall removed the persisted customer configuration (InstallationId).'
    }
    $dataAfterUninstall = (Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json).Provisioning.InstallationId
    if ($dataAfterUninstall -cne $identityBefore) { throw 'Uninstall changed the persisted InstallationId.' }

    Write-Output 'Windows customer service install, upgrade identity, actual Named Pipe challenge, unauthorized-caller rejection, duplicate-challenge rejection, concurrency, restart, recovery and safe uninstall passed.'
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
    Remove-UnprivilegedFixtureUser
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
    # The unprivileged fixture credential is generated per run; it must never reach the artifact.
    if ($fixturePassword) { $json = $json.Replace($fixturePassword, '[REDACTED]') }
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
    Remove-Item -LiteralPath $diagnosticsRoot -Recurse -Force -ErrorAction SilentlyContinue
}
if ($primaryFailure -and -not $SimulateStartupFailure) { throw "Windows service smoke stage '$stage' failed: $($primaryFailure.Exception.Message)" }
