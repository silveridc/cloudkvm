using System.ComponentModel.DataAnnotations;

namespace Control.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    [Required]
    [StringLength(128, MinimumLength = 1)]
    public string Issuer { get; set; } = "KvmControl";

    [Required]
    [StringLength(128, MinimumLength = 1)]
    public string Audience { get; set; } = "KvmControl.Admin";

    public string SigningKey { get; set; } = string.Empty;

    [Range(1, 168)]
    public int ExpirationHours { get; set; } = 12;
}
