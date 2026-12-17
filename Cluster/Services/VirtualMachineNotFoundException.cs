namespace Cluster.Services;

public sealed class VirtualMachineNotFoundException(string name) : Exception($"Virtual machine '{name}' was not found.")
{
    public string Name { get; } = name;
}
