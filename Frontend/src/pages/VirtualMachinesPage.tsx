import { useCallback, useMemo, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Table, Tag, TextArea, Toast } from '../semi';
import { IconArrowLeft, IconDesktop, IconPlus, IconSearch, IconPlay, IconDelete, IconSetting, IconExternalOpen } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { consoleUrl, errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import { getPools, getVersions, getReplicas } from '../management-api';
import type { AcceptedOperation, CreateVmRequest, PowerAction, Vm, VmAdoptionCandidate } from '../types';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading, VmBadge } from '../components';
import { useIntentKey, useResource } from '../hooks';
import { formatBytes, lines, requireInteger } from '../format';
import { getNodeInventory } from '../resource-api';
import VmDetails from './VmDetails';
import VmAdoptionDialog from './VmAdoptionDialog';
import './vm-workflow.css';

export default function VirtualMachinesPage({ api, node, nodeId, vmUuid, onSelect, onAccepted, canManage, canAdopt, actor }: { api: ApiClient; node: string; nodeId: string; vmUuid?: string; onSelect: (uuid?: string, nodeId?: string) => void; onAccepted: (accepted: AcceptedOperation) => void; canManage: boolean; canAdopt: boolean; actor: AdminActor }) {
    const can = (permission: string) => canManage && hasPermission(actor, permission);
    const load = useCallback((signal: AbortSignal) => api.vms(node, signal), [api, node]);
    const resource = useResource<Vm[]>(load, 15_000, hasPermission(actor, 'vm.read'));
    const [search, setSearch] = useState('');
    const [state, setState] = useState('all');
    const [create, setCreate] = useState(false);
    const [adopt, setAdopt] = useState(false);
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
        <PowerButton key={vm.name} api={api} node={node} vm={vm} onAccepted={onAccepted} />;
    const filtered = useMemo(() => {
        const query = search.trim().toLowerCase();
        return (resource.data || []).filter(vm => (state === 'all' || vm.state === state) &&
            [vm.name, vm.metadata?.displayName, vm.metadata?.notes, vm.primaryIp].some(value => value?.toLowerCase().includes(query)));
    }, [resource.data, state, search]);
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
                    onConsole={() => { void openConsole(selected); }} consoleBusy={Boolean(consoleBusy)} renderPower={renderPower} canManage={canManage} actor={actor} />
                : resource.loading ? <LoadingPanel /> : !resource.error && <ErrorNotice message="书签中的 UUID / 节点身份不匹配，或虚拟机已不存在。不会退回同名虚拟机，请返回列表重新选择。" />}
        </div>;
    }
    const columns: ColumnProps<Vm>[] = [
        { title: '虚拟机', dataIndex: 'name', width: 210, render: (_, vm) => <button className="resource-link" onClick={() => select(vm)}><span className="node-icon"><IconDesktop /></span><span>{vm.metadata?.displayName || vm.name}<small className="mono">{vm.name} · {vm.uuid.slice(0, 8)}</small></span></button> },
        { title: '状态', dataIndex: 'state', width: 130, render: (_, vm) => <VmBadge state={vm.state} /> },
        { title: '主 IP', dataIndex: 'primaryIp', width: 162, render: (_, vm) => <span className="mono">{vm.primaryIp || '—'}</span> },
        { title: 'vCPU', dataIndex: 'virtualCpuCount', width: 90, render: (_, vm) => <span className="tabular">{vm.virtualCpuCount} 核</span> },
        { title: '内存', dataIndex: 'memoryMiB', width: 130, render: (_, vm) => <span className="tabular">{formatBytes(vm.memoryMiB * 1024 * 1024)}</span> },
        { title: '配置', dataIndex: 'persistent', width: 160, render: (_, vm) => vm.fullAdopted ? <Tag color="green">完全接管</Tag> : vm.configOnly ? <Tag>仅配置接管</Tag> : <span className="muted">{vm.persistent ? '持久' : '临时'}</span> },
        { title: '操作', dataIndex: 'actions', width: canManage ? 390 : 110, render: (_, vm) => <div className="table-actions">
            <Button theme="borderless" size="small" icon={<IconSetting />} onClick={() => select(vm)}>{can('vm.configure') ? '配置' : '详情'}</Button>
            {canManage && <>
                {renderPower(vm)}
                {vm.configOnly && !vm.fullAdopted && canAdopt && <Button theme="borderless" size="small" onClick={() => setUpgrade({ ...vm, eligible: true, reason: '' })}>升级为完全接管</Button>}
                {(!vm.configOnly || vm.fullAdopted) && <>{can('vm.console') && <Button theme="borderless" size="small" icon={<IconExternalOpen />} disabled={vm.state !== 'running' || Boolean(consoleBusy)} loading={consoleBusy === vm.name} onClick={() => { void openConsole(vm); }}>VNC</Button>}
                    {can('vm.delete') && <Button theme="borderless" size="small" type="danger" icon={<IconDelete />} aria-label={`删除 ${vm.name}`} onClick={() => setRemove(vm)} />}</>}
            </>}
        </div> },
    ];
    return <div className="page-stack vm-list">
        <SectionHeading title="虚拟机" description={`管理 ${node} 上的受管虚拟机。`}><RefreshButton loading={resource.loading} onClick={resource.refresh} />{canAdopt && <Button onClick={() => setAdopt(true)}>接管现有虚拟机</Button>}{can('vm.create') && hasPermission(actor, 'images.use') && <Button theme="solid" icon={<IconPlus />} onClick={() => setCreate(true)}>创建虚拟机</Button>}</SectionHeading>
        {!hasPermission(actor, 'vm.read') && <Banner type="info" fullMode={false} closeIcon={null} description="当前身份没有 vm.read，不会读取虚拟机列表或配置。可对明确的技术名提交独立获授权动作，服务端仍校验当前资源身份和策略。" />}
        {!hasPermission(actor, 'vm.read') && <DirectVmAction api={api} node={node} actor={actor} canManage={canManage} onAccepted={onAccepted} />}
        <ErrorNotice message={resource.error} />
        {consoleNotice}
        {hasPermission(actor, 'vm.read') && <section className="panel"><div className="toolbar"><Input prefix={<IconSearch />} placeholder="搜索名称、备注或主 IP" aria-label="搜索虚拟机" value={search} onChange={setSearch} showClear style={{ width: 280 }} /><Select aria-label="虚拟机状态筛选" value={state} onChange={value => setState(String(value))} optionList={[{ label: '全部状态', value: 'all' }, { label: '运行中', value: 'running' }, { label: '已关机', value: 'shutoff' }, { label: '已暂停', value: 'paused' }, { label: '已崩溃', value: 'crashed' }]} style={{ width: 150 }} /><span className="toolbar-count">共 {resource.data ? filtered.length : '—'} 台</span></div>
            {resource.loading && !resource.data ? <LoadingPanel /> : <Table<Vm> rowKey="uuid" columns={columns} dataSource={filtered} pagination={{ pageSize: 10 }} scroll={{ x: canManage ? 1272 : 992 }} empty={<EmptyPanel title={search || state !== 'all' ? '没有匹配的虚拟机' : '暂无受管虚拟机'} description={search || state !== 'all' ? '尝试调整搜索词或状态筛选。' : '创建虚拟机后即可在这里管理资源和电源状态。'} />} />}
        </section>}
        {canAdopt && adopt && <VmAdoptionDialog api={api} node={node} onCancel={() => setAdopt(false)} onAccepted={onAccepted} />}
        {canAdopt && upgrade && <VmAdoptionDialog api={api} node={node} initialCandidate={upgrade} onCancel={() => setUpgrade(undefined)} onAccepted={onAccepted} />}
        {can('vm.create') && create && <CreateVmDialog api={api} node={node} actor={actor} onCancel={() => setCreate(false)} onAccepted={reply => { setCreate(false); onAccepted(reply); }} />}
        {can('vm.delete') && remove && resource.data?.some(vm => vm.uuid === remove.uuid && vm.nodeId === remove.nodeId && vm.name === remove.name) && !resource.error && <DeleteVmDialog api={api} node={node} vm={remove} onCancel={() => setRemove(undefined)} onAccepted={onAccepted} />}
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

