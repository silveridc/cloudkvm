export type MaybeNumber = number | null | undefined;
export type VmState = 'unspecified' | 'running' | 'blocked' | 'paused' | 'shutdown' | 'shutoff' | 'crashed' | 'powerManagementSuspended';
export type OperationStatus = 'queued' | 'running' | 'succeeded' | 'failed' | 'aborted';
export type PowerAction = 'start' | 'shutdown' | 'reboot' | 'force-off';
export type BridgeType = 'linux' | 'open-vswitch';

export interface HostMetrics {
    cpuUsageRatio?: MaybeNumber;
    logicalCpuCount?: MaybeNumber;
    memoryTotalBytes?: MaybeNumber;
    memoryAvailableBytes?: MaybeNumber;
    virtualMachineDirectory: string;
    diskTotalBytes?: MaybeNumber;
    diskAvailableBytes?: MaybeNumber;
    uptimeSeconds?: MaybeNumber;
}
export interface VmMetrics {
    cpuUsageRatio?: MaybeNumber;
    memoryUsedBytes?: MaybeNumber;
    allocatedVirtualCpuCount?: MaybeNumber;
    allocatedMemoryBytes?: MaybeNumber;
}
export interface ClusterNode {
    node: string;
    online: boolean;
    lastSeen?: string | null;
    host?: HostMetrics | null;
    virtualMachines: { count: number; managedCount?: MaybeNumber; activeCount?: MaybeNumber; allocatedVirtualCpuCount?: MaybeNumber; allocatedMemoryMiB?: MaybeNumber };
}
export interface HostStatus {
    node: string;
    hostName: string;
    libvirtUri: string;
    hypervisorType: string;
    hypervisorVersion: string;
    metrics?: HostMetrics | null;
}
export interface Vm {
    primaryIp?: string | null;
    nodeId: string;
    metadata: { displayName: string; notes: string; revision: number };
    name: string;
    uuid: string;
    id: number;
    state: VmState;
    memoryMiB: number;
    virtualCpuCount: number;
    persistent: boolean;
    configOnly?: boolean;
    fullAdopted?: boolean;
    metrics?: VmMetrics | null;
}
export interface SystemDisk {
    file: string;
    sizeGiB: number;
    target?: string;
    canResize?: boolean;
    resizeReason?: string;
    adopted?: boolean;
}
export interface VmConfig {
    name: string;
    state: VmState;
    running: boolean;
    persistentVirtualCpuCount: number;
    persistentMemoryMiB: number;
    liveVirtualCpuCount: number;
    liveMemoryMiB: number;
    configOnly?: boolean;
    fullAdopted?: boolean;
    systemDisk?: SystemDisk | null;
}
export interface VmAdoptionCandidate {
    name: string;
    uuid: string;
    state: VmState;
    persistent: boolean;
    eligible: boolean;
    reason: string;
    configOnly?: boolean;
}
export interface VmAdoptionCandidates { enabled: boolean; candidates: VmAdoptionCandidate[] }
export interface AdoptionStorageEntry {
    target: string;
    file: string;
    kind: string;
    managed: boolean;
    canResize: boolean;
    reason: string;
}
export interface VmAdoptionPreview {
    candidate: VmAdoptionCandidate;
    configurationFingerprint: string;
    persistentVirtualCpuCount: number;
    persistentMemoryMiB: number;
    fullEligible?: boolean;
    fullReason?: string;
    storageFingerprint?: string;
    storage?: AdoptionStorageEntry[];
}
export interface VmAdoptionRequest {
    uuid: string;
    configurationFingerprint: string;
    full: boolean;
    storageFingerprint?: string;
}
export interface ConfigUpdate {
    persistentApplied: boolean;
    liveApplied: boolean;
    liveMessage: string;
    persistentVirtualCpuCount: number;
    persistentMemoryMiB: number;
    liveVirtualCpuCount: number;
    liveMemoryMiB: number;
}
export interface UpdateConfigRequest { virtualCpuCount?: number; memoryMiB?: number; applyLive: boolean }
export interface CreateVmRequest {
    name: string;
    memoryMiB: number;
    virtualCpuCount: number;
    imageVersionId: string;
    ipPoolId?: string;
    bridgeName: string;
    macAddress: string;
    start: boolean;
    cloudInit: {
        userName: string;
        sshAuthorizedKeys: string[];
        ipv4Address: string;
        ipv4Gateway: string | null;
        dnsServers: string[];
        searchDomain: string;
    };
}
export interface Bridge { name: string; type: BridgeType; ports: string[]; up: boolean }
export interface NatRule {
    id: string;
    protocol: string;
    listenAddress: string;
    listenPort: number;
    targetAddress: string;
    targetPort: number;
}
export type CreateNatRequest = Omit<NatRule, 'id'>;
export interface OperationSummary {
    id: string;
    type: string;
    node: string;
    status: OperationStatus;
    grpcStatusCode?: string | null;
    error?: string | null;
    createdAt: string;
    startedAt?: string | null;
    actor?: { id: string; userName: string; displayName: string; role: string } | null;
    target?: string | null;
    completedAt?: string | null;
}
export interface OperationFilters { status?: string; type?: string; target?: string; actorId?: string; from?: string; to?: string }
export interface OperationPage { items: OperationSummary[]; hasMore: boolean; nextCursor?: string | null; scanLimitReached: boolean }
export interface Operation extends OperationSummary { result?: Vm | Bridge | NatRule | null; provisioningIntentId?: string | null }
export interface AcceptedOperation { operation: Operation; location: string }
export interface VncConsole { url: string; expiresAt: string }
