import type { AdminActor, AdminLogin, CurrentAdmin } from './resource-types';
import { getActiveLocale, translate, translateApiMessage } from './i18n';
import type {
    AcceptedOperation, Bridge, BridgeType, ClusterNode, ConfigUpdate, CreateNatRequest,
    CreateVmRequest, HostStatus, NatRule, Operation, OperationSummary, PowerAction,
    OperationPage, OperationFilters, AlertEvent, AlertRule, ApiToken, BandwidthTemplate, FloatingIp, HaPolicy, HostPciDevice, HostUsbDevice, IsoLibrary, IssuedApiToken, MigrationPreflight, ReinstallVmRequest, ReplicationJob, StoragePool, SystemDisk, TotpEnable, TotpSetup, TotpStatus, UpdateConfigRequest, UpdateVmHardwareOptionsRequest, UpsertVmBackupPolicyRequest, Vm, VmAdoptionCandidates, VmAdoptionPreview, VmAdoptionRequest, VmBackup, VmBackupPolicy, VmConfig, VmCredentialsReset, VmCredentialsResetRequest, VmDataDisk, VmFirewallRule, VmHardwareOptions, VmMedia, VmPassthrough, VmRecycleBinItem, VmRescueState, VmSnapshot, VncConsole, CloneVmRequest,
} from './types';

export const ADMIN_API_PREFIX = '/api/v1/admin';

