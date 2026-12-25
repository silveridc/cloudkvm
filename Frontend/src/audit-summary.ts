import { getActiveLocale, translate } from './i18n';
import type { AuditEvent } from './resource-types';

export interface AuditSummary { rows: { label: string; value: string }[]; partial: boolean }
type Kind = 'text' | 'number' | 'boolean' | 'strings';
const entity: Record<string, Kind> = { id: 'text', name: 'text', displayName: 'text', description: 'text', enabled: 'boolean', revision: 'number' };
const shapes: Record<string, Record<string, Kind>> = {
    'access.user': { ...entity, userName: 'text', role: 'text', permissions: 'strings', allNodes: 'boolean', nodes: 'strings', allIpPools: 'boolean', ipPoolIds: 'strings', allImageVersions: 'boolean', imageVersionIds: 'strings', passwordChanged: 'boolean' },
    'access.role': { ...entity, permissions: 'strings', builtIn: 'boolean' },
    region: entity, 'node-group': { ...entity, regionId: 'text' },
    node: { ...entity, regionId: 'text', groupId: 'text', maintenance: 'boolean', rpcTokenChanged: 'boolean', agentId: 'text' },
    image: { ...entity, file: 'text', osFamily: 'text', architecture: 'text' },
    'images.version': { ...entity, versionId: 'text', osFamily: 'text', architecture: 'text', sha256: 'text', sizeBytes: 'number', virtualSizeBytes: 'number', status: 'text' },
    'images.upload': { uploadId: 'text', versionId: 'text', nodeId: 'text', agentId: 'text', sha256: 'text', sizeBytes: 'number', virtualSizeBytes: 'number', status: 'text', revision: 'number' },
    'ipam.pool': { ...entity, cidr: 'text', gateway: 'text', dnsServers: 'strings', searchDomains: 'strings' },
    'ipam.address': { id: 'text', poolId: 'text', address: 'text', state: 'text', bindingId: 'text', revision: 'number' },
    'ipam.binding': { id: 'text', poolId: 'text', address: 'text', state: 'text', nodeId: 'text', uuid: 'text', revision: 'number' },
    'vm.metadata': { nodeId: 'text', uuid: 'text', displayName: 'text', notes: 'text', revision: 'number' },
    'vm.config': { virtualCpuCount: 'number', memoryMiB: 'number', applyLive: 'boolean', persistentApplied: 'boolean', liveApplied: 'boolean' },
    'vm.disk': { sizeGiB: 'number', target: 'text' },
    'vm.power': { action: 'text' },
    'vm.delete': { force: 'boolean', deleteStorage: 'boolean', uuid: 'text' },
    'vm.create': { name: 'text', imageVersionId: 'text', ipPoolId: 'text', memoryMiB: 'number', virtualCpuCount: 'number', bridgeName: 'text', start: 'boolean' },
    'network.bridge': { name: 'text', type: 'text', ports: 'strings' },
    'network.nat': { id: 'text', protocol: 'text', listenAddress: 'text', listenPort: 'number', targetAddress: 'text', targetPort: 'number' },
};
const actions = new Map<string, Record<string, Kind>>();
for (const [prefix, shape] of Object.entries(shapes)) {
    for (const suffix of ['', '.create', '.update', '.delete', '.register', '.bind', '.confirm', '.cancel', '.release']) actions.set(prefix + suffix, shape);
}
const operations = { type: 'text', status: 'text' } as const;
for (const action of ['vm.create', 'vm.power', 'vm.delete', 'vm.adopt', 'network.bridge.create', 'network.bridge.delete', 'network.nat.create', 'network.nat.delete']) actions.set(action, { ...actions.get(action), ...operations });
for (const action of ['images.upload.begin', 'images.upload.validated', 'images.upload.publish', 'images.upload.failed', 'images.upload.unknown', 'images.upload.commit-authorized', 'images.upload.cancel', 'images.existing.begin']) actions.set(action, shapes['images.upload']!);
actions.set('vm.config.update', { ...shapes['vm.config'], liveRequested: 'boolean' });
actions.set('vm.disk.resize', shapes['vm.disk']!);
actions.set('vm.metadata.update', shapes['vm.metadata']!);
// Only these exact action/path/type combinations are rendered. Never stringify an unknown value.
function safe(value: unknown, kind: Kind): string | undefined {
    const locale = getActiveLocale();
    if (value === null) return translate(locale, 'audit.unset');
    if (kind === 'text' && typeof value === 'string') return value.split('\n').slice(0, 8).join('\n').slice(0, 1000);
    if (kind === 'number' && typeof value === 'number' && Number.isFinite(value)) return String(value);
    if (kind === 'boolean' && typeof value === 'boolean') return translate(locale, value ? 'audit.yes' : 'audit.no');
    if (kind === 'strings' && Array.isArray(value) && value.length <= 256 && value.every(item => typeof item === 'string')) return value.slice(0, 32).map(item => item.slice(0, 100)).join(translate(locale, 'audit.listSep')).slice(0, 1000);
    return undefined;
}
export function summarizeAudit(event: Pick<AuditEvent, 'action' | 'changes'>): AuditSummary {
    const locale = getActiveLocale();
    const shape = actions.get(event.action);
    const rows: AuditSummary['rows'] = [];
    let partial = false;
    if (event.changes == null) return { rows, partial: false };
    if (!shape || typeof event.changes !== 'object' || Array.isArray(event.changes)) return { rows, partial: true };
    function visit(object: Record<string, unknown>, prefix: string) {
        for (const [key, value] of Object.entries(object)) {
            if (rows.length >= 48) { partial = true; break; }
            const kind = shape?.[key];
            const rendered = kind ? safe(value, kind) : undefined;
            if (rendered === undefined) partial = true;
            else rows.push({ label: `${prefix}${key}`, value: rendered });
        }
    }
    for (const [key, value] of Object.entries(event.changes)) {
        if (['before', 'after'].includes(key) && value && typeof value === 'object' && !Array.isArray(value)) visit(value as Record<string, unknown>, translate(locale, key === 'before' ? 'audit.beforePrefix' : 'audit.afterPrefix'));
        else if (shape[key]) { const rendered = safe(value, shape[key]); if (rendered === undefined) partial = true; else rows.push({ label: key, value: rendered }); }
        else partial = true;
    }
    return { rows, partial };
}
