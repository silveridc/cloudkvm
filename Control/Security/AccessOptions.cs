namespace Control.Security;

public sealed class AccessOptions
{
    public const string SectionName = "Access";

    public string BootstrapUserName { get; set; } = string.Empty;

    public string BootstrapPassword { get; set; } = string.Empty;

    public string BootstrapDisplayName { get; set; } = string.Empty;
}
