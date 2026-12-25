import { useCallback, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { IconAlertCircle, IconClock, IconDelete, IconPlus, IconServer, IconSetting, IconTickCircle } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, canAccessNode, errorMessage, hasPermission } from '../api';
import { getActiveLocale, translate, translateApiMessage, useI18n } from '../i18n';
import AgentBindingDialog from './AgentBindingDialog';
import HostDiagnostics from './HostDiagnostics';
import type { ApiClient } from '../api';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { CopyValue } from '../CopyValue';
import { formatDate, formatNumber } from '../format';
import { useResource } from '../hooks';
import {
    checkManagedNode, createManagedNode, createNodeGroup, createRegion, deleteManagedNode,
    deleteNodeGroup, deleteRegion, getManagedNodes, getNodeGroups, getRegions, updateManagedNode,
    updateNodeGroup, updateRegion,
} from '../resource-api';
import type { AdminActor, ManagedNode, ManagedNodeWrite, NodeCheck, NodeGroup, Region } from '../resource-types';
import { Button, Checkbox, Input, Modal, Select, Table, Tag, TextArea } from '../semi';
import './management-layout.css';

type ResourceSection = 'regions' | 'node-groups' | 'nodes';
type DirectorySection = 'regions' | 'node-groups';
type DirectoryDialog = { action: 'create' } | { action: 'edit' | 'delete'; record: Region | NodeGroup };
type NodeDialog = { action: 'create' } | { action: 'edit' | 'delete'; record: ManagedNode };

function useLifetime() {
    const active = useRef(false);
    useEffect(() => { active.current = true; return () => { active.current = false; }; }, []);
    return active;
}

function ResourceDialog({ title, busy, conflicted, error, onCancel, onSubmit, submitText, danger, children }: {
    title: string; busy: boolean; conflicted: boolean; error: string; onCancel: () => void; onSubmit: () => void; submitText: string; danger: boolean; children: ReactNode;
}) {
    const { t } = useI18n();
    const errorRef = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (error) errorRef.current?.closest('.semi-modal-body')?.scrollTo({ top: 0 });
    }, [error]);
    return <Modal visible centered className="action-dialog management-dialog" width={760} style={{ maxWidth: 'calc(100vw - 32px)' }} title={title}
        maskClosable={false} closeOnEsc={!busy} closable={!busy} onCancel={busy ? undefined : onCancel}
        footer={<div className="dialog-footer"><Button disabled={busy} onClick={onCancel}>{t('common.cancel')}</Button><Button theme="solid" type={danger ? 'danger' : 'primary'} loading={busy} disabled={conflicted} onClick={onSubmit}>{submitText}</Button></div>}>
        <div ref={errorRef}><ErrorNotice message={error} /></div>{children}
    </Modal>;
}

function requiredName(value: string, label: string): string {
    const name = value.trim();
    if (!name || name.length > 100) throw new Error(translate(getActiveLocale(), 'resources.nameLenError', { label }));
    return name;
}

function conflictMessage(reason: unknown): string {
    return reason instanceof ApiError && reason.httpStatus === 409
        ? `${errorMessage(reason)}${translate(getActiveLocale(), 'resources.conflictSuffix')}`
        : errorMessage(reason);
}

function CheckBadge({ check }: { check?: NodeCheck | null }) {
    const { t } = useI18n();
    return <Tag color={!check ? 'grey' : check.reachable ? 'green' : 'red'} prefixIcon={!check ? <IconClock /> : check.reachable ? <IconTickCircle /> : <IconAlertCircle />}>
        {t(!check ? 'resources.unchecked' : check.reachable ? 'resources.reachable' : 'resources.unreachable')}
    </Tag>;
}

export default function ResourcesPage({ api, section, onOpenNode, canManage, actor }: {
    api: ApiClient; section: ResourceSection; onOpenNode: (name: string) => void; canManage: boolean; actor: AdminActor;
}) {
    // A replacement client is a new session, including when the actor ID stays the same.
    const [session, setSession] = useState({ api, version: 0 });
    if (session.api !== api) setSession({ api, version: session.version + 1 });
    const identity = JSON.stringify([session.version, actor, canManage, section]);
    return section === 'nodes'
        ? <NodesDirectory key={identity} api={api} onOpenNode={onOpenNode} canManage={canManage} actor={actor} />
        : <NamedDirectory key={identity} api={api} section={section} canManage={canManage} />;
}

