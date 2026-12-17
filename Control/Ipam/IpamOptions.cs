using System.ComponentModel.DataAnnotations;

namespace Control.Ipam;

public sealed class IpamOptions
{
    public const string SectionName = "Ipam";

    [Range(1, 65536)]
    public int MaxRegisteredAddressesPerPool { get; set; } = 4096;

    [Range(1, 4096)]
    public int MaxInflightPerAccount { get; set; } = 256;

    [Range(1, 100)]
    public int MaxPageSize { get; set; } = 100;

    internal void Validate()
    {
        Validator.ValidateObject(this, new ValidationContext(this), true);
    }
}
