using Cluster.Interface;
using Cluster.Persistence;

namespace Cluster.Services;

public sealed class ProvisioningLifecycleService(
    AgentIdentityStore agentIdentityStore,
    ProvisioningReceiptStore receiptStore,
    VirtualMachineProvisioner provisioner,
    IVirshClient virshClient,
    IVirtualMachineLockManager virtualMachineLockManager,
    ILogger<ProvisioningLifecycleService> logger)
{
    private static readonly TimeSpan _evidenceTimeout = TimeSpan.FromSeconds(120);

    public Task<VirshVirtualMachine> CreateAsync(VirtualMachineProvisionRequest request, ProvisioningIdentity identity, CancellationToken cancellationToken)
    {
        identity = identity.Validate();
        agentIdentityStore.RequireExpectedAgent(identity.ExpectedAgentId);
        VirtualMachineProvisioner.ValidateName(request.Name);
        if (request.Identity is not null && request.Identity.Validate() != identity)
        {
            throw new InvalidOperationException("The request and lifecycle provisioning identities differ.");
        }

        VirtualMachineProvisionRequest protectedRequest = request with { Identity = identity };
        return virtualMachineLockManager.RunAsync(
            request.Name,
            token => CreateLockedAsync(protectedRequest, identity, token),
            cancellationToken);
    }

    public async Task<ProvisioningReceipt> GetReceiptAsync(string creationId, string expectedAgentId, CancellationToken cancellationToken)
    {
        agentIdentityStore.RequireExpectedAgent(expectedAgentId);
        ProvisioningReceipt receipt = await receiptStore.GetAsync(creationId, cancellationToken)
            ?? throw new KeyNotFoundException("No durable creation receipt exists. Absence is not release evidence.");
        if (receipt.AgentId != agentIdentityStore.AgentId)
        {
            throw new InvalidOperationException("The creation receipt belongs to another agent identity.");
        }

        return receipt;
    }

    public async Task<ProvisioningDomainEvidence> GetEvidenceAsync(string creationId, string expectedAgentId, CancellationToken cancellationToken)
    {
        ProvisioningReceipt receipt = await GetReceiptAsync(creationId, expectedAgentId, cancellationToken);
        return await virtualMachineLockManager.RunAsync(
            receipt.Name,
            async token =>
            {
                ProvisioningReceipt current = await GetReceiptAsync(creationId, expectedAgentId, token);
                if (current.State != ProvisioningReceiptState.Created)
                {
                    // Terminal receipts remain observable even when their domain has been removed.
                    return new ProvisioningDomainEvidence(current);
                }

                VirshVirtualMachine domain = await VerifyCreatedDomainAsync(current, token);
                string xml = (await virshClient.DumpXmlAsync(current.Uuid, inactive: true, token)).Xml;
                (string mac, string bridge, string address) = provisioner.ReadCreationNetworkEvidence(xml, current);
                return new ProvisioningDomainEvidence(current, domain, true, true, mac, bridge, address);
            },
            cancellationToken);
    }

    public Task<ProvisioningReceipt> TerminateAsync(string creationId, string expectedAgentId, string name, string expectedUuid, string fingerprint, CancellationToken cancellationToken)
    {
        agentIdentityStore.RequireExpectedAgent(expectedAgentId);
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity identity = new ProvisioningIdentity(creationId, expectedUuid, expectedAgentId, fingerprint, string.Empty, string.Empty, string.Empty, 0).Validate(requireImage: false);
        return virtualMachineLockManager.RunAsync(name, token => TerminateLockedAsync(name, identity, token), cancellationToken);
    }

    public Task<ProvisioningReceipt> DeleteAsync(string name, string expectedUuid, string creationId, string expectedAgentId, string deleteId, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        agentIdentityStore.RequireExpectedAgent(expectedAgentId);
        VirtualMachineProvisioner.ValidateName(name);
        ProvisioningIdentity.RequireUuid(expectedUuid, nameof(expectedUuid));
        ProvisioningIdentity.RequireId(creationId, nameof(creationId));
        ProvisioningIdentity.RequireId(deleteId, nameof(deleteId));
        string canonicalUuid = Guid.Parse(expectedUuid).ToString("D");
        return virtualMachineLockManager.RunAsync(
            name,
            token => DeleteLockedAsync(name, canonicalUuid, creationId, deleteId, force, deleteStorage, token),
            cancellationToken);
    }

    private async Task<VirshVirtualMachine> CreateLockedAsync(VirtualMachineProvisionRequest request, ProvisioningIdentity identity, CancellationToken cancellationToken)
    {
        (ProvisioningReceipt receipt, bool inserted) = await receiptStore.ReserveAsync(request.Name, identity, ProvisioningReceiptState.Received, cancellationToken);
        if (!inserted)
        {
            if (receipt.State == ProvisioningReceiptState.Created)
            {
                try
                {
                    return await VerifyCreatedDomainAsync(receipt, cancellationToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Unknown, false, "CreatedDomainEvidenceChanged", receipt.DeleteId, cancellationToken);
                    throw new InvalidOperationException("The existing creation result is Unknown; it will not be executed again.", exception);
                }
            }

            throw new InvalidOperationException($"The durable creation receipt is {receipt.State}; this creation cannot execute again.");
        }

        receipt = await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Executing, false, null, null, cancellationToken);
        try
        {
            await provisioner.CreateWithNameLockHeldAsync(request, cancellationToken);
            VirshVirtualMachine created = await VerifyCreatedDomainAsync(receipt, cancellationToken);
            await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Created, false, null, null, cancellationToken);
            return created;
        }
        catch (Exception exception)
        {
            using CancellationTokenSource evidenceTimeout = new(_evidenceTimeout);
            bool absent = await TryProveAbsenceAsync(receipt, evidenceTimeout.Token);
            try
            {
                await receiptStore.TransitionAsync(
                    receipt,
                    absent ? ProvisioningReceiptState.Failed : ProvisioningReceiptState.Unknown,
                    absent,
                    absent ? "CreationFailedAndCleaned" : "CreationOutcomeUnknown",
                    null,
                    evidenceTimeout.Token);
            }
            catch (Exception evidenceException)
            {
                logger.LogError(evidenceException, "Unable to persist failed creation evidence for {CreationId}; no release is authorized.", receipt.CreationId);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
            throw new System.Diagnostics.UnreachableException();
        }
    }

    private async Task<ProvisioningReceipt> TerminateLockedAsync(string name, ProvisioningIdentity identity, CancellationToken cancellationToken)
    {
        ProvisioningReceipt? receipt = await receiptStore.GetAsync(identity.CreationId, cancellationToken);
        if (receipt is null)
        {
            // The tombstone commits before inspection, fencing requests that have not arrived yet.
            (receipt, _) = await receiptStore.ReserveAsync(name, identity, ProvisioningReceiptState.Terminated, cancellationToken);
        }
        else
        {
            ProvisioningReceiptStore.RequireMatch(receipt, name, identity.PlannedUuid, identity.ExpectedAgentId, identity.RequestFingerprint);
            if (receipt.State == ProvisioningReceiptState.Deleted || (receipt.State == ProvisioningReceiptState.Terminated && receipt.CanRelease))
            {
                return receipt;
            }

            receipt = await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Terminated, false, "TerminationPendingEvidence", receipt.DeleteId, cancellationToken);
        }

        // Termination never undefines or deletes a domain, including unexpected same-name residue.
        bool absent = await TryProveAbsenceAsync(receipt, cancellationToken);
        return await receiptStore.TransitionAsync(
            receipt,
            absent ? ProvisioningReceiptState.Terminated : ProvisioningReceiptState.Unknown,
            absent,
            absent ? null : "DomainOrStorageResidue",
            receipt.DeleteId,
            cancellationToken);
    }

    private async Task<ProvisioningReceipt> DeleteLockedAsync(string name, string uuid, string creationId, string deleteId, bool force, bool deleteStorage, CancellationToken cancellationToken)
    {
        ProvisioningReceipt receipt = await GetReceiptAsync(creationId, agentIdentityStore.AgentId, cancellationToken);
        ProvisioningReceiptStore.RequireMatch(receipt, name, uuid, agentIdentityStore.AgentId);
        if (receipt.DeleteId is not null)
        {
            if (receipt.DeleteId != deleteId)
            {
                throw new InvalidOperationException("A different durable deletion attempt already exists; reconciliation is required.");
            }

            // An interrupted or ambiguous delete is never replayed, even with the same identifier.
            return receipt;
        }

        if (receipt.State is ProvisioningReceiptState.Received or ProvisioningReceiptState.Executing or ProvisioningReceiptState.Deleting)
        {
            throw new InvalidOperationException("The creation has not reached a deletable durable state.");
        }

        if (receipt.State == ProvisioningReceiptState.Deleted)
        {
            return receipt;
        }

        // Read-only policy failures must not consume a deletion attempt. The caller holds the name lock.
        await PreflightDeletionAsync(receipt, force, cancellationToken);
        receipt = await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Deleting, false, null, deleteId, cancellationToken);
        try
        {
            await provisioner.DeleteWithNameLockHeldAsync(name, uuid, creationId, force, deleteStorage, cancellationToken);
            bool domainAbsent = await TryProveDomainAbsenceAsync(receipt, cancellationToken);
            bool canRelease = domainAbsent && TryProveStorageAbsence(receipt);
            return await receiptStore.TransitionAsync(
                receipt,
                domainAbsent ? ProvisioningReceiptState.Deleted : ProvisioningReceiptState.Unknown,
                canRelease,
                domainAbsent ? (canRelease ? null : "StorageRetained") : "DomainAbsenceUnconfirmed",
                deleteId,
                cancellationToken);
        }
        catch (Exception exception)
        {
            using CancellationTokenSource evidenceTimeout = new(_evidenceTimeout);
            try
            {
                await receiptStore.TransitionAsync(receipt, ProvisioningReceiptState.Unknown, false, "DeletionOutcomeUnknown", deleteId, evidenceTimeout.Token);
            }
            catch (Exception evidenceException)
            {
                logger.LogError(evidenceException, "Unable to persist deletion evidence for {CreationId}; no release is authorized.", creationId);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception).Throw();
            throw new System.Diagnostics.UnreachableException();
        }
    }

    private async Task PreflightDeletionAsync(ProvisioningReceipt receipt, bool force, CancellationToken cancellationToken)
    {
        bool nameExists = await virshClient.DomainExistsAsync(receipt.Name, cancellationToken);
        VirshVirtualMachine? namedDomain = await virshClient.GetDomainAsync(receipt.Name, cancellationToken);
        bool uuidExists = await virshClient.DomainExistsAsync(receipt.Uuid, cancellationToken);
        VirshVirtualMachine? uuidDomain = await virshClient.GetDomainAsync(receipt.Uuid, cancellationToken);
        if (nameExists != (namedDomain is not null) || uuidExists != (uuidDomain is not null))
        {
            throw new InvalidOperationException("The raw virtual machine identity could not be established before deletion.");
        }

        if (namedDomain is null)
        {
            if (uuidDomain is not null)
            {
                throw new InvalidOperationException("The expected UUID still exists under another name; deletion has not started.");
            }

            return;
        }

        if (uuidDomain is null || namedDomain.Name != receipt.Name || uuidDomain.Name != receipt.Name
            || !string.Equals(namedDomain.Uuid, receipt.Uuid, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(uuidDomain.Uuid, receipt.Uuid, StringComparison.OrdinalIgnoreCase)
            || namedDomain.State != uuidDomain.State)
        {
            throw new InvalidOperationException("The current virtual machine does not match the expected deletion identity and state.");
        }

        VirshDomainXml definition = await virshClient.DumpXmlAsync(receipt.Uuid, inactive: true, cancellationToken);
        VirtualMachineProvisioner.RequireCreationMetadata(definition.Xml, receipt);
        VmOperationsPolicy.RequireDeletionAllowed(definition.Xml, receipt.Name, receipt.Uuid);
        VirtualMachineOwnership ownership = VirtualMachineOwnershipPolicy.GetOwnership(definition.Xml);
        if (ownership is not (VirtualMachineOwnership.Full or VirtualMachineOwnership.AdoptedFull)
            || await virshClient.GetOwnershipAsync(receipt.Uuid, cancellationToken) != ownership
            || !await virshClient.IsManagedAsync(receipt.Uuid, cancellationToken))
        {
            throw new InvalidOperationException("The tracked virtual machine does not grant managed deletion ownership.");
        }

        VirshVirtualMachine managedDomain = await virshClient.GetVirtualMachineAsync(receipt.Uuid, cancellationToken)
            ?? throw new InvalidOperationException("The tracked virtual machine managed ownership is unavailable before deletion.");
        if (managedDomain.Name != receipt.Name || !string.Equals(managedDomain.Uuid, receipt.Uuid, StringComparison.OrdinalIgnoreCase)
            || managedDomain.State != namedDomain.State)
        {
            throw new InvalidOperationException("The tracked virtual machine identity or state changed during deletion preflight.");
        }

        VirtualMachineOwnershipPolicy.RequireFull(managedDomain);
        if (!force && managedDomain.State != VirshVirtualMachineState.Shutoff)
        {
            throw new InvalidOperationException("Virtual machine must be shut off before deletion, or force must be enabled.");
        }
    }

    private async Task<VirshVirtualMachine> VerifyCreatedDomainAsync(ProvisioningReceipt receipt, CancellationToken cancellationToken)
    {
        if (!await virshClient.DomainExistsAsync(receipt.Name, cancellationToken))
        {
            throw new InvalidOperationException("The created domain is absent.");
        }

        VirshVirtualMachine domain = await virshClient.GetDomainAsync(receipt.Name, cancellationToken)
            ?? throw new InvalidOperationException("The created domain identity is unavailable.");
        if (domain.Name != receipt.Name || !string.Equals(domain.Uuid, receipt.Uuid, StringComparison.OrdinalIgnoreCase)
            || !await virshClient.IsManagedAsync(receipt.Uuid, cancellationToken))
        {
            throw new InvalidOperationException("The created domain does not match its durable receipt.");
        }

        VirtualMachineProvisioner.RequireCreationMetadata((await virshClient.DumpXmlAsync(receipt.Uuid, inactive: true, cancellationToken)).Xml, receipt);
        return await virshClient.GetVirtualMachineAsync(receipt.Uuid, cancellationToken)
            ?? throw new InvalidOperationException("The created domain managed ownership is unavailable.");
    }

    private async Task<bool> TryProveAbsenceAsync(ProvisioningReceipt receipt, CancellationToken cancellationToken)
    {
        return await TryProveDomainAbsenceAsync(receipt, cancellationToken) && TryProveStorageAbsence(receipt);
    }

    private async Task<bool> TryProveDomainAbsenceAsync(ProvisioningReceipt receipt, CancellationToken cancellationToken)
    {
        try
        {
            // Both raw APIs must agree. Filtered managed-domain lookup is never absence evidence.
            return !await virshClient.DomainExistsAsync(receipt.Name, cancellationToken)
                && await virshClient.GetDomainAsync(receipt.Name, cancellationToken) is null
                && !await virshClient.DomainExistsAsync(receipt.Uuid, cancellationToken)
                && await virshClient.GetDomainAsync(receipt.Uuid, cancellationToken) is null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Unable to prove domain absence for {CreationId}.", receipt.CreationId);
            return false;
        }
    }

    private bool TryProveStorageAbsence(ProvisioningReceipt receipt)
    {
        try
        {
            return !provisioner.HasStorageResidue(receipt.Name);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Unable to prove storage absence for {CreationId}.", receipt.CreationId);
            return false;
        }
    }
}