function NamedDirectory({ api, section, canManage }: { api: ApiClient; section: DirectorySection; canManage: boolean }) {
    const { locale, t } = useI18n();
    const loadRegions = useCallback((signal: AbortSignal) => getRegions(api, signal), [api]);
    const loadGroups = useCallback((signal: AbortSignal) => section === 'node-groups' ? getNodeGroups(api, signal) : Promise.resolve<NodeGroup[]>([]), [api, section]);
    const regions = useResource(loadRegions);
    const groups = useResource(loadGroups);
    const resource = section === 'regions' ? regions : groups;
    const label = t(section === 'regions' ? 'resources.region' : 'resources.nodeGroup');
    const [search, setSearch] = useState('');
    const [page, setPage] = useState(1);
    const [dialog, setDialog] = useState<DirectoryDialog | null>(null);
    const records = (resource.data || []).filter(record => `${record.name} ${record.description}`.toLowerCase().includes(search.trim().toLowerCase()));
    const refresh = () => { regions.refresh(); if (section === 'node-groups') groups.refresh(); };
    const done = () => { setDialog(null); refresh(); };
    const regionLabel = (id: string | null) => id ? regions.data?.find(region => region.id === id)?.name || t('resources.regionMissing') : t('resources.unassigned');
    const columns: ColumnProps<Region | NodeGroup>[] = [
        { title: t('resources.colDirName', { label }), dataIndex: 'name', width: 220 },
        ...(section === 'node-groups' ? [{ title: t('resources.colRegion'), key: 'region', width: 160, render: (_value: unknown, record: Region | NodeGroup) => regionLabel('regionId' in record ? record.regionId : null) }] : []),
        { title: t('resources.colDesc'), dataIndex: 'description', render: (_value, record) => <span className="muted">{record.description || '—'}</span> },
        { title: t('resources.colUpdated'), dataIndex: 'updatedAt', width: 190, render: (_value, record) => formatDate(record.updatedAt, locale) },
        ...(canManage ? [{ title: t('resources.colActions'), key: 'actions', width: 170, render: (_value: unknown, record: Region | NodeGroup) => <div className="table-actions">
            <Button theme="borderless" icon={<IconSetting />} disabled={section === 'node-groups' && !regions.data} onClick={() => setDialog({ action: 'edit', record })}>{t('resources.edit')}</Button>
            <Button theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record })} aria-label={t('resources.deleteDirAria', { label, name: record.name })} />
        </div> }] : []),
    ];
    const searching = Boolean(search.trim());
    return <div className="page-stack management-page">
        <SectionHeading title={t('resources.dirTitle', { label })} description={t(section === 'regions' ? 'resources.regionsDesc' : 'resources.groupsDesc')}>
            <RefreshButton loading={resource.loading || regions.loading} onClick={refresh} />
            {canManage && <Button theme="solid" icon={<IconPlus />} disabled={section === 'node-groups' && !regions.data} onClick={() => setDialog({ action: 'create' })}>{t('resources.addDir', { label })}</Button>}
        </SectionHeading>
        <ErrorNotice message={resource.error} />
        {section === 'node-groups' && <ErrorNotice message={regions.error} />}
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label={t('resources.searchDirAria', { label })} placeholder={t('resources.searchDirPlaceholder', { label })} value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{searching && <Button theme="borderless" onClick={() => { setSearch(''); setPage(1); }}>{t('access.clearFilter')}</Button>}<span className="management-count muted" role="status">{resource.loading && resource.data ? t('access.refreshingPrefix') : resource.error && resource.data ? t('access.stalePrefix') : ''}{searching ? t('access.matchedPrefix', { count: records.length }) : t('access.totalPrefix')}{t('resources.countDir', { total: resource.data?.length ?? '—', label })}</span></div>
            {resource.loading && !resource.data ? <LoadingPanel /> : resource.data ? <Table<Region | NodeGroup> rowKey="id" columns={columns} dataSource={records} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(records.length / 10))), onPageChange: setPage }} scroll={{ x: 800 }} empty={<EmptyPanel title={t(searching ? 'resources.emptyDirMatch' : 'resources.emptyDir', { label })} description={searching ? t('access.emptyUsersMatchDesc') : t('resources.emptyDirDesc', { label })} />} /> : <EmptyPanel title={t('resources.dirLoadFailed', { label })} description={t('access.retryTop')} />}
        </section>
        {canManage && dialog && <DirectoryEditor api={api} section={section} dialog={dialog} regions={regions.data || []} onCancel={() => setDialog(null)} onSaved={done} onConflict={refresh} />}
    </div>;
}

