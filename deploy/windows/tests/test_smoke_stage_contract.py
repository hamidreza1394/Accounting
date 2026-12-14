import pathlib
import unittest

ROOT = pathlib.Path(__file__).parents[3]
SMOKE = (pathlib.Path(__file__).parent / "Invoke-CustomerServiceSmokeTest.ps1").read_text(encoding="utf-8")
BROKER = (ROOT / "Server/Infrastructure/Licensing/LocalCustomerActivationBroker.cs").read_text(encoding="utf-8")


class CustomerServiceSmokeStageContractTests(unittest.TestCase):
    """The Windows smoke test must exercise the real security edges, not only the happy path."""

    def test_every_required_stage_is_present(self):
        for stage in (
            "initial-install",
            "simulated-startup-failure",
            "installation-identity",
            "upgrade",
            "upgrade-rollback",
            "pipe-challenge",
            "duplicate-challenge",
            "challenge-binding",
            "unauthorized-caller",
            "concurrent-requests",
            "event-log-conflict-fallback",
            "service-restart",
            "recovery-after-failure",
            "safe-uninstall",
        ):
            self.assertIn("$stage = '" + stage + "'", SMOKE, stage)

    def test_unauthorized_caller_probe_runs_as_an_unprivileged_local_account(self):
        self.assertIn("New-LocalUser", SMOKE)
        self.assertIn("Remove-LocalUser", SMOKE)
        self.assertIn("$startInfo.UserName = $script:fixtureUser", SMOKE)
        self.assertIn("if ($unprivilegedProbe -ne 'DENIED')", SMOKE)
        # The fixture account must be removed even when the run fails.
        self.assertLess(SMOKE.index("Remove-UnprivilegedFixtureUser\n"), SMOKE.index("$installed = Get-Service"))
        self.assertIn("Remove-UnprivilegedFixtureUser", SMOKE.split("finally {", 1)[1])

    def test_unprivileged_probe_command_line_stays_under_the_logon_limit(self):
        # CreateProcessWithLogonW rejects command lines over 1024 characters with
        # ERROR_INVALID_PARAMETER, which is exactly how the unauthorised-caller stage broke in CI.
        # The probe must therefore run a short script file and never an -EncodedCommand payload.
        self.assertIn("'faranou-pipe-probe.ps1'", SMOKE)
        self.assertIn("$startInfo.ArgumentList.Add('-File')", SMOKE)
        self.assertIn("$startInfo.ArgumentList.Add($probePath)", SMOKE)
        self.assertNotIn("'-EncodedCommand'", SMOKE)
        self.assertNotIn("ToBase64String([Text.Encoding]::Unicode.GetBytes", SMOKE)
        # The launch guard must fail closed before Start() rather than surfacing a raw Win32 error.
        self.assertIn("PROBE-FAILED command-line-too-long", SMOKE)
        self.assertIn("-ge 1000", SMOKE)

    def test_unprivileged_probe_script_is_plain_utf8_with_bom_and_takes_the_pipe_name_as_an_argument(self):
        self.assertIn("[Parameter(Mandatory = $true)][string] $PipeName", SMOKE)
        self.assertIn("[Text.UTF8Encoding]::new($true)", SMOKE)
        self.assertIn("$startInfo.ArgumentList.Add($PipeNameValue)", SMOKE)

    def test_unprivileged_probe_uses_a_working_directory_accessible_to_standard_users(self):
        self.assertIn("$startInfo.WorkingDirectory = $env:PUBLIC", SMOKE)
        self.assertIn("$startInfo.Domain = $env:COMPUTERNAME", SMOKE)

    def test_unprivileged_pipe_probe_only_reports_denied_for_access_denied(self):
        self.assertIn("$nativeCode -eq 5", SMOKE)
        self.assertIn("PROBE-FAILED", SMOKE)
        self.assertNotIn("catch { 'DENIED' }", SMOKE)

    def test_unprivileged_pipe_probe_walks_the_whole_exception_chain(self):
        # The ACL denial surfaced as MethodInvocationException -> UnauthorizedAccessException, so a
        # probe that only inspected the first exception (and its direct inner one) reported
        # PROBE-FAILED instead of DENIED and the stage failed for the wrong reason.
        self.assertIn("for ($current = $_.Exception; $null -ne $current; $current = $current.InnerException)", SMOKE)
        self.assertIn("if ($denied) {", SMOKE)
        self.assertIn("MethodInvocationException", SMOKE)

    def test_rollback_fixture_reaches_the_destructive_staging_point(self):
        self.assertIn("Join-Path $brokenPackage 'Server.exe'", SMOKE)
        self.assertIn("Get-FileHash -LiteralPath (Join-Path $install 'Server.exe')", SMOKE)
        self.assertIn("Rollback did not restore the exact previous Server.exe binary.", SMOKE)

    def test_generated_fixture_credential_never_reaches_the_diagnostic_artifact(self):
        self.assertIn("if ($fixturePassword) { $json = $json.Replace($fixturePassword, '[REDACTED]') }", SMOKE)

    def test_remote_clients_are_rejected_by_connecting_through_the_network_name(self):
        # Only a machine-name connect uses the SMB remote path; a "." connect stays local.
        self.assertIn("[IO.Pipes.NamedPipeClientStream]::new($env:COMPUTERNAME, $pipeName", SMOKE)
        self.assertIn("PIPE_REJECT_REMOTE_CLIENTS is ineffective", SMOKE)

    def test_challenge_reuse_and_duplicate_issuance_are_both_rejected(self):
        self.assertIn("activation_challenge_invalid", SMOKE)
        self.assertIn("activation_challenge_busy", SMOKE)
        self.assertIn("A challenge was accepted for a different bundle.", SMOKE)

    def test_restart_recovery_and_uninstall_never_lose_the_installation_identity(self):
        self.assertIn("Restart-Service -Name $name -Force", SMOKE)
        self.assertIn("Win32_Service -Filter \"Name='$name'\"", SMOKE)
        self.assertIn("Stop-Process -Id $serviceInfoForKill.ProcessId -Force", SMOKE)
        self.assertIn("sc.exe delete $name", SMOKE)
        self.assertIn("Uninstall changed the persisted InstallationId.", SMOKE)
        # Stop/delete stages must run last, after everything that needs a live service.
        self.assertLess(SMOKE.index("$stage = 'event-log-conflict-fallback'"), SMOKE.index("$stage = 'safe-uninstall'"))
        self.assertLess(SMOKE.index("$stage = 'recovery-after-failure'"), SMOKE.index("$stage = 'safe-uninstall'"))

    def test_broker_codes_the_smoke_expects_exist_in_the_server(self):
        for code in ("activation_challenge_invalid", "activation_challenge_busy"):
            self.assertIn(code, BROKER)


if __name__ == "__main__":
    unittest.main()
