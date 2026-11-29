using System.Security.Cryptography;
using System.Text;

namespace Nexus.Application.Common.Helpers;

/// <summary>SHA-256 hex hashing (refresh tokens, reset tokens, idempotency bodies).</summary>
public static class HashHelper
{
    public static string Sha256Hex(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
