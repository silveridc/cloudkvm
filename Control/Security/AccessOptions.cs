using System.ComponentModel.DataAnnotations;

namespace Control.Security;

public sealed class AccessOptions
{
    public const string SectionName = "Access";

    [Range(8, 128)]
    public int MinimumPasswordLength { get; set; } = 12;

    public string BootstrapUserName { get; set; } = string.Empty;

    public string BootstrapPassword { get; set; } = string.Empty;

    public string BootstrapDisplayName { get; set; } = string.Empty;
}
