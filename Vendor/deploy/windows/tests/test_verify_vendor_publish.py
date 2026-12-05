"""Tests for the Vendor publish guard (Issue #768 phase 4).

These tests are self-contained: they build small synthetic artifacts in a temporary
directory, so they run on any machine with Python 3 and never need the .NET SDK,
SQL Server or PowerShell. The real artifact is verified in CI by the
`windows-vendor-publish` job (`Vendor/deploy/windows/verify_vendor_publish.py`).

Run locally:
    python3 -m unittest discover -s Vendor/deploy/windows/tests -p "test_*.py" -v
"""

from __future__ import annotations

import io
import json
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

TESTS_DIR = Path(__file__).resolve().parent
GUARD_DIR = TESTS_DIR.parent
REPOSITORY_ROOT = GUARD_DIR.parent.parent.parent
sys.path.insert(0, str(GUARD_DIR))

import verify_vendor_publish as guard  # noqa: E402

POLICY_PATH = GUARD_DIR / "vendor-publish-policy.json"

CLEAN_DEPENDENCIES = {
    "runtimeTarget": {"name": ".NETCoreApp,Version=v10.0/win-x64", "signature": ""},
    "targets": {
        ".NETCoreApp,Version=v10.0/win-x64": {
            "Faranou.Vendor.Host/1.0.0": {
                "runtime": {"Faranou.Vendor.Host.dll": {}},
            },
            "Faranou.Vendor.Persistence/1.0.0": {
                "runtime": {"Faranou.Vendor.Persistence.dll": {}},
            },
            "Faranou.Licensing.Contracts/1.0.0": {
                "runtime": {"Faranou.Licensing.Contracts.dll": {}},
            },
            "Pkcs11Interop/5.3.0": {
                "runtime": {"lib/net8.0/Pkcs11Interop.dll": {"assemblyVersion": "5.3.0.0"}},
            },
            "Microsoft.Extensions.Hosting.WindowsServices/10.0.15": {
                "runtime": {"lib/net10.0/Microsoft.Extensions.Hosting.WindowsServices.dll": {}},
            },
            "System.ServiceProcess.ServiceController/10.0.0": {
                "runtime": {"lib/net10.0/System.ServiceProcess.ServiceController.dll": {}},
            },
        }
    },
    "libraries": {
        "Faranou.Vendor.Host/1.0.0": {"type": "project"},
        "Faranou.Vendor.Persistence/1.0.0": {"type": "project"},
        "Faranou.Licensing.Contracts/1.0.0": {"type": "project"},
        "Pkcs11Interop/5.3.0": {"type": "package"},
        "Microsoft.Extensions.Hosting.WindowsServices/10.0.15": {"type": "package"},
        "System.ServiceProcess.ServiceController/10.0.0": {"type": "package"},
    },
}

# A literal PEM block in the repository is reported by the CI secret scanner (Gitleaks
# rule "private-key"), so the markers are assembled at runtime. The guard still sees the
# exact marker text and must reject it.
PEM_HEADER = "-----BEGIN" + " "
PEM_FOOTER = "-----END" + " "
RSA_PRIVATE_KEY_LABEL = "RSA" + " " + "PRIVATE" + " " + "KEY" + "-----"
OPENSSH_PRIVATE_KEY_LABEL = "OPENSSH" + " " + "PRIVATE" + " " + "KEY" + "-----"
FAKE_KEY_MATERIAL = "FAKEKEYMATERIALFORTESTONLY"


def private_key_block(label: str) -> bytes:
    return f"{PEM_HEADER}{label}\n{FAKE_KEY_MATERIAL}\n{PEM_FOOTER}{label}\n".encode()


# The official install/upgrade script travels with the release package (D-136 decision 6);
# the content here is only a stand-in for the real file.
DEPLOY_SCRIPT_CONTENT = (
    "# Farano official install/upgrade script (test stand-in)\n"
    "param([string]$Product, [string]$PackageDirectory, [string]$InstallDirectory)\n"
    "Write-Host \"Upgrading the database with the new package before activating it.\"\n"
).encode()

