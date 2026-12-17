import { ADMIN_API_PREFIX } from './api';
import type { ApiClient } from './api';

export interface CursorPage<T> { items: T[]; nextCursor?: string | null }
export interface PoolWrite { name: string; cidr: string; gateway: string | null; dnsServers: string[]; searchDomains: string[]; enabled: boolean; nodeBindings: { nodeId: string; bridge: string }[] }
export interface IpPool extends PoolWrite { id: string; revision: number; createdAt: string; updatedAt: string; nodeBindings: { nodeId: string; nodeName: string; bridge: string }[]; registeredAddresses: number; availableAddresses: number; occupiedAddresses: number }
export interface IpAddress { id: string; poolId: string; address: string; state: 'available' | 'unavailable' | 'reserved' | 'provisioning' | 'bound' | 'quarantined'; bindingId: string | null; revision: number }
export interface IpBinding { id: string; intentId: string; creationId: string; poolId: string; addressId: string; address: string; nodeId: string; nodeName: string; agentId: string; name: string; plannedUuid: string; mac: string; actorId: string; operationId: string | null; imageVersionId: string; imageHash: string; state: string; revision: number; createdAt: string; updatedAt: string }
export interface ImageVersion { versionId: string; name: string; osFamily: string; architecture: string; sha256: string; sizeBytes: number; virtualSizeBytes: number; fileName: string; status: string; enabled: boolean; revision: number; createdAt: string; updatedAt: string }
export interface ImageReplica { versionId: string; nodeId: string; node: string; agentId: string; fileName: string; sha256: string; sizeBytes: number; virtualSizeBytes: number; status: string; fileIdentity: string; validationVersion: string; revision: number; observedAt: string }
export interface ImageUpload { uploadId: string; attemptId: string; versionId: string; nodeId: string; node: string; agentId: string; actorId: string; sha256: string; sizeBytes: number; virtualSizeBytes: number; status: string; revision: number; createdAt: string; updatedAt: string }
export type ImageRegistration = { node: string; path: string } & (
    | Pick<ImageVersion, 'name' | 'osFamily' | 'architecture'>
    | { versionId: string; versionRevision: number }
);
const ipam = `${ADMIN_API_PREFIX}/ipam`;
const images = `${ADMIN_API_PREFIX}/images`;
const segment = encodeURIComponent;
async function get<T>(api: ApiClient, path: string, signal?: AbortSignal): Promise<T> { return (await api.request<T>(path, 'GET', undefined, signal)).data; }
export function getPools(api: ApiClient, node = '', after = '', signal?: AbortSignal) { const query = new URLSearchParams({ limit: '50' }); if (node) query.set('node', node); if (after) query.set('after', after); return get<CursorPage<IpPool>>(api, `${ipam}/pools?${query}`, signal); }
export function getPool(api: ApiClient, id: string, signal?: AbortSignal) { return get<IpPool>(api, `${ipam}/pools/${segment(id)}`, signal); }
export async function savePool(api: ApiClient, body: PoolWrite, record?: IpPool) { return (await api.request<IpPool>(`${ipam}/pools${record ? `/${segment(record.id)}` : ''}`, record ? 'PUT' : 'POST', { ...body, revision: record?.revision ?? 0 })).data; }
export async function deletePool(api: ApiClient, record: IpPool) { await api.request(`${ipam}/pools/${segment(record.id)}?revision=${record.revision}`, 'DELETE'); }
export function getAddresses(api: ApiClient, id: string, after = '', signal?: AbortSignal) { const query = new URLSearchParams({ limit: '50' }); if (after) query.set('after', after); return get<CursorPage<IpAddress>>(api, `${ipam}/pools/${segment(id)}/addresses?${query}`, signal); }
export async function registerAddresses(api: ApiClient, pool: IpPool, addresses: string[]) { return (await api.request(`${ipam}/pools/${segment(pool.id)}/addresses`, 'POST', { addresses, revision: pool.revision })).data; }
export async function deleteAddress(api: ApiClient, address: IpAddress) { await api.request(`${ipam}/pools/${segment(address.poolId)}/addresses/${segment(address.id)}?revision=${address.revision}`, 'DELETE'); }
export function getBindings(api: ApiClient, id: string, after = '', signal?: AbortSignal) { const query = new URLSearchParams({ limit: '50' }); if (after) query.set('after', after); return get<CursorPage<IpBinding>>(api, `${ipam}/pools/${segment(id)}/bindings?${query}`, signal); }
export function getBinding(api: ApiClient, id: string, signal?: AbortSignal) { return get<IpBinding>(api, `${ipam}/bindings/${segment(id)}`, signal); }
export function getVersions(api: ApiClient, signal?: AbortSignal) { return get<ImageVersion[]>(api, `${images}/versions?limit=100`, signal); }
export function getReplicas(api: ApiClient, id: string, signal?: AbortSignal) { return get<ImageReplica[]>(api, `${images}/versions/${segment(id)}/replicas`, signal); }
export async function setVersionEnabled(api: ApiClient, version: ImageVersion, enabled: boolean) { return (await api.request<ImageVersion>(`${images}/versions/${segment(version.versionId)}`, 'PUT', { enabled, revision: version.revision })).data; }
export function getImageDirectory(api: ApiClient, node: string, signal?: AbortSignal) {
    return get<{ directory: string }>(api, `${images}/directory?node=${segment(node)}`, signal);
}
export async function registerImagePath(api: ApiClient, body: ImageRegistration, key: string) {
    // The host verifies the entire image before returning the registration.
    return (await api.request<ImageUpload>(`${images}/pathregistrations`, 'POST', body, undefined, key, 60 * 60 * 1000)).data;
}
export function getUpload(api: ApiClient, id: string, signal?: AbortSignal) { return get<ImageUpload>(api, `${images}/uploads/${segment(id)}`, signal); }
export async function cancelUpload(api: ApiClient, upload: ImageUpload) { return (await api.request<ImageUpload>(`${images}/uploads/${segment(upload.uploadId)}/cancel`, 'POST', { revision: upload.revision })).data; }
export async function reconcileUpload(api: ApiClient, upload: ImageUpload) { return (await api.request<ImageUpload>(`${images}/uploads/${segment(upload.uploadId)}/reconcile`, 'POST', { revision: upload.revision })).data; }
export async function abortUpload(api: ApiClient, upload: ImageUpload) { return (await api.request<ImageUpload>(`${images}/uploads/${segment(upload.uploadId)}/abort`, 'POST', { revision: upload.revision })).data; }
