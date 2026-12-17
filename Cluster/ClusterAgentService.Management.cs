using Cluster.Images;
using Cluster.Persistence;
using Cluster.Services;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Kvm.Protos;
using ImageMetadata = Cluster.Images.ImageUploadMetadata;

namespace Cluster;

public sealed partial class ClusterAgentService
{
    public override Task<AgentCapabilitiesReply> GetAgentCapabilities(Empty request, ServerCallContext context)
    {
        if (agentIdentity is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "The durable agent identity is unavailable."));
        }

        return Task.FromResult(new AgentCapabilitiesReply
        {
            AgentId = agentIdentity.AgentId,
            ProtocolVersion = 1,
            ProvisioningReceipts = provisioningLifecycle is not null,
            ExpectedUuidDelete = provisioningLifecycle is not null,
            ImageTransfer = imageTransfer is not null,
        });
    }

    public override async Task<ProvisioningReceiptReply> GetProvisioningReceipt(ProvisioningReceiptRequest request, ServerCallContext context)
    {
        RequireProvisioning();
        return ToReceipt(await provisioningLifecycle!.GetReceiptAsync(request.CreationId, request.ExpectedAgentId, context.CancellationToken));
    }

    public override async Task<ProvisioningEvidenceReply> GetProvisioningEvidence(ProvisioningReceiptRequest request, ServerCallContext context)
    {
        RequireProvisioning();
        try
        {
            ProvisioningDomainEvidence evidence = await provisioningLifecycle!.GetEvidenceAsync(request.CreationId, request.ExpectedAgentId, context.CancellationToken);
            ProvisioningEvidenceReply reply = new()
            {
                Receipt = ToReceipt(evidence.Receipt),
                ManagedDomainVerified = evidence.ManagedDomainVerified,
                CreationMarkerVerified = evidence.CreationMarkerVerified,
                Mac = evidence.Mac,
                Bridge = evidence.Bridge,
                Address = evidence.Address,
            };
            if (evidence.VirtualMachine is not null)
            {
                reply.VirtualMachine = ToContract(evidence.VirtualMachine);
            }

            return reply;
        }
        catch (KeyNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "The provisioning receipt was not found."));
        }
        catch (InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The current domain evidence does not match the durable creation."));
        }
    }

    public override async Task<ProvisioningReceiptReply> TerminateCreation(TerminateCreationRequest request, ServerCallContext context)
    {
        RequireProvisioning();
        return ToReceipt(await provisioningLifecycle!.TerminateAsync(request.CreationId, request.ExpectedAgentId, request.Name, request.ExpectedUuid, request.RequestFingerprint, context.CancellationToken));
    }

    public override async Task<ProvisioningReceiptReply> DeleteVirtualMachineWithReceipt(DeleteVirtualMachineRequest request, ServerCallContext context)
    {
        RequireProvisioning();
        return ToReceipt(await provisioningLifecycle!.DeleteAsync(request.Name, request.ExpectedUuid, request.CreationId, request.ExpectedAgentId, request.DeleteId, request.Force, request.DeleteStorage, context.CancellationToken));
    }

    public override async Task<InspectImagePathReply> InspectImagePath(InspectImagePathRequest request, ServerCallContext context)
    {
        RequireImages();
        agentIdentity!.RequireExpectedAgent(request.ExpectedAgentId);
        try
        {
            return await imageTransfer!.InspectPathAsync(request.HasPath ? request.Path : null, request.ExpectedAgentId, context.CancellationToken);
        }
        catch (ArgumentException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid path in the configured template directory."));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "The template is unavailable, unsafe or unsupported."));
        }
    }

    public override async Task<ImageTransferReceiptReply> GetImageTransferReceipt(ImageTransferReceiptRequest request, ServerCallContext context)
    {
        RequireImages();
        agentIdentity!.RequireExpectedAgent(request.ExpectedAgentId);
        ImageTransferReceipt receipt = request.Reconcile
            ? await imageTransfer!.ReconcileAsync(request.UploadId, request.ExpectedAgentId, context.CancellationToken)
            : await imageTransfer!.GetReceiptAsync(request.UploadId, request.ExpectedAgentId, context.CancellationToken)
                ?? throw new RpcException(new Status(StatusCode.NotFound, "The image upload receipt was not found."));
        return ToImageReceipt(receipt);
    }

    public override async Task<ImageTransferReceiptReply> AbortImageTransfer(ImageTransferReceiptRequest request, ServerCallContext context)
    {
        RequireImages();
        agentIdentity!.RequireExpectedAgent(request.ExpectedAgentId);
        Kvm.Protos.ImageUploadMetadata? metadata = request.Metadata;
        if (metadata is null || metadata.UploadId != request.UploadId || metadata.ExpectedAgentId != request.ExpectedAgentId)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Abort requires immutable metadata matching the exact upload and agent."));
        }

        ImageMetadata attempt = new(metadata.UploadId, metadata.VersionId, metadata.ExpectedAgentId, metadata.PhysicalSizeBytes, metadata.Sha256, metadata.AttemptId, checked((long)metadata.VirtualSizeBytes));
        return ToImageReceipt(await imageTransfer!.AbortAsync(attempt, request.HasExistingFileName ? request.ExistingFileName : null, context.CancellationToken));
    }

    public override async Task<ImageTransferReceiptReply> RegisterExistingImage(RegisterExistingImageRequest request, ServerCallContext context)
    {
        RequireImages();
        if (request.Metadata is null)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Image registration metadata is required."));
        }

        Kvm.Protos.ImageUploadMetadata metadata = request.Metadata;
        agentIdentity!.RequireExpectedAgent(metadata.ExpectedAgentId);
        ImageTransferReceipt receipt = await imageTransfer!.RegisterExistingAsync(new ImageMetadata(metadata.UploadId, metadata.VersionId, metadata.ExpectedAgentId, metadata.PhysicalSizeBytes, metadata.Sha256, metadata.AttemptId, checked((long)metadata.VirtualSizeBytes)), request.FileName, metadata.ExpectedAgentId, context.CancellationToken);
        return ToImageReceipt(receipt);
    }

    public override async Task<ImageTransferReceiptReply> VerifyImageReplica(VerifyImageReplicaRequest request, ServerCallContext context)
    {
        RequireImages();
        agentIdentity!.RequireExpectedAgent(request.ExpectedAgentId);
        ImageTransferReceipt receipt = await imageTransfer!.VerifyReplicaAsync(request.VersionId, request.ExpectedAgentId, request.Sha256, request.FileName, context.CancellationToken);
        return ToImageReceipt(receipt);
    }

    private void RequireProvisioning()
    {
        if (agentIdentity is null || provisioningLifecycle is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Identity-aware provisioning is unavailable."));
        }
    }

    private void RequireImages()
    {
        if (agentIdentity is null || imageTransfer is null)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "Verified image transfer is unavailable."));
        }
    }

    private static ProvisioningReceiptReply ToReceipt(ProvisioningReceipt receipt)
    {
        return new ProvisioningReceiptReply
        {
            CreationId = receipt.CreationId,
            Uuid = receipt.Uuid,
            Name = receipt.Name,
            RequestFingerprint = receipt.Fingerprint,
            AgentId = receipt.AgentId,
            State = receipt.State.ToString(),
            CanRelease = receipt.CanRelease,
            Attempt = receipt.Attempt,
            DeleteId = receipt.DeleteId ?? string.Empty,
        };
    }

    private static ImageTransferReceiptReply ToImageReceipt(ImageTransferReceipt receipt)
    {
        return new ImageTransferReceiptReply
        {
            UploadId = receipt.UploadId,
            VersionId = receipt.VersionId,
            AgentId = receipt.AgentId,
            RequestFingerprint = receipt.Fingerprint,
            State = receipt.State.ToString(),
            FileName = receipt.FileName,
            PhysicalSizeBytes = receipt.PhysicalSizeBytes,
            VirtualSizeBytes = checked((ulong)(receipt.VirtualSizeBytes ?? 0)),
            Sha256 = receipt.Sha256,
            BytesWritten = receipt.BytesWritten,
            FileIdentity = receipt.FileIdentity,
            ValidationVersion = receipt.ValidationVersion,
            AttemptId = receipt.AttemptId,
            PublicationIntent = receipt.PublicationIntent,
            ReservedBytes = receipt.ReservedBytes,
        };
    }
}