LOCAL_INDEX_HTML = (
    '<!doctype html><html dir="rtl" lang="fa"><head>'
    '<link rel="stylesheet" href="/assets/app-abc123.css"></head>'
    '<body><div id="root"></div><script type="module" src="/assets/app-abc123.js"></script></body></html>'
)


def default_files() -> dict[str, bytes]:
    return {
        "Faranou.Vendor.Host.dll": b"MZ-vendor-host-binary",
        "Faranou.Vendor.Host.exe": b"MZ-apphost-binary",
        "Faranou.Vendor.Host.runtimeconfig.json": json.dumps(
            {"runtimeOptions": {"tfm": "net10.0", "frameworks": [{"name": "Microsoft.AspNetCore.App"}]}}
        ).encode(),
        "Faranou.Vendor.Host.deps.json": json.dumps(CLEAN_DEPENDENCIES).encode(),
        "Faranou.Vendor.Persistence.dll": b"MZ-vendor-persistence-binary",
        "Faranou.Licensing.Contracts.dll": b"MZ-licensing-contracts-binary",
        "Pkcs11Interop.dll": b"MZ-pkcs11-binary",
        "Microsoft.Extensions.Hosting.WindowsServices.dll": b"MZ-windowsservices-binary",
        "System.ServiceProcess.ServiceController.dll": b"MZ-servicecontroller-binary",
        "Update-FaranoInstallation.ps1": DEPLOY_SCRIPT_CONTENT,
        "wwwroot/index.html": LOCAL_INDEX_HTML.encode(),
        "wwwroot/assets/app-abc123.js": b"console.log('vendor');",
        "wwwroot/assets/app-abc123.css": b"body{color:#111}",
    }


def write_artifact(root: Path, files: dict[str, bytes] | None = None) -> None:
    payload = default_files()
    if files:
        payload.update(files)
    for relative, content in payload.items():
        target = root / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)


def remove_file(root: Path, relative: str) -> None:
    (root / relative).unlink()


