import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Table, Tag, TextArea, Toast } from '../semi';
import { IconArrowLeft, IconDesktop, IconPlus, IconSearch, IconPlay, IconDelete, IconSetting, IconExternalOpen } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { consoleUrl, errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import { getPools, getVersions, getReplicas } from '../management-api';
import type { AcceptedOperation, CreateVmRequest, PowerAction, Vm, VmAdoptionCandidate } from '../types';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading, VmBadge } from '../components';
import { CopyValue } from '../CopyValue';
import { useIntentKey, useResource } from '../hooks';
import { formatBytes, lines, requireInteger } from '../format';
import { getNodeInventory } from '../resource-api';
import VmDetails from './VmDetails';
import VmAdoptionDialog from './VmAdoptionDialog';
import BatchPower from './BatchPower';
import RecycleBinPanel from './RecycleBinPanel';
import './vm-workflow.css';
import './vm-task-workflow.css';

interface VirtualMachinesPageProps { api: ApiClient; node: string; nodeId: string; vmUuid?: string; onSelect: (uuid?: string, nodeId?: string) => void; onAccepted: (accepted: AcceptedOperation) => void; canManage: boolean; canAdopt: boolean; actor: AdminActor }

function vmIdentity(vm: Vm) {
    return JSON.stringify([vm.nodeId, vm.uuid, vm.name]);
}

export default function VirtualMachinesPage(props: VirtualMachinesPageProps) {
    return <VirtualMachines key={JSON.stringify([props.node, props.nodeId, props.actor.id])} {...props} />;
}

