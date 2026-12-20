using System.Security.Cryptography;
using System.Text;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Per-process challenge for the pre-login database recovery surface. Only a SHA-256 hash lives in
/// memory for validation; the plaintext is printed ONCE to this process console and is never served
/// over HTTP or written to <see cref="Microsoft.Extensions.Logging.ILogger"/>. A new process prints a new code.
/// </summary>
internal sealed class VendorDatabaseRecoveryChallenge
{
    internal const string HeaderName = "X-Faranou-Setup-Challenge";
    internal const string ConsoleHeader = "FARANO VENDOR DATABASE RECOVERY / بازیابی اتصال دیتابیس Vendor";

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private byte[]? _hash;
    private DateTimeOffset _issuedAtUtc;
    private string? _plaintext;
    private bool _printed;

    public VendorDatabaseRecoveryChallenge(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    internal VendorDatabaseRecoveryChallenge(string fixedSecretForTests) : this(TimeProvider.System)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fixedSecretForTests);
        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(fixedSecretForTests));
        _issuedAtUtc = _timeProvider.GetUtcNow();
        _plaintext = fixedSecretForTests;
    }

    /// <summary>Returns the current plaintext code (same code for 12 hours; regenerated afterwards).</summary>
    public string Issue()
    {
        lock (_sync)
        {
            var now = _timeProvider.GetUtcNow();
            if (_hash is null || _plaintext is null || now - _issuedAtUtc > Lifetime)
            {
                var plain = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))
                    .TrimEnd('=')
                    .Replace('+', '-')
                    .Replace('/', '_');
                _hash = SHA256.HashData(Encoding.UTF8.GetBytes(plain));
                _issuedAtUtc = now;
                _plaintext = plain;
            }

            return _plaintext;
        }
    }

    /// <summary>Constant-time comparison of SHA-256 hashes (fixed 32-byte length); never logs input.</summary>
    public bool TryValidate(string? presented)
    {
        if (string.IsNullOrWhiteSpace(presented))
        {
            return false;
        }

        lock (_sync)
        {
            if (_hash is null || _timeProvider.GetUtcNow() - _issuedAtUtc > Lifetime)
            {
                return false;
            }

            var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
            return CryptographicOperations.FixedTimeEquals(_hash, candidateHash);
        }
    }

    /// <summary>Prints the operator banner and plaintext code to <see cref="Console"/> exactly once per process.</summary>
    public void PrintToConsoleOnce()
    {
        string code;
        lock (_sync)
        {
            if (_printed)
            {
                return;
            }

            _printed = true;
            code = Issue();
        }

        Console.WriteLine();
        Console.WriteLine("======================================================================");
        Console.WriteLine(ConsoleHeader);
        Console.WriteLine("راهنمای اپراتور محلی — Database Recovery (pre-login, loopback only)");
        Console.WriteLine($"کد امنیتی این نشست (12 ساعت اعتبار، با Restart عوض می‌شود): / Setup challenge:");
        Console.WriteLine($"    {code}");
        Console.WriteLine($"هدر HTTP مورد نیاز مسیرهای پیش از ورود: {HeaderName}");
        Console.WriteLine("پنل بازیابی فقط از localhost (loopback) و با توکن ضدجعل کار می‌کند.");
        Console.WriteLine("Only an operator reading this local process console can obtain this code.");
        Console.WriteLine("======================================================================");
        Console.WriteLine();
    }
}
