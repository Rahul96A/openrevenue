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

    [Range(5, 24 * 60)] public int AccessTokenMinutes { get; set; } = 480;

    public SymmetricSecurityKey GetSecurityKey() => new(Encoding.UTF8.GetBytes(SigningKey));
}
