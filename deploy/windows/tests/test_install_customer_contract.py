import json
import pathlib
import os
import shutil
import subprocess
import tempfile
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
        self.assertIn("Set-Missing (Get-Section $configuration 'Provisioning') 'InstallationId' $InstallationId", SCRIPT)
        self.assertIn("if (-not $carriedOver)", SCRIPT)
        self.assertIn("requestedInstallationId -cne $existingInstallationId", SCRIPT)
        self.assertIn("refusing to generate a replacement installation identity", SCRIPT)
        self.assertIn("if (-not $dataPathExisted -and (Test-Path -LiteralPath $dataFull))", SCRIPT)
        self.assertIn("$failure = $_", SCRIPT)

    def test_reads_configuration_safely_and_never_loses_trust_or_leaves_old_acl_entries(self):
        self.assertIn("$packageInstallationId = Get-InstallationIdValue $packageConfig", SCRIPT)
        self.assertIn("$existingInstallationId = Get-InstallationIdValue $existingConfig", SCRIPT)
        self.assertLess(SCRIPT.index("Assert-VendorTrustPreserved (Join-Path"), SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        self.assertIn("Set-Blank (Get-Section $configuration 'Licensing') 'DataDirectory' $dataFull", SCRIPT)
        self.assertLess(SCRIPT.index("icacls.exe $dataFull /setowner"), SCRIPT.index("icacls.exe $dataFull /reset"))
        self.assertLess(SCRIPT.index("icacls.exe $dataFull /reset"), SCRIPT.index("icacls.exe $dataFull /inheritance:r"))

    def test_never_overrides_the_identity_adopted_from_the_activation_file(self):
        self.assertIn("'installation-binding.json'", SCRIPT)
        self.assertIn('"$primary.bak"', SCRIPT)
        self.assertIn("exists but cannot be read", SCRIPT)
        self.assertLess(SCRIPT.index("Get-BoundInstallationId $bindingDirectory"),
                        SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        self.assertIn("differs from the identity this server adopted", SCRIPT)
        self.assertEqual(SCRIPT.count("-not $identityFromBinding -and"), 2)

    def test_reads_the_binding_where_the_service_will_read_it(self):
        # The service resolves Licensing:DataDirectory, else ProgramData. The installer follows the same rule
        # for the directory the service will use after this run: a configured directory is authoritative,
        # otherwise DataPath (not the ProgramData default) is where the binding is looked up.
        self.assertIn("$bindingDirectory = $dataFull", SCRIPT)
        self.assertNotIn("$bindingDirectory = $defaultDataPath", SCRIPT)
        self.assertIn("$configuredDataDirectory = Get-DataDirectoryValue $existingConfig", SCRIPT)
        self.assertIn("$dataFull = $configuredDataFull", SCRIPT)
        self.assertLess(SCRIPT.index("$dataFull = $configuredDataFull"),
                        SCRIPT.index("DataPath must be separate from and outside"))
        # An explicit DataPath that differs from the configured data directory is refused before anything changes.
        self.assertIn("$PSBoundParameters.ContainsKey('DataPath')", SCRIPT)
        self.assertIn("the requested DataPath differs", SCRIPT)
        self.assertLess(SCRIPT.index("the requested DataPath differs"),
                        SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        # A different -InstallationId can never override an adopted identity, wherever the binding lives.
        self.assertLess(SCRIPT.index("Get-BoundInstallationId $bindingDirectory"),
                        SCRIPT.index("differs from the identity this server adopted"))

    def test_carries_the_binding_when_the_update_moves_the_data_directory(self):
        # A configuration without Licensing:DataDirectory read its binding in ProgramData; when DataPath moves
        # the directory, the binding is copied there before the configuration records the new directory.
        self.assertIn("$previousBindingDirectory = $defaultDataPath", SCRIPT)
        self.assertIn("Get-BoundInstallationId $previousBindingDirectory", SCRIPT)
        self.assertIn("$bindingToCarry = $previousBindingDirectory", SCRIPT)
        self.assertIn("with different identities; refusing to choose one", SCRIPT)
        self.assertIn("Copy-Item -LiteralPath $bindingSource -Destination (Join-Path $dataFull $bindingFile)", SCRIPT)
        self.assertLess(SCRIPT.index("Copy-Item -LiteralPath $bindingSource"),
                        SCRIPT.index("Set-Blank (Get-Section $configuration 'Licensing') 'DataDirectory' $dataFull"))
        self.assertLess(SCRIPT.index("Copy-Item -LiteralPath $bindingSource"),
                        SCRIPT.index("Move-Item -LiteralPath $installFull -Destination $installBackup"))
        self.assertIn("(Get-BoundInstallationId $dataFull) -cne $boundInstallationId", SCRIPT)
        # The originals are never deleted: a rolled-back update still finds them.
        self.assertNotIn("Remove-Item -LiteralPath $bindingSource", SCRIPT)
        self.assertNotIn("Move-Item -LiteralPath $bindingSource", SCRIPT)

    def test_never_invents_an_installation_identity(self):
        self.assertNotIn("$InstallationId = [Guid]", SCRIPT)

    def test_fresh_install_opens_first_activation_for_a_limited_time(self):
        self.assertIn("Set-Missing $firstActivation 'Enabled' $true", SCRIPT)
        self.assertIn("Set-Missing $firstActivation 'EnabledUntilUtc'", SCRIPT)
        self.assertIn("Set-Missing $licensing 'DataDirectory' $dataFull", SCRIPT)

    def test_captures_original_service_state_and_restores_before_restart(self):
        self.assertLess(SCRIPT.index("$originalServiceWasRunning ="), SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        self.assertLess(
            SCRIPT.index("Move-Item -LiteralPath $installBackup -Destination $installFull"),
            SCRIPT.index("Start-Service -Name $ServiceName -ErrorAction Stop"))

    def test_validates_package_supplied_installation_identity_and_reports_real_config_path(self):
        self.assertIn("$packageConfigPath = Join-Path $resolvedPackage 'appsettings.Production.json'", SCRIPT)
        self.assertIn("package InstallationId differs from the requested identity", SCRIPT)
        self.assertIn("Package appsettings.Production.json has an invalid Provisioning.InstallationId.", SCRIPT)
        # -notmatch ignores case, and then some non-ASCII letters pass [A-Za-z]; Vendor would refuse such a code.
        self.assertEqual(SCRIPT.count("-cnotmatch $installationIdPattern"), 2)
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

    def test_refuses_a_packaged_trust_file_the_server_would_refuse_before_anything_changes(self):
        # The same strict rules as VendorTrustFile.Parse, checked in the preflight: before the preserved-keys
        # check, before the service is stopped and before anything is copied.
        self.assertIn("Assert-VendorTrustFileValid (Join-Path $resolvedPackage 'vendor-trust.json')", SCRIPT)
        self.assertLess(
            SCRIPT.index("Assert-VendorTrustFileValid (Join-Path $resolvedPackage"),
            SCRIPT.index("Assert-VendorTrustPreserved (Join-Path"))
        self.assertLess(
            SCRIPT.index("Assert-VendorTrustFileValid (Join-Path $resolvedPackage"),
            SCRIPT.index("Stop-Service -Name $ServiceName -Force"))
        self.assertIn("if ($file.Length -gt 65536)", SCRIPT)
        self.assertIn("if ($text -match '(?i)PRIVATE')", SCRIPT)
        self.assertIn("$versionToken -cne '1'", SCRIPT)
        self.assertIn("$purposes = 'licenseKeys', 'provisioningKeys', 'revocationKeys'", SCRIPT)
        self.assertIn("$key.Name -cnotmatch '^[A-Za-z0-9_-]{1,128}$'", SCRIPT)
        self.assertIn("'3059301306072a8648ce3d020106082a8648ce3d03010703420004'", SCRIPT)
        self.assertIn("$ecdsa.ImportParameters($parameters)", SCRIPT)
        self.assertIn("catch { return $false }", SCRIPT)
        self.assertNotIn("catch { return $true }", SCRIPT)
        self.assertIn("is not an ECDSA P-256 public key. Nothing was changed.", SCRIPT)

    def test_rejects_unsafe_paths_and_identifiers(self):
        self.assertIn("DataPath must be separate from and outside", SCRIPT)
        self.assertIn(r"$installationIdPattern = '\A[A-Za-z0-9._-]{8,64}\z'", SCRIPT)
        self.assertIn("$InstallationId -cnotmatch $installationIdPattern", SCRIPT)
        self.assertNotIn("[Guid]::NewGuid().ToString('D')", SCRIPT)
        self.assertIn("ServiceName must be", SCRIPT)

    def test_a_relative_data_directory_is_refused_and_a_full_one_is_kept(self):
        shell = shutil.which("pwsh") or shutil.which("powershell")
        if shell is None:
            self.skipTest("PowerShell is not available")
        start = SCRIPT.index("function Get-DataDirectoryValue")
        function = SCRIPT[start:SCRIPT.index("\nAssert-Elevated", start)]
        full = "C:\\Data\\Faranou" if os.name == "nt" else "/srv/faranou"
        for value, accepted in (("data", False), (".\\data", False), ("C:data", False), ("", True), (full, True)):
            with self.subTest(value=value):
                script = (function + "\n$c = [pscustomobject]@{ Licensing = [pscustomobject]@{ DataDirectory = '"
                          + value + "' } }\ntry { $null = Get-DataDirectoryValue $c; 'accepted' } catch { 'refused' }\n")
                output = subprocess.run([shell, "-NoProfile", "-Command", script],
                                        capture_output=True, text=True, check=True).stdout.strip()
                self.assertEqual("accepted" if accepted else "refused", output)


class CustomerInstallerPreflightTests(unittest.TestCase):
    """Runs the whole installer up to Stop-Service, which is stubbed to stop the run: nothing is installed."""

    def setUp(self):
        self.shell = shutil.which("pwsh") or shutil.which("powershell")
        if self.shell is None:
            self.skipTest("PowerShell is not available")
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = pathlib.Path(temporary.name).resolve()
        self.package = self.root / "package"
        self.install = self.root / "apps" / "customer"
        self.data = self.root / "data"
        for directory in (self.package, self.install, self.data):
            directory.mkdir(parents=True)
        (self.package / "Server.exe").write_bytes(b"")
        self.installer = self.root / "installer.ps1"
        # Elevation is the only check replaced: it needs a real Windows administrator token.
        self.installer.write_text(SCRIPT.lstrip("\ufeff").replace("\nAssert-Elevated\n", "\n"), encoding="utf-8-sig")
        # os.environ is case-insensitive on Windows while a copy of it is not: the folders are read by name here.
        names = ("SystemRoot", "ProgramFiles", "ProgramFiles(x86)", "ProgramData", "PUBLIC", "USERPROFILE")
        if os.name == "nt":
            self.folders = {name: os.environ[name] for name in names}
            self.environment = dict(os.environ)
        else:
            system = self.root / "system"
            self.folders = {name: str(system / part) for name, part in zip(names, (
                "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users/Public", "Users/operator"))}
            self.environment = {**os.environ, **self.folders}

    def run_installer(self, data_path=None, diagnostics=None, configured=None):
        def quote(value):
            return "'" + str(value).replace("'", "''") + "'"

        if configured is not None:
            (self.install / "appsettings.Production.json").write_text(
                json.dumps({"Licensing": {"DataDirectory": str(configured)}}), encoding="utf-8")
        arguments = f"-PackagePath {quote(self.package)} -InstallPath {quote(self.install)}"
        if data_path is not None:
            arguments += f" -DataPath {quote(data_path)}"
        if diagnostics is not None:
            arguments += f" -StartupDiagnosticsPath {quote(diagnostics)}"
        harness = self.root / "harness.ps1"
        harness.write_text(
            "function Get-Service { [pscustomobject]@{ Status = 'Running' } }\n"
            "function Stop-Service { throw 'REACHED-STOP-SERVICE' }\n"
            f"try {{ & {quote(self.installer)} {arguments} | Out-Null; 'completed' }} "
            "catch { $_.Exception.Message }\n", encoding="utf-8-sig")
        return subprocess.run(
            [self.shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(harness)],
            capture_output=True, text=True, check=True, env=self.environment).stdout.strip()

    def assert_accepted(self, output):
        self.assertEqual("REACHED-STOP-SERVICE", output)

    def assert_refused(self, output, reason):
        self.assertIn(reason, output)
        self.assertIn("Nothing was changed", output)
        self.assertNotIn("REACHED-STOP-SERVICE", output)

    def test_accepts_a_trailing_separator_on_the_data_directory(self):
        data = str(self.data) + os.sep
        diagnostics = self.data / "startup-diagnostics.log"
        with self.subTest("DataPath"):
            self.assert_accepted(self.run_installer(data_path=data, diagnostics=diagnostics))
        with self.subTest("Licensing:DataDirectory"):
            self.assert_accepted(self.run_installer(configured=data, diagnostics=diagnostics))

    def test_refuses_diagnostics_outside_the_data_directory_before_the_service_is_stopped(self):
        for diagnostics in (self.root / "elsewhere.log", str(self.data) + os.sep, str(self.data) + "-x.log"):
            with self.subTest(diagnostics=diagnostics):
                self.assert_refused(self.run_installer(data_path=self.data, diagnostics=diagnostics),
                                    "Startup diagnostics must be a file beneath DataPath")

    def test_refuses_a_data_directory_that_holds_more_than_the_application_data(self):
        windows = pathlib.Path(self.folders["SystemRoot"])
        users = pathlib.Path(self.folders["PUBLIC"]).parent
        cases = [
            (pathlib.Path(self.root.anchor), "root of a drive"),
            (self.install.parent, "application directory is inside it"),
            (windows, "shared system folder"),
            (windows / "Temp" / "Faranou", "inside the Windows directory"),
            (pathlib.Path(self.folders["ProgramFiles"]), "shared system folder"),
            (pathlib.Path(self.folders["ProgramFiles(x86)"]), "shared system folder"),
            (pathlib.Path(self.folders["ProgramData"]), "shared system folder"),
            (pathlib.Path(self.folders["USERPROFILE"]), "shared system folder"),
            (users, "shared system folder"),
            (users / "someone-else", "user profile folder"),
        ]
        if os.name == "nt":
            cases.append(("\\\\server\\share\\", "root of a drive or network share"))
        # On Windows the temporary install folder lies inside the real user profile, so the installer
        # reports that first; both reasons refuse the directory before anything changes.
        cases = [(directory, "application directory is inside it"
                  if reason == "shared system folder" and pathlib.Path(directory) in self.install.parents else reason)
                 for directory, reason in cases]
        for directory, reason in cases:
            with self.subTest(directory=directory, source="DataPath"):
                self.assert_refused(self.run_installer(data_path=directory), reason)
        for directory, reason in cases:
            with self.subTest(directory=directory, source="Licensing:DataDirectory"):
                self.assert_refused(self.run_installer(configured=str(directory).rstrip("\\/") + os.sep), reason)

    def test_a_space_or_dot_before_the_separator_does_not_disguise_a_shared_folder(self):
        for suffix in (" ", "."):
            data = self.folders["ProgramData"] + suffix + os.sep
            with self.subTest(suffix=suffix):
                self.assert_refused(self.run_installer(data_path=data), "shared system folder")

    def test_allows_a_dedicated_folder_below_a_shared_folder(self):
        for name in ("ProgramData", "ProgramFiles", "USERPROFILE"):
            directory = pathlib.Path(self.folders[name]) / "FaranouPreflightTest" / "Customer"
            with self.subTest(directory=directory):
                self.assert_accepted(self.run_installer(data_path=directory))


if __name__ == "__main__":
    unittest.main()
