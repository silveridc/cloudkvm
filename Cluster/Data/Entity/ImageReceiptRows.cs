using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Cluster.Data.Entity;

[Table("kvm_image_transfer_lock")]
[PrimaryKey(nameof(Id))]
public sealed class ImageTransferLockRow
{
    [Column("id", TypeName = "int")]
    public int Id { get; set; }
}

[Table("kvm_image_receipts")]
[PrimaryKey(nameof(UploadId))]
public sealed class ImageReceiptRow
{
    [Column("upload_id", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string UploadId { get; set; } = string.Empty;

    [Column("attempt_id", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string AttemptId { get; set; } = string.Empty;

    [Column("version_id", TypeName = "varchar(32)")]
    [MaxLength(32)]
    public string VersionId { get; set; } = string.Empty;

    [Column("state", TypeName = "varchar(16)")]
    [MaxLength(16)]
    public string State { get; set; } = string.Empty;

    [Column("reserved_bytes", TypeName = "bigint")]
    public long ReservedBytes { get; set; }

    [Column("revision", TypeName = "bigint")]
    public long Revision { get; set; }

    [Column("updated_at", TypeName = "datetime(6)")]
    public DateTime UpdatedAt { get; set; }

    [Column("receipt_json", TypeName = "longtext")]
    public string ReceiptJson { get; set; } = string.Empty;
}
