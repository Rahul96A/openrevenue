using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace OpenRevenue.Infrastructure.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public const int MinimumKeyBytes = 32;

    [Required] public string Issuer { get; set; } = "openrevenue";
    [Required] public string Audience { get; set; } = "openrevenue-web";

    /// <summary>HMAC-SHA256 key, at least 32 bytes. Supply via user-secrets or the JWT__SigningKey env var — never commit it.</summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>
    /// When no <see cref="SigningKey"/> is configured: a file that holds a generated key, created on first start and
    /// reused afterwards (docker compose keeps it on a named volume), so sessions survive restarts without a committed secret.
    /// </summary>
    public string? KeyFile { get; set; }

    [Range(5, 24 * 60)] public int AccessTokenMinutes { get; set; } = 480;

    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));

    /// <summary>Reads the key from <paramref name="path"/>, creating a random 48-byte key there if the file doesn't exist.</summary>
    public static string LoadOrCreateKeyFile(string path)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (Encoding.UTF8.GetByteCount(existing) >= MinimumKeyBytes) return existing;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
        File.WriteAllText(path, key);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); // owner-only
        }

        return key;
    }
}
