using Cluster.Interface;
using Cluster.Models.Options;
using Cluster.Persistence;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Cluster.Services;

public static class FullAdoptionSafety
{
    private static readonly string[] _protectedRoots = ["/proc", "/sys", "/dev", "/etc", "/usr", "/bin", "/sbin", "/run"];

    public static async Task<(IReadOnlyList<FullAdoptionResource> Resources, IReadOnlyList<VirtualMachineAdoptionStorageResource> Display)> InspectAsync(
        VirshDomainDefinition definition,
        string baseImageDirectory,
        IVirshClient virshClient,
        CancellationToken cancellationToken)
    {
        List<FullAdoptionResource> resources = new();
        foreach (VirshDomainDisk disk in definition.Disks)
        {
            string path = disk.SourceFile ?? string.Empty;
            string kind = $"{disk.Device}:{disk.SourceType}:{(disk.ReadOnly ? "ro" : "rw")}";
            string reason = "This storage device is retained and will not be deleted or resized.";
            string identity = string.Empty;
            bool managed = false;
            bool canResize = false;
            if (disk.Device == "disk" && disk.SourceType == "file" && !disk.ReadOnly && disk.SourceFile is not null)
            {
                if (!string.Equals(disk.DriverType, "qcow2", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(disk.DriverType, "raw", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Only raw and qcow2 files can be considered for ownership.";
                }
                else if (!TryGetStrictCanonicalPath(disk.SourceFile, out string canonicalPath))
                {
                    reason = "Storage paths with dot segments or non-canonical aliases are retained.";
                }
                else if (IsProtectedPath(canonicalPath) || IsWithin(canonicalPath, baseImageDirectory))
                {
                    reason = "System paths and configured base-image storage are never owned.";
                }
                else
                {
                    path = canonicalPath;
                    try
                    {
                        identity = AdoptionFileIdentity.Read(path);
                        string actualFormat = await virshClient.GetDiskImageFormatAsync(path, cancellationToken);
                        if (!string.Equals(actualFormat, disk.DriverType, StringComparison.OrdinalIgnoreCase))
                        {
                            reason = "The file format does not match the libvirt disk declaration; storage is retained.";
                            identity = string.Empty;
                            resources.Add(new FullAdoptionResource(disk.TargetDevice, path, kind, disk.DriverType ?? string.Empty, false, false, reason, identity));
                            continue;
                        }

                        if (await virshClient.HasExternalDomainReferenceAsync(path, definition.Uuid, cancellationToken))
                        {
                            reason = "Another libvirt domain references this file; it is retained.";
                            identity = string.Empty;
                        }
                        else if (string.Equals(actualFormat, "qcow2", StringComparison.OrdinalIgnoreCase))
                        {
                            IReadOnlyList<string> chain = await virshClient.GetDiskBackingChainAsync(path, cancellationToken);
                            if (chain.Count != 1 || !PathEquals(chain[0], path))
                            {
                                reason = "Images with backing chains are retained to protect shared base files.";
                                identity = string.Empty;
                            }
                            else
                            {
                                bool snapshots = await virshClient.GetDiskImageHasSnapshotsAsync(path, cancellationToken);
                                managed = true;
                                canResize = !snapshots;
                                reason = snapshots ? "The exclusive file is owned, but disk snapshots prevent resize." : string.Empty;
                            }
                        }
                        else
                        {
                            managed = true;
                            canResize = true;
                            reason = string.Empty;
                        }
                    }
                    catch (Exception exception) when (exception is InvalidOperationException or VirshCommandException or IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        identity = string.Empty;
                        reason = "A regular, exclusive file identity could not be verified; storage is retained.";
                    }
                }
            }

            resources.Add(new FullAdoptionResource(disk.TargetDevice, path, kind, disk.DriverType ?? string.Empty, managed, canResize, reason, identity));
        }

        if (definition.NvramPath is { Length: > 0 } nvram)
        {
            string path = nvram;
            bool managed = false;
            string identity = string.Empty;
            string reason = "NVRAM is retained because exclusive file ownership could not be verified.";
            if (!TryGetStrictCanonicalPath(nvram, out string canonicalNvramPath))
            {
                reason = "NVRAM paths with dot segments or non-canonical aliases are retained.";
            }
            else if (IsProtectedPath(canonicalNvramPath) || IsWithin(canonicalNvramPath, baseImageDirectory))
            {
                reason = "System paths and configured base-image storage are never owned.";
            }
            else
            {
                path = canonicalNvramPath;
                try
                {
                    identity = AdoptionFileIdentity.Read(path);
                    if (await virshClient.HasExternalDomainReferenceAsync(path, definition.Uuid, cancellationToken))
                    {
                        identity = string.Empty;
                        reason = "Another libvirt domain references this NVRAM file; it is retained.";
                    }
                    else
                    {
                        managed = true;
                        reason = string.Empty;
                    }
                }
                catch (Exception exception) when (exception is InvalidOperationException or VirshCommandException or IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    identity = string.Empty;
                    reason = "NVRAM must be a regular exclusive file to be owned.";
                }
            }

            resources.Add(new FullAdoptionResource("nvram", path, "nvram", "raw", managed, false, reason, identity));
        }

        foreach (IGrouping<string, FullAdoptionResource> duplicate in resources.Where(resource => resource.Path.Length > 0).GroupBy(resource => GetReferencePathKey(resource.Path), PathComparer()))
        {
            if (duplicate.Count() > 1)
            {
                foreach (FullAdoptionResource resource in duplicate.ToArray())
                {
                    int index = resources.IndexOf(resource);
                    resources[index] = resource with { Managed = false, CanResize = false, Identity = string.Empty, Reason = "The same file is attached more than once; it is retained." };
                }
            }
        }

        return (resources, resources.Select(ToDisplay).ToArray());
    }

    public static string Fingerprint(IReadOnlyList<FullAdoptionResource> resources)
    {
        string canonical = JsonSerializer.Serialize(resources.OrderBy(resource => resource.Target, StringComparer.Ordinal).ThenBy(resource => resource.Path, PathComparer()));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static async Task<FullAdoptionManifest> VerifyAsync(
        string name,
        VirshVirtualMachine domain,
        string persistentXml,
        string? liveXml,
        IFullAdoptionStore? store,
        IVirshClient virshClient,
        ProvisioningOptions options,
        bool requireActive,
        CancellationToken cancellationToken)
    {
        if (store is null || VirtualMachineOwnershipPolicy.GetOwnership(persistentXml) != VirtualMachineOwnership.AdoptedFull
            || !Guid.TryParse(domain.Uuid, out Guid domainUuid) || domainUuid == Guid.Empty)
        {
            throw new InvalidOperationException("Full adoption storage ownership could not be verified.");
        }

        XElementMarker marker = VirtualMachineOwnershipPolicy.GetFullAdoptionMarker(persistentXml);
        FullAdoptionManifest manifest = await store.GetAsync(domainUuid.ToString(), cancellationToken)
            ?? throw new InvalidOperationException("The full adoption manifest is missing; destructive operations are disabled.");
        if (manifest.Name != name || manifest.AdoptionId != marker.AdoptionId || manifest.StorageFingerprint != marker.StorageFingerprint
            || manifest.Uuid != domainUuid.ToString()
            || (requireActive ? manifest.Status is not ("active" or "deleting") : manifest.Status is not ("prepared" or "active"))
            || FullAdoptionSafety.Fingerprint(manifest.Resources) != manifest.StorageFingerprint)
        {
            throw new InvalidOperationException("The full adoption marker and durable storage manifest do not match.");
        }

        if (await virshClient.HasDomainSnapshotsAsync(manifest.Uuid, cancellationToken))
        {
            throw new InvalidOperationException("Libvirt domain snapshots prevent full-adopted storage operations.");
        }

        VirshDomainDefinition definition = VirshDomainXmlParser.Parse(persistentXml);
        if (!string.Equals(definition.Uuid, manifest.Uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The current domain UUID differs from the adopted manifest.");
        }

        if (!StoragePathsMatch(definition, manifest.Resources))
        {
            throw new InvalidOperationException("The current storage paths differ from the adopted manifest.");
        }

        if (liveXml is not null)
        {
            VirshDomainDefinition liveDefinition = VirshDomainXmlParser.Parse(liveXml);
            if (!Guid.TryParse(liveDefinition.Uuid, out Guid liveUuid) || liveUuid != domainUuid
                || !StoragePathsMatch(liveDefinition, manifest.Resources)
                || VirtualMachineOwnershipPolicy.Resolve(persistentXml, liveXml) != VirtualMachineOwnership.AdoptedFull)
            {
                throw new InvalidOperationException("The live identity or storage paths differ from the adopted manifest.");
            }
        }

        foreach (FullAdoptionResource resource in manifest.Resources.Where(item => item.Managed))
        {
            if (!TryGetStrictCanonicalPath(resource.Path, out string canonicalPath)
                || !PathEquals(canonicalPath, resource.Path))
            {
                throw new InvalidOperationException("An adopted storage path is not a strict canonical file path.");
            }

            string currentIdentity;
            try
            {
                currentIdentity = AdoptionFileIdentity.Read(canonicalPath);
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("An adopted storage file is missing or no longer safe.", exception);
            }

            if (!string.Equals(currentIdentity, resource.Identity, StringComparison.Ordinal)
                || IsProtectedPath(resource.Path)
                || IsWithin(resource.Path, options.BaseImageDirectory)
                || await virshClient.HasExternalDomainReferenceAsync(resource.Path, manifest.Uuid, cancellationToken))
            {
                throw new InvalidOperationException("An adopted storage file changed identity or is now shared.");
            }

            if (resource.Kind.StartsWith("disk:file:rw", StringComparison.Ordinal))
            {
                IReadOnlyList<string> chain = await virshClient.GetDiskBackingChainAsync(resource.Path, cancellationToken);
                if (chain.Count != 1 || !PathEquals(chain[0], resource.Path))
                {
                    throw new InvalidOperationException("An adopted disk now has a backing chain and cannot be changed destructively.");
                }
            }
        }

        return manifest;
    }

    public static string GetDisplayFile(string path)
    {
        return string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
    }

    public static bool PathEquals(string first, string second)
    {
        return PathComparer().Equals(Path.GetFullPath(first), Path.GetFullPath(second));
    }

    private static VirtualMachineAdoptionStorageResource ToDisplay(FullAdoptionResource resource)
    {
        return new VirtualMachineAdoptionStorageResource(resource.Target, GetDisplayFile(resource.Path), resource.Format, resource.Managed, resource.CanResize, resource.Reason);
    }

    public static bool StoragePathsMatch(VirshDomainDefinition definition, IReadOnlyList<FullAdoptionResource> resources)
    {
        if (resources.Any(resource => !HasStrictManifestPath(resource)))
        {
            return false;
        }

        List<FullAdoptionResource> actual = definition.Disks.Select(disk => new FullAdoptionResource(
            disk.TargetDevice,
            disk.SourceFile ?? string.Empty,
            $"{disk.Device}:{disk.SourceType}:{(disk.ReadOnly ? "ro" : "rw")}",
            disk.DriverType ?? string.Empty,
            false,
            false,
            string.Empty,
            string.Empty)).ToList();
        if (definition.NvramPath is { Length: > 0 } nvram)
        {
            actual.Add(new FullAdoptionResource("nvram", nvram, "nvram", "raw", false, false, string.Empty, string.Empty));
        }

        string[] actualKeys = actual.Select(StorageKey).Order(StringComparer.Ordinal).ToArray();
        string[] expectedKeys = resources.Select(StorageKey).Order(StringComparer.Ordinal).ToArray();
        return actualKeys.SequenceEqual(expectedKeys, StringComparer.Ordinal);
    }

    private static string StorageKey(FullAdoptionResource resource)
    {
        return string.Join('\n', resource.Target, resource.Path, resource.Kind, resource.Format);
    }

    private static bool HasStrictManifestPath(FullAdoptionResource resource)
    {
        // Retained attachments are compared byte-for-byte, but are never used as owned filesystem paths.
        return !resource.Managed
            || (TryGetStrictCanonicalPath(resource.Path, out string canonicalPath) && PathEquals(canonicalPath, resource.Path));
    }

    private static string GetReferencePathKey(string path)
    {
        try
        {
            return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return path;
        }
    }

    private static bool TryGetStrictCanonicalPath(string? rawPath, out string canonicalPath)
    {
        canonicalPath = string.Empty;
        if (string.IsNullOrEmpty(rawPath) || rawPath.IndexOf('\0') >= 0 || !Path.IsPathFullyQualified(rawPath))
        {
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(rawPath);
            string? root = Path.GetPathRoot(rawPath);
            if (string.IsNullOrEmpty(root) || !string.Equals(rawPath, fullPath, StringComparison.Ordinal))
            {
                return false;
            }

            if (OperatingSystem.IsWindows()
                && (root.Length != 3 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || root[2] != Path.DirectorySeparatorChar))
            {
                return false;
            }

            string[] components = rawPath[root.Length..].Split(Path.DirectorySeparatorChar);
            if (components.Any(component => component.Length == 0 || component is "." or ".."
                || (OperatingSystem.IsWindows() && (component.EndsWith('.') || component.EndsWith(' ') || component.Contains(':') || component.Contains('~')))))
            {
                return false;
            }

            canonicalPath = fullPath;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsProtectedPath(string path)
    {
        return _protectedRoots.Any(root => IsWithin(path, root));
    }

    private static bool IsWithin(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(fullPath, fullRoot, comparison) || fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }

    private static StringComparer PathComparer()
    {
        return OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    }
}

public sealed record XElementMarker(string AdoptionId, string StorageFingerprint);

public sealed record VirtualMachineAdoptionStorageResource(string Target, string File, string Kind, bool Managed, bool CanResize, string Reason);