function DirectoryEditor({ api, section, dialog, regions, onCancel, onSaved, onConflict }: {
    api: ApiClient; section: DirectorySection; dialog: DirectoryDialog; regions: Region[];
    onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
    const { t } = useI18n();
    const record = dialog.action === 'create' ? undefined : dialog.record;
    const [name, setName] = useState(record?.name || '');
    const [description, setDescription] = useState(record?.description || '');
    const [regionId, setRegionId] = useState<string>(record && 'regionId' in record && typeof record.regionId === 'string' ? record.regionId : '');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [conflicted, setConflicted] = useState(false);
    const sending = useRef(false);
    const active = useLifetime();
    const label = t(section === 'regions' ? 'resources.region' : 'resources.nodeGroup');
    const deleting = dialog.action === 'delete';
    async function submit() {
        if (sending.current || conflicted) return;
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            if (deleting && record) {
                if (section === 'regions') await deleteRegion(api, record);
                else await deleteNodeGroup(api, record);
            } else {
                const request = { name: requiredName(name, t('resources.colDirName', { label })), description: description.trim() };
                if (request.description.length > 1000) throw new Error(t('resources.descTooLong'));
                if (section === 'regions') {
                    if (record) await updateRegion(api, record.id, { ...request, revision: record.revision });
                    else await createRegion(api, request);
                } else {
                    const group = { ...request, regionId: regionId || null };
                    if (record) await updateNodeGroup(api, record.id, { ...group, revision: record.revision });
                    else await createNodeGroup(api, group);
                }
            }
            if (active.current) onSaved();
        } catch (reason) {
            if (!active.current) return;
            setError(conflictMessage(reason));
            if (reason instanceof ApiError && reason.httpStatus === 409) { setConflicted(true); onConflict(); }
        } finally { sending.current = false; if (active.current) setBusy(false); }
    }
    const actionText = t(deleting ? 'resources.actionDelete' : record ? 'resources.actionEdit' : 'resources.actionAdd');
    return <ResourceDialog title={t('resources.dialogDir', { action: actionText, label })} busy={busy} conflicted={conflicted} error={error} onCancel={() => { if (!sending.current) onCancel(); }} onSubmit={() => { void submit(); }} submitText={t(deleting ? 'ipam.submitDelete' : 'resources.save')} danger={deleting}>
        {deleting ? <div className="page-stack"><p>{t('resources.deleteDirConfirm', { label, name: record?.name || '' })}</p><p className="muted">{t('resources.deleteDirHint')}</p></div> : <div className="page-stack">
            <Field label={t('resources.colDirName', { label })} htmlFor="directory-name" hint={t('resources.nameHint')}><Input id="directory-name" value={name} onChange={setName} disabled={busy || conflicted} maxLength={100} /></Field>
            {section === 'node-groups' && <Field label={t('resources.colRegion')} htmlFor="directory-region"><Select id="directory-region" value={regionId} disabled={busy || conflicted} style={{ width: '100%' }} optionList={[{ label: t('resources.unassignedRegion'), value: '' }, ...regions.map(region => ({ label: region.name, value: region.id }))]} onSelect={value => setRegionId(String(value))} /></Field>}
            <Field label={t('resources.colDesc')} htmlFor="directory-description" hint={t('resources.descHint')}><TextArea id="directory-description" value={description} onChange={setDescription} disabled={busy || conflicted} maxLength={1000} rows={3} /></Field>
        </div>}
        {conflicted && <Button onClick={onSaved}>{t('access.refreshAndClose')}</Button>}
    </ResourceDialog>;
}