function VirtualMachines({ api, node, nodeId, vmUuid, onSelect, onAccepted, canManage, canAdopt, actor }: VirtualMachinesPageProps) {
    const can = (permission: string) => canManage && hasPermission(actor, permission);
    const load = useCallback(async (signal: AbortSignal) => {
        const vms = await api.vms(node, signal);
        if (vms.some(vm => !vm.nodeId || !vm.uuid || !vm.name || nodeId && vm.nodeId !== nodeId) || new Set(vms.map(vm => vm.nodeId)).size > 1) throw new Error('虚拟机列表的节点身份不匹配，请重新选择节点并刷新。');
        return vms;
    }, [api, node, nodeId]);
    const resource = useResource<Vm[]>(load, 15_000, hasPermission(actor, 'vm.read'));
    const [search, setSearch] = useState('');
    const [state, setState] = useState('all');
    const [create, setCreate] = useState(false);
    const [adopt, setAdopt] = useState(false);
    const [showRecycleBin, setShowRecycleBin] = useState(false);
    const [batchSelection, setBatchSelection] = useState<Vm[]>([]);
    const [batchOpen, setBatchOpen] = useState(false);
    const [page, setPage] = useState(1);
    const [upgrade, setUpgrade] = useState<VmAdoptionCandidate>();
    const selected = vmUuid ? resource.data?.find(vm => vm.uuid === vmUuid && Boolean(nodeId) && vm.nodeId === nodeId) : undefined;
    const select = (vm: Vm) => onSelect(vm.uuid, vm.nodeId);
    const [remove, setRemove] = useState<Vm>();
    const [consoleBusy, setConsoleBusy] = useState('');
    const [consoleLink, setConsoleLink] = useState<{ uuid: string; url: string }>();
    const openingConsole = useRef(false);
    const openConsole = async (vm: Vm) => {
        if (openingConsole.current || !can('vm.console') || vm.configOnly && !vm.fullAdopted) return;
        if (location.protocol !== 'https:') { Toast.error('VNC 控制台需要使用 HTTPS 访问管理界面。'); return; }
        openingConsole.current = true; setConsoleBusy(vm.name); setConsoleLink(undefined);
        try {
            const reply = await api.console(node, vm.name);
            const url = consoleUrl(reply.url, location.origin);
            // noopener must apply at creation: clearing opener later still copies sessionStorage.
            window.open(url, '_blank', 'noopener,noreferrer');
            setConsoleLink({ uuid: vm.uuid, url });
        } catch (reason) { Toast.error(errorMessage(reason)); }
        finally { openingConsole.current = false; setConsoleBusy(''); }
    };
    const consoleNotice = can('vm.console') && consoleLink && (!vmUuid || consoleLink.uuid === vmUuid) &&
        <Banner type="info" fullMode={false} onClose={() => setConsoleLink(undefined)} description={<a href={consoleLink.url} target="_blank" rel="noopener noreferrer" onClick={() => setConsoleLink(undefined)}>若控制台窗口未打开，点击此处继续（票据仅可使用一次）</a>} />;
    const renderPower = (vm: Vm) => can('vm.power') && !resource.error &&
        <PowerButton key={vmIdentity(vm)} api={api} node={node} vm={vm} onAccepted={onAccepted} />;
    const filtered = useMemo(() => {
        const query = search.trim().toLowerCase();
        return (resource.data || []).filter(vm => (state === 'all' || vm.state === state) &&
            [vm.name, vm.uuid, vm.metadata?.displayName, vm.metadata?.notes, vm.primaryIp].some(value => value?.toLowerCase().includes(query)));
    }, [resource.data, state, search]);
    const pageCount = Math.max(1, Math.ceil(filtered.length / 10));
    useEffect(() => { setPage(current => Math.min(current, pageCount)); }, [pageCount]);
    const pagination = useMemo(() => ({ pageSize: 10, total: filtered.length, currentPage: Math.min(page, pageCount), onPageChange: (next: number) => setPage(next) }), [page, pageCount, filtered.length]);
    const currentIdentities = new Set(resource.data?.map(vmIdentity));
    const invalidSelection = batchSelection.filter(vm => !currentIdentities.has(vmIdentity(vm)));
    const visibleIdentities = new Set(filtered.map(vmIdentity));
    const hiddenSelectionCount = batchSelection.filter(vm => currentIdentities.has(vmIdentity(vm)) && !visibleIdentities.has(vmIdentity(vm))).length;
    const selectionError = resource.error ? '列表读取失败，请刷新成功后重新核对名单。' : invalidSelection.length ? `所选名单中有 ${invalidSelection.length} 台虚拟机已不存在或身份已变化，请移除失效选择后继续。` : '';
    if (showRecycleBin && !vmUuid) {
        return <RecycleBinPanel api={api} node={node} actor={actor} canManage={canManage} onBack={() => { setShowRecycleBin(false); resource.refresh(); }} onAccepted={onAccepted} />;
    }
    if (vmUuid) {
        return <div className="page-stack vm-details">
            <div className="detail-heading">
                <Button theme="borderless" aria-label="返回虚拟机列表" icon={<IconArrowLeft aria-hidden="true" />} onClick={() => { onSelect(undefined); resource.refresh(); }}>返回虚拟机列表</Button>
                {(!selected || resource.error) && <RefreshButton loading={resource.loading} onClick={resource.refresh} />}
            </div>
            {consoleNotice}
            <ErrorNotice message={resource.error} />
            {!hasPermission(actor, 'vm.read') ? <ErrorNotice message="当前身份没有读取虚拟机详情的权限。" />
                : selected ? <VmDetails key={`${selected.nodeId}:${selected.uuid}:${selected.name}`} api={api} node={node} vm={selected} listError={resource.error}
                    onConsole={() => { void openConsole(selected); }} consoleBusy={Boolean(consoleBusy)} renderPower={renderPower} canManage={canManage} actor={actor} onAccepted={onAccepted} />
                : resource.loading ? <LoadingPanel /> : !resource.error && <ErrorNotice message="书签中的 UUID / 节点身份不匹配，或虚拟机已不存在。不会退回同名虚拟机，请返回列表重新选择。" />}
        </div>;
    }
    const columns: ColumnProps<Vm>[] = [
        ...(can('vm.power') ? [{ title: '选择', key: 'selection', width: 64, render: (_: unknown, vm: Vm) => {
            const checked = batchSelection.some(item => vmIdentity(item) === vmIdentity(vm));
            return <Checkbox aria-label={'选择虚拟机 ' + vm.name} checked={checked} disabled={Boolean(resource.error) || resource.loading || batchOpen || !checked && batchSelection.length >= 50} onChange={event => setBatchSelection(previous => event.target.checked ? [...previous.filter(item => item.uuid !== vm.uuid || item.nodeId !== vm.nodeId), vm] : previous.filter(item => vmIdentity(item) !== vmIdentity(vm)))} />;
        } }] : []),
        { title: '虚拟机', dataIndex: 'name', width: 240, render: (_, vm) => <CopyValue value={vm.uuid} label="虚拟机 UUID" display={<button className="resource-link" onClick={() => select(vm)}><span className="node-icon"><IconDesktop /></span><span>{vm.metadata?.displayName || vm.name}<small className="mono">{vm.name} · {vm.uuid.slice(0, 8)}</small></span></button>} /> },
        { title: '状态', dataIndex: 'state', width: 130, render: (_, vm) => <VmBadge state={vm.state} /> },
        { title: '主 IP', dataIndex: 'primaryIp', width: 184, render: (_, vm) => <span className="mono"><CopyValue value={vm.primaryIp || ''} label="主 IP" display={vm.primaryIp || '—'} /></span> },
        { title: 'vCPU', dataIndex: 'virtualCpuCount', width: 90, render: (_, vm) => <span className="tabular">{vm.virtualCpuCount} 核</span> },
        { title: '内存', dataIndex: 'memoryMiB', width: 130, render: (_, vm) => <span className="tabular">{formatBytes(vm.memoryMiB * 1024 * 1024)}</span> },
        { title: '配置', dataIndex: 'persistent', width: 160, render: (_, vm) => vm.fullAdopted ? <Tag color="green">完全接管</Tag> : vm.configOnly ? <Tag>仅配置接管</Tag> : <span className="muted">{vm.persistent ? '持久' : '临时'}</span> },
        { title: '操作', dataIndex: 'actions', width: canManage ? 310 : 110, render: (_, vm) => <div className="table-actions copy-value-actions">
            <Button theme="borderless" size="small" icon={<IconSetting />} onClick={() => select(vm)}>{can('vm.configure') ? '配置' : '详情'}</Button>
            {canManage && <>
                {renderPower(vm)}
                {vm.configOnly && !vm.fullAdopted && canAdopt && <Button theme="borderless" size="small" disabled={Boolean(resource.error)} onClick={() => setUpgrade({ ...vm, eligible: true, reason: '' })}>升级为完全接管</Button>}
                {(!vm.configOnly || vm.fullAdopted) && <>{can('vm.console') && <Button theme="borderless" size="small" icon={<IconExternalOpen />} disabled={Boolean(resource.error) || vm.state !== 'running' || Boolean(consoleBusy)} loading={consoleBusy === vm.name} onClick={() => { void openConsole(vm); }}>VNC</Button>}
                    {can('vm.delete') && <Button theme="borderless" size="small" type="danger" icon={<IconDelete />} disabled={Boolean(resource.error)} aria-label={`删除 ${vm.name}`} onClick={() => setRemove(vm)} />}</>}
            </>}
        </div> },
    ];
    return <div className="page-stack vm-list">
        <SectionHeading title="虚拟机" description={`管理 ${node} 上的受管虚拟机。`}><RefreshButton loading={resource.loading} onClick={resource.refresh} />{hasPermission(actor, 'vm.read') && <Button onClick={() => setShowRecycleBin(true)}>回收站</Button>}{canAdopt && <Button onClick={() => setAdopt(true)}>接管现有虚拟机</Button>}{can('vm.create') && hasPermission(actor, 'images.use') && <Button theme="solid" icon={<IconPlus />} onClick={() => setCreate(true)}>创建虚拟机</Button>}</SectionHeading>
        {!hasPermission(actor, 'vm.read') && <Banner type="info" fullMode={false} closeIcon={null} description="当前身份没有 vm.read，不会读取虚拟机列表或配置。可对明确的技术名提交独立获授权动作，服务端仍校验当前资源身份和策略。" />}
        {!hasPermission(actor, 'vm.read') && <DirectVmAction api={api} node={node} actor={actor} canManage={canManage} onAccepted={onAccepted} />}
        <ErrorNotice message={resource.error} />
        {consoleNotice}
        {can('vm.power') && hasPermission(actor, 'vm.read') && <div className="panel maintenance-selection vm-batch-selection"><div role="status"><strong>已选择 {batchSelection.length} / 50 台</strong><small>筛选和翻页保留名单{hiddenSelectionCount > 0 ? ` · ${hiddenSelectionCount} 台被当前筛选隐藏` : ''}{invalidSelection.length > 0 ? ` · ${invalidSelection.length} 台已失效` : ''}</small></div><div className="table-actions"><Button theme="solid" disabled={!batchSelection.length || batchSelection.length > 50 || Boolean(selectionError) || resource.loading || batchOpen} onClick={() => setBatchOpen(true)}>批量电源操作</Button><Button disabled={!batchSelection.length || batchOpen} onClick={() => setBatchSelection([])}>清空所选</Button></div></div>}
        {can('vm.power') && invalidSelection.length > 0 && <Banner type="warning" fullMode={false} closeIcon={null} description={<span>{selectionError}<Button disabled={batchOpen} onClick={() => setBatchSelection(previous => previous.filter(vm => currentIdentities.has(vmIdentity(vm))))}>移除失效选择</Button></span>} />}
        {hasPermission(actor, 'vm.read') && <section className="panel vm-list-panel">
            <div className="vm-list-summary" aria-label="虚拟机概览"><span>受管虚拟机 <strong>{resource.data?.length ?? '—'}</strong></span><span><i className="vm-running-dot" />运行中 <strong>{resource.data?.filter(vm => vm.state === 'running').length ?? '—'}</strong></span><span>已关机 <strong>{resource.data?.filter(vm => vm.state === 'shutoff').length ?? '—'}</strong></span></div>
            <div className="toolbar vm-list-toolbar"><Input className="vm-list-search" prefix={<IconSearch />} placeholder="搜索名称、UUID、备注或主 IP" aria-label="搜索虚拟机" value={search} onChange={value => { setSearch(value); setPage(1); }} showClear /><span id="vm-state-label" className="vm-visually-hidden">虚拟机状态筛选</span><Select id="vm-state-filter" className="vm-list-state" aria-labelledby="vm-state-label" value={state} onChange={value => { setState(String(value)); setPage(1); }} optionList={[{ label: '全部状态', value: 'all' }, { label: '运行中', value: 'running' }, { label: '已关机', value: 'shutoff' }, { label: '已暂停', value: 'paused' }, { label: '已崩溃', value: 'crashed' }, { label: '阻塞', value: 'blocked' }, { label: '关机中', value: 'shutdown' }, { label: '电源管理挂起', value: 'powerManagementSuspended' }, { label: '未知', value: 'unspecified' }]} /><span className="toolbar-count" role="status">{resource.data ? `${filtered.length} / ${resource.data.length} 台` : resource.loading ? '正在读取…' : '读取失败'}</span></div>
            {resource.loading && !resource.data ? <LoadingPanel /> : resource.data ? <Table<Vm> rowKey={vm => vm ? vmIdentity(vm) : ''} columns={columns} dataSource={filtered.slice((Math.min(page, pageCount) - 1) * 10, Math.min(page, pageCount) * 10)} pagination={pagination} scroll={{ x: canManage ? 1244 : 1044 }} empty={<div className="vm-filter-empty"><EmptyPanel title={search.trim() || state !== 'all' ? '没有匹配的虚拟机' : '暂无受管虚拟机'} description={search.trim() || state !== 'all' ? `当前节点有 ${resource.data.length} 台受管虚拟机，尝试调整搜索词或状态筛选。` : '创建或手动接管虚拟机后，即可在这里管理。'} />{(search.trim() || state !== 'all') && <Button onClick={() => { setSearch(''); setState('all'); setPage(1); }}>清除全部筛选</Button>}</div>} /> : resource.error && <EmptyPanel title="虚拟机列表加载失败" description="请使用页面顶部的刷新按钮重试。" />}
        </section>}
        {canAdopt && adopt && <VmAdoptionDialog api={api} node={node} onCancel={() => setAdopt(false)} onAccepted={onAccepted} />}
        {batchOpen && can('vm.power') && hasPermission(actor, 'vm.read') && <BatchPower api={api} node={node} nodeId={nodeId || batchSelection[0]?.nodeId || ''} targets={batchSelection} canManage={can('vm.power') && !resource.loading && !selectionError} validationError={selectionError || (resource.loading ? '正在刷新列表，请等待身份核对完成。' : '')} onClose={() => setBatchOpen(false)} onAccepted={reply => { setBatchOpen(false); setBatchSelection([]); onAccepted(reply); }} />}
        {canAdopt && upgrade && <VmAdoptionDialog api={api} node={node} initialCandidate={upgrade} onCancel={() => setUpgrade(undefined)} onAccepted={onAccepted} />}
        {can('vm.create') && hasPermission(actor, 'images.use') && create && <CreateVmDialog api={api} node={node} nodeId={nodeId} actor={actor} onCancel={() => setCreate(false)} onAccepted={reply => { setCreate(false); onAccepted(reply); }} />}
        {can('vm.delete') && remove && resource.data?.some(vm => vmIdentity(vm) === vmIdentity(remove)) && !resource.error && <DeleteVmDialog key={vmIdentity(remove)} api={api} node={node} vm={remove} onCancel={() => setRemove(undefined)} onAccepted={reply => { setRemove(undefined); onAccepted(reply); }} />}
    </div>;
}

