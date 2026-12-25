export type AdminRole = 'administrator' | 'operator' | 'reader' | `custom:${string}`;

export interface PermissionDescriptor { name: string; displayName?: string; description: string; scope?: string }
export interface AdminRoleDescriptor {
    id: string; name: string; displayName: string; description: string;
    permissions: string[]; revision: number; builtIn: boolean;
}
export interface AdminRoleWrite { name: string; displayName: string; description: string; permissions: string[] }

export interface AdminActor {
    id: string;
    userName: string;
    displayName: string;
    role: AdminRole;
    roleDisplayName?: string;
    roleRevision: number;
    permissions: string[];
    builtIn?: boolean;
    allNodes: boolean;
    nodes: string[];
    allIpPools: boolean;
    ipPoolIds: string[];
    allImageVersions: boolean;
    imageVersionIds: string[];
}

export interface CurrentAdmin {
    actor: AdminActor;
    expiresAt?: string | null;
}

export interface AdminLogin extends CurrentAdmin {
    token: string;
}

export interface ResourceRecord {
    id: string;
    revision: number;
    createdAt: string;
    updatedAt: string;
}

export interface Region extends ResourceRecord {
    name: string;
    description: string;
}

export interface NodeGroup extends Region {
    regionId: string | null;
}

export interface NodeCheck {
    checkedAt: string;
    reachable: boolean;
    status: string;
    message: string;
    latencyMs: number | null;
    hostName: string | null;
    agentVersion: string | null;
    inventorySupported: boolean;
}

export interface ManagedNode extends ResourceRecord {
    name: string;
    displayName: string;
    address: string;
    regionId: string | null;
    groupId: string | null;
    enabled: boolean;
    maintenance: boolean;
    allowSelfSignedCertificate: boolean;
    rpcTokenConfigured: boolean;
    agentId?: string | null;
    lastCheck?: NodeCheck | null;
}

export interface NodeImage {
    file: string;
    fileSizeBytes: number;
    lastModifiedAt: string;
    qcow2HeaderValid: boolean;
    virtualSizeBytes?: number | null;
}

export interface NodeInventory {
    hostName: string;
    agentVersion: string;
    observedAt: string;
    images: NodeImage[];
    allowedBridges: string[];
    tools: { name: string; available: boolean }[];
    imageDirectoryAvailable: boolean;
    storageDirectoryAvailable: boolean;
    storageTotalBytes?: number | null;
    storageAvailableBytes?: number | null;
    maximumMemoryMiB: number;
    maximumVirtualCpuCount: number;
    maximumVirtualMachines: number;
    firmwareAvailable: boolean;
    imagesTruncated: boolean;
}

export interface ImageRecord extends ResourceRecord {
    name: string;
    file: string;
    osFamily: string;
    architecture: 'x86_64';
    description: string;
    enabled: boolean;
}

export interface AdminUser extends AdminActor, ResourceRecord {
    enabled: boolean;
}

export interface AuditEvent {
    id: number;
    time: string;
    actorId: string;
    actorName: string;
    action: string;
    target: string;
    outcome: string;
    node?: string | null;
    operationId?: string | null;
    correlationId?: string | null;
    changes?: unknown;
}

export interface RegionWrite {
    name: string;
    description: string;
}

export interface NodeGroupWrite extends RegionWrite {
    regionId: string | null;
}

export interface ManagedNodeWrite {
    displayName: string;
    address: string;
    regionId: string | null;
    groupId: string | null;
    enabled: boolean;
    maintenance: boolean;
    allowSelfSignedCertificate: boolean;
    rpcToken?: string;
}

export interface ManagedNodeCreate extends ManagedNodeWrite {
    name: string;
    rpcToken: string;
}

export interface ImageWrite {
    name: string;
    file: string;
    osFamily: string;
    architecture: 'x86_64';
    description: string;
    enabled: boolean;
}

export interface AdminUserWrite {
    userName?: string;
    displayName: string;
    password?: string;
    role: AdminRole;
    allNodes: boolean;
    nodes: string[];
    allIpPools: boolean;
    ipPoolIds: string[];
    allImageVersions: boolean;
    imageVersionIds: string[];
    enabled: boolean;
}

export interface AdminUserCreate extends AdminUserWrite {
    userName: string;
    password: string;
}

export interface DeletedResource {
    deleted: boolean;
}
