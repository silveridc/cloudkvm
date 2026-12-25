using System.ComponentModel.DataAnnotations;

namespace Control.Model.Options;

public sealed class RecycleBinOptions
{
    public const string SectionName = "RecycleBin";

    [Range(1, 365)]
    public int DefaultRetentionDays { get; init; } = 7;

    // Must be explicitly enabled before expired entries are automatically purged.
    public bool AutoPurgeEnabled { get; init; }

    [Range(5, 1440)]
    public int SweepIntervalMinutes { get; init; } = 60;
}