function CreateVmDialog({ api, node, actor, onCancel, onAccepted }: { api: ApiClient; node: string; actor: AdminActor; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const loadInventory = useCallback((signal: AbortSignal) => getNodeInventory(api, node, signal), [api, node]);
    const loadCatalog = useCallback(async (signal: AbortSignal) => {
        const versions = await getVersions(api, signal);
        const eligible = versions.filter(version => version.enabled && version.status === 'ready');
        const replicas = await Promise.all(eligible.map(version => getReplicas(api, version.versionId, signal)));
        return eligible.filter((_, index) => replicas[index]?.some(replica => replica.node.toLowerCase() === node.toLowerCase() && replica.status === 'ready'));
    }, [api, node]);
    const loadPools = useCallback((signal: AbortSignal) => getPools(api, node, '', signal), [api, node]);
    const inventory = useResource(loadInventory, 0, hasPermission(actor, 'inventory.read'));
    const catalog = useResource(loadCatalog, 0, hasPermission(actor, 'images.read'));
    const pools = useResource(loadPools, 0, hasPermission(actor, 'ipam.read') && hasPermission(actor, 'ipam.allocate'));
    const [directImage, setDirectImage] = useState(''); const [directBridge, setDirectBridge] = useState('');
    const safeImages = catalog.data || [];
    const bridges = inventory.data?.allowedBridges || [];
    const inventoryReady = Boolean(inventory.data?.storageDirectoryAvailable && inventory.data.firmwareAvailable) && !inventory.error && !inventory.loading;
    const maxCpu = Math.min(256, inventory.data?.maximumVirtualCpuCount || 256);
    const maxMemory = Math.min(1_048_576, inventory.data?.maximumMemoryMiB || 1_048_576);
    const [form, setForm] = useState(() => ({ name: '', memory: '2048', cpu: '2', baseImage: '', pool: '', bridge: '', mac: generateMac(), userName: 'cloud', sshKeys: '', ipv4: 'dhcp', gateway: '', dns: '', domain: '', start: false }));
    const [busy, setBusy] = useState(false); const [error, setError] = useState('');
    const sending = useRef(false); const intent = useIntentKey();
    const field = (name: keyof typeof form, value: string | boolean) => setForm(previous => ({ ...previous, [name]: value }));
    async function submit() {
        if (sending.current) return;
        setError('');
        try {
            const canReadInventory = hasPermission(actor, 'inventory.read');
            const canReadImages = hasPermission(actor, 'images.read');
            if (canReadInventory && !inventoryReady) throw new Error('节点资源清单尚不可用，请刷新确认后再创建。');
            if (canReadImages && !safeImages.some(image => image.versionId === form.baseImage)) throw new Error('请选择当前节点 Ready 副本。');
            if (!canReadImages && !/^[a-f0-9]{32}$/.test(directImage)) throw new Error('请填写获授权的不可变镜像版本 ID。');
            if (canReadInventory && !bridges.includes(form.bridge)) throw new Error('请选择当前节点获准使用的网桥。');
            if (!canReadInventory && !directBridge.trim()) throw new Error('请填写明确获准网桥名称。');
            if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(form.name)) throw new Error('名称应为 1–63 个字母、数字、点、下划线或短横线，并以字母或数字开头。');
            if (!form.userName.trim()) throw new Error('请填写登录用户。');
            if (!/^[0-9a-f][26ae](:[0-9a-f]{2}){5}$/i.test(form.mac)) throw new Error('请输入本地单播 MAC 地址，例如 52:54:00:12:34:56，首字节的末位须为 2、6、a 或 e。');
            const sshAuthorizedKeys = form.sshKeys.split('\n').map(value => value.trim()).filter(Boolean);
            if (!sshAuthorizedKeys.length) throw new Error('请至少提供一个 SSH 公钥。');
            const pool = form.pool ? pools.data?.items.find(item => item.id === form.pool && item.enabled) : undefined;
            if (form.pool && (!pool || !hasPermission(actor, 'ipam.allocate'))) throw new Error('所选地址池不可分配。');
            if (pool && !pool.nodeBindings.some(binding => binding.bridge === form.bridge)) throw new Error('所选池未关联此网桥。');
            const request: CreateVmRequest = { name: form.name, memoryMiB: requireInteger(form.memory, '内存 MiB', 512, maxMemory), virtualCpuCount: requireInteger(form.cpu, 'vCPU', 1, maxCpu), imageVersionId: canReadImages ? form.baseImage : directImage, ...(pool ? { ipPoolId: pool.id } : {}), bridgeName: canReadInventory ? form.bridge.trim() : directBridge.trim(), macAddress: form.mac, start: form.start, cloudInit: { userName: form.userName.trim(), sshAuthorizedKeys, ipv4Address: pool ? '' : 'dhcp', ipv4Gateway: null, dnsServers: pool ? [] : lines(form.dns), searchDomain: pool ? '' : form.domain.trim() } };
            sending.current = true; setBusy(true);
            const reply = await api.createVm(node, request, intent.key({ node, request }));
            intent.reset(); onAccepted(reply);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog title="创建虚拟机" visible busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="创建虚拟机">
        <p className="dialog-description">在 {node} 创建受管虚拟机。选择节点实际返回的有效镜像和获准网桥。</p>
        <div className="detail-heading"><h3>节点资源</h3><RefreshButton loading={inventory.loading} onClick={inventory.refresh} /></div><ErrorNotice message={inventory.error} /><ErrorNotice message={catalog.error} />
        {inventory.loading && !inventory.data && <p className="muted" role="status">正在读取节点镜像与网桥…</p>}
        {inventory.data && !inventoryReady && <Banner type="warning" fullMode={false} closeIcon={null} description="节点镜像目录、虚拟机存储或固件尚不可用，请检查节点配置。" />}
        {inventory.data?.imagesTruncated && <Banner type="warning" fullMode={false} closeIcon={null} description="节点镜像清单不完整，仅能选择已列出的有效文件。" />}
        {inventoryReady && (!safeImages.length || !bridges.length) && <Banner type="warning" fullMode={false} closeIcon={null} description={!safeImages.length ? '当前节点没有可选择的有效镜像。' : '当前节点没有获准使用的网桥。'} />}
        <div className="form-grid">
            <Field label="虚拟机名称" htmlFor="vm-name"><Input id="vm-name" value={form.name} onChange={value => field('name', value)} placeholder="例如 web-01" /></Field>
            <Field label="基础镜像" htmlFor="vm-image" hint="仅显示当前授权范围内、在所选节点存在 Ready 副本的不可变版本。"><Select id="vm-image" value={form.baseImage || undefined} disabled={busy || !inventoryReady} placeholder="选择节点镜像" optionList={safeImages.map(image => ({ label: `${image.name} · ${image.sha256.slice(0, 12)}`, value: image.versionId }))} onSelect={value => field('baseImage', String(value))} /></Field>
            <Field label="vCPU（核）" htmlFor="vm-cpu"><InputNumber id="vm-cpu" min={1} max={maxCpu} precision={0} value={form.cpu} onChange={value => field('cpu', String(value))} disabled={busy} /></Field>
            <Field label="内存（MiB）" htmlFor="vm-memory"><InputNumber id="vm-memory" min={512} max={maxMemory} precision={0} step={512} value={form.memory} onChange={value => field('memory', String(value))} disabled={busy} /></Field>
            <Field label="网桥名称" htmlFor="vm-bridge" hint="仅可选择节点获准用于创建虚拟机的网桥。"><Select id="vm-bridge" value={form.bridge || undefined} disabled={busy || !inventoryReady} placeholder="选择获准网桥" optionList={bridges.map(bridge => ({ label: bridge, value: bridge }))} onSelect={value => field('bridge', String(value))} /></Field>
            <Field label="MAC 地址" htmlFor="vm-mac" hint="自动生成本地单播地址，可手动修改。">
                <div className="vm-mac-field">
                    <Input id="vm-mac" value={form.mac} onChange={value => field('mac', value)} placeholder="52:54:00:12:34:56" disabled={busy} />
                    <Button theme="borderless" disabled={busy} aria-label="重新生成 MAC 地址" onClick={() => field('mac', generateMac())}>重新生成</Button>
                </div>
            </Field>
        </div><h3 className="form-section-title">Cloud-init 初始化</h3><div className="form-grid">
            <Field label="登录用户" htmlFor="vm-user"><Input id="vm-user" value={form.userName} onChange={value => field('userName', value)} /></Field>
            <Field label="网络分配" htmlFor="vm-ip" hint="地址池由服务端原子分配，不能指定池内任意 IP。仅生成 Cloud-init，不保证客户机已经联网。"><Select id="vm-ip" value={form.pool} optionList={[{ value: '', label: 'DHCP（非 IPAM 分配）' }, ...(pools.data?.items || []).filter(pool => pool.enabled).map(pool => ({ value: pool.id, label: `${pool.name} · ${pool.cidr} · 可用 ${pool.availableAddresses}` }))]} onChange={value => field('pool', String(value))} /></Field>
            {!form.pool && <Field label="DNS（可选）" htmlFor="vm-dns"><Input id="vm-dns" value={form.dns} onChange={value => field('dns', value)} placeholder="用逗号分隔" /></Field>}
        </div><Field label="SSH 公钥" htmlFor="vm-ssh" hint="每行一个公钥；不要粘贴私钥。"><TextArea id="vm-ssh" rows={3} value={form.sshKeys} onChange={value => field('sshKeys', value)} placeholder="ssh-ed25519 AAAA…" /></Field>
        <ErrorNotice message={pools.error} />{pools.data?.nextCursor && <p className="muted">此选择器仅显示首批 50 个授权池，请到 IP 台账确认目标池。</p>}
        {!hasPermission(actor, 'images.read') && <Field label="明确的不可变镜像版本 ID" htmlFor="vm-direct-image"><Input id="vm-direct-image" value={directImage} onChange={setDirectImage} disabled={busy} /></Field>}
        {!hasPermission(actor, 'inventory.read') && <Field label="明确获准的网桥名" htmlFor="vm-direct-bridge"><Input id="vm-direct-bridge" value={directBridge} onChange={setDirectBridge} disabled={busy} /></Field>}
        {(!hasPermission(actor, 'inventory.read') || !hasPermission(actor, 'images.read')) && <Banner type="warning" fullMode={false} closeIcon={null} description="没有读取权限时不查询对应资源；请准确提供版本 ID / 网桥。服务端独立校验授权、节点副本与当前准入，写权限不自动补充读取。" />}
        {!form.pool && <Field label="搜索域（可选）" htmlFor="vm-domain"><Input id="vm-domain" value={form.domain} onChange={value => field('domain', value)} /></Field>}
        <Checkbox checked={form.start} onChange={event => field('start', Boolean(event.target.checked))}>创建完成后立即启动</Checkbox>
    </ActionDialog>;
}
const powerLabels: Record<PowerAction, string> = { start: '开机', shutdown: '正常关机', reboot: '重启', 'force-off': '强制断电' };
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
    return <ActionDialog visible title={`电源操作 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={powerLabels[action]} danger={action === 'force-off'}>
        <p className="dialog-description">操作对象：<strong>{node} / {vm.name}</strong></p><Field label="选择电源操作" htmlFor="power-action"><Select id="power-action" style={{ width: '100%' }} value={action} disabled={busy} onSelect={value => setAction(value as PowerAction)} optionList={Object.entries(powerLabels).map(([value, label]) => ({ value, label }))} /></Field>
        <Banner type={action === 'force-off' ? 'danger' : 'info'} fullMode={false} closeIcon={null} description={action === 'force-off' ? '强制断电不会等待客户机完成写入，可能造成未保存数据丢失。确认后将立即提交操作。' : '提交后将生成异步操作记录，请以最终执行状态为准。'} />
    </ActionDialog>;
}
function DeleteVmDialog({ api, node, vm, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const [confirmation, setConfirmation] = useState(''); const [force, setForce] = useState(false); const [storage, setStorage] = useState(!vm.fullAdopted);
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit() {
        if (sending.current) return;
        if (confirmation !== vm.name) { setError('输入的名称不匹配，请输入完整虚拟机名称。'); return; }
        sending.current = true; setBusy(true); setError('');
        try { const reply = await api.deleteVm(node, vm.name, vm.uuid, force, storage, intent.key({ node, name: vm.name, expectedUuid: vm.uuid, force, storage })); intent.reset(); onAccepted(reply); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={`删除虚拟机 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="确认删除" danger>
        {vm.fullAdopted
            ? <Banner type="danger" fullMode={false} closeIcon={null} description="完全接管虚拟机：将删除域定义。勾选删除存储后，仅删除接管清单中的文件；共享/只读/基础镜像保留。仅删除精确记录的文件，不递归删除目录；默认不删除存储。" />
            : <Banner type="danger" fullMode={false} closeIcon={null} description={`将删除 ${node} / ${vm.name} 的域定义。勾选删除存储后，受管磁盘数据也会被永久移除。`} />}
        <div className="checkbox-stack"><Checkbox checked={storage} disabled={busy} onChange={event => setStorage(Boolean(event.target.checked))}>{vm.fullAdopted ? '删除接管清单中精确记录的文件（永久删除）' : '同时删除受管存储（永久删除磁盘数据）'}</Checkbox><Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>若正在运行，先强制断电</Checkbox></div>
        <Field label={`输入 ${vm.name} 以确认`} htmlFor="delete-vm-confirm"><Input id="delete-vm-confirm" value={confirmation} onChange={setConfirmation} disabled={busy} autoComplete="off" /></Field>
    </ActionDialog>;
}