function DirectVmAction({ api, node, actor, canManage, onAccepted }: { api: ApiClient; node: string; actor: AdminActor; canManage: boolean; onAccepted: (reply: AcceptedOperation) => void }) {
    const [name, setName] = useState(''); const [action, setAction] = useState<PowerAction>('start'); const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit(console: boolean) {
        if (sending.current || !canManage || !hasPermission(actor, console ? 'vm.console' : 'vm.power')) return;
        if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(name)) { setError('请输入有效技术名。'); return; }
        if (!console && !window.confirm(`确认对 ${node}/${name} 执行 ${powerLabels[action]}？技术名不是显示名。`)) return;
        sending.current = true; setBusy(true); setError('');
        try {
            if (console) { const reply = await api.console(node, name); window.open(consoleUrl(reply.url, location.origin), '_blank', 'noopener,noreferrer'); }
            else onAccepted(await api.power(node, name, action, intent.key({ node, name, action })));
        } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <section className="panel panel-body"><Field label="明确的 VM 技术名" htmlFor="direct-vm-name"><Input id="direct-vm-name" value={name} onChange={setName} disabled={busy} /></Field><div className="table-actions">{hasPermission(actor, 'vm.power') && <><Select aria-label="直接电源操作" value={action} optionList={Object.entries(powerLabels).map(([value, label]) => ({ value, label }))} onChange={value => setAction(value as PowerAction)} /><Button disabled={busy || !canManage} onClick={() => { void submit(false); }}>确认技术名并提交电源</Button></>}{hasPermission(actor, 'vm.console') && <Button disabled={busy || !canManage} onClick={() => { void submit(true); }}>打开指定技术名的 VNC</Button>}</div><ErrorNotice message={error} /></section>;
}

