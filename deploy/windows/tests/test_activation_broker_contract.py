import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).parents[3]
BROKER = (ROOT / "Server/Infrastructure/Licensing/LocalCustomerActivationBroker.cs").read_text(encoding="utf-8")
CLIENT = (pathlib.Path(__file__).parents[1] / "Invoke-FaranouCustomerActivation.ps1").read_text(encoding="utf-8")


class ActivationBrokerContractTests(unittest.TestCase):
    def test_pipe_has_local_admin_and_service_sid_acl_and_rejects_remote_clients(self):
        self.assertIn('D:P(A;;GA;;;BA)(A;;GA;;;{serviceSid})', BROKER)
        self.assertIn("PipeRejectRemoteClients = 0x00000008", BROKER)
        self.assertIn("CreateNamedPipe(", BROKER)
        self.assertIn("S-1-5-80-", BROKER)

    def test_impersonated_windows_identity_is_authorized_before_activation(self):
        self.assertIn("pipe.RunAsClient", BROKER)
        self.assertIn("WindowsIdentity.GetCurrent()", BROKER)
        self.assertIn("IsInRole(WindowsBuiltInRole.Administrator)", BROKER)
        self.assertIn('"activation_pipe_forbidden"', BROKER)
        self.assertLess(BROKER.index("if (!isAdministrator)"), BROKER.index("activation.ActivateAsync("))

    def test_pipe_client_identity_is_checked_before_any_bundle_bytes_are_sent(self):
        self.assertIn("GetNamedPipeServerProcessId", CLIENT)
        self.assertIn("Win32_Service -Filter \"ProcessId=$serverPid\"", CLIENT)
        self.assertIn("NT SERVICE\\$ServiceName", CLIENT)
        self.assertIn("server executable does not match", CLIENT)
        self.assertLess(CLIENT.index("GetServerProcessId($pipe.SafePipeHandle)"), CLIENT.index("$pipe.Write($length"))

    def test_broker_reads_pipe_prefix_before_impersonating_the_client(self):
        self.assertLess(BROKER.index("ReadExactlyAsync(frameLength"), BROKER.index("pipe.RunAsClient"))
        self.assertLess(BROKER.index("if (!isAdministrator)"), BROKER.index("ReadExactlyAsync(body"))

    def test_broker_delegates_to_existing_activation_orchestrator(self):
        self.assertIn("GetRequiredService<CustomerActivationService>()", BROKER)
        self.assertIn("activation.ActivateAsync(", BROKER)
        self.assertNotIn("DatabaseConnectionSettingsStore", BROKER)

    def test_two_phase_challenge_is_bound_and_single_use(self):
        registry = (ROOT / "Server/Infrastructure/Licensing/ActivationChallengeRegistry.cs").read_text(encoding="utf-8")
        self.assertIn('Operation, "challenge"', BROKER)
        self.assertIn('Operation, "activate"', BROKER)
        self.assertIn("RandomNumberGenerator.GetBytes(32)", registry)
        self.assertIn("SHA256.HashData", registry)
        self.assertIn("InstallationId", registry)
        self.assertIn("CallerSid", registry)
        self.assertIn("FixedTimeEquals", registry)
        self.assertIn("entries.Remove(requestId)", registry)
        self.assertIn("TimeSpan.FromMinutes(2)", registry)

    def test_reject_remote_clients_stays_in_the_pipe_mode_argument(self):
        # CreateNamedPipeW(lpName, dwOpenMode, dwPipeMode, ...): the remote-client modes are
        # documented dwPipeMode flags. Putting PIPE_REJECT_REMOTE_CLIENTS into dwOpenMode makes the
        # call fail (dwOpenMode accepts only access modes and FILE_FLAG_*), the broker never listens,
        # and every activation attempt times out. Pin the documented placement.
        invocation = re.search(r"CreateNamedPipe\s*\((.*?)\);", BROKER, re.DOTALL)
        self.assertIsNotNone(invocation, "CreateNamedPipe invocation must be present")
        arguments = [argument.strip() for argument in invocation.group(1).split(",")]
        self.assertEqual(len(arguments), 8, "CreateNamedPipe must keep its eight native arguments")
        self.assertEqual(arguments[1], "PipeAccessDuplex | FileFlagOverlapped")
        self.assertEqual(arguments[2], "PipeTypeByte | PipeReadModeByte | PipeWait | PipeRejectRemoteClients")

    def test_protocol_is_length_bounded_and_uses_single_connection_instance(self):
        self.assertIn("MaximumRequestBytes = 1_048_576", BROKER)
        self.assertIn("if (length is < 1 or > MaximumRequestBytes)", BROKER)
        self.assertIn("PipeRejectRemoteClients", BROKER)
        self.assertIn("maxInstances", BROKER)
        self.assertIn("MaximumRequestBytes + sizeof(int)", BROKER)
        activation = (ROOT / "Server/Infrastructure/Licensing/CustomerActivationService.cs").read_text(encoding="utf-8")
        self.assertIn("SemaphoreSlim ProcessGate", activation)
        lock = (ROOT / "Server/Infrastructure/Licensing/ActivationSqlLock.cs").read_text(encoding="utf-8")
        self.assertIn("sp_getapplock", lock)
        self.assertIn("ActivationSqlLock.TryAcquireAsync", activation)

    def test_operator_client_uses_named_pipe_and_never_http_or_browser_storage(self):
        self.assertIn("NamedPipeClientStream", CLIENT)
        self.assertIn("[Security.Principal.WindowsBuiltInRole]::Administrator", CLIENT)
        self.assertNotIn("HttpClient", CLIENT)
        self.assertNotIn("localStorage", CLIENT)
        self.assertNotIn("localhost:", CLIENT)


if __name__ == "__main__":
    unittest.main()