interface Envelope<T> { code: number; message: string; data: T | null; time: number }
export class ApiError extends Error {
    constructor(message: string, public readonly httpStatus = 0, public readonly details: unknown = null) {
        super(message);
        this.name = 'ApiError';
    }
}
export function errorMessage(error: unknown): string {
    return error instanceof Error ? error.message : translate(getActiveLocale(), 'api.defaultError');
}
export function apiPath(node: string, suffix = ''): string {
    return `${ADMIN_API_PREFIX}/clusters/${encodeURIComponent(node)}${suffix}`;
}
export function vmPath(node: string, name: string, suffix = ''): string {
    return apiPath(node, `/vms/${encodeURIComponent(name)}${suffix}`);
}
export function isTerminal(operation: Pick<Operation, 'status'>): boolean {
    return ['succeeded', 'failed', 'aborted', 'cancelled'].includes(operation.status);
}
export function consoleUrl(path: string, origin: string): string {
    const url = new URL(path, origin);
    if (url.origin !== origin || url.pathname !== '/noVNC/vnc_lite.html' || url.protocol !== 'https:') {
        throw new ApiError(translate(getActiveLocale(), 'api.unsafeConsoleUrl'));
    }
    return url.href;
}
export function hasPermission(actor: AdminActor, permission: string): boolean {
    if (permission === 'access.manage' && actor.role !== 'administrator') return false;
    return actor.permissions?.includes(permission) === true;
}
export function canAccessNode(actor: AdminActor, node: string): boolean {
    return Boolean(node.trim()) && (actor.allNodes || actor.nodes.some(name => name.toLowerCase() === node.toLowerCase()));
}
export function canWriteNode(actor: AdminActor, node: string): boolean {
    return canAccessNode(actor, node) && actor.permissions?.some(permission => ['vm.create', 'vm.power', 'vm.delete', 'vm.configure', 'vm.resize', 'vm.console', 'vm.adopt', 'vm.credentials', 'vm.rescue', 'vm.reinstall', 'vm.snapshot', 'vm.backup', 'storage.manage', 'iso.mount', 'firewall.manage', 'floatingip.manage', 'bandwidth.manage', 'vm.migrate', 'ha.manage', 'passthrough.manage', 'network.bridge.create', 'network.bridge.delete', 'network.nat.create', 'network.nat.delete'].includes(permission));
}
function validateApiPath(path: string): void {
    const err = () => translate(getActiveLocale(), 'api.unsupportedPath');
    if (!path.startsWith(`${ADMIN_API_PREFIX}/`) || /[\\#\s]/.test(path)) throw new ApiError(err());
    const pathname = path.split('?')[0] || '';
    try {
        const segments = pathname.split('/');
        if (segments.some(segment => {
            const decoded = decodeURIComponent(segment);
            return decoded === '.' || decoded === '..' || decoded.includes('/') || decoded.includes('\\') || [...decoded].some(character => character.charCodeAt(0) < 32 || character.charCodeAt(0) === 127);
        })) throw new Error('Invalid path segment');
    } catch { throw new ApiError(err()); }
    const url = new URL(path, location.origin);
    if (url.origin !== location.origin || url.pathname !== pathname || !url.pathname.startsWith(`${ADMIN_API_PREFIX}/`)) throw new ApiError(err());
}
function detailMessage(data: unknown): string {
    if (!data || typeof data !== 'object') return '';
    const locale = getActiveLocale();
    if ('errors' in data && data.errors && typeof data.errors === 'object') {
        return Object.entries(data.errors).map(([field, values]) => {
            const sep = locale === 'zh-CN' ? '；' : '; ';
            const items = Array.isArray(values)
                ? values.map(value => translateApiMessage(String(value), locale)).join(sep)
                : translateApiMessage(String(values), locale);
            return `${field}: ${items}`;
        }).join('\n');
    }
    return 'detail' in data && typeof data.detail === 'string' ? translateApiMessage(data.detail, locale) : '';
}

export class ApiClient {
    constructor(private readonly token: string, private readonly unauthorized: () => void = () => {}) {}

    async request<T>(path: string, method = 'GET', body?: unknown, signal?: AbortSignal, idempotencyKey?: string, timeoutMs = 40_000): Promise<{ data: T; location: string | null }> {
        validateApiPath(path);
        const controller = new AbortController();
        const abort = () => controller.abort(signal?.reason);
        if (signal?.aborted) abort();
        else signal?.addEventListener('abort', abort, { once: true });
        const timeout = setTimeout(() => controller.abort(new DOMException('Timeout', 'TimeoutError')), timeoutMs);
        try {
            const headers = new Headers({ Accept: 'application/json', 'Accept-Language': getActiveLocale() });
            if (this.token) headers.set('Authorization', `Bearer ${this.token}`);
            if (body !== undefined) headers.set('Content-Type', 'application/json');
            if (idempotencyKey) headers.set('Idempotency-Key', idempotencyKey);
            const response = await fetch(path, {
                method, headers, body: body === undefined ? undefined : JSON.stringify(body),
                credentials: 'same-origin', cache: 'no-store', redirect: 'error', signal: controller.signal,
            });
            if (response.status === 401) this.unauthorized();
            let envelope: Envelope<T>;
            try { envelope = await response.json() as Envelope<T>; }
            catch { throw new ApiError(translate(getActiveLocale(), 'api.unparseable', { status: response.status }), response.status); }
            if (!response.ok || envelope.code !== 200100) {
                const details = detailMessage(envelope.data);
                const message = envelope.message ? translateApiMessage(envelope.message, getActiveLocale()) : `HTTP ${response.status}`;
                throw new ApiError(`${message}${details ? `\n${details}` : ''}`, response.status, envelope.data);
            }
            if (envelope.data == null) {
                if (method === 'DELETE' && !path.startsWith(`${ADMIN_API_PREFIX}/clusters/`)) return { data: { deleted: true } as T, location: response.headers.get('Location') };
                if (method === 'POST' && path === `${ADMIN_API_PREFIX}/auth/logout`) return { data: null as T, location: null };
                throw new ApiError(translate(getActiveLocale(), 'api.missingData'), response.status);
            }
            return { data: envelope.data, location: response.headers.get('Location') };
        } catch (error) {
            if (error instanceof ApiError || signal?.aborted) throw error;
            const locale = getActiveLocale();
            if (controller.signal.aborted) throw new ApiError(translate(locale, method === 'GET' ? 'api.timeoutGet' : idempotencyKey ? 'api.timeoutIdemp' : 'api.timeoutWrite'));
            throw new ApiError(translate(locale, idempotencyKey ? 'api.networkIdemp' : 'api.networkRead'));
        } finally {
            clearTimeout(timeout);
            signal?.removeEventListener('abort', abort);
        }
    }
    private async get<T>(path: string, signal?: AbortSignal): Promise<T> { return (await this.request<T>(path, 'GET', undefined, signal)).data; }
    private async enqueue(path: string, method: string, body: unknown, key: string): Promise<AcceptedOperation> {
        const reply = await this.request<Operation>(path, method, body, undefined, key);
        return { operation: reply.data, location: reply.location || apiPath(reply.data.node, `/operations/${encodeURIComponent(reply.data.id)}`) };
    }
    async login(userName: string, password: string): Promise<AdminLogin> { return (await this.request<AdminLogin>(`${ADMIN_API_PREFIX}/auth/login`, 'POST', { userName, password })).data; }
    me(signal?: AbortSignal) { return this.get<CurrentAdmin>(`${ADMIN_API_PREFIX}/auth/me`, signal); }
    async logout(): Promise<void> { await this.request<null>(`${ADMIN_API_PREFIX}/auth/logout`, 'POST'); }
    clusters(signal?: AbortSignal) { return this.get<ClusterNode[]>(`${ADMIN_API_PREFIX}/clusters`, signal); }
    host(node: string, signal?: AbortSignal) { return this.get<HostStatus>(apiPath(node), signal); }
    vms(node: string, signal?: AbortSignal) { return this.get<Vm[]>(apiPath(node, '/vms'), signal); }
    vm(node: string, name: string, signal?: AbortSignal) { return this.get<Vm>(vmPath(node, name), signal); }
    config(node: string, name: string, signal?: AbortSignal) { return this.get<VmConfig>(vmPath(node, name, '/config'), signal); }
    adoptionCandidates(node: string, signal?: AbortSignal) { return this.get<VmAdoptionCandidates>(apiPath(node, '/adoptions/candidates'), signal); }
    adoptionPreview(node: string, name: string, signal?: AbortSignal) { return this.get<VmAdoptionPreview>(vmPath(node, name, '/adoption'), signal); }
    adoptVm(node: string, name: string, request: VmAdoptionRequest, key: string) { return this.enqueue(vmPath(node, name, '/adoption'), 'POST', request, key); }
    createVm(node: string, request: CreateVmRequest, key: string) { return this.enqueue(apiPath(node, '/vms'), 'POST', request, key); }
    power(node: string, name: string, action: PowerAction, key: string) { return this.enqueue(vmPath(node, name, '/power'), 'POST', { action }, key); }
    deleteVm(node: string, name: string, expectedUuid: string, force: boolean, deleteStorage: boolean, key: string) {
        if (!expectedUuid) throw new ApiError(translate(getActiveLocale(), 'api.deleteUuidRequired'));
        return this.enqueue(vmPath(node, name, `?force=${force}&deleteStorage=${deleteStorage}&expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE', undefined, key);
    }
    async updateConfig(node: string, name: string, request: UpdateConfigRequest) { return (await this.request<ConfigUpdate>(vmPath(node, name, '/config'), 'PUT', request)).data; }
    async resize(node: string, name: string, sizeGiB: number) { return (await this.request<SystemDisk>(vmPath(node, name, '/disk'), 'PUT', { sizeGiB })).data; }
    async console(node: string, name: string) { return (await this.request<VncConsole>(vmPath(node, name, '/consoles'), 'POST')).data; }
    async resetCredentials(node: string, name: string, body: VmCredentialsResetRequest): Promise<VmCredentialsReset> {
        return (await this.request<VmCredentialsReset>(vmPath(node, name, '/credentials'), 'POST', body)).data;
    }
    rescueMode(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmRescueState>(vmPath(node, name, `/rescue?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    setRescueMode(node: string, name: string, body: { expectedUuid: string; enable: boolean; reboot: boolean }, key: string) {
        return this.enqueue(vmPath(node, name, '/rescue'), 'PUT', body, key);
    }
    reinstallVm(node: string, name: string, body: ReinstallVmRequest, key: string) {
        return this.enqueue(vmPath(node, name, '/reinstall'), 'POST', body, key);
    }
    recycleVm(node: string, name: string, body: { expectedUuid: string; force: boolean; retentionDays?: number }, key: string) {
        return this.enqueue(vmPath(node, name, '/recycle'), 'POST', body, key);
    }
    recycleBin(node: string, includeHistory = false, signal?: AbortSignal) {
        return this.get<VmRecycleBinItem[]>(apiPath(node, `/recyclebin?includeHistory=${includeHistory ? 'true' : 'false'}`), signal);
    }
    restoreRecycledVm(node: string, id: string, start: boolean, key: string) {
        return this.enqueue(apiPath(node, `/recyclebin/${encodeURIComponent(id)}/restore`), 'POST', { start }, key);
    }
    purgeRecycledVm(node: string, id: string, deleteStorage: boolean, key: string) {
        return this.enqueue(apiPath(node, `/recyclebin/${encodeURIComponent(id)}?deleteStorage=${deleteStorage ? 'true' : 'false'}`), 'DELETE', undefined, key);
    }
    convertToTemplate(node: string, name: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, '/template'), 'POST', { expectedUuid }, key);
    }
    cloneVm(node: string, name: string, body: CloneVmRequest, key: string) {
        return this.enqueue(vmPath(node, name, '/clone'), 'POST', body, key);
    }
    hardwareOptions(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmHardwareOptions>(vmPath(node, name, `/hardware?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    async updateHardwareOptions(node: string, name: string, body: UpdateVmHardwareOptionsRequest): Promise<VmHardwareOptions> {
        return (await this.request<VmHardwareOptions>(vmPath(node, name, '/hardware'), 'PUT', body)).data;
    }
    async updateCloudInit(node: string, name: string, body: { expectedUuid: string; cloudInit: CloneVmRequest['cloudInit'] }): Promise<{ name: string; uuid: string; userName: string; ipv4Address: string; networkSha256: string }> {
        return (await this.request<{ name: string; uuid: string; userName: string; ipv4Address: string; networkSha256: string }>(vmPath(node, name, '/cloudinit'), 'PUT', body)).data;
    }
    snapshots(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmSnapshot[]>(vmPath(node, name, `/snapshots?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    createSnapshot(node: string, name: string, body: { expectedUuid: string; snapshotName: string; description?: string }, key: string) {
        return this.enqueue(vmPath(node, name, '/snapshots'), 'POST', body, key);
    }
    revertSnapshot(node: string, name: string, snapshotName: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, `/snapshots/${encodeURIComponent(snapshotName)}/revert`), 'POST', { expectedUuid }, key);
    }
    deleteSnapshot(node: string, name: string, snapshotName: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, `/snapshots/${encodeURIComponent(snapshotName)}?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE', undefined, key);
    }
    backups(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmBackup[]>(vmPath(node, name, `/backups?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    createBackup(node: string, name: string, body: { expectedUuid: string; description?: string }, key: string) {
        return this.enqueue(vmPath(node, name, '/backups'), 'POST', body, key);
    }
    restoreBackup(node: string, name: string, backupId: string, body: { expectedUuid: string; force: boolean; start: boolean }, key: string) {
        return this.enqueue(vmPath(node, name, `/backups/${encodeURIComponent(backupId)}/restore`), 'POST', body, key);
    }
    deleteBackup(node: string, name: string, backupId: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, `/backups/${encodeURIComponent(backupId)}?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE', undefined, key);
    }
    async backupPolicy(node: string, name: string, expectedUuid: string, signal?: AbortSignal): Promise<VmBackupPolicy | null> {
        const reply = await this.request<VmBackupPolicy | null>(vmPath(node, name, `/backuppolicy?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'GET', undefined, signal);
        if (!reply.data || Object.keys(reply.data).length === 0) return null;
        return reply.data;
    }
    async upsertBackupPolicy(node: string, name: string, body: UpsertVmBackupPolicyRequest): Promise<VmBackupPolicy> {
        return (await this.request<VmBackupPolicy>(vmPath(node, name, '/backuppolicy'), 'PUT', body)).data;
    }
    async deleteBackupPolicy(node: string, name: string, expectedUuid: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(vmPath(node, name, `/backuppolicy?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE')).data;
    }
    storagePools(node: string, signal?: AbortSignal) {
        return this.get<StoragePool[]>(apiPath(node, '/storage/pools'), signal);
    }
    isoImages(node: string, signal?: AbortSignal) {
        return this.get<IsoLibrary>(apiPath(node, '/storage/isos'), signal);
    }
    vmMedia(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmMedia>(vmPath(node, name, `/media?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    mountIso(node: string, name: string, body: { expectedUuid: string; isoFileName: string; applyLive: boolean }, key: string) {
        return this.enqueue(vmPath(node, name, '/media'), 'PUT', body, key);
    }
    ejectIso(node: string, name: string, expectedUuid: string, applyLive: boolean, key: string) {
        return this.enqueue(vmPath(node, name, `/media?expectedUuid=${encodeURIComponent(expectedUuid)}&applyLive=${applyLive ? 'true' : 'false'}`), 'DELETE', undefined, key);
    }
    vmDataDisks(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmDataDisk[]>(vmPath(node, name, `/disks?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    createDataDisk(node: string, name: string, body: { expectedUuid: string; sizeGiB: number; diskId?: string }, key: string) {
        return this.enqueue(vmPath(node, name, '/disks'), 'POST', body, key);
    }
    resizeDataDisk(node: string, name: string, target: string, body: { expectedUuid: string; sizeGiB: number }, key: string) {
        return this.enqueue(vmPath(node, name, `/disks/${encodeURIComponent(target)}`), 'PUT', body, key);
    }
    detachDataDisk(node: string, name: string, target: string, expectedUuid: string, deleteFile: boolean, key: string) {
        return this.enqueue(vmPath(node, name, `/disks/${encodeURIComponent(target)}?expectedUuid=${encodeURIComponent(expectedUuid)}&deleteFile=${deleteFile ? 'true' : 'false'}`), 'DELETE', undefined, key);
    }
    firewallRules(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmFirewallRule[]>(vmPath(node, name, `/firewall?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    async addFirewallRule(node: string, name: string, body: { expectedUuid: string; direction: string; protocol: string; portRange?: string; cidr?: string; action: string; priority: number; enabled: boolean; notes?: string }): Promise<VmFirewallRule> {
        return (await this.request<VmFirewallRule>(vmPath(node, name, '/firewall'), 'POST', body)).data;
    }
    async deleteFirewallRule(node: string, name: string, ruleId: string, expectedUuid: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(vmPath(node, name, `/firewall/${encodeURIComponent(ruleId)}?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE')).data;
    }
    floatingIps(node: string, signal?: AbortSignal) {
        return this.get<FloatingIp[]>(apiPath(node, '/floatingips'), signal);
    }
    async createFloatingIp(node: string, body: { address: string; notes?: string }): Promise<FloatingIp> {
        return (await this.request<FloatingIp>(apiPath(node, '/floatingips'), 'POST', body)).data;
    }
    async bindFloatingIp(node: string, id: string, body: { vmUuid: string; vmName: string }): Promise<FloatingIp> {
        return (await this.request<FloatingIp>(apiPath(node, `/floatingips/${encodeURIComponent(id)}/bind`), 'POST', body)).data;
    }
    async unbindFloatingIp(node: string, id: string): Promise<FloatingIp> {
        return (await this.request<FloatingIp>(apiPath(node, `/floatingips/${encodeURIComponent(id)}/unbind`), 'POST')).data;
    }
    async deleteFloatingIp(node: string, id: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(apiPath(node, `/floatingips/${encodeURIComponent(id)}`), 'DELETE')).data;
    }
    bandwidthTemplates(node: string, signal?: AbortSignal) {
        return this.get<BandwidthTemplate[]>(apiPath(node, '/bandwidthtemplates'), signal);
    }
    async createBandwidthTemplate(node: string, body: { name: string; inboundMbps?: number; outboundMbps?: number; totalBytesPerSecond?: number; totalIops?: number }): Promise<BandwidthTemplate> {
        return (await this.request<BandwidthTemplate>(apiPath(node, '/bandwidthtemplates'), 'POST', body)).data;
    }
    async deleteBandwidthTemplate(node: string, id: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(apiPath(node, `/bandwidthtemplates/${encodeURIComponent(id)}`), 'DELETE')).data;
    }
    preflightMigration(node: string, name: string, expectedUuid: string, targetUri: string, live: boolean, signal?: AbortSignal) {
        return this.get<MigrationPreflight>(vmPath(node, name, `/migration/preflight?expectedUuid=${encodeURIComponent(expectedUuid)}&targetUri=${encodeURIComponent(targetUri)}&live=${live ? 'true' : 'false'}`), signal);
    }
    migrateVm(node: string, name: string, body: { expectedUuid: string; targetUri: string; live: boolean; copyStorageAll: boolean }, key: string) {
        return this.enqueue(vmPath(node, name, '/migration'), 'POST', body, key);
    }
    haPolicies(node: string, signal?: AbortSignal) {
        return this.get<HaPolicy[]>(apiPath(node, '/ha'), signal);
    }
    async upsertHaPolicy(node: string, name: string, body: { expectedUuid: string; enabled: boolean; priority: number; maxRestarts: number; requireQuorum: boolean }): Promise<HaPolicy> {
        return (await this.request<HaPolicy>(vmPath(node, name, '/ha'), 'PUT', body)).data;
    }
    async deleteHaPolicy(node: string, name: string, expectedUuid: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(vmPath(node, name, `/ha?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE')).data;
    }
    replications(node: string, signal?: AbortSignal) {
        return this.get<ReplicationJob[]>(apiPath(node, '/replications'), signal);
    }
    async createReplication(node: string, name: string, body: { expectedUuid: string; targetNode: string; intervalHours: number; enabled: boolean }): Promise<ReplicationJob> {
        return (await this.request<ReplicationJob>(vmPath(node, name, '/replications'), 'POST', body)).data;
    }
    async deleteReplication(node: string, id: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(apiPath(node, `/replications/${encodeURIComponent(id)}`), 'DELETE')).data;
    }
    pciDevices(node: string, signal?: AbortSignal) {
        return this.get<HostPciDevice[]>(apiPath(node, '/hardware/pci'), signal);
    }
    usbDevices(node: string, signal?: AbortSignal) {
        return this.get<HostUsbDevice[]>(apiPath(node, '/hardware/usb'), signal);
    }
    vmPassthrough(node: string, name: string, expectedUuid: string, signal?: AbortSignal) {
        return this.get<VmPassthrough>(vmPath(node, name, `/passthrough?expectedUuid=${encodeURIComponent(expectedUuid)}`), signal);
    }
    attachPci(node: string, name: string, body: { expectedUuid: string; pciAddress: string }, key: string) {
        return this.enqueue(vmPath(node, name, '/passthrough/pci'), 'POST', body, key);
    }
    detachPci(node: string, name: string, address: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, `/passthrough/pci/${encodeURIComponent(address)}?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE', undefined, key);
    }
    attachUsb(node: string, name: string, body: { expectedUuid: string; vendorId: string; productId: string }, key: string) {
        return this.enqueue(vmPath(node, name, '/passthrough/usb'), 'POST', body, key);
    }
    detachUsb(node: string, name: string, vendorProduct: string, expectedUuid: string, key: string) {
        return this.enqueue(vmPath(node, name, `/passthrough/usb/${encodeURIComponent(vendorProduct)}?expectedUuid=${encodeURIComponent(expectedUuid)}`), 'DELETE', undefined, key);
    }
    alertRules(signal?: AbortSignal) { return this.get<AlertRule[]>(`${ADMIN_API_PREFIX}/alerts/rules`, signal); }
    async createAlertRule(body: { name: string; metric: string; threshold: number; nodeFilter?: string; webhookUrl?: string; enabled: boolean }): Promise<AlertRule> {
        return (await this.request<AlertRule>(`${ADMIN_API_PREFIX}/alerts/rules`, 'POST', body)).data;
    }
    async deleteAlertRule(id: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(`${ADMIN_API_PREFIX}/alerts/rules/${encodeURIComponent(id)}`, 'DELETE')).data;
    }
    alertEvents(signal?: AbortSignal) { return this.get<AlertEvent[]>(`${ADMIN_API_PREFIX}/alerts/events`, signal); }
    apiTokens(signal?: AbortSignal) { return this.get<ApiToken[]>(`${ADMIN_API_PREFIX}/tokens`, signal); }
    async createApiToken(body: { name: string; expiresInDays: number; permissions?: string[] }): Promise<IssuedApiToken> {
        return (await this.request<IssuedApiToken>(`${ADMIN_API_PREFIX}/tokens`, 'POST', body)).data;
    }
    async revokeApiToken(id: string): Promise<{ deleted: boolean }> {
        return (await this.request<{ deleted: boolean }>(`${ADMIN_API_PREFIX}/tokens/${encodeURIComponent(id)}`, 'DELETE')).data;
    }
    totpStatus(signal?: AbortSignal) { return this.get<TotpStatus>(`${ADMIN_API_PREFIX}/auth/totp`, signal); }
    async setupTotp(): Promise<TotpSetup> { return (await this.request<TotpSetup>(`${ADMIN_API_PREFIX}/auth/totp/setup`, 'POST')).data; }
    async enableTotp(code: string): Promise<TotpEnable> { return (await this.request<TotpEnable>(`${ADMIN_API_PREFIX}/auth/totp/enable`, 'POST', { code })).data; }
    async disableTotp(code: string): Promise<{ deleted: boolean }> { return (await this.request<{ deleted: boolean }>(`${ADMIN_API_PREFIX}/auth/totp/disable`, 'POST', { code })).data; }
    bridges(node: string, signal?: AbortSignal) { return this.get<Bridge[]>(apiPath(node, '/networks/bridges'), signal); }
    createBridge(node: string, request: { name: string; type: BridgeType; ports: string[] }, key: string) { return this.enqueue(apiPath(node, '/networks/bridges'), 'POST', request, key); }
    deleteBridge(node: string, bridge: Bridge, key: string) { return this.enqueue(apiPath(node, `/networks/bridges/${encodeURIComponent(bridge.name)}?type=${encodeURIComponent(bridge.type)}`), 'DELETE', undefined, key); }
    natRules(node: string, signal?: AbortSignal) { return this.get<NatRule[]>(apiPath(node, '/networks/natrules'), signal); }
    createNat(node: string, request: CreateNatRequest, key: string) { return this.enqueue(apiPath(node, '/networks/natrules'), 'POST', request, key); }
    deleteNat(node: string, id: string, key: string) { return this.enqueue(apiPath(node, `/networks/natrules/${encodeURIComponent(id)}`), 'DELETE', undefined, key); }
    operations(node: string, before?: string, signal?: AbortSignal) {
        const query = new URLSearchParams({ limit: '50' });
        if (before) query.set('before', before);
        return this.get<OperationSummary[]>(apiPath(node, `/operations?${query}`), signal);
    }
    async updateMetadata(node: string, vm: Vm, displayName: string, notes: string) {
        return (await this.request<Vm['metadata']>(vmPath(node, vm.name, '/metadata'), 'PUT', { nodeId: vm.nodeId, uuid: vm.uuid, revision: vm.metadata?.revision ?? 0, displayName, notes })).data;
    }
    operationsPage(node: string, filters: OperationFilters = {}, cursor?: string, signal?: AbortSignal) {
        const query = new URLSearchParams({ limit: '50' });
        for (const [key, value] of Object.entries(filters)) if (value) query.set(key, value);
        if (cursor) query.set('cursor', cursor);
        return this.get<OperationPage>(apiPath(node, `/operations/page?${query}`), signal);
    }
    operation(node: string, id: string, waitSeconds = 0, signal?: AbortSignal) { return this.get<Operation>(apiPath(node, `/operations/${encodeURIComponent(id)}?waitSeconds=${waitSeconds}`), signal); }
}
