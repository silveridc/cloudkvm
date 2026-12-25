using Cluster.Interface;
using Cluster.Persistence;

namespace Cluster.Services;

public sealed class VmOperationsService(
    IVirshClient virsh,
    IVmOperationsCommands commands,
    IVirtualMachineLockManager locks,
    IFullAdoptionStore? adoptionStore = null,
    IOptions<Models.Options.ProvisioningOptions>? provisioning = null,
    TimeProvider? clock = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<VmPolicySnapshot> GetAsync(string name, string uuid, CancellationToken cancellationToken)
    {
        ValidateTarget(new VmOperationTarget(name, uuid));
        return await locks.RunAsync(name, token => ReadAsync(name, uuid, token), cancellationToken);
    }

    public async Task<VmPolicySnapshot> UpdateAsync(string name, string uuid, string revision, VmPolicy policy, CancellationToken cancellationToken)
    {
        ValidateTarget(new VmOperationTarget(name, uuid));
        VmOperationsPolicy.Validate(policy);
        return await locks.RunAsync(
            name,
            async token =>
        {
            VmPolicySnapshot before = await ReadAsync(name, uuid, token);
            if (before.Revision != revision)
            {
                throw new InvalidOperationException("The VM policy revision has changed.");
            }

            if (policy.AutoStart && await commands.IsNativeAutostartEnabledAsync(uuid, token))
            {
                throw new InvalidOperationException("Disable native libvirt autostart before enabling controlled VM autostart.");
            }

            string xml = (await virsh.DumpXmlAsync(uuid, inactive: true, token)).Xml;
            string updated = VmOperationsPolicy.Update(xml, name, uuid, revision, policy);
            await commands.DefinePolicyAsync(updated, token);
            VmPolicySnapshot applied = await ReadAsync(name, uuid, token);
            if (applied.Policy != policy)
            {
                throw new InvalidOperationException("The persistent VM policy could not be confirmed after define.");
            }

            return applied;
        },
            cancellationToken);
    }

    // A single bounded pass: partial results remain real, and cancellation never schedules a replay.
    public async Task<IReadOnlyList<VmOperationResult>> BatchAsync(string action, IReadOnlyList<VmOperationTarget> targets, CancellationToken cancellationToken, bool autoStartOnly = false)
    {
        ValidateBatch(action, targets, autoStartOnly ? 4096 : 50);
        if (autoStartOnly && action != "start")
        {
            throw new ArgumentException("Host boot batches only support start.", nameof(action));
        }

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        CancellationToken token = deadline.Token;
        List<VmOperationResult> results = new();
        List<VmPolicySnapshot> plan = new();
        foreach (VmOperationTarget target in targets)
        {
            try
            {
                VmPolicySnapshot policy = await GetAsync(target.Name, target.Uuid, token);
                if (!autoStartOnly || policy.Policy.AutoStart)
                {
                    plan.Add(policy);
                }
                else
                {
                    results.Add(new(target.Name, target.Uuid, "skipped", "VM autostart is not enabled."));
                }
            }
            catch (OperationCanceledException)
            {
                results.Add(new(target.Name, target.Uuid, "cancelled", "The batch deadline or cancellation was reached before execution."));
            }
            catch (Exception exception) when (IsOperational(exception))
            {
                results.Add(new(target.Name, target.Uuid, "failed", "The VM identity, ownership or policy could not be verified."));
            }
        }

        IEnumerable<VmPolicySnapshot> ordered = plan.OrderBy(item => item.Policy.StartupOrder).ThenBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Uuid, StringComparer.Ordinal);
        if (action == "shutdown")
        {
            ordered = ordered.Reverse();
        }

        TimeSpan pendingDelay = TimeSpan.Zero;
        foreach (VmPolicySnapshot item in ordered)
        {
            bool commandAttempted = false;
            try
            {
                token.ThrowIfCancellationRequested();
                if (pendingDelay > TimeSpan.Zero)
                {
                    await DelayAsync(pendingDelay, token);
                    pendingDelay = TimeSpan.Zero;
                }

                VmOperationResult result = await locks.RunAsync(
                    item.Name,
                    async lockedToken =>
                {
                    VmPolicySnapshot current = await ReadAsync(item.Name, item.Uuid, lockedToken);
                    if (current.Revision != item.Revision || (autoStartOnly && !current.Policy.AutoStart))
                    {
                        throw new InvalidOperationException("The VM policy changed after batch planning.");
                    }

                    if (autoStartOnly && await commands.IsNativeAutostartEnabledAsync(item.Uuid, lockedToken))
                    {
                        throw new InvalidOperationException("Native autostart conflicts with controlled startup.");
                    }

                    VirshVirtualMachine vm = await RequireDomainAsync(item.Name, item.Uuid, lockedToken);
                    if ((action == "start" && vm.State == VirshVirtualMachineState.Running) || (action == "shutdown" && vm.State == VirshVirtualMachineState.Shutoff))
                    {
                        return new VmOperationResult(item.Name, item.Uuid, "skipped", "The VM is already in the requested state.");
                    }

                    if (action == "start" && vm.State != VirshVirtualMachineState.Shutoff)
                    {
                        throw new InvalidOperationException("Only a shutoff VM can be started by a controlled batch.");
                    }

                    lockedToken.ThrowIfCancellationRequested();
                    commandAttempted = true;
                    await virsh.ChangePowerStateAsync(item.Uuid, action == "start" ? VirshPowerAction.Start : VirshPowerAction.Shutdown, lockedToken);
                    if (action == "shutdown")
                    {
                        long started = _clock.GetTimestamp();
                        while ((await RequireDomainAsync(item.Name, item.Uuid, lockedToken)).State != VirshVirtualMachineState.Shutoff)
                        {
                            if (_clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(current.Policy.ShutdownTimeoutSeconds))
                            {
                                return new VmOperationResult(item.Name, item.Uuid, "timedOut", "Graceful shutdown timed out; no force-off was issued.");
                            }

                            await DelayAsync(TimeSpan.FromSeconds(1), lockedToken);
                        }
                    }
                    else if ((await RequireDomainAsync(item.Name, item.Uuid, lockedToken)).State != VirshVirtualMachineState.Running)
                    {
                        return new VmOperationResult(item.Name, item.Uuid, "unknown", "Start was requested but running state could not be confirmed.");
                    }

                    return new VmOperationResult(item.Name, item.Uuid, "succeeded", "The requested VM state was confirmed.");
                },
                    token);
                results.Add(result);
            }
            catch (OperationCanceledException)
            {
                results.Add(new(item.Name, item.Uuid, commandAttempted ? "unknown" : "cancelled", commandAttempted ? "Execution was interrupted; the host may have applied the command. No replay is scheduled." : "The batch was cancelled before this VM was changed."));
            }
            catch (Exception exception) when (IsOperational(exception))
            {
                results.Add(new(item.Name, item.Uuid, commandAttempted ? "unknown" : "failed", commandAttempted ? "The host outcome could not be confirmed. No rollback or replay is scheduled." : "The VM identity, ownership, state or policy changed; execution was refused."));
            }
            finally
            {
                // An interrupted start may already have reached the host; retain its spacing before any next VM.
                if (action == "start" && commandAttempted)
                {
                    pendingDelay = TimeSpan.FromSeconds(item.Policy.StartupDelaySeconds);
                }
            }
        }

        return results;
    }

    public static void ValidateBatch(string action, IReadOnlyList<VmOperationTarget> targets, int maximumTargets = 50)
    {
        if (action is not ("start" or "shutdown") || targets.Count < 1 || targets.Count > maximumTargets
            || targets.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != targets.Count
            || targets.Select(item => item.Uuid).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Count)
        {
            throw new ArgumentException("Select distinct VMs within the supported batch limit and either start or shutdown.");
        }

        foreach (VmOperationTarget target in targets)
        {
            ValidateTarget(target);
        }
    }

    private async Task<VmPolicySnapshot> ReadAsync(string name, string uuid, CancellationToken token)
    {
        VirshVirtualMachine vm = await RequireDomainAsync(name, uuid, token);
        VirshDomainXml definition = await virsh.DumpXmlAsync(uuid, inactive: true, token);
        VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.GetOwnership(definition.Xml);
        if (ownership == VirtualMachineOwnership.None)
        {
            throw new InvalidOperationException("Only a managed persistent VM has an operations policy.");
        }

        if (ownership == VirtualMachineOwnership.AdoptedFull)
        {
            string? live = vm.State == VirshVirtualMachineState.Shutoff ? null : (await virsh.DumpXmlAsync(uuid, inactive: false, token)).Xml;
            FullAdoptionManifest manifest = await FullAdoptionSafety.VerifyAsync(name, vm, definition.Xml, live, adoptionStore, virsh, provisioning?.Value ?? new Models.Options.ProvisioningOptions(), requireActive: true, token);
            if (manifest.Status != "active")
            {
                throw new InvalidOperationException("The full adoption manifest is not active.");
            }
        }

        return VmOperationsPolicy.Read(definition.Xml, name, uuid);
    }

    private async Task<VirshVirtualMachine> RequireDomainAsync(string name, string uuid, CancellationToken token)
    {
        VirshVirtualMachine vm = await virsh.GetVirtualMachineAsync(name, token) ?? throw new InvalidOperationException("Managed VM was not found.");
        if (!vm.Persistent || vm.Name != name || !string.Equals(vm.Uuid, uuid, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The persistent VM identity changed.");
        }

        return vm;
    }

    private Task DelayAsync(TimeSpan duration, CancellationToken token)
    {
        return delay is null ? Task.Delay(duration, _clock, token) : delay(duration, token);
    }

    private static void ValidateTarget(VmOperationTarget target)
    {
        if (target.Name.Any(char.IsControl) || !VirtualMachineConfigurationPolicy.IsNameValid(target.Name) || !Guid.TryParseExact(target.Uuid, "D", out Guid uuid) || uuid == Guid.Empty)
        {
            throw new ArgumentException("A VM name and nonempty UUID are required.");
        }
    }

    private static bool IsOperational(Exception exception)
    {
        return exception is InvalidOperationException or ArgumentException or VirshCommandException or IOException or UnauthorizedAccessException or NotSupportedException;
    }
}
