import { useCallback, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { IconAlertCircle, IconClock, IconDelete, IconPlus, IconServer, IconSetting, IconTickCircle } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, canAccessNode, errorMessage, hasPermission } from '../api';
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
    const errorRef = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (error) errorRef.current?.closest('.semi-modal-body')?.scrollTo({ top: 0 });
    }, [error]);
    return <Modal visible centered className="action-dialog management-dialog" width={760} style={{ maxWidth: 'calc(100vw - 32px)' }} title={title}
        maskClosable={false} closeOnEsc={!busy} closable={!busy} onCancel={busy ? undefined : onCancel}
        footer={<div className="dialog-footer"><Button disabled={busy} onClick={onCancel}>取消</Button><Button theme="solid" type={danger ? 'danger' : 'primary'} loading={busy} disabled={conflicted} onClick={onSubmit}>{submitText}</Button></div>}>
        <div ref={errorRef}><ErrorNotice message={error} /></div>{children}
    </Modal>;
}

function requiredName(value: string, label: string): string {
    const name = value.trim();
    if (!name || name.length > 100) throw new Error(`${label}应为 1–100 个字符。`);
    return name;
}

function conflictMessage(reason: unknown): string {
    return reason instanceof ApiError && reason.httpStatus === 409
        ? `${errorMessage(reason)}\n请刷新列表并重新打开，确认最新内容后再提交。`
        : errorMessage(reason);
}

function CheckBadge({ check }: { check?: NodeCheck | null }) {
    return <Tag color={!check ? 'grey' : check.reachable ? 'green' : 'red'} prefixIcon={!check ? <IconClock /> : check.reachable ? <IconTickCircle /> : <IconAlertCircle />}>
        {!check ? '尚未检查' : check.reachable ? '连接正常' : '连接失败'}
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
    const loadRegions = useCallback((signal: AbortSignal) => getRegions(api, signal), [api]);
    const loadGroups = useCallback((signal: AbortSignal) => section === 'node-groups' ? getNodeGroups(api, signal) : Promise.resolve<NodeGroup[]>([]), [api, section]);
    const regions = useResource(loadRegions);
    const groups = useResource(loadGroups);
    const resource = section === 'regions' ? regions : groups;
    const label = section === 'regions' ? '区域' : '节点组';
    const [search, setSearch] = useState('');
    const [page, setPage] = useState(1);
    const [dialog, setDialog] = useState<DirectoryDialog | null>(null);
    const records = (resource.data || []).filter(record => `${record.name} ${record.description}`.toLowerCase().includes(search.trim().toLowerCase()));
    const refresh = () => { regions.refresh(); if (section === 'node-groups') groups.refresh(); };
    const done = () => { setDialog(null); refresh(); };
    const regionLabel = (id: string | null) => id ? regions.data?.find(region => region.id === id)?.name || '区域不可用' : '未分配';
    const columns: ColumnProps<Region | NodeGroup>[] = [
        { title: `${label}名称`, dataIndex: 'name', width: 220 },
        ...(section === 'node-groups' ? [{ title: '所属区域', key: 'region', width: 160, render: (_value: unknown, record: Region | NodeGroup) => regionLabel('regionId' in record ? record.regionId : null) }] : []),
        { title: '说明', dataIndex: 'description', render: (_value, record) => <span className="muted">{record.description || '—'}</span> },
        { title: '更新时间', dataIndex: 'updatedAt', width: 190, render: (_value, record) => formatDate(record.updatedAt) },
        ...(canManage ? [{ title: '操作', key: 'actions', width: 170, render: (_value: unknown, record: Region | NodeGroup) => <div className="table-actions">
            <Button theme="borderless" icon={<IconSetting />} disabled={section === 'node-groups' && !regions.data} onClick={() => setDialog({ action: 'edit', record })}>编辑</Button>
            <Button theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record })} aria-label={`删除${label} ${record.name}`} />
        </div> }] : []),
    ];
    const searching = Boolean(search.trim());
    return <div className="page-stack management-page">
        <SectionHeading title={`${label}管理`} description={section === 'regions' ? '用区域整理基础设施位置，为节点组和节点建立归属。' : '按用途或位置组织节点；节点组也可暂不归属区域。'}>
            <RefreshButton loading={resource.loading || regions.loading} onClick={refresh} />
            {canManage && <Button theme="solid" icon={<IconPlus />} disabled={section === 'node-groups' && !regions.data} onClick={() => setDialog({ action: 'create' })}>添加{label}</Button>}
        </SectionHeading>
        <ErrorNotice message={resource.error} />
        {section === 'node-groups' && <ErrorNotice message={regions.error} />}
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label={`搜索${label}`} placeholder={`搜索${label}名称或说明`} value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{searching && <Button theme="borderless" onClick={() => { setSearch(''); setPage(1); }}>清除筛选</Button>}<span className="management-count muted" role="status">{resource.loading && resource.data ? '正在刷新 · ' : resource.error && resource.data ? '上次加载 · ' : ''}{searching ? `匹配 ${records.length} / ` : '共 '}{resource.data?.length ?? '—'} 个{label}</span></div>
            {resource.loading && !resource.data ? <LoadingPanel /> : resource.data ? <Table<Region | NodeGroup> rowKey="id" columns={columns} dataSource={records} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(records.length / 10))), onPageChange: setPage }} scroll={{ x: 800 }} empty={<EmptyPanel title={searching ? `没有匹配的${label}` : `暂无${label}`} description={searching ? '调整搜索内容，或清除筛选查看全部。' : `添加${label}后可为节点设置归属。`} />} /> : <EmptyPanel title={`${label}加载失败`} description="请使用页首刷新重试。" />}
        </section>
        {canManage && dialog && <DirectoryEditor api={api} section={section} dialog={dialog} regions={regions.data || []} onCancel={() => setDialog(null)} onSaved={done} onConflict={refresh} />}
    </div>;
}

