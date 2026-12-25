using System.Text;

namespace Cluster.Services;

public sealed partial class VirshClient : IVmOperationsCommands
{
    public async Task<bool> IsNativeAutostartEnabledAsync(string uuid, CancellationToken cancellationToken)
    {
        string info = await RunAsync(["dominfo", uuid], cancellationToken);
        string? value = info.Split('\n').Select(line => line.Split(':', 2)).FirstOrDefault(parts => parts.Length == 2 && parts[0].Trim() == "Autostart")?[1].Trim();
        return value switch
        {
            "enable" => true,
            "disable" => false,
            _ => throw new InvalidOperationException("Native libvirt autostart could not be verified."),
        };
    }

    public async Task DefinePolicyAsync(string xml, CancellationToken cancellationToken)
    {
        string path = Path.Combine(Path.GetTempPath(), $"kvm-policy-{Guid.NewGuid():N}.xml");
        try
        {
            FileStreamOptions fileOptions = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (FileStream stream = new(path, fileOptions))
            await using (StreamWriter writer = new(stream, new UTF8Encoding(false)))
            {
                await writer.WriteAsync(xml.AsMemory(), cancellationToken);
            }

            await DefineAsync(path, cancellationToken);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
