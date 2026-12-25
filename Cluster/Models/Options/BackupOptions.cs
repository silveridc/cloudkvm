namespace Cluster.Models.Options;

public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    public bool Enabled { get; init; } = true;

    public string BackupDirectory { get; init; } = "/var/lib/kvmcontrol/backups";

    public int MaxBackupsPerVm { get; init; } = 30;
}
