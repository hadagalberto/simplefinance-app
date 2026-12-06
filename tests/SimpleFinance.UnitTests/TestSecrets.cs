using System.Security.Cryptography;

namespace SimpleFinance.UnitTests;

internal static class TestSecrets
{
    // Every test host in this process uses the same synthetic key with its isolated data.
    public static string TotpEncryptionKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
}