class VendorPublishGuardTests(unittest.TestCase):
    def setUp(self) -> None:
        self.policy = guard.load_policy(POLICY_PATH)
        self._temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self._temporary.cleanup)
        self.root = Path(self._temporary.name) / "artifact"
        self.root.mkdir()
        write_artifact(self.root)

    def codes(self) -> set[str]:
        violations, _ = guard.verify(self.root, self.policy)
        return {violation.code for violation in violations}

    def paths(self) -> set[str]:
        violations, _ = guard.verify(self.root, self.policy)
        return {violation.path for violation in violations}

    # --- happy path -----------------------------------------------------------------

    def test_clean_artifact_is_accepted(self):
        violations, inventory = guard.verify(self.root, self.policy)
        self.assertEqual([], [violation.render() for violation in violations])
        self.assertIsNotNone(inventory)
        assert inventory is not None
        self.assertEqual(len(default_files()), inventory["fileCount"])
        self.assertEqual("win-x64", inventory["runtimeIdentifier"])

    def test_runtime_target_native_asset_is_accounted(self):
        # Native RID assets (for example the SqlClient SNI DLL) are referenced through
        # runtimeTargets, not runtime; the guard must accept that shape.
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        target = dependencies["targets"][".NETCoreApp,Version=v10.0/win-x64"]
        target["Microsoft.Data.SqlClient/6.1.1"] = {
            "runtimeTargets": {
                "runtimes/win-x64/native/Microsoft.Data.SqlClient.SNI.dll": {"assetType": "native"}
            }
        }
        dependencies["libraries"]["Microsoft.Data.SqlClient/6.1.1"] = {"type": "package"}
        write_artifact(
            self.root,
            {
                "Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode(),
                "Microsoft.Data.SqlClient.SNI.dll": b"MZ-sni-native",
            },
        )
        violations, _ = guard.verify(self.root, self.policy)
        self.assertEqual([], [violation.render() for violation in violations])

    # --- required files ------------------------------------------------------------

    def test_missing_required_file_is_rejected(self):
        remove_file(self.root, "Faranou.Vendor.Host.dll")
        self.assertIn("missing_required_file", self.codes())

    def test_missing_stylesheet_is_rejected(self):
        remove_file(self.root, "wwwroot/assets/app-abc123.css")
        self.assertIn("missing_required_pattern", self.codes())

    def test_empty_artifact_is_rejected(self):
        empty = Path(self._temporary.name) / "empty"
        empty.mkdir()
        codes = {violation.code for violation in guard.verify(empty, self.policy)[0]}
        self.assertIn("artifact_empty", codes)
        self.assertIn("missing_required_file", codes)

    def test_missing_artifact_directory_is_rejected(self):
        missing = Path(self._temporary.name) / "does-not-exist"
        codes = {violation.code for violation in guard.verify(missing, self.policy)[0]}
        self.assertEqual({"artifact_missing"}, codes)

    # --- deployment script allow-list (D-136) ---------------------------------------

    def test_missing_deployment_script_is_rejected(self):
        remove_file(self.root, "Update-FaranoInstallation.ps1")
        codes = self.codes()
        self.assertIn("missing_required_file", codes)

    def test_unlisted_powershell_script_is_rejected(self):
        write_artifact(self.root, {"Install-Farano-Update.ps1": b"Write-Host 'not the official script'\n"})
        self.assertIn("unlisted_script", self.codes())
        self.assertIn("Install-Farano-Update.ps1", self.paths())

    def test_nested_copy_of_the_official_script_is_rejected(self):
        # Only the root-level script named in the policy may ship; a nested copy is an injection.
        write_artifact(
            self.root,
            {"wwwroot/assets/Update-FaranoInstallation.ps1": DEPLOY_SCRIPT_CONTENT},
        )
        violations, _ = guard.verify(self.root, self.policy)
        self.assertIn(
            "wwwroot/assets/Update-FaranoInstallation.ps1",
            {violation.path for violation in violations if violation.code == "unlisted_script"},
        )

    def test_injected_batch_and_shell_scripts_are_rejected(self):
        write_artifact(
            self.root,
            {
                "upgrade.bat": b"@echo off\r\ndotnet Faranou.Vendor.Host.dll upgrade-database\r\n",
                "upgrade.sh": b"#!/bin/sh\ndotnet Faranou.Vendor.Host.dll upgrade-database\n",
            },
        )
        violations, _ = guard.verify(self.root, self.policy)
        rejected = {violation.path for violation in violations if violation.code == "unlisted_script"}
        self.assertEqual({"upgrade.bat", "upgrade.sh"}, rejected)

    def test_script_with_private_key_is_still_rejected(self):
        write_artifact(
            self.root,
            {"Update-FaranoInstallation.ps1": DEPLOY_SCRIPT_CONTENT + private_key_block(RSA_PRIVATE_KEY_LABEL)},
        )
        self.assertIn("content_private_key", self.codes())

    def test_policy_without_the_script_allow_list_is_rejected(self):
        document = json.loads(POLICY_PATH.read_text(encoding="utf-8"))
        document.pop("allowedDeployScripts")
        broken = Path(self._temporary.name) / "policy-no-scripts.json"
        broken.write_text(json.dumps(document), encoding="utf-8")
        with self.assertRaises(ValueError):
            guard.load_policy(broken)

    def test_policy_declares_the_shipped_deployment_script_only(self):
        document = json.loads(POLICY_PATH.read_text(encoding="utf-8"))
        self.assertEqual(["Update-FaranoInstallation.ps1"], document["allowedDeployScripts"])
        self.assertIn("Update-FaranoInstallation.ps1", document["requiredFiles"])

    # --- Customer boundary (D-041) --------------------------------------------------

    def test_customer_assembly_is_rejected_by_name(self):
        write_artifact(self.root, {"Server.dll": b"MZ-customer-server"})
        self.assertIn("denied_assembly", self.codes())
        self.assertIn("Server.dll", self.paths())

    def test_customer_assembly_in_dependency_manifest_is_rejected(self):
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        dependencies["libraries"]["Faranou.Server/1.0.0"] = {"type": "project"}
        write_artifact(self.root, {"Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode()})
        self.assertIn("denied_dependency", self.codes())

    def test_reference_assembly_entries_are_declared_explicitly(self):
        # The SDK records Faranou.*.Reference libraries in deps.json; they are named in the
        # policy one by one rather than allowed through a wildcard.
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        for reference in (
            "Faranou.Vendor.Host.Reference/1.0.0",
            "Faranou.Vendor.Persistence.Reference/1.0.0",
            "Faranou.Licensing.Contracts.Reference/1.0.0",
        ):
            dependencies["libraries"][reference] = {"type": "project"}
        write_artifact(self.root, {"Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode()})
        violations, _ = guard.verify(self.root, self.policy)
        self.assertEqual([], [violation.render() for violation in violations])

    def test_transitive_native_runtime_is_allowed_by_name(self):
        # Microsoft.Data.SqlClient ships the MSAL native runtime; it is allowed by its exact
        # name and must still be referenced by deps.json.
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        target = dependencies["targets"][".NETCoreApp,Version=v10.0/win-x64"]
        target["Microsoft.Identity.Client/4.0.0"] = {
            "runtimeTargets": {"runtimes/win-x64/native/msalruntime.dll": {"assetType": "native"}}
        }
        dependencies["libraries"]["Microsoft.Identity.Client/4.0.0"] = {"type": "package"}
        write_artifact(
            self.root,
            {
                "Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode(),
                "msalruntime.dll": b"MZ-msal-native",
            },
        )
        violations, _ = guard.verify(self.root, self.policy)
        self.assertEqual([], [violation.render() for violation in violations])

    def test_deny_wins_over_allow_prefix(self):
        # A Customer assembly renamed into the Microsoft.* namespace must still fail:
        # the name is not enough, the DLL must also be referenced by deps.json.
        write_artifact(self.root, {"Microsoft.Faranou.Server.dll": b"MZ-renamed-customer"})
        codes = self.codes()
        self.assertIn("unaccounted_assembly", codes)

    def test_unknown_third_party_dependency_is_rejected(self):
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        dependencies["libraries"]["Contoso.SecretSauce/1.0.0"] = {"type": "package"}
        write_artifact(self.root, {"Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode()})
        self.assertIn("unlisted_dependency", self.codes())

    def test_denied_prefix_dependency_is_rejected(self):
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        dependencies["libraries"]["Template.Core/1.0.0"] = {"type": "package"}
        write_artifact(self.root, {"Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode()})
        self.assertIn("denied_dependency", self.codes())

    def test_unlisted_assembly_is_rejected(self):
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        dependencies["libraries"]["SomeVendor.Toolkit/2.0.0"] = {"type": "package"}
        target = dependencies["targets"][".NETCoreApp,Version=v10.0/win-x64"]
        target["SomeVendor.Toolkit/2.0.0"] = {"runtime": {"lib/net10.0/SomeVendor.Toolkit.dll": {}}}
        write_artifact(
            self.root,
            {
                "Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode(),
                "SomeVendor.Toolkit.dll": b"MZ-third-party",
            },
        )
        self.assertIn("unlisted_assembly", self.codes())

    def test_unaccounted_assembly_is_rejected(self):
        write_artifact(self.root, {"Microsoft.Extensions.Caching.Memory.dll": b"MZ-injected"})
        self.assertIn("unaccounted_assembly", self.codes())

    def test_extra_executable_is_rejected(self):
        write_artifact(self.root, {"tools/migrator.exe": b"MZ-tool"})
        self.assertIn("denied_executable", self.codes())

    # --- development leftovers and configuration ------------------------------------

    def test_source_file_is_rejected(self):
        write_artifact(self.root, {"Vendor.Host/Program.cs": b"class Program {}"})
        self.assertTrue({"denied_path_segment", "denied_extension"} & self.codes())

    def test_source_tree_directory_is_rejected(self):
        write_artifact(self.root, {"Vendor.Web/src/App.tsx": b"export default 1;"})
        self.assertIn("denied_path_segment", self.codes())

    def test_development_directory_is_rejected(self):
        write_artifact(self.root, {"node_modules/left-pad/index.js": b"module.exports = 1;"})
        self.assertIn("denied_path_segment", self.codes())

    def test_launch_settings_is_rejected(self):
        write_artifact(self.root, {"Properties/launchSettings.json": b"{}"})
        codes = self.codes()
        self.assertTrue({"denied_path_segment", "denied_file_name"} & codes)

    def test_build_generated_static_asset_manifest_is_allowed(self):
        # The Web SDK can emit a static-asset runtime manifest next to the host; it is
        # build metadata, not configuration, and is accepted by its exact suffix only.
        write_artifact(self.root, {"Faranou.Vendor.Host.staticwebassets.runtime.json": b"{}"})
        violations, _ = guard.verify(self.root, self.policy)
        self.assertEqual([], [violation.render() for violation in violations])

    def test_application_settings_is_rejected(self):
        write_artifact(self.root, {"appsettings.Production.json": b'{"AllowedHosts":"*"}'})
        self.assertIn("denied_json_file", self.codes())

    def test_debug_symbols_are_rejected(self):
        write_artifact(self.root, {"Faranou.Vendor.Host.pdb": b"symbols"})
        self.assertIn("denied_extension", self.codes())

    def test_linux_native_library_is_rejected(self):
        write_artifact(self.root, {"libe_sqlite3.so": b"\x7fELF"})
        self.assertIn("denied_extension", self.codes())

    def test_web_config_is_rejected(self):
        write_artifact(self.root, {"web.config": b"<configuration />"})
        self.assertIn("denied_file_name", self.codes())

    # --- secret material -----------------------------------------------------------

    def test_private_key_extension_is_rejected(self):
        write_artifact(self.root, {"vendor-signing.key": b"not-a-real-key"})
        self.assertIn("denied_extension", self.codes())

    def test_renamed_private_key_is_rejected_by_content(self):
        write_artifact(self.root, {"notes.txt": private_key_block(RSA_PRIVATE_KEY_LABEL)})
        self.assertIn("content_private_key", self.codes())

    def test_private_key_marker_inside_binary_file_is_rejected(self):
        write_artifact(
            self.root,
            {"Pkcs11Interop.dll": b"MZ\x00\x01" + private_key_block(OPENSSH_PRIVATE_KEY_LABEL)},
        )
        codes = self.codes()
        self.assertIn("content_private_key", codes)

    def test_connection_string_in_runtime_config_is_rejected(self):
        config = {
            "runtimeOptions": {"tfm": "net10.0"},
            "ConnectionStrings": {"VendorDb": "Server=db;Database=Vendor;User Id=sa;Password=Sup3rSecret!"},
        }
        write_artifact(self.root, {"Faranou.Vendor.Host.runtimeconfig.json": json.dumps(config).encode()})
        self.assertIn("content_configuration_secret", self.codes())

    def test_customer_configuration_marker_is_rejected(self):
        dependencies = json.loads(json.dumps(CLEAN_DEPENDENCIES))
        dependencies["note"] = "FARANO_CUSTOMER_ConnectionStrings__Database"
        write_artifact(self.root, {"Faranou.Vendor.Host.deps.json": json.dumps(dependencies).encode()})
        self.assertIn("content_forbidden", self.codes())

    def test_external_asset_reference_in_page_is_rejected(self):
        remote = '<html><head><script src="https://cdn.example.com/app.js"></script></head></html>'
        write_artifact(self.root, {"wwwroot/index.html": remote.encode()})
        self.assertIn("content_external_asset", self.codes())

    # --- inventory evidence ---------------------------------------------------------

    def test_inventory_records_hashes_and_detects_tampering(self):
        inventory_path = Path(self._temporary.name) / "inventory.json"
        violations, inventory = guard.verify(self.root, self.policy, inventory_path=inventory_path)
        self.assertEqual([], [violation.render() for violation in violations])
        self.assertTrue(inventory_path.is_file())
        recorded = json.loads(inventory_path.read_text(encoding="utf-8"))
        self.assertEqual(len(recorded["files"]), recorded["fileCount"])
        self.assertTrue(all(len(entry["sha256"]) == 64 for entry in recorded["files"]))

        (self.root / "wwwroot/assets/app-abc123.js").write_bytes(b"console.log('tampered');")
        tampered, _ = guard.verify(self.root, self.policy, expected_inventory=inventory_path)
        self.assertIn("inventory_hash_mismatch", {violation.code for violation in tampered})

    def test_inventory_detects_extra_and_missing_files(self):
        inventory_path = Path(self._temporary.name) / "inventory.json"
        guard.verify(self.root, self.policy, inventory_path=inventory_path)

        (self.root / "wwwroot/assets/added.js").write_bytes(b"console.log('added');")
        extra, _ = guard.verify(self.root, self.policy, expected_inventory=inventory_path)
        self.assertIn("inventory_extra_file", {violation.code for violation in extra})

        (self.root / "wwwroot/assets/added.js").unlink()
        remove_file(self.root, "wwwroot/assets/app-abc123.css")
        missing, _ = guard.verify(self.root, self.policy, expected_inventory=inventory_path)
        codes = {violation.code for violation in missing}
        self.assertIn("inventory_missing_file", codes)

    # --- policy integrity -----------------------------------------------------------

    def test_policy_rejects_unknown_schema_version(self):
        document = json.loads(POLICY_PATH.read_text(encoding="utf-8"))
        document["schemaVersion"] = 99
        broken = Path(self._temporary.name) / "policy-v99.json"
        broken.write_text(json.dumps(document), encoding="utf-8")
        with self.assertRaises(ValueError):
            guard.load_policy(broken)

    def test_policy_requires_every_key(self):
        document = json.loads(POLICY_PATH.read_text(encoding="utf-8"))
        document.pop("requiredFiles")
        broken = Path(self._temporary.name) / "policy-incomplete.json"
        broken.write_text(json.dumps(document), encoding="utf-8")
        with self.assertRaises(ValueError):
            guard.load_policy(broken)

    def test_policy_itself_is_valid_and_versioned(self):
        document = json.loads(POLICY_PATH.read_text(encoding="utf-8"))
        self.assertEqual(1, document["schemaVersion"])
        self.assertEqual("win-x64", document["runtimeIdentifier"])
        self.assertIn("Faranou.Vendor.Host", document["allowedAssemblies"])
        self.assertIn("Server", document["deniedAssemblies"])

    # --- guard independence from the Customer guard ---------------------------------

    def test_vendor_policy_is_not_the_customer_allow_list(self):
        customer_allow_list = REPOSITORY_ROOT / "scripts" / "lib" / "publish-assembly-allowlist.txt"
        self.assertTrue(customer_allow_list.is_file(), "Customer G2 allow-list must still exist")
        policy_text = POLICY_PATH.read_text(encoding="utf-8")
        self.assertNotIn("Customer publish allow-list is the only list", policy_text)
        self.assertTrue(POLICY_PATH.is_relative_to(REPOSITORY_ROOT / "Vendor"))

    def test_guard_never_references_the_customer_guard(self):
        source = (GUARD_DIR / "verify_vendor_publish.py").read_text(encoding="utf-8")
        self.assertNotIn("publish-assembly-allowlist", source)
        self.assertNotIn("publish-output.sh", source)
        self.assertNotIn("scripts/lib", source)

    # --- CLI contract ---------------------------------------------------------------

    def run_cli(self, arguments: list[str]) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = guard.main(arguments)
        return code, out.getvalue(), err.getvalue()

    def test_cli_accepts_clean_artifact_and_writes_inventory(self):
        inventory_path = Path(self._temporary.name) / "cli-inventory.json"
        code, out, _ = self.run_cli(
            ["--artifact", str(self.root), "--policy", str(POLICY_PATH), "--write-inventory", str(inventory_path)]
        )
        self.assertEqual(guard.EXIT_OK, code)
        self.assertIn("ACCEPTED", out)
        self.assertTrue(inventory_path.is_file())

    def test_cli_rejects_violation_with_ascii_guidance(self):
        write_artifact(self.root, {"Server.dll": b"MZ-customer"})
        code, _, err = self.run_cli(["--artifact", str(self.root), "--policy", str(POLICY_PATH)])
        self.assertEqual(guard.EXIT_VIOLATION, code)
        self.assertIn("REJECTED", err)
        self.assertIn("never weaken the guard", err)
        self.assertTrue(err.isascii(), "guard diagnostics must stay ASCII for any console code page")

    def test_cli_returns_usage_error_for_broken_policy(self):
        broken = Path(self._temporary.name) / "broken.json"
        broken.write_text("{ not json", encoding="utf-8")
        code, _, err = self.run_cli(["--artifact", str(self.root), "--policy", str(broken)])
        self.assertEqual(guard.EXIT_USAGE, code)
        self.assertIn("not valid JSON", err)


if __name__ == "__main__":
    unittest.main()