function generateMac() {
    const bytes = crypto.getRandomValues(new Uint8Array(6));
    // Keep 46 random bits and set the local/unicast bits in the first octet.
    bytes[0] = (bytes[0]! & 0xfc) | 0x02;
    return Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join(':');
}

function CreateVmDialog({ api, node, nodeId, actor, onCancel, onAccepted }: { api: ApiClient; node: string; nodeId: string; actor: AdminActor; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const canReadInventory = hasPermission(actor, 'inventory.read');
    const canReadImages = hasPermission(actor, 'images.read');
    const canReadPools = hasPermission(actor, 'ipam.read') && hasPermission(actor, 'ipam.allocate');
    const loadInventory = useCallback((signal: AbortSignal) => getNodeInventory(api, node, signal), [api, node]);
    const loadCatalog = useCallback(async (signal: AbortSignal) => {
        const versions = await getVersions(api, signal);
        const eligible = versions.filter(version => version.enabled && version.status === 'ready');
        const replicas = await Promise.all(eligible.map(version => getReplicas(api, version.versionId, signal)));
        return eligible.filter((_, index) => replicas[index]?.some(replica => replica.node.toLowerCase() === node.toLowerCase() && (!nodeId || replica.nodeId === nodeId) && replica.status === 'ready'));
    }, [api, node, nodeId]);
    const loadPools = useCallback((signal: AbortSignal) => getPools(api, node, '', signal), [api, node]);
    const inventory = useResource(loadInventory, 0, canReadInventory);
    const catalog = useResource(loadCatalog, 0, canReadImages);
    const pools = useResource(loadPools, 0, canReadPools);
    const [directImage, setDirectImage] = useState('');
    const [directBridge, setDirectBridge] = useState('');
    const safeImages = catalog.data || [];
    const bridges = inventory.data?.allowedBridges || [];
    const inventoryReady = Boolean(inventory.data?.storageDirectoryAvailable && inventory.data.firmwareAvailable) && !inventory.error && !inventory.loading;
    const catalogReady = Boolean(catalog.data) && !catalog.error && !catalog.loading;
    const maxCpu = Math.min(256, inventory.data?.maximumVirtualCpuCount || 256);
    const maxMemory = Math.min(1_048_576, inventory.data?.maximumMemoryMiB || 1_048_576);
    const [form, setForm] = useState(() => ({ name: '', memory: '2048', cpu: '2', baseImage: '', pool: '', bridge: '', mac: generateMac(), userName: 'cloud', sshKeys: '', dns: '', domain: '', start: false }));
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const active = useRef(false);
    const sending = useRef(false);
    const intent = useIntentKey();
    useEffect(() => { active.current = true; return () => { active.current = false; }; }, []);
    const field = (name: keyof typeof form, value: string | boolean) => {
        if (!sending.current) setForm(previous => ({ ...previous, [name]: value }));
    };
    const bridgeName = (canReadInventory ? form.bridge : directBridge).trim();
    const nodePoolBinding = (pool: NonNullable<typeof pools.data>['items'][number]) => pool.nodeBindings.some(binding => (nodeId ? binding.nodeId === nodeId : binding.nodeName.toLowerCase() === node.toLowerCase()) && binding.bridge === bridgeName);
    const selectedPool = canReadPools ? pools.data?.items.find(pool => pool.id === form.pool && pool.enabled) : undefined;
    const poolError = !form.pool ? '' : !canReadPools ? '地址池权限已变化，请重新选择网络分配方式。'
        : pools.loading ? '正在核对地址池，请等待加载完成。' : pools.error ? '地址池读取失败，请刷新地址池后重试，或明确选择 DHCP。'
        : !selectedPool ? '所选地址池已不可用，请重新选择网络分配方式。'
        : !nodePoolBinding(selectedPool) ? '所选地址池未关联当前节点和网桥，请重新选择地址池或 DHCP。'
        : selectedPool.availableAddresses < 1 ? '所选地址池没有可用地址，请重新选择地址池或 DHCP。' : '';
    const resourcesLoading = inventory.loading || catalog.loading || pools.loading;
    const refreshResources = () => {
        if (sending.current) return;
        if (canReadInventory) inventory.refresh();
        if (canReadImages) catalog.refresh();
        if (canReadPools) pools.refresh();
    };
    async function submit() {
        if (sending.current) return;
        setError('');
        try {
            if (!hasPermission(actor, 'vm.create') || !hasPermission(actor, 'images.use')) throw new Error('当前身份没有创建虚拟机或使用镜像的权限。');
            if (canReadInventory && !inventoryReady) throw new Error('节点资源清单尚不可用，请刷新确认后再创建。');
            if (canReadImages && !catalogReady) throw new Error('镜像清单尚不可用，请刷新镜像后再创建。');
            if (canReadImages && !safeImages.some(image => image.versionId === form.baseImage)) throw new Error('请选择当前节点 Ready 副本。');
            if (!canReadImages && !/^[a-f0-9]{32}$/.test(directImage.trim())) throw new Error('请填写获授权的不可变镜像版本 ID。');
            if (canReadInventory && !bridges.includes(bridgeName)) throw new Error('请选择当前节点获准使用的网桥。');
            if (!bridgeName) throw new Error('请填写明确获准网桥名称。');
            if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(form.name)) throw new Error('名称应为 1–63 个字母、数字、点、下划线或短横线，并以字母或数字开头。');
            if (!form.userName.trim()) throw new Error('请填写登录用户。');
            if (!/^[0-9a-f][26ae](:[0-9a-f]{2}){5}$/i.test(form.mac)) throw new Error('请输入本地单播 MAC 地址，例如 52:54:00:12:34:56，首字节的末位须为 2、6、a 或 e。');
            const sshAuthorizedKeys = form.sshKeys.split('\n').map(value => value.trim()).filter(Boolean);
            if (!sshAuthorizedKeys.length) throw new Error('请至少提供一个 SSH 公钥。');
            if (poolError) throw new Error(poolError);
            const request: CreateVmRequest = { name: form.name, memoryMiB: requireInteger(form.memory, '内存 MiB', 512, maxMemory), virtualCpuCount: requireInteger(form.cpu, 'vCPU', 1, maxCpu), imageVersionId: canReadImages ? form.baseImage : directImage.trim(), ...(selectedPool && form.pool ? { ipPoolId: selectedPool.id } : {}), bridgeName, macAddress: form.mac, start: form.start, cloudInit: { userName: form.userName.trim(), sshAuthorizedKeys, ipv4Address: form.pool ? '' : 'dhcp', ipv4Gateway: null, dnsServers: form.pool ? [] : lines(form.dns), searchDomain: form.pool ? '' : form.domain.trim() } };
            sending.current = true; setBusy(true);
            const reply = await api.createVm(node, request, intent.key({ node, request }));
            if (!active.current) return;
            intent.reset(); onAccepted(reply);
        } catch (reason) { if (active.current) setError(errorMessage(reason)); }
        finally { sending.current = false; if (active.current) setBusy(false); }
    }
    return <ActionDialog title="创建虚拟机" visible busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="创建虚拟机">
        <div className="vm-create">
            <div className="vm-create-intro"><div><span className="vm-create-eyebrow">部署到节点</span><strong><IconDesktop aria-hidden="true" />{node}</strong></div>{(canReadInventory || canReadImages || canReadPools) && <Button theme="borderless" aria-label="刷新创建资源" disabled={busy || resourcesLoading} onClick={refreshResources}>刷新资源</Button>}</div>
            <section className="vm-create-section" aria-labelledby="vm-create-basics"><div className="vm-create-section-heading"><span aria-hidden="true">01</span><div><h3 id="vm-create-basics">基本配置</h3><p>选择镜像并分配计算资源。</p></div></div>
                {canReadInventory && <div className="vm-create-source"><span>节点资源{inventory.loading ? ' · 读取中…' : inventoryReady ? ' · 已就绪' : ' · 待核对'}</span><Button theme="borderless" size="small" aria-label="刷新节点资源" disabled={busy || inventory.loading} onClick={inventory.refresh}>刷新</Button></div>}
                <ErrorNotice message={canReadInventory ? inventory.error : ''} />
                {canReadInventory && inventory.data && !inventory.loading && !inventory.error && !inventoryReady && <Banner type="warning" fullMode={false} closeIcon={null} description="节点虚拟机存储或固件尚不可用，请检查节点配置后刷新。" />}
                <div className="form-grid">
                    <Field label="虚拟机名称" htmlFor="vm-name" hint="技术名，创建后用于定位虚拟机。"><Input id="vm-name" value={form.name} disabled={busy} onChange={value => field('name', value)} placeholder="例如 web-01" autoComplete="off" /></Field>
                    {canReadImages ? <Field label="基础镜像" htmlFor="vm-image" hint="仅列出当前节点有 Ready 副本的授权版本。"><Select id="vm-image" aria-label="基础镜像" value={form.baseImage || undefined} disabled={busy || !catalogReady} placeholder={catalog.loading ? '正在读取镜像…' : '选择镜像版本'} filter optionList={safeImages.map(image => ({ label: image.name + ' · ' + image.versionId.slice(0, 8) + ' · ' + image.sha256.slice(0, 12), value: image.versionId }))} onChange={value => field('baseImage', String(value))} /></Field>
                        : <Field label="明确的不可变镜像版本 ID" htmlFor="vm-direct-image" hint="提供已获授权的 32 位版本 ID。"><Input id="vm-direct-image" value={directImage} onChange={value => { if (!sending.current) setDirectImage(value); }} disabled={busy} placeholder="不可变镜像版本 ID" /></Field>}
                </div>
                {canReadImages && <><div className="vm-create-source"><span>镜像版本{catalog.loading ? ' · 读取中…' : catalog.error ? ' · 读取失败' : ' · ' + safeImages.length + ' 个可选'}</span><Button theme="borderless" size="small" aria-label="刷新镜像" disabled={busy || catalog.loading} onClick={catalog.refresh}>刷新</Button></div><ErrorNotice message={catalog.error} />{catalogReady && !safeImages.length && <Banner type="warning" fullMode={false} closeIcon={null} description="当前节点没有可选择的 Ready 镜像副本，请完成镜像分发后刷新镜像。" />}</>}
                <div className="form-grid">
                    <Field label="vCPU（核）" htmlFor="vm-cpu"><InputNumber id="vm-cpu" min={1} max={maxCpu} precision={0} value={form.cpu} onChange={value => field('cpu', String(value ?? ''))} disabled={busy} /></Field>
                    <Field label="内存（MiB）" htmlFor="vm-memory"><InputNumber id="vm-memory" min={512} max={maxMemory} precision={0} step={512} value={form.memory} onChange={value => field('memory', String(value ?? ''))} disabled={busy} /></Field>
                </div>
            </section>
            <section className="vm-create-section" aria-labelledby="vm-create-network"><div className="vm-create-section-heading"><span aria-hidden="true">02</span><div><h3 id="vm-create-network">网络连接</h3><p>网桥决定可用地址池，地址由服务端分配。</p></div></div>
                <div className="form-grid">
                    {canReadInventory ? <Field label="网桥名称" htmlFor="vm-bridge" hint="节点获准用于创建虚拟机的网桥。"><Select id="vm-bridge" aria-label="网桥名称" value={form.bridge || undefined} disabled={busy || !inventoryReady} placeholder="选择获准网桥" optionList={bridges.map(bridge => ({ label: bridge, value: bridge }))} onChange={value => field('bridge', String(value))} /></Field>
                        : <Field label="明确获准的网桥名" htmlFor="vm-direct-bridge" hint="提供当前节点已获准使用的网桥。"><Input id="vm-direct-bridge" value={directBridge} onChange={value => { if (!sending.current) setDirectBridge(value); }} disabled={busy} placeholder="例如 br-vm" /></Field>}
                    <Field label="MAC 地址" htmlFor="vm-mac" hint="自动生成本地单播地址，可手动修改。"><div className="vm-mac-field"><Input id="vm-mac" value={form.mac} onChange={value => field('mac', value)} placeholder="52:54:00:12:34:56" disabled={busy} /><Button theme="borderless" size="small" disabled={busy} aria-label="重新生成 MAC 地址" onClick={() => field('mac', generateMac())}>重新生成</Button></div></Field>
                </div>
                {canReadInventory && inventoryReady && !bridges.length && <Banner type="warning" fullMode={false} closeIcon={null} description="当前节点没有获准使用的网桥，请配置节点后刷新资源。" />}
                <Field label="网络分配" htmlFor="vm-ip" hint="仅生成 Cloud-init，不保证客户机已经联网。"><Select id="vm-ip" aria-label="网络分配" value={form.pool} disabled={busy} optionList={[{ value: '', label: 'DHCP（非 IPAM 分配）' }, ...(canReadPools ? pools.data?.items || [] : []).filter(pool => pool.enabled || pool.id === form.pool).map(pool => ({ value: pool.id, label: pool.name + ' · ' + pool.cidr + ' · ' + (!pool.enabled ? '已停用' : !bridgeName ? '请先选择网桥' : !nodePoolBinding(pool) ? '未绑定当前网桥' : '可用 ' + pool.availableAddresses), disabled: !pool.enabled || !nodePoolBinding(pool) || pool.availableAddresses < 1 || pools.loading || Boolean(pools.error) })), ...(form.pool && !pools.data?.items.some(pool => pool.id === form.pool) ? [{ value: form.pool, label: '原地址池（请重新选择）', disabled: true }] : [])]} onChange={value => field('pool', String(value))} /></Field>
                {canReadPools && <><div className="vm-create-source"><span>地址池{pools.loading ? ' · 读取中…' : ' · 按节点和网桥匹配'}</span><Button theme="borderless" size="small" aria-label="刷新地址池" disabled={busy || pools.loading} onClick={pools.refresh}>刷新</Button></div><ErrorNotice message={pools.error} />{pools.data?.nextCursor && <p className="vm-create-hint">仅显示首批 50 个授权池，更多地址池请到 IP 台账确认。</p>}</>}
                {poolError && <Banner type="warning" fullMode={false} closeIcon={null} description={poolError} />}
                {!canReadPools && <p className="vm-create-hint">当前身份无法读取并分配地址池，使用 DHCP。</p>}
                {!form.pool && <div className="form-grid"><Field label="DNS（可选）" htmlFor="vm-dns"><Input id="vm-dns" value={form.dns} disabled={busy} onChange={value => field('dns', value)} placeholder="用逗号分隔" /></Field><Field label="搜索域（可选）" htmlFor="vm-domain"><Input id="vm-domain" value={form.domain} disabled={busy} onChange={value => field('domain', value)} placeholder="例如 internal.example" /></Field></div>}
            </section>
            <section className="vm-create-section" aria-labelledby="vm-create-access"><div className="vm-create-section-heading"><span aria-hidden="true">03</span><div><h3 id="vm-create-access">登录与初始化</h3><p>通过 Cloud-init 注入用户与 SSH 公钥。</p></div></div>
                <Field label="登录用户" htmlFor="vm-user"><Input id="vm-user" value={form.userName} disabled={busy} onChange={value => field('userName', value)} /></Field>
                <Field label="SSH 公钥" htmlFor="vm-ssh" hint="每行一个公钥；不要粘贴私钥。"><TextArea id="vm-ssh" rows={3} value={form.sshKeys} disabled={busy} onChange={value => field('sshKeys', value)} placeholder="ssh-ed25519 AAAA…" /></Field>
            </section>
            {(!canReadInventory || !canReadImages) && <Banner type="info" fullMode={false} closeIcon={null} description="缺少读取权限的资源需手动提供。服务端仍会校验镜像授权、副本和节点准入。" />}
            <div className="vm-create-launch"><Checkbox checked={form.start} disabled={busy} onChange={event => field('start', Boolean(event.target.checked))}>创建完成后立即启动</Checkbox><p>提交后生成异步操作，请以操作终态确认创建结果。</p></div>
        </div>
    </ActionDialog>;
}
const powerLabels: Record<PowerAction, string> = { start: '开机', shutdown: '正常关机', reboot: '重启', reset: '硬重启', pause: '暂停', resume: '恢复', 'force-off': '强制断电' };
function PowerButton({ api, node, vm, onAccepted }: { api: ApiClient; node: string; vm: Vm; onAccepted: (reply: AcceptedOperation) => void }) {
    const [open, setOpen] = useState(false);
    return <>
        <Button theme="borderless" size="small" aria-label="电源" icon={<IconPlay aria-hidden="true" />} onClick={() => setOpen(true)}>电源</Button>
        {open && <PowerDialog api={api} node={node} vm={vm} onCancel={() => setOpen(false)} onAccepted={reply => { setOpen(false); onAccepted(reply); }} />}
    </>;
}

