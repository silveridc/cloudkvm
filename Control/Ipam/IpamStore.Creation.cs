using Control.Data.Context;
using Control.Data.Entity;
using Control.Images;
using Control.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Control.Ipam;

public sealed partial class IpamStore
{
    public async Task<IpamCreationIntent> ReserveCreationAsync(IpamCreateReservation request, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        string nodeId = Id(request.NodeId);
        string nodeName = Text(request.NodeName, 63);
        string agentId = Uuid(request.AgentId);
        string name = Text(request.Name, 63);
        if (!_vmName.IsMatch(name) || !_vmName.IsMatch(nodeName))
        {
            throw Invalid("VM and node names must be safe technical identifiers.");
        }

        string imageId = Id(request.ImageVersionId);
        string hash = Hash(request.ImageHash);
        string fingerprint = Hash(request.RequestFingerprint);
        string idempotency = Text(request.IdempotencyKey, 128);
        string mac = Mac(request.Mac);
        string? poolId = request.IpPoolId is null ? null : Id(request.IpPoolId);
        string? bridge = request.Bridge is null ? null : Bridge(request.Bridge);
        string? unmanagedAddress = string.IsNullOrEmpty(request.UnmanagedAddress) ? null : IpamIpv4.Format(IpamIpv4.Parse(request.UnmanagedAddress.Split('/')[0]));
        if (poolId is not null && unmanagedAddress is not null)
        {
            throw Invalid("A pool allocation cannot also contain an unmanaged static address.");
        }

        if (request.OperationId is not null)
        {
            Text(request.OperationId, 128);
        }

        Text(correlation, 128);
        if (request.FinalRequestJson is null || Encoding.UTF8.GetByteCount(request.FinalRequestJson) > 262144)
        {
            throw Invalid("The durable creation request must not exceed 256 KiB.");
        }

        using (JsonDocument document = JsonDocument.Parse(request.FinalRequestJson))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("The final creation request must be a JSON object.");
            }
        }

        return await MutateAsync(
            actor,
            async (context, current) =>
        {
            if (!current.Can("vm.create", nodeName) || !current.CanImage("images.use", imageId, nodeName) || (poolId is not null && !current.CanIpPool("ipam.allocate", poolId, nodeName)))
            {
                throw Forbidden();
            }

            CreationIntentRow? existingRow = await context.CreationIntents.AsNoTracking().SingleOrDefaultAsync(intent => intent.ActorId == current.Id && intent.NodeId == nodeId && intent.Action == "vm.create" && intent.IdempotencyKey == idempotency, cancellationToken);
            IpamCreationIntent? existing = existingRow is null ? null : ReadIntent(existingRow);
            if (existing is not null)
            {
                if (existing.RequestFingerprint != fingerprint || existing.Name != name || existing.AgentId != agentId || existing.ImageVersionId != imageId || existing.ImageHash != hash || existing.Network?.PoolId != poolId || existing.UnmanagedAddress != unmanagedAddress)
                {
                    throw Conflict("The durable idempotency key already identifies a different request.");
                }

                if (!current.Can("vm.create", existing.NodeName) || !current.CanImage("images.use", existing.ImageVersionId, existing.NodeName) || (existing.Network is not null && !current.CanIpPool("ipam.allocate", existing.Network.PoolId, existing.NodeName)))
                {
                    throw Forbidden();
                }

                return existing;
            }

            if (await context.CreationIntents.AnyAsync(intent => intent.NodeId == nodeId && intent.VmName == name && intent.State != "released", cancellationToken))
            {
                throw Conflict("The VM name already has a nonterminated durable creation intent; reconcile it before reserving another.");
            }

            await EnsureNodeAsync(context, nodeId, nodeName, agentId, cancellationToken);
            if (unmanagedAddress is not null)
            {
                if (!current.IsSuperAdministrator)
                {
                    throw Forbidden();
                }

                await EnsureNotInManagedPoolAsync(context, unmanagedAddress, cancellationToken);
            }

            await ImageArtifactStore.EnsureCreationImageAsync(context, imageId, hash, nodeId, agentId, cancellationToken);
            if (await context.CreationIntents.CountAsync(intent => intent.ActorId == current.Id && (intent.State == "reserved" || intent.State == "provisioning" || intent.State == "quarantined"), cancellationToken) >= options.Value.MaxInflightPerAccount)
            {
                throw Conflict("Account inflight/quarantined creation quota exceeded.");
            }

            string intentId = Guid.NewGuid().ToString("N");
            string creationId = Guid.NewGuid().ToString("N");
            string uuid = Guid.NewGuid().ToString("D");
            string? bindingId = poolId is null ? null : Guid.NewGuid().ToString("N");
            string? addressId = null;
            IpamNetworkSnapshot? network = null;
            if (poolId is not null)
            {
                IpamPool pool = await ReadPoolAsync(context, poolId, cancellationToken) ?? throw Missing();
                if (!pool.Enabled)
                {
                    throw Conflict("The selected IP pool is disabled.");
                }

                IpamNodeBinding[] candidates = pool.NodeBindings.Where(item => item.NodeId == nodeId && (bridge is null || item.Bridge == bridge)).ToArray();
                if (candidates.Length != 1)
                {
                    throw Conflict("Select an unambiguous pool/node bridge association.");
                }

                IpamAddressRow free = await context.IpamAddresses.AsNoTracking()
                    .Where(address => address.PoolId == poolId && address.BindingId == null)
                    .OrderBy(address => address.AddressValue)
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw Conflict("The selected pool has no registered available address.");
                addressId = free.Id;

                network = new IpamNetworkSnapshot(poolId, free.Address, IpamIpv4.ParseCidr(pool.Cidr).PrefixLength, pool.Gateway, pool.DnsServers, pool.SearchDomains, candidates[0].Bridge);
                int reserved = await context.IpamAddresses.Where(address => address.Id == addressId && address.BindingId == null)
                    .ExecuteUpdateAsync(update => update.SetProperty(address => address.BindingId, bindingId).SetProperty(address => address.Revision, address => address.Revision + 1), cancellationToken);
                if (reserved != 1)
                {
                    throw Conflict("Address reservation changed concurrently.");
                }
            }

            IpamCreationEnvelope envelope = new(creationId, uuid, agentId, mac, imageId, hash, network, request.FinalRequestJson) { UnmanagedAddress = unmanagedAddress };
            string cipher = _requests.Protect(JsonSerializer.Serialize(envelope, _json));
            DateTime now = DateTime.UtcNow;
            CreationIntentRow intentRow = new()
            {
                Id = intentId,
                CreationId = creationId,
                PlannedUuid = uuid,
                NodeId = nodeId,
                NodeName = nodeName,
                AgentId = agentId,
                VmName = name,
                ActorId = current.Id,
                ActorName = current.UserName,
                Action = "vm.create",
                IdempotencyKey = idempotency,
                Fingerprint = fingerprint,
                ImageVersionId = imageId,
                ImageHash = hash,
                Mac = mac,
                BindingId = bindingId,
                NetworkJson = network is null ? null : JsonSerializer.Serialize(network, _json),
                RequestCipher = cipher,
                UnmanagedAddress = unmanagedAddress,
                UnmanagedAddressValue = unmanagedAddress is null ? null : (long)IpamIpv4.Parse(unmanagedAddress),
                State = "reserved",
                OperationId = request.OperationId,
                CorrelationId = correlation,
                Revision = 1,
                CreatedAt = now,
                UpdatedAt = now,
            };
            context.CreationIntents.Add(intentRow);
            if (bindingId is not null)
            {
                context.IpamBindings.Add(new IpamBindingRow { Id = bindingId, IntentId = intentId, PoolId = poolId!, AddressId = addressId!, State = "reserved", Revision = 1, CreatedAt = now, UpdatedAt = now });
            }

            IpamCreationIntent intent = ReadIntent(intentRow);
            await AuditAsync(
                context,
                current,
                "ipam.creation.reserve",
                intentId,
                correlation,
                null,
                SafeIntent(intent),
                cancellationToken);
            return intent;
        },
            cancellationToken,
            acquireImage: true);
    }

    // Only the transaction winning reserved -> provisioning may issue the initial host RPC.
    // A false result must never trigger replay, even when the Redis operation has disappeared.
    public async Task<bool> MarkDispatchedAsync(string intentId, CancellationToken cancellationToken = default)
    {
        return await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            if (intent.State != "reserved")
            {
                return false;
            }

            AdminActor original = await access.GetActorAsync(intent.ActorId, cancellationToken) ?? throw Forbidden();
            if (!original.Can("vm.create", intent.NodeName) || !original.CanImage("images.use", intent.ImageVersionId, intent.NodeName) || (intent.Network is not null && !original.CanIpPool("ipam.allocate", intent.Network.PoolId, intent.NodeName)))
            {
                throw Forbidden();
            }

            await EnsureNodeAsync(context, intent.NodeId, intent.NodeName, intent.AgentId, cancellationToken);
            if (intent.UnmanagedAddress is not null)
            {
                if (!original.IsSuperAdministrator)
                {
                    throw Forbidden();
                }

                await EnsureNotInManagedPoolAsync(context, intent.UnmanagedAddress, cancellationToken);
            }

            await ImageArtifactStore.EnsureCreationImageAsync(context, intent.ImageVersionId, intent.ImageHash, intent.NodeId, intent.AgentId, cancellationToken);
            if (intent.Network is not null)
            {
                IpamPool pool = await ReadPoolAsync(context, intent.Network.PoolId, cancellationToken) ?? throw Missing();
                if (!pool.Enabled || !pool.NodeBindings.Any(binding => binding.NodeId == intent.NodeId && binding.Bridge == intent.Network.Bridge))
                {
                    throw Conflict("The pool or its node/bridge association no longer permits this creation.");
                }
            }

            await TransitionAsync(context, intent, "provisioning", cancellationToken);
            return true;
        },
            cancellationToken,
            acquireImage: true);
    }

    public Task BindAsync(string intentId, string expectedUuid, string agentId, CancellationToken cancellationToken = default)
    {
        return ConfirmBoundAsync(intentId, expectedUuid, agentId, null, cancellationToken);
    }

    public Task BindAsync(string intentId, IpamCreationProof proof, CancellationToken cancellationToken = default)
    {
        return ConfirmBoundAsync(intentId, proof.PlannedUuid, proof.AgentId, proof, cancellationToken);
    }

    public async Task QuarantineAsync(string intentId, CancellationToken cancellationToken = default)
    {
        await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            if (intent.State is not ("released" or "quarantined"))
            {
                await TransitionAsync(context, intent, "quarantined", cancellationToken);
            }

            return true;
        },
            cancellationToken);
    }

    // Trusted lifecycle coordinator calls this only after validating the fixed agent's complete termination receipt.
    public Task ReleaseConfirmedAsync(string bindingId, string uuid, string agentId, string receiptCreationId, CancellationToken cancellationToken = default)
    {
        return ReleaseBindingAsync(bindingId, uuid, agentId, receiptCreationId, null, cancellationToken);
    }

    public Task ReleaseConfirmedAsync(string bindingId, IpamReleaseProof proof, CancellationToken cancellationToken = default)
    {
        return ReleaseBindingAsync(bindingId, proof.PlannedUuid, proof.AgentId, proof.CreationId, proof, cancellationToken);
    }

    public async Task TerminateConfirmedAsync(string intentId, IpamReleaseProof proof, CancellationToken cancellationToken = default)
    {
        await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            VerifyRelease(intent, proof.PlannedUuid, proof.AgentId, proof.CreationId, proof);
            await ReleaseIntentAsync(context, intent, cancellationToken);
            return true;
        },
            cancellationToken);
    }

    public async Task AttachOperationAsync(string intentId, string operationId, AdminActor actor, string correlation, CancellationToken cancellationToken = default)
    {
        Text(operationId, 128);
        Text(correlation, 128);
        await MutateAsync(
            actor,
            async (context, current) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            if (intent.ActorId != current.Id && !current.IsSuperAdministrator)
            {
                throw Forbidden();
            }

            if (!current.Can("vm.create", intent.NodeName) || !current.CanImage("images.use", intent.ImageVersionId, intent.NodeName) || (intent.Network is not null && !current.CanIpPool("ipam.allocate", intent.Network.PoolId, intent.NodeName)))
            {
                throw Forbidden();
            }

            if (intent.OperationId is not null && intent.OperationId != operationId)
            {
                throw Conflict("Intent is already associated with a different operation.");
            }

            if (intent.OperationId is null)
            {
                int changed = await context.CreationIntents.Where(row => row.Id == intent.Id && row.Revision == intent.Revision)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.OperationId, operationId).SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedAt, DateTime.UtcNow), cancellationToken);
                if (changed != 1)
                {
                    throw Conflict("Creation intent changed concurrently.");
                }

                await AuditAsync(context, current, "ipam.creation.operation", intent.Id, correlation, new IpamOperationAuditPayload(intent.OperationId), new IpamOperationAuditPayload(operationId), cancellationToken);
            }

            return true;
        },
            cancellationToken);
    }

    public async Task AssociateOperationAsync(string intentId, string operationId, CancellationToken cancellationToken = default)
    {
        Text(operationId, 128);
        await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            if (intent.OperationId is not null && intent.OperationId != operationId)
            {
                throw Conflict("Intent is already associated with a different operation.");
            }

            if (intent.OperationId is null)
            {
                await context.CreationIntents.Where(row => row.Id == intent.Id && row.Revision == intent.Revision)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.OperationId, operationId).SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedAt, DateTime.UtcNow), cancellationToken);
            }

            return true;
        },
            cancellationToken);
    }

    private async Task ConfirmBoundAsync(string intentId, string expectedUuid, string agentId, IpamCreationProof? proof, CancellationToken cancellationToken)
    {
        if (proof is null)
        {
            throw Conflict("Authenticated domain, creation marker and NIC evidence is required to bind an address.");
        }

        await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamCreationIntent intent = await RequireIntentAsync(context, intentId, cancellationToken);
            if (intent.PlannedUuid != Uuid(expectedUuid) || intent.AgentId != Uuid(agentId))
            {
                throw Conflict("Creation receipt UUID or agent identity does not match the reserved intent.");
            }

            if (proof is not null && (proof.CreationId != intent.CreationId || !proof.ManagedDomainVerified || !proof.CreationMarkerVerified || Mac(proof.Mac) != intent.Mac || Hash(proof.ImageHash) != intent.ImageHash || proof.Address != intent.Network?.Address || (intent.Network is not null && proof.Bridge != intent.Network.Bridge)))
            {
                throw Conflict("Creation proof does not verify the exact managed domain, creation marker and reserved NIC.");
            }

            if (intent.State == "bound")
            {
                return true;
            }

            if (intent.State is not ("provisioning" or "quarantined"))
            {
                throw Conflict("Only an attempted, nonterminated creation may be bound by a receipt.");
            }

            await EnsureAgentBindingAsync(context, intent.NodeId, intent.AgentId, cancellationToken);
            await TransitionAsync(context, intent, "bound", cancellationToken);
            return true;
        },
            cancellationToken);
    }

    private async Task ReleaseBindingAsync(string bindingId, string uuid, string agentId, string creationId, IpamReleaseProof? proof, CancellationToken cancellationToken)
    {
        await MutateAsync(
            null,
            async (context, _) =>
        {
            IpamBinding binding = await BindingByIdAsync(context, Id(bindingId), cancellationToken) ?? throw Missing();
            IpamCreationIntent intent = await RequireIntentAsync(context, binding.IntentId, cancellationToken);
            if (intent.BindingId != binding.Id)
            {
                throw Conflict("Binding and durable intent identities do not match.");
            }

            VerifyRelease(intent, uuid, agentId, creationId, proof);
            await ReleaseIntentAsync(context, intent, cancellationToken);
            return true;
        },
            cancellationToken);
    }

    private async Task ReleaseIntentAsync(ControlDbContext context, IpamCreationIntent intent, CancellationToken cancellationToken)
    {
        if (intent.State == "released")
        {
            return;
        }

        await EnsureAgentBindingAsync(context, intent.NodeId, intent.AgentId, cancellationToken);
        if (intent.BindingId is not null)
        {
            IpamBinding binding = await BindingByIdAsync(context, intent.BindingId, cancellationToken) ?? throw Missing();
            int released = await context.IpamAddresses.Where(address => address.Id == binding.AddressId && address.BindingId == binding.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(address => address.BindingId, (string?)null).SetProperty(address => address.Revision, address => address.Revision + 1), cancellationToken);
            if (released != 1)
            {
                throw Conflict("Address is no longer occupied by the receipt's exact binding.");
            }
        }

        await TransitionAsync(context, intent, "released", cancellationToken);
    }

    private static void VerifyRelease(IpamCreationIntent intent, string uuid, string agentId, string creationId, IpamReleaseProof? proof)
    {
        if (intent.PlannedUuid != Uuid(uuid) || intent.AgentId != Uuid(agentId) || intent.CreationId != creationId)
        {
            throw Conflict("Termination receipt does not match the exact creation, UUID and fixed agent.");
        }

        if (proof is null || !proof.GenerationTerminated || !proof.DomainAbsent || !proof.StaticConfigurationRemoved)
        {
            throw Conflict("Termination and exact domain/static configuration cleanup must all be proven before release.");
        }
    }

    private static async Task<IpamCreationIntent> RequireIntentAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        return await ReadIntentAsync(context, Id(id), cancellationToken) ?? throw Missing();
    }

    private static async Task TransitionAsync(ControlDbContext context, IpamCreationIntent intent, string state, CancellationToken cancellationToken)
    {
        DateTime now = DateTime.UtcNow;
        int changed = await context.CreationIntents.Where(row => row.Id == intent.Id && row.Revision == intent.Revision)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.State, state).SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedAt, now), cancellationToken);
        if (changed != 1)
        {
            throw Conflict("Creation intent changed concurrently.");
        }

        if (intent.BindingId is not null)
        {
            int bindingChanged = await context.IpamBindings.Where(row => row.Id == intent.BindingId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.State, state).SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedAt, now), cancellationToken);
            if (bindingChanged != 1)
            {
                throw Conflict("The durable address binding is missing.");
            }
        }

        await AuditAsync(context, SystemActor(), "ipam.creation." + state, intent.Id, intent.CorrelationId, SafeIntent(intent), SafeIntent(intent with { State = state, Revision = intent.Revision + 1 }), cancellationToken);
    }

    private static async Task EnsureNodeAsync(ControlDbContext context, string nodeId, string nodeName, string agentId, CancellationToken cancellationToken)
    {
        bool valid = await context.Nodes.AsNoTracking().AnyAsync(
            node => node.Id == nodeId && node.Name == nodeName && node.Enabled && !node.Maintenance
                && context.NodeAgents.Any(agent => agent.NodeId == node.Id && agent.AgentId == agentId),
            cancellationToken);
        if (!valid)
        {
            throw Conflict("Node identity, enabled/maintenance policy or explicitly bound agent identity changed.");
        }
    }

    private static async Task EnsureAgentBindingAsync(ControlDbContext context, string nodeId, string agentId, CancellationToken cancellationToken)
    {
        if (!await context.NodeAgents.AnyAsync(agent => agent.NodeId == nodeId && agent.AgentId == agentId, cancellationToken))
        {
            throw Conflict("The receipt's node/agent binding no longer matches; keep occupancy quarantined.");
        }
    }

    private static async Task<IpamBinding?> BindingByIdAsync(ControlDbContext context, string id, CancellationToken cancellationToken)
    {
        IQueryable<IpamBindingRow> query = context.IpamBindings.AsNoTracking().Where(binding => binding.Id == id);
        return await BindingQuery(context, query).SingleOrDefaultAsync(cancellationToken);
    }

    private static IpamIntentAuditPayload SafeIntent(IpamCreationIntent intent)
    {
        return new(
            intent.Id,
            intent.CreationId,
            intent.PlannedUuid,
            intent.NodeId,
            intent.NodeName,
            intent.AgentId,
            intent.Name,
            intent.ActorId,
            intent.BindingId,
            intent.ImageVersionId,
            intent.ImageHash,
            intent.Mac,
            intent.State,
            intent.Revision,
            intent.OperationId);
    }

    private sealed record IpamOperationAuditPayload(string? OperationId);

    private sealed record IpamIntentAuditPayload(
        string Id,
        string CreationId,
        string PlannedUuid,
        string NodeId,
        string NodeName,
        string AgentId,
        string Name,
        string ActorId,
        string? BindingId,
        string ImageVersionId,
        string ImageHash,
        string Mac,
        string State,
        long Revision,
        string? OperationId);

    private static string Hash(string? value)
    {
        if (value is null || !_hash.IsMatch(value))
        {
            throw Invalid("A SHA-256 hexadecimal digest is required.");
        }

        return value.ToLowerInvariant();
    }

    private static string Mac(string? value)
    {
        if (value is null || !_mac.IsMatch(value) || (Convert.ToByte(value[..2], 16) & 1) != 0 || value.Equals("00:00:00:00:00:00", StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("A nonzero unicast MAC address is required.");
        }

        return value.ToLowerInvariant();
    }
}
