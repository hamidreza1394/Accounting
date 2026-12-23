import re
import shutil
import subprocess
import pathlib
import unittest


SCRIPT = (pathlib.Path(__file__).parents[1] / "Install-FaranouCustomer.ps1").read_text(encoding="utf-8")


class CustomerInstallerContractTests(unittest.TestCase):
    def test_requires_a_published_windows_apphost_and_elevation(self):
        self.assertIn("Server.exe", SCRIPT)
        self.assertIn("Assert-Elevated", SCRIPT)
        self.assertIn("WindowsBuiltInRole]::Administrator", SCRIPT)

    def test_prepares_fixed_event_source_without_reassigning_conflicts(self):
        self.assertIn("$source = 'FaranouCustomerServer'", SCRIPT)
        self.assertIn("$requiredLog = 'Application'", SCRIPT)
        self.assertIn("LogNameFromSourceName($source, '.')", SCRIPT)
        self.assertIn('left untouched', SCRIPT)
        self.assertIn('$null = Ensure-FaranouEventSource', SCRIPT)

    def test_provisions_restricted_service_identity_and_recovery(self):
        self.assertIn('"NT SERVICE\\$ServiceName"', SCRIPT)
        self.assertIn("sc.exe sidtype $ServiceName unrestricted", SCRIPT)
        self.assertIn("sc.exe failure $ServiceName", SCRIPT)
        self.assertIn('"*$($serviceSid.Value):(OI)(CI)M"', SCRIPT)
        self.assertIn('"*$($serviceSid.Value):(OI)(CI)RX"', SCRIPT)
        self.assertIn('--windows-service-name=', SCRIPT)
        self.assertLess(SCRIPT.index('Stop-Service -Name $ServiceName -Force'), SCRIPT.index('sc.exe create $ServiceName'))
        self.assertLess(SCRIPT.index('sc.exe sidtype $ServiceName unrestricted'), SCRIPT.index('icacls.exe $dataFull'))
        self.assertIn('Assert-AclGrant $dataFull', SCRIPT)
        self.assertIn('Get-Acl -LiteralPath $Path', SCRIPT)
        self.assertIn('runningIdentity -cne $serviceAccount', SCRIPT)
        self.assertIn("LogName = 'Application'", SCRIPT)
        self.assertIn('ServiceImagePath=$serviceCommand', SCRIPT)

    def test_keeps_installation_identity_stable_across_updates(self):
        self.assertIn("appsettings.Production.json", SCRIPT)
        self.assertIn("Provisioning = @{ InstallationId = $InstallationId }", SCRIPT)
        self.assertIn("if (-not (Test-Path -LiteralPath $configPath))", SCRIPT)
        self.assertIn("requestedInstallationId -cne $existingInstallationId", SCRIPT)
        self.assertIn("refusing to generate a replacement installation identity", SCRIPT)
        self.assertIn("if (-not $dataPathExisted -and (Test-Path -LiteralPath $dataFull))", SCRIPT)
        self.assertIn("$failure = $_", SCRIPT)

    def test_captures_original_service_state_and_restores_before_restart(self):
        self.assertLess(SCRIPT.index("$originalServiceWasRunning ="), SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        self.assertLess(
            SCRIPT.index("Move-Item -LiteralPath $installBackup -Destination $installFull"),
            SCRIPT.index("Start-Service -Name $ServiceName -ErrorAction Stop"))

    def test_validates_package_supplied_installation_identity_and_reports_real_config_path(self):
        self.assertIn("$packageConfigPath = Join-Path $resolvedPackage 'appsettings.Production.json'", SCRIPT)
        self.assertIn("package InstallationId differs from the requested identity", SCRIPT)
        self.assertIn("Package appsettings.Production.json must contain a valid Provisioning.InstallationId.", SCRIPT)
        self.assertIn("ConfigurationPath = $configPath", SCRIPT)

    def test_uses_powerShell7_compatible_event_log_registration(self):
        self.assertIn("[System.Diagnostics.EventLog]::CreateEventSource($source, $requiredLog)", SCRIPT)
        self.assertNotIn("New-EventLog", SCRIPT)

    def test_confirms_windows_created_a_service_sid_before_start(self):
        self.assertIn("sc.exe showsid $ServiceName", SCRIPT)
        self.assertIn("S-1-5-80-", SCRIPT)
        self.assertIn("sc.exe qsidtype $ServiceName", SCRIPT)
        self.assertIn("refusing to start a service without the expected identity", SCRIPT)

    def test_configuration_never_contains_private_key_material(self):
        self.assertIn("Provisioning = @{ InstallationId = $InstallationId }", SCRIPT)
        self.assertNotIn("PrivateKey", SCRIPT)
        self.assertNotIn("Secret", SCRIPT)
        self.assertNotIn("Password", SCRIPT)

    def test_upgrade_is_rollback_safe_and_carries_configuration_forward(self):
        # A failed update must restore the exact previous application directory: never leave a
        # half-copied mixture of old and new binaries behind.
        self.assertIn("$installBackup = $null", SCRIPT)
        self.assertIn("'.previous-'", SCRIPT)
        self.assertIn("Move-Item -LiteralPath $installFull -Destination $installBackup", SCRIPT)
        self.assertIn("Move-Item -LiteralPath $installBackup -Destination $installFull", SCRIPT)
        self.assertIn("$installCompleted = $false", SCRIPT)
        self.assertIn("$installCompleted = $true", SCRIPT)
        # The parked copy is removed only after a fully successful update.
        self.assertIn("if ($installCompleted -and $installBackup", SCRIPT)
        # Customer data and the persisted installation identity are never deleted by rollback.
        self.assertLess(
            SCRIPT.index("Move-Item -LiteralPath $installBackup -Destination $installFull"),
            SCRIPT.index("-not $dataPathExisted -and (Test-Path -LiteralPath $dataFull)"))
        # The previous production configuration is carried over, so an upgrade cannot rotate identity.
        self.assertIn("$previousConfig = Join-Path $installBackup 'appsettings.Production.json'", SCRIPT)
        self.assertIn("Copy-Item -LiteralPath $previousConfig -Destination $configPath -Force", SCRIPT)

    def test_rejects_unsafe_paths_and_identifiers(self):
        self.assertIn("DataPath must be separate from and outside", SCRIPT)
        self.assertIn(r"$installationIdPattern = '\A[A-Za-z0-9._-]{8,64}\z'", SCRIPT)
        self.assertIn("$InstallationId -cnotmatch $installationIdPattern", SCRIPT)
        self.assertIn("[Guid]::NewGuid().ToString('D')", SCRIPT)
        self.assertIn("ServiceName must be", SCRIPT)


    def test_installation_identity_pattern_matches_vendor_rule_in_real_powershell(self):
        """Runs the script's own guard in PowerShell: ASCII only, no Unicode look-alikes (Vendor rule)."""
        shell = shutil.which("pwsh") or shutil.which("powershell")
        if shell is None:
            self.skipTest("PowerShell is not installed")
        assignment = re.search(r"^\$installationIdPattern = .*$", SCRIPT, re.MULTILINE).group(0)
        operators = set(re.findall(r"(-\w+) \$installationIdPattern", SCRIPT))
        self.assertEqual({"-cnotmatch"}, operators)
        # accepted, then rejected: Kelvin sign, long s, dotless i, Persian digit, too short, newline
        values = ["'INS-0001'", "'ins-k001'", "('INS-' + [char]0x212A + '001')", "('IN' + [char]0x017F + '-0001')",
                  "([string][char]0x0131 + 'NS-0001')", "('INS-000' + [char]0x06F1)", "'INS-001'",
                  '"INS-0001`n"']
        command = assignment + "; @(" + ",".join(values) + ") | ForEach-Object { if ($_ -cnotmatch $installationIdPattern) { 'no' } else { 'yes' } }"
        output = subprocess.run([shell, "-NoProfile", "-Command", command], capture_output=True, text=True, check=True)
        self.assertEqual(["yes", "yes"] + ["no"] * 6, output.stdout.split())


if __name__ == "__main__":
    unittest.main()
