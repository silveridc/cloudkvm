import { ADMIN_API_PREFIX, apiPath } from './api';
import type { ApiClient } from './api';
import type {
    AdminActor, AdminRoleDescriptor, AdminRoleWrite, PermissionDescriptor, AdminUser, AdminUserCreate, AdminUserWrite, AuditEvent, DeletedResource, ImageRecord,
    ImageWrite, ManagedNode, ManagedNodeCreate, ManagedNodeWrite, NodeCheck, NodeGroup,
    NodeGroupWrite, NodeInventory, Region, RegionWrite,
} from './resource-types';

const resourcesPath = `${ADMIN_API_PREFIX}/resources`;
const usersPath = `${ADMIN_API_PREFIX}/access/users`;
const rolesPath = `${ADMIN_API_PREFIX}/access/roles`;

async function get<T>(api: ApiClient, path: string, signal?: AbortSignal): Promise<T> {
    return (await api.request<T>(path, 'GET', undefined, signal)).data;
}

async function write<T>(api: ApiClient, path: string, method: string, body?: unknown): Promise<T> {
    return (await api.request<T>(path, method, body)).data;
}

function recordPath(collection: string, id: string): string {
    return `${collection}/${encodeURIComponent(id)}`;
}

function remove(api: ApiClient, collection: string, id: string, revision: number): Promise<DeletedResource> {
    const query = new URLSearchParams({ revision: String(revision) });
    return write<DeletedResource>(api, `${recordPath(collection, id)}?${query}`, 'DELETE');
}

export function getRegions(api: ApiClient, signal?: AbortSignal): Promise<Region[]> {
    return get<Region[]>(api, `${resourcesPath}/regions`, signal);
}

export function createRegion(api: ApiClient, request: RegionWrite): Promise<Region> {
    return write<Region>(api, `${resourcesPath}/regions`, 'POST', request);
}

export function updateRegion(api: ApiClient, id: string, request: RegionWrite & { revision: number }): Promise<Region> {
    return write<Region>(api, recordPath(`${resourcesPath}/regions`, id), 'PUT', request);
}

export function deleteRegion(api: ApiClient, region: Pick<Region, 'id' | 'revision'>): Promise<DeletedResource> {
    return remove(api, `${resourcesPath}/regions`, region.id, region.revision);
}

export function getNodeGroups(api: ApiClient, signal?: AbortSignal): Promise<NodeGroup[]> {
    return get<NodeGroup[]>(api, `${resourcesPath}/nodegroups`, signal);
}

export function createNodeGroup(api: ApiClient, request: NodeGroupWrite): Promise<NodeGroup> {
    return write<NodeGroup>(api, `${resourcesPath}/nodegroups`, 'POST', request);
}

export function updateNodeGroup(api: ApiClient, id: string, request: NodeGroupWrite & { revision: number }): Promise<NodeGroup> {
    return write<NodeGroup>(api, recordPath(`${resourcesPath}/nodegroups`, id), 'PUT', request);
}

export function deleteNodeGroup(api: ApiClient, group: Pick<NodeGroup, 'id' | 'revision'>): Promise<DeletedResource> {
    return remove(api, `${resourcesPath}/nodegroups`, group.id, group.revision);
}

export function getManagedNodes(api: ApiClient, signal?: AbortSignal): Promise<ManagedNode[]> {
    return get<ManagedNode[]>(api, `${resourcesPath}/nodes`, signal);
}

export function createManagedNode(api: ApiClient, request: ManagedNodeCreate): Promise<ManagedNode> {
    return write<ManagedNode>(api, `${resourcesPath}/nodes`, 'POST', request);
}

export function updateManagedNode(api: ApiClient, id: string, request: ManagedNodeWrite & { revision: number }): Promise<ManagedNode> {
    return write<ManagedNode>(api, recordPath(`${resourcesPath}/nodes`, id), 'PUT', request);
}

export function deleteManagedNode(api: ApiClient, node: Pick<ManagedNode, 'id' | 'revision'>): Promise<DeletedResource> {
    return remove(api, `${resourcesPath}/nodes`, node.id, node.revision);
}

export function checkManagedNode(api: ApiClient, id: string): Promise<NodeCheck> {
    return write<NodeCheck>(api, `${recordPath(`${resourcesPath}/nodes`, id)}/check`, 'POST');
}

export function getNodeInventory(api: ApiClient, node: string, signal?: AbortSignal): Promise<NodeInventory> {
    return get<NodeInventory>(api, apiPath(node, '/inventory'), signal);
}

export function getImages(api: ApiClient, signal?: AbortSignal): Promise<ImageRecord[]> {
    return get<ImageRecord[]>(api, `${resourcesPath}/images`, signal);
}

export function createImage(api: ApiClient, request: ImageWrite): Promise<ImageRecord> {
    return write<ImageRecord>(api, `${resourcesPath}/images`, 'POST', request);
}

export function updateImage(api: ApiClient, id: string, request: ImageWrite & { revision: number }): Promise<ImageRecord> {
    return write<ImageRecord>(api, recordPath(`${resourcesPath}/images`, id), 'PUT', request);
}

export function deleteImage(api: ApiClient, image: Pick<ImageRecord, 'id' | 'revision'>): Promise<DeletedResource> {
    return remove(api, `${resourcesPath}/images`, image.id, image.revision);
}

export function getAdminUsers(api: ApiClient, signal?: AbortSignal): Promise<AdminUser[]> {
    return get<AdminUser[]>(api, usersPath, signal);
}

export function createAdminUser(api: ApiClient, request: AdminUserCreate): Promise<AdminUser> {
    return write<AdminUser>(api, usersPath, 'POST', request);
}

export function updateAdminUser(api: ApiClient, id: string, request: AdminUserWrite & { revision: number }): Promise<AdminUser> {
    return write<AdminUser>(api, recordPath(usersPath, id), 'PUT', request);
}

export function deleteAdminUser(api: ApiClient, user: Pick<AdminUser, 'id' | 'revision'>): Promise<DeletedResource> {
    return remove(api, usersPath, user.id, user.revision);
}

export function getRoles(api: ApiClient, signal?: AbortSignal) { return get<AdminRoleDescriptor[]>(api, rolesPath, signal); }
export function getPermissionCatalog(api: ApiClient, signal?: AbortSignal) { return get<{ actor: AdminActor; roles: AdminRoleDescriptor[]; permissions: string[]; catalog: PermissionDescriptor[] }>(api, `${ADMIN_API_PREFIX}/access/permissions`, signal); }
export function createRole(api: ApiClient, body: AdminRoleWrite) { return write<AdminRoleDescriptor>(api, rolesPath, 'POST', body); }
export function updateRole(api: ApiClient, id: string, body: AdminRoleWrite & { revision: number }) { return write<AdminRoleDescriptor>(api, recordPath(rolesPath, id), 'PUT', body); }
export function deleteRole(api: ApiClient, record: AdminRoleDescriptor) { return remove(api, rolesPath, record.id, record.revision); }

export function getAuditEvents(api: ApiClient, before?: number, signal?: AbortSignal): Promise<AuditEvent[]> {
    const query = new URLSearchParams({ limit: '50' });
    if (before !== undefined) query.set('before', String(before));
    return get<AuditEvent[]>(api, `${ADMIN_API_PREFIX}/audits?${query}`, signal);
}