function PowerDialog({ api, node, vm, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const [action, setAction] = useState<PowerAction>(vm.state === 'running' ? 'shutdown' : 'start');
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit() {
        if (sending.current) return;
        sending.current = true; setBusy(true); setError('');
        try { const reply = await api.power(node, vm.name, action, intent.key({ node, name: vm.name, action })); intent.reset(); onAccepted(reply); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={`电源操作 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={powerLabels[action]} danger={action === 'force-off' || action === 'reset'}>
        <p className="dialog-description">操作对象：<strong>{node} / {vm.name}</strong></p><Field label="选择电源操作" htmlFor="power-action"><Select id="power-action" style={{ width: '100%' }} value={action} disabled={busy} onSelect={value => setAction(value as PowerAction)} optionList={Object.entries(powerLabels).map(([value, label]) => ({ value, label }))} /></Field>
        <Banner type={action === 'force-off' || action === 'reset' ? 'danger' : 'info'} fullMode={false} closeIcon={null} description={action === 'force-off' ? '强制断电不会等待客户机完成写入，可能造成未保存数据丢失。确认后将立即提交操作。' : action === 'reset' ? '硬重启会立即复位虚拟机电源，可能造成未保存数据丢失。' : '提交后将生成异步操作记录，请以最终执行状态为准。'} />
    </ActionDialog>;
}
function DeleteVmDialog({ api, node, vm, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const [confirmation, setConfirmation] = useState(''); const [force, setForce] = useState(false); const [storage, setStorage] = useState(!vm.fullAdopted); const [useRecycleBin, setUseRecycleBin] = useState(true);
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit() {
        if (sending.current) return;
        if (confirmation !== vm.name) { setError('输入的名称不匹配，请输入完整虚拟机名称。'); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = useRecycleBin
                ? await api.recycleVm(node, vm.name, { expectedUuid: vm.uuid, force }, intent.key({ mode: 'recycle', node, name: vm.name, expectedUuid: vm.uuid, force }))
                : await api.deleteVm(node, vm.name, vm.uuid, force, storage, intent.key({ node, name: vm.name, expectedUuid: vm.uuid, force, storage }));
            intent.reset(); onAccepted(reply);
        }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={`${useRecycleBin ? '移入回收站' : '永久删除虚拟机'} · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={useRecycleBin ? '移入回收站' : '确认永久删除'} danger={!useRecycleBin}>
        {useRecycleBin
            ? <Banner type="warning" fullMode={false} closeIcon={null} description={`将 ${node} / ${vm.name} 移入回收站。保留期内原磁盘与 IP 绑定继续占用，可无冲突恢复；删除保护开启时禁止操作。`} />
            : vm.fullAdopted
                ? <Banner type="danger" fullMode={false} closeIcon={null} description="完全接管虚拟机：将删除域定义。勾选删除存储后，仅删除接管清单中的文件；共享/只读/基础镜像保留。仅删除精确记录的文件，不递归删除目录；默认不删除存储。" />
                : <Banner type="danger" fullMode={false} closeIcon={null} description={`将删除 ${node} / ${vm.name} 的域定义。勾选删除存储后，受管磁盘数据也会被永久移除。`} />}
        <div className="checkbox-stack">
            <Checkbox checked={useRecycleBin} disabled={busy} onChange={event => setUseRecycleBin(Boolean(event.target.checked))}>移入回收站（推荐，保留磁盘与 IP 绑定以便恢复）</Checkbox>
            {!useRecycleBin && <Checkbox checked={storage} disabled={busy} onChange={event => setStorage(Boolean(event.target.checked))}>{vm.fullAdopted ? '删除接管清单中精确记录的文件（永久删除）' : '同时删除受管存储（永久删除磁盘数据）'}</Checkbox>}
            <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>若正在运行，先强制断电</Checkbox>
        </div>
        <Field label={`输入 ${vm.name} 以确认`} htmlFor="delete-vm-confirm"><Input id="delete-vm-confirm" value={confirmation} onChange={setConfirmation} disabled={busy} autoComplete="off" /></Field>
    </ActionDialog>;
}
