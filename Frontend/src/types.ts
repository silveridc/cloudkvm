export type MaybeNumber = number | null | undefined;
export type VmState = 'unspecified' | 'running' | 'blocked' | 'paused' | 'shutdown' | 'shutoff' | 'crashed' | 'powerManagementSuspended';
export type OperationStatus = 'queued' | 'running' | 'succeeded' | 'failed' | 'aborted' | 'cancelled';
export type PowerAction = 'start' | 'shutdown' | 'reboot' | 'force-off' | 'reset' | 'pause' | 'resume';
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
export interface Operation extends OperationSummary { result?: Vm | Bridge | NatRule | import('./maintenance-types').BatchPowerResult | null; provisioningIntentId?: string | null }
export interface AcceptedOperation { operation: Operation; location: string }
export interface VncConsole { url: string; expiresAt: string }
export interface VmCredentialsResetRequest { expectedUuid: string; userName: string; password?: string; sshAuthorizedKeys?: string[] }
export interface VmCredentialsReset { name: string; uuid: string; guestAgent: string; passwordApplied: boolean; sshKeysApplied: boolean }
export interface VmRescueState { name: string; uuid: string; enabled: boolean; isoPath: string; rebooted: boolean }
export interface ReinstallVmRequest {
    expectedUuid: string;
    imageVersionId: string;
    baseImage?: string;
    force: boolean;
    start: boolean;
    resetNvram: boolean;
    cloudInit: { userName: string; sshAuthorizedKeys: string[]; ipv4Address: string; ipv4Gateway: string | null; dnsServers: string[]; searchDomain: string };
}
export interface VmRecycleBinItem {
    id: string;
    nodeId: string;
    nodeName: string;
    vmName: string;
    vmUuid: string;
    primaryIp?: string | null;
    ownershipKind: string;
    state: string;
    retentionDays: number;
    recycledAt: string;
    expiresAt: string;
    restoredAt?: string | null;
    purgedAt?: string | null;
    actorName: string;
    revision: number;
}
export interface VmHardwareOptions {
    name: string;
    uuid: string;
    revision: string;
    bootOrder: string[];
    machineType: string;
    bios: string;
    cpuMode: string;
    cpuModel: string;
    isTemplate: boolean;
    configOnly: boolean;
}
export interface UpdateVmHardwareOptionsRequest {
    expectedUuid: string;
    expectedRevision: string;
    bootOrder?: string[];
    machineType?: string;
    bios?: string;
    cpuMode?: string;
    cpuModel?: string;
}
export interface CloneVmRequest {
    sourceExpectedUuid: string;
    targetName: string;
    linked: boolean;
    bridgeName: string;
    macAddress: string;
    memoryMiB: number;
    virtualCpuCount: number;
    start: boolean;
    cloudInit: { userName: string; sshAuthorizedKeys: string[]; ipv4Address: string; ipv4Gateway: string | null; dnsServers: string[]; searchDomain: string };
}
export interface VmSnapshot {
    name: string;
    description: string;
    state: string;
    createdAt: string;
    isCurrent: boolean;
    parentName: string;
}
export interface VmBackup {
    backupId: string;
    vmName: string;
    vmUuid: string;
    description: string;
    state: string;
    sizeBytes: number;
    diskSha256: string;
    createdAt: string;
    expiresAt?: string | null;
    ownershipKind: string;
    policyId?: string | null;
    actorName: string;
}
export interface VmBackupPolicy {
    id: string;
    nodeId: string;
    nodeName: string;
    vmUuid: string;
    vmName: string;
    enabled: boolean;
    intervalHours: number;
    retentionCount: number;
    retentionDays: number;
    nextRunAt: string;
    lastRunAt?: string | null;
    lastStatus?: string | null;
    revision: number;
    updatedAt: string;
}
export interface UpsertVmBackupPolicyRequest {
    expectedUuid: string;
    enabled: boolean;
    intervalHours: number;
    retentionCount: number;
    retentionDays: number;
}
export interface StoragePool {
    name: string;
    kind: string;
    path: string;
    contents: string[];
    totalBytes?: number | null;
    availableBytes?: number | null;
    available: boolean;
}
export interface IsoImage {
    fileName: string;
    sizeBytes: number;
    modifiedAt: string;
}
export interface IsoLibrary {
    directory: string;
    images: IsoImage[];
}
export interface VmMedia {
    name: string;
    uuid: string;
    targetDevice: string;
    mountedIsoFileName: string;
    persistentApplied: boolean;
    liveApplied: boolean;
}
export interface VmDataDisk {
    targetDevice: string;
    diskId: string;
    fileName: string;
    virtualSizeBytes: number;
    physicalSizeBytes: number;
    format: string;
    managed: boolean;
    canResize: boolean;
}
export interface VmFirewallRule {
    id: string;
    vmUuid: string;
    vmName: string;
    direction: string;
    protocol: string;
    portRange: string;
    cidr: string;
    action: string;
    priority: number;
    enabled: boolean;
    notes: string;
    updatedAt: string;
}
export interface FloatingIp {
    id: string;
    address: string;
    state: string;
    vmUuid?: string | null;
    vmName?: string | null;
    notes: string;
    updatedAt: string;
}
export interface BandwidthTemplate {
    id: string;
    name: string;
    inboundMbps?: number | null;
    outboundMbps?: number | null;
    totalBytesPerSecond?: number | null;
    totalIops?: number | null;
    updatedAt: string;
}
export interface MigrationPreflight {
    name: string;
    uuid: string;
    allowed: boolean;
    blockers: string[];
    passthroughDeviceCount: number;
}
export interface HaPolicy {
    id: string;
    vmUuid: string;
    vmName: string;
    enabled: boolean;
    priority: number;
    maxRestarts: number;
    requireQuorum: boolean;
    state: string;
    updatedAt: string;
}
export interface ReplicationJob {
    id: string;
    vmUuid: string;
    vmName: string;
    targetNode: string;
    intervalHours: number;
    enabled: boolean;
    lastStatus?: string | null;
    nextRunAt: string;
    updatedAt: string;
}
export interface HostPciDevice {
    address: string;
    vendorId: string;
    deviceId: string;
    pciClass: string;
    iommuGroup: string;
    driver: string;
    isVgpuOrMdev: boolean;
    assignedVmName: string;
}
export interface HostUsbDevice {
    vendorId: string;
    productId: string;
    busNum: string;
    devNum: string;
    productName: string;
    assignedVmName: string;
}
export interface VmPassthrough {
    name: string;
    uuid: string;
    pciAddresses: string[];
    usbVendorProducts: string[];
}
export interface AlertRule {
    id: string;
    name: string;
    metric: string;
    threshold: number;
    nodeFilter: string;
    hasWebhook: boolean;
    enabled: boolean;
    createdAt: string;
}
export interface AlertEvent {
    id: string;
    ruleId: string;
    ruleName: string;
    nodeName: string;
    metric: string;
    observedValue: number;
    threshold: number;
    state: string;
    triggeredAt: string;
    resolvedAt?: string | null;
}
export interface ApiToken {
    id: string;
    name: string;
    prefix: string;
    permissions: string[];
    expiresAt: string;
    lastUsedAt?: string | null;
    revoked: boolean;
    createdAt: string;
}
export interface IssuedApiToken {
    token: ApiToken;
    plainTextToken: string;
}
export interface TotpStatus {
    enabled: boolean;
    configured: boolean;
    recoveryCodesRemaining: number;
}
export interface TotpSetup {
    secretBase32: string;
    otpAuthUri: string;
}
export interface TotpEnable {
    enabled: boolean;
    recoveryCodes: string[];
}