function NodesDirectory({ api, canManage, onOpenNode, actor }: { api: ApiClient; canManage: boolean; onOpenNode: (name: string) => void; actor: AdminActor }) {
    const { locale, t } = useI18n();
    const loadNodes = useCallback(async (signal: AbortSignal) => (await getManagedNodes(api, signal)).filter(node => canAccessNode(actor, node.name)), [api, actor]);
    const loadRegions = useCallback((signal: AbortSignal) => canManage ? getRegions(api, signal) : Promise.resolve<Region[]>([]), [api, canManage]);
    const loadGroups = useCallback((signal: AbortSignal) => canManage ? getNodeGroups(api, signal) : Promise.resolve<NodeGroup[]>([]), [api, canManage]);
    const nodes = useResource(loadNodes, 15_000);
    const regions = useResource(loadRegions);
    const groups = useResource(loadGroups);
    const [search, setSearch] = useState('');
    const [page, setPage] = useState(1);
    const [regionFilter, setRegionFilter] = useState('all');
    const [dialog, setDialog] = useState<NodeDialog | null>(null);
    const [checking, setChecking] = useState('');
    const [binding, setBinding] = useState<ManagedNode>();
    const [diagnostics, setDiagnostics] = useState<ManagedNode>();
    const canDiagnose = actor.role === 'administrator' && hasPermission(actor, 'inventory.read');
    const checkInFlight = useRef(false);
    const active = useLifetime();
    const [checkError, setCheckError] = useState('');
    const [checked, setChecked] = useState<{ node: string; result: NodeCheck }>();
    const refresh = () => { nodes.refresh(); regions.refresh(); groups.refresh(); };
    const done = () => { setDialog(null); refresh(); };
    const directoriesReady = Boolean(regions.data && groups.data) && !regions.error && !groups.error;
    const regionName = (id: string | null) => id ? regions.data?.find(region => region.id === id)?.name || t('resources.regionMissing') : t('resources.unassignedRegion');
    const groupName = (id: string | null) => id ? groups.data?.find(group => group.id === id)?.name || t('resources.groupMissing') : t('resources.unassignedGroup');
    const selectedRegion = regionFilter === 'all' || regionFilter === '' || !regions.data || regions.data.some(region => region.id === regionFilter) ? regionFilter : 'all';
    const filtering = Boolean(search.trim()) || selectedRegion !== 'all';
    const filtered = (nodes.data || []).filter(node => `${node.name} ${node.displayName} ${node.address}`.toLowerCase().includes(search.trim().toLowerCase()) && (selectedRegion === 'all' || (node.regionId || '') === selectedRegion));
    const clearFilters = () => { setSearch(''); setRegionFilter('all'); setPage(1); };
    async function check(node: ManagedNode) {
        if (checkInFlight.current) return;
        checkInFlight.current = true;
        setChecking(node.id);
        setCheckError('');
        try {
            const result = await checkManagedNode(api, node.id);
            if (!active.current) return;
            setChecked({ node: node.name, result });
            nodes.refresh();
        } catch (reason) { if (active.current) setCheckError(errorMessage(reason)); }
        finally { checkInFlight.current = false; if (active.current) setChecking(''); }
    }
    const columns: ColumnProps<ManagedNode>[] = [
        { title: t('resources.colNode'), dataIndex: 'name', width: 176, render: (_value, node) => <CopyValue value={node.name} label={t('images.nodeNameLabel')} display={<button className="resource-link" onClick={() => onOpenNode(node.name)}><span className="node-icon"><IconServer /></span><span>{node.displayName || node.name}<small className="mono">{node.name}</small></span></button>} /> },
        ...(canManage ? [{ title: t('resources.colMembership'), key: 'membership', width: 142, render: (_value: unknown, node: ManagedNode) => <div>{regionName(node.regionId)}<small className="muted" style={{ display: 'block' }}>{groupName(node.groupId)}</small></div> }] : []),
        { title: t('resources.colAddress'), dataIndex: 'address', width: 252, render: (_value, node) => <span className="mono copy-value-nowrap"><CopyValue value={node.address} label={t('resources.colAddress')} /></span> },
        { title: t('resources.colState'), key: 'state', width: 84, render: (_value, node) => <Tag color={!node.enabled ? 'grey' : node.maintenance ? 'orange' : 'green'}>{t(!node.enabled ? 'access.disabled' : node.maintenance ? 'resources.stateMaintenance' : 'access.enabled')}</Tag> },
        { title: t('resources.colCheck'), key: 'check', width: 144, render: (_value, node) => <div><CheckBadge check={node.lastCheck} /><small className="muted" style={{ display: 'block', marginTop: 2 }}>{node.lastCheck ? formatDate(node.lastCheck.checkedAt, locale) : t('resources.neverChecked')}</small></div> },
        { title: t('resources.colActions'), key: 'actions', width: canManage ? 268 : 110, render: (_value, node) => <div className="table-actions copy-value-actions">
            {canManage && <Button size="small" theme="borderless" loading={checking === node.id} disabled={Boolean(checking)} onClick={() => { void check(node); }} aria-label={t('resources.checkAria', { name: node.name })}>{t('resources.checkBtn')}</Button>}
            <Button size="small" theme="borderless" onClick={() => setBinding(node)}>{t('resources.agentBtn')}</Button>
            {canDiagnose && <Button size="small" theme="borderless" disabled={!node.enabled || Boolean(nodes.error)} onClick={() => setDiagnostics(node)}>{t('resources.diagBtn')}</Button>}
            {canManage && <><Button size="small" theme="borderless" icon={<IconSetting />} disabled={!directoriesReady} onClick={() => setDialog({ action: 'edit', record: node })}>{t('resources.edit')}</Button><Button size="small" theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record: node })} aria-label={t('resources.deleteNodeAria', { name: node.name })} /></>}
        </div> },
    ];
    return <div className="page-stack management-page">
        <SectionHeading title={t('resources.nodesTitle')} description={t('resources.nodesDesc')}>
            <RefreshButton loading={nodes.loading} onClick={refresh} />
            {canManage && <Button theme="solid" icon={<IconPlus />} disabled={!directoriesReady} onClick={() => setDialog({ action: 'create' })}>{t('resources.addNode')}</Button>}
        </SectionHeading>
        <ErrorNotice message={nodes.error} /><ErrorNotice message={regions.error} /><ErrorNotice message={groups.error} /><ErrorNotice message={checkError} />
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label={t('resources.searchNodesAria')} placeholder={t('resources.searchNodesPlaceholder')} value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{canManage && <><span id="management-region-filter-label" className="management-sr-only">{t('resources.filterRegionAria')}</span><Select aria-labelledby="management-region-filter-label" value={selectedRegion} style={{ width: 180 }} optionList={[{ label: t('resources.allRegions'), value: 'all' }, { label: t('resources.unassignedRegion'), value: '' }, ...(regions.data || []).map(region => ({ label: region.name, value: region.id }))]} onSelect={value => { setRegionFilter(String(value)); setPage(1); }} /></>}{filtering && <Button theme="borderless" onClick={clearFilters}>{t('access.clearFilter')}</Button>}<span className="management-count muted" role="status">{nodes.loading && nodes.data ? t('access.refreshingPrefix') : nodes.error && nodes.data ? t('access.stalePrefix') : ''}{filtering ? t('access.matchedPrefix', { count: filtered.length }) : t('access.totalPrefix')}{t('resources.countNodes', { total: nodes.data?.length ?? '—' })}</span></div>
            {selectedRegion !== regionFilter && <p className="management-filter-note muted">{t('resources.regionRemovedNote')}</p>}
            {nodes.loading && !nodes.data ? <LoadingPanel /> : nodes.data ? <Table<ManagedNode> rowKey="id" columns={columns} dataSource={filtered} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(filtered.length / 10))), onPageChange: setPage }} scroll={{ x: 1066 }} empty={<EmptyPanel title={t(filtering ? 'resources.emptyNodesMatch' : 'resources.emptyNodes')} description={t(filtering ? 'resources.emptyNodesMatchDesc' : 'resources.emptyNodesDesc')} />} /> : <EmptyPanel title={t('resources.nodesLoadFailed')} description={t('access.retryTop')} />}
        </section>
        {binding && <AgentBindingDialog api={api} node={binding} canBind={hasPermission(actor, 'access.manage')} onClose={() => { setBinding(undefined); nodes.refresh(); }} />}
        {diagnostics && canDiagnose && !nodes.error && nodes.data?.some(node => node.id === diagnostics.id && node.name === diagnostics.name && node.agentId === diagnostics.agentId && node.enabled) && <HostDiagnostics key={diagnostics.id} api={api} node={diagnostics.name} onClose={() => setDiagnostics(undefined)} />}
        {checked && <section className="panel" aria-labelledby="node-check-heading"><div className="panel-heading"><div className="detail-heading"><h2 id="node-check-heading">{t('resources.checkHeading', { node: checked.node })}</h2><CheckBadge check={checked.result} /></div></div><div className="panel-body"><p>{checked.result.message ? translateApiMessage(checked.result.message, locale) : t(checked.result.reachable ? 'resources.checkOkMsg' : 'resources.checkFailMsg')}</p><dl className="detail-grid host-detail-grid">
            <div><dt>{t('resources.checkTime')}</dt><dd>{formatDate(checked.result.checkedAt, locale)}</dd></div><div><dt>{t('resources.checkLatency')}</dt><dd>{checked.result.latencyMs == null ? '—' : t('resources.msUnit', { value: formatNumber(checked.result.latencyMs) })}</dd></div>
            <div><dt>{t('resources.hostName')}</dt><dd><CopyValue value={checked.result.hostName || ''} label={t('resources.hostName')} display={checked.result.hostName || t('access.notProvided')} /></dd></div><div><dt>{t('resources.agentVersion')}</dt><dd>{checked.result.agentVersion || t('access.notProvided')}</dd></div>
            <div><dt>{t('resources.checkStatus')}</dt><dd className="mono">{checked.result.status}</dd></div><div><dt>{t('resources.inventoryCap')}</dt><dd>{t(checked.result.inventorySupported ? 'resources.inventoryYes' : 'resources.inventoryNo')}</dd></div>
        </dl></div></section>}
        {canManage && dialog && <NodeEditor api={api} dialog={dialog} regions={regions.data || []} groups={groups.data || []} onCancel={() => setDialog(null)} onSaved={done} onConflict={refresh} />}
    </div>;
}