function DirectoryEditor({ api, section, dialog, regions, onCancel, onSaved, onConflict }: {
    api: ApiClient; section: DirectorySection; dialog: DirectoryDialog; regions: Region[];
    onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
    const record = dialog.action === 'create' ? undefined : dialog.record;
    const [name, setName] = useState(record?.name || '');
    const [description, setDescription] = useState(record?.description || '');
    const [regionId, setRegionId] = useState<string>(record && 'regionId' in record && typeof record.regionId === 'string' ? record.regionId : '');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [conflicted, setConflicted] = useState(false);
    const sending = useRef(false);
    const active = useLifetime();
    const label = section === 'regions' ? '区域' : '节点组';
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
                const request = { name: requiredName(name, `${label}名称`), description: description.trim() };
                if (request.description.length > 1000) throw new Error('说明不能超过 1000 个字符。');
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
    return <ResourceDialog title={`${deleting ? '删除' : record ? '编辑' : '添加'}${label}`} busy={busy} conflicted={conflicted} error={error} onCancel={() => { if (!sending.current) onCancel(); }} onSubmit={() => { void submit(); }} submitText={deleting ? '确认删除' : '保存'} danger={deleting}>
        {deleting ? <div className="page-stack"><p>确认删除{label} <strong>{record?.name}</strong>？</p><p className="muted">有关联节点或节点组时无法删除，请先调整归属。</p></div> : <div className="page-stack">
            <Field label={`${label}名称`} htmlFor="directory-name" hint="1–100 个字符，支持中文。"><Input id="directory-name" value={name} onChange={setName} disabled={busy || conflicted} maxLength={100} /></Field>
            {section === 'node-groups' && <Field label="所属区域" htmlFor="directory-region"><Select id="directory-region" value={regionId} disabled={busy || conflicted} style={{ width: '100%' }} optionList={[{ label: '未分配区域', value: '' }, ...regions.map(region => ({ label: region.name, value: region.id }))]} onSelect={value => setRegionId(String(value))} /></Field>}
            <Field label="说明" htmlFor="directory-description" hint="可选，最多 1000 个字符。"><TextArea id="directory-description" value={description} onChange={setDescription} disabled={busy || conflicted} maxLength={1000} rows={3} /></Field>
        </div>}
        {conflicted && <Button onClick={onSaved}>刷新列表并关闭</Button>}
    </ResourceDialog>;
}

function NodesDirectory({ api, canManage, onOpenNode, actor }: { api: ApiClient; canManage: boolean; onOpenNode: (name: string) => void; actor: AdminActor }) {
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
    const regionName = (id: string | null) => id ? regions.data?.find(region => region.id === id)?.name || '区域不可用' : '未分配区域';
    const groupName = (id: string | null) => id ? groups.data?.find(group => group.id === id)?.name || '节点组不可用' : '未分配节点组';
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
        { title: '节点', dataIndex: 'name', width: 176, render: (_value, node) => <CopyValue value={node.name} label="节点技术名" display={<button className="resource-link" onClick={() => onOpenNode(node.name)}><span className="node-icon"><IconServer /></span><span>{node.displayName || node.name}<small className="mono">{node.name}</small></span></button>} /> },
        ...(canManage ? [{ title: '归属', key: 'membership', width: 142, render: (_value: unknown, node: ManagedNode) => <div>{regionName(node.regionId)}<small className="muted" style={{ display: 'block' }}>{groupName(node.groupId)}</small></div> }] : []),
        { title: '代理地址', dataIndex: 'address', width: 252, render: (_value, node) => <span className="mono copy-value-nowrap"><CopyValue value={node.address} label="代理地址" /></span> },
        { title: '管理状态', key: 'state', width: 84, render: (_value, node) => <Tag color={!node.enabled ? 'grey' : node.maintenance ? 'orange' : 'green'}>{!node.enabled ? '已停用' : node.maintenance ? '维护中' : '已启用'}</Tag> },
        { title: '连接检查', key: 'check', width: 144, render: (_value, node) => <div><CheckBadge check={node.lastCheck} /><small className="muted" style={{ display: 'block', marginTop: 2 }}>{node.lastCheck ? formatDate(node.lastCheck.checkedAt) : '尚无检查记录'}</small></div> },
        { title: '操作', key: 'actions', width: canManage ? 268 : 110, render: (_value, node) => <div className="table-actions copy-value-actions">
            {canManage && <Button size="small" theme="borderless" loading={checking === node.id} disabled={Boolean(checking)} onClick={() => { void check(node); }} aria-label={`检查节点 ${node.name} 连接`}>检查连接</Button>}
            <Button size="small" theme="borderless" onClick={() => setBinding(node)}>代理身份</Button>
            {canDiagnose && <Button size="small" theme="borderless" disabled={!node.enabled || Boolean(nodes.error)} onClick={() => setDiagnostics(node)}>宿主诊断</Button>}
            {canManage && <><Button size="small" theme="borderless" icon={<IconSetting />} disabled={!directoriesReady} onClick={() => setDialog({ action: 'edit', record: node })}>编辑</Button><Button size="small" theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record: node })} aria-label={`删除节点 ${node.name}`} /></>}
        </div> },
    ];
    return <div className="page-stack management-page">
        <SectionHeading title="节点管理" description="管理宿主连接与资源归属。停用或维护中的节点保留在目录中，暂停宿主变更。">
            <RefreshButton loading={nodes.loading} onClick={refresh} />
            {canManage && <Button theme="solid" icon={<IconPlus />} disabled={!directoriesReady} onClick={() => setDialog({ action: 'create' })}>添加节点</Button>}
        </SectionHeading>
        <ErrorNotice message={nodes.error} /><ErrorNotice message={regions.error} /><ErrorNotice message={groups.error} /><ErrorNotice message={checkError} />
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label="搜索节点" placeholder="搜索节点名称、显示名称或地址" value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{canManage && <><span id="management-region-filter-label" className="management-sr-only">按区域筛选节点</span><Select aria-labelledby="management-region-filter-label" value={selectedRegion} style={{ width: 180 }} optionList={[{ label: '全部区域', value: 'all' }, { label: '未分配区域', value: '' }, ...(regions.data || []).map(region => ({ label: region.name, value: region.id }))]} onSelect={value => { setRegionFilter(String(value)); setPage(1); }} /></>}{filtering && <Button theme="borderless" onClick={clearFilters}>清除筛选</Button>}<span className="management-count muted" role="status">{nodes.loading && nodes.data ? '正在刷新 · ' : nodes.error && nodes.data ? '上次加载 · ' : ''}{filtering ? `匹配 ${filtered.length} / ` : '共 '}{nodes.data?.length ?? '—'} 个节点</span></div>
            {selectedRegion !== regionFilter && <p className="management-filter-note muted">原筛选区域已不存在，现显示全部区域。</p>}
            {nodes.loading && !nodes.data ? <LoadingPanel /> : nodes.data ? <Table<ManagedNode> rowKey="id" columns={columns} dataSource={filtered} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(filtered.length / 10))), onPageChange: setPage }} scroll={{ x: 1066 }} empty={<EmptyPanel title={filtering ? '没有匹配的节点' : '暂无受管节点'} description={filtering ? '调整搜索内容或区域，或清除筛选查看全部。' : '添加节点并检查连接后，即可管理其虚拟机与网络。'} />} /> : <EmptyPanel title="节点加载失败" description="请使用页首刷新重试。" />}
        </section>
        {binding && <AgentBindingDialog api={api} node={binding} canBind={hasPermission(actor, 'access.manage')} onClose={() => { setBinding(undefined); nodes.refresh(); }} />}
        {diagnostics && canDiagnose && !nodes.error && nodes.data?.some(node => node.id === diagnostics.id && node.name === diagnostics.name && node.agentId === diagnostics.agentId && node.enabled) && <HostDiagnostics key={diagnostics.id} api={api} node={diagnostics.name} onClose={() => setDiagnostics(undefined)} />}
        {checked && <section className="panel" aria-labelledby="node-check-heading"><div className="panel-heading"><div className="detail-heading"><h2 id="node-check-heading">连接检查 · {checked.node}</h2><CheckBadge check={checked.result} /></div></div><div className="panel-body"><p>{checked.result.message || (checked.result.reachable ? '代理连接正常。' : '无法连接节点代理。')}</p><dl className="detail-grid host-detail-grid">
            <div><dt>检查时间</dt><dd>{formatDate(checked.result.checkedAt)}</dd></div><div><dt>响应耗时</dt><dd>{checked.result.latencyMs == null ? '—' : `${formatNumber(checked.result.latencyMs)} 毫秒`}</dd></div>
            <div><dt>主机名称</dt><dd><CopyValue value={checked.result.hostName || ''} label="主机名称" display={checked.result.hostName || '未提供'} /></dd></div><div><dt>代理版本</dt><dd>{checked.result.agentVersion || '未提供'}</dd></div>
            <div><dt>检查状态</dt><dd className="mono">{checked.result.status}</dd></div><div><dt>清单能力</dt><dd>{checked.result.inventorySupported ? '代理支持资源清单' : '未确认支持，不能据此判断镜像可用'}</dd></div>
        </dl></div></section>}
        {canManage && dialog && <NodeEditor api={api} dialog={dialog} regions={regions.data || []} groups={groups.data || []} onCancel={() => setDialog(null)} onSaved={done} onConflict={refresh} />}
    </div>;
}

