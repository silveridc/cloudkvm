export interface VmPolicy {
    name: string; uuid: string; revision: string;
    deleteProtection: boolean; autoStart: boolean; startupOrder: number;
    startupDelaySeconds: number; shutdownTimeoutSeconds: number;
}
export type VmPolicyWrite = Omit<VmPolicy, 'name' | 'uuid' | 'agentId'> & { expectedUuid: string };
export interface VmInterfaceLimit { interfaceMac: string; inboundMbps: number; outboundMbps: number; inboundKiBPerSecond: number; outboundKiBPerSecond: number }
export interface VmDiskLimit { diskTarget: string; totalBytesPerSecond: number; readBytesPerSecond: number; writeBytesPerSecond: number; totalIops: number; readIops: number; writeIops: number }
export interface VmLimits {
    name: string; uuid: string; nodeId: string; agentId: string; revision: string;
    interfaces: VmInterfaceLimit[]; disks: VmDiskLimit[]; configOnly: boolean;
}
export interface VmLimitsWrite {
    expectedUuid: string; revision: string; interfaceMac?: string; diskTarget?: string;
    inboundMbps?: number; outboundMbps?: number; totalBytesPerSecond?: number;
    readBytesPerSecond?: number; writeBytesPerSecond?: number; totalIops?: number;
    readIops?: number; writeIops?: number; applyLive: boolean;
}
export interface VmLimitsResult { limits: VmLimits; persistentApplied: boolean; liveApplied: boolean; liveMessage: string }
export interface BatchPowerResult { results: { name: string; uuid: string; status: string; message: string }[] }
export interface HostDiagnostics {
    node: string; observedAt: string; minutes: number; lines: number; systemdStatus: string; journalStatus: string; truncated: boolean;
    units: { unit: string; availability: string; loadState: string; activeState: string; subState: string }[];
    journal: { timestamp: string; unit: string; priority?: number | null; category: string }[];
}