function NodeEditor({ api, dialog, regions, groups, onCancel, onSaved, onConflict }: {
    api: ApiClient; dialog: NodeDialog; regions: Region[]; groups: NodeGroup[];
    onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
    const { t } = useI18n();
    const record = dialog.action === 'create' ? undefined : dialog.record;
    const [form, setForm] = useState({
        name: record?.name || '', displayName: record?.displayName || '', address: record?.address || '',
        regionId: record?.regionId || '', groupId: record?.groupId || '', enabled: record?.enabled ?? true,
        maintenance: record?.maintenance ?? false, allowSelfSignedCertificate: record?.allowSelfSignedCertificate ?? false, rpcToken: '',
    });
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [conflicted, setConflicted] = useState(false);
    const sending = useRef(false);
    const active = useLifetime();
    const deleting = dialog.action === 'delete';
    const field = (key: keyof typeof form, value: string | boolean) => setForm(current => ({ ...current, [key]: value }));
    async function submit() {
        if (sending.current || conflicted) return;
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            if (deleting && record) await deleteManagedNode(api, record);
            else {
                const name = form.name.trim();
                if (!record && !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(name)) throw new Error(t('resources.nodeIdInvalid'));
                let address: URL;
                try { address = new URL(form.address.trim()); } catch { throw new Error(t('resources.urlInvalid')); }
                if (address.protocol !== 'https:' || address.username || address.password || address.search || address.hash) throw new Error(t('resources.urlPolicy'));
                const selectedGroup = form.groupId ? groups.find(group => group.id === form.groupId) : undefined;
                if (form.groupId && (!selectedGroup || selectedGroup.regionId !== (form.regionId || null))) throw new Error(t('resources.groupMismatch'));
                const request: ManagedNodeWrite = {
                    displayName: requiredName(form.displayName, t('resources.displayName')), address: form.address.trim(),
                    regionId: form.regionId || null, groupId: form.groupId || null, enabled: form.enabled,
                    maintenance: form.maintenance, allowSelfSignedCertificate: form.allowSelfSignedCertificate,
                    ...(form.rpcToken.trim() ? { rpcToken: form.rpcToken } : {}),
                };
                if (record) await updateManagedNode(api, record.id, { ...request, revision: record.revision });
                else {
                    if (!form.rpcToken.trim()) throw new Error(t('resources.tokenRequired'));
                    await createManagedNode(api, { ...request, name, rpcToken: form.rpcToken });
                }
            }
            if (active.current) {
                setForm(current => ({ ...current, rpcToken: '' }));
                onSaved();
            }
        } catch (reason) {
            if (!active.current) return;
            setError(conflictMessage(reason));
            if (reason instanceof ApiError && reason.httpStatus === 409) { setConflicted(true); onConflict(); }
        } finally { sending.current = false; if (active.current) setBusy(false); }
    }
    const disabled = busy || conflicted;
    const actionText = t(deleting ? 'resources.actionDelete' : record ? 'resources.actionEdit' : 'resources.actionAdd');
    return <ResourceDialog title={t('resources.dialogNode', { action: actionText })} busy={busy} conflicted={conflicted} error={error} onCancel={() => { if (!sending.current) onCancel(); }} onSubmit={() => { void submit(); }} submitText={t(deleting ? 'ipam.submitDelete' : 'resources.saveNode')} danger={deleting}>
        {deleting ? <div className="page-stack"><p>{t('resources.deleteNodeConfirm', { name: record?.name || '' })}</p><p className="muted">{t('resources.deleteNodeHint')}</p></div> : <div className="management-form">
            <section className="management-form-section"><h3>{t('resources.secBasic')}</h3>
            <div className="form-grid">
                <Field label={t('resources.fieldNodeId')} htmlFor="managed-node-name" hint={t('resources.fieldNodeIdHint')}><Input id="managed-node-name" value={form.name} onChange={value => field('name', value)} disabled={disabled || Boolean(record)} maxLength={63} placeholder={t('resources.fieldNodeIdPlaceholder')} /></Field>
                <Field label={t('resources.displayName')} htmlFor="managed-node-display-name"><Input id="managed-node-display-name" value={form.displayName} onChange={value => field('displayName', value)} disabled={disabled} maxLength={100} /></Field>
            </div>
            <Field label={t('resources.fieldAddress')} htmlFor="managed-node-address" hint={t('resources.fieldAddressHint')}><Input id="managed-node-address" value={form.address} onChange={value => field('address', value)} disabled={disabled} placeholder="https://node.example.com:7226" /></Field>
            </section><section className="management-form-section"><h3>{t('resources.secMembership')}</h3>
            <div className="form-grid">
                <Field label={t('resources.colRegion')} htmlFor="managed-node-region"><Select id="managed-node-region" value={form.regionId} disabled={disabled} style={{ width: '100%' }} optionList={[{ label: t('resources.unassignedRegion'), value: '' }, ...regions.map(region => ({ label: region.name, value: region.id }))]} onSelect={value => {
                    const regionId = String(value);
                    setForm(current => ({ ...current, regionId, groupId: groups.find(group => group.id === current.groupId)?.regionId === (regionId || null) ? current.groupId : '' }));
                }} /></Field>
                <Field label={t('resources.fieldGroup')} htmlFor="managed-node-group" hint={t('resources.fieldGroupHint')}><Select id="managed-node-group" value={form.groupId} disabled={disabled} style={{ width: '100%' }} optionList={[{ label: t('resources.unassignedGroup'), value: '' }, ...groups.filter(group => group.regionId === (form.regionId || null)).map(group => ({ label: group.name, value: group.id }))]} onSelect={value => {
                    const groupId = String(value);
                    const group = groups.find(item => item.id === groupId);
                    setForm(current => ({ ...current, groupId, regionId: group ? group.regionId || '' : current.regionId }));
                }} /></Field>
            </div>
            </section><section className="management-form-section"><h3>{t('resources.secConn')}</h3>
            <Field label={t('resources.fieldToken')} htmlFor="managed-node-token" hint={record ? t(record.rpcTokenConfigured ? 'resources.hintTokenEditSet' : 'resources.hintTokenEditUnset') : t('resources.hintTokenNew')}><Input id="managed-node-token" type="password" autoComplete="new-password" value={form.rpcToken} onChange={value => field('rpcToken', value)} disabled={disabled} /></Field>
            <div className="checkbox-stack">
                <Checkbox checked={form.enabled} disabled={disabled} onChange={event => field('enabled', Boolean(event.target.checked))}>{t('resources.checkEnableNode')}</Checkbox>
                <Checkbox checked={form.maintenance} disabled={disabled} onChange={event => field('maintenance', Boolean(event.target.checked))}>{t('resources.checkMaintenance')}</Checkbox>
                <Checkbox checked={form.allowSelfSignedCertificate} disabled={disabled} onChange={event => field('allowSelfSignedCertificate', Boolean(event.target.checked))}>{t('resources.checkSelfSigned')}</Checkbox>
            </div>
            <p className="muted">{t('resources.connNote')}</p>
            </section>
        </div>}
        {conflicted && <Button onClick={onSaved}>{t('access.refreshAndClose')}</Button>}
    </ResourceDialog>;
}