function NodeEditor({ api, dialog, regions, groups, onCancel, onSaved, onConflict }: {
    api: ApiClient; dialog: NodeDialog; regions: Region[]; groups: NodeGroup[];
    onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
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
                if (!record && !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(name)) throw new Error('节点标识应为 1–63 个字母、数字、点、下划线或短横线，并以字母或数字开头。');
                let address: URL;
                try { address = new URL(form.address.trim()); } catch { throw new Error('请输入有效的 HTTPS 代理地址。'); }
                if (address.protocol !== 'https:' || address.username || address.password || address.search || address.hash) throw new Error('代理地址必须使用 HTTPS，且不能包含凭据、查询参数或片段。');
                const selectedGroup = form.groupId ? groups.find(group => group.id === form.groupId) : undefined;
                if (form.groupId && (!selectedGroup || selectedGroup.regionId !== (form.regionId || null))) throw new Error('节点组与区域不匹配，请重新选择。');
                const request: ManagedNodeWrite = {
                    displayName: requiredName(form.displayName, '显示名称'), address: form.address.trim(),
                    regionId: form.regionId || null, groupId: form.groupId || null, enabled: form.enabled,
                    maintenance: form.maintenance, allowSelfSignedCertificate: form.allowSelfSignedCertificate,
                    ...(form.rpcToken.trim() ? { rpcToken: form.rpcToken } : {}),
                };
                if (record) await updateManagedNode(api, record.id, { ...request, revision: record.revision });
                else {
                    if (!form.rpcToken.trim()) throw new Error('请输入节点 RPC 令牌。');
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
    return <ResourceDialog title={`${deleting ? '删除' : record ? '编辑' : '添加'}节点`} busy={busy} conflicted={conflicted} error={error} onCancel={() => { if (!sending.current) onCancel(); }} onSubmit={() => { void submit(); }} submitText={deleting ? '确认删除' : '保存节点'} danger={deleting}>
        {deleting ? <div className="page-stack"><p>确认从管理目录删除节点 <strong className="mono">{record?.name}</strong>？</p><p className="muted">此操作移除连接配置，不会删除宿主上的虚拟机或磁盘。有资源关联时可能无法删除。</p></div> : <div className="management-form">
            <section className="management-form-section"><h3>基本信息</h3>
            <div className="form-grid">
                <Field label="节点标识" htmlFor="managed-node-name" hint="稳定标识，保存后不可修改。"><Input id="managed-node-name" value={form.name} onChange={value => field('name', value)} disabled={disabled || Boolean(record)} maxLength={63} placeholder="例如 node-01" /></Field>
                <Field label="显示名称" htmlFor="managed-node-display-name"><Input id="managed-node-display-name" value={form.displayName} onChange={value => field('displayName', value)} disabled={disabled} maxLength={100} /></Field>
            </div>
            <Field label="代理 HTTPS 地址" htmlFor="managed-node-address" hint="使用与节点证书主机名一致的 HTTPS 地址。"><Input id="managed-node-address" value={form.address} onChange={value => field('address', value)} disabled={disabled} placeholder="https://node.example.com:7226" /></Field>
            </section><section className="management-form-section"><h3>资源归属</h3>
            <div className="form-grid">
                <Field label="所属区域" htmlFor="managed-node-region"><Select id="managed-node-region" value={form.regionId} disabled={disabled} style={{ width: '100%' }} optionList={[{ label: '未分配区域', value: '' }, ...regions.map(region => ({ label: region.name, value: region.id }))]} onSelect={value => {
                    const regionId = String(value);
                    setForm(current => ({ ...current, regionId, groupId: groups.find(group => group.id === current.groupId)?.regionId === (regionId || null) ? current.groupId : '' }));
                }} /></Field>
                <Field label="所属节点组" htmlFor="managed-node-group" hint="已按所属区域筛选；切换区域会清除不匹配的节点组。"><Select id="managed-node-group" value={form.groupId} disabled={disabled} style={{ width: '100%' }} optionList={[{ label: '未分配节点组', value: '' }, ...groups.filter(group => group.regionId === (form.regionId || null)).map(group => ({ label: group.name, value: group.id }))]} onSelect={value => {
                    const groupId = String(value);
                    const group = groups.find(item => item.id === groupId);
                    setForm(current => ({ ...current, groupId, regionId: group ? group.regionId || '' : current.regionId }));
                }} /></Field>
            </div>
            </section><section className="management-form-section"><h3>连接与状态</h3>
            <Field label="RPC 令牌" htmlFor="managed-node-token" hint={record ? `${record.rpcTokenConfigured ? '已配置令牌。' : '尚未配置令牌。'}留空保留现值；输入新值以替换。` : '需与该节点代理的 RPC 令牌一致；仅随本次请求发送。'}><Input id="managed-node-token" type="password" autoComplete="new-password" value={form.rpcToken} onChange={value => field('rpcToken', value)} disabled={disabled} /></Field>
            <div className="checkbox-stack">
                <Checkbox checked={form.enabled} disabled={disabled} onChange={event => field('enabled', Boolean(event.target.checked))}>启用节点</Checkbox>
                <Checkbox checked={form.maintenance} disabled={disabled} onChange={event => field('maintenance', Boolean(event.target.checked))}>维护模式（暂停宿主变更）</Checkbox>
                <Checkbox checked={form.allowSelfSignedCertificate} disabled={disabled} onChange={event => field('allowSelfSignedCertificate', Boolean(event.target.checked))}>允许自签名证书</Checkbox>
            </div>
            <p className="muted">允许自签名证书时仍校验证书主机名。停用和维护模式不会停止现有虚拟机。</p>
            </section>
        </div>}
        {conflicted && <Button onClick={onSaved}>刷新列表并关闭</Button>}
    </ResourceDialog>;
}
