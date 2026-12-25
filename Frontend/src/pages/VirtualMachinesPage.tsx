import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Table, Tag, TextArea, Toast } from '../semi';
import { IconArrowLeft, IconDesktop, IconPlus, IconSearch, IconPlay, IconDelete, IconSetting, IconExternalOpen } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { consoleUrl, errorMessage, hasPermission } from '../api';
import { useI18n, type MessageKey } from '../i18n';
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

const powerActions: PowerAction[] = ['start', 'shutdown', 'reboot', 'reset', 'pause', 'resume', 'force-off'];

function vmIdentity(vm: Vm) {
    return JSON.stringify([vm.nodeId, vm.uuid, vm.name]);
}

export default function VirtualMachinesPage(props: VirtualMachinesPageProps) {
    return <VirtualMachines key={JSON.stringify([props.node, props.nodeId, props.actor.id])} {...props} />;
}

function VirtualMachines({ api, node, nodeId, vmUuid, onSelect, onAccepted, canManage, canAdopt, actor }: VirtualMachinesPageProps) {
    const { t } = useI18n();
    const can = (permission: string) => canManage && hasPermission(actor, permission);
    const load = useCallback(async (signal: AbortSignal) => {
        const vms = await api.vms(node, signal);
        if (vms.some(vm => !vm.nodeId || !vm.uuid || !vm.name || nodeId && vm.nodeId !== nodeId) || new Set(vms.map(vm => vm.nodeId)).size > 1) throw new Error(t('vmList.nodeMismatch'));
        return vms;
    }, [api, node, nodeId, t]);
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
        if (location.protocol !== 'https:') { Toast.error(t('vmList.httpsRequired')); return; }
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
        <Banner type="info" fullMode={false} onClose={() => setConsoleLink(undefined)} description={<a href={consoleLink.url} target="_blank" rel="noopener noreferrer" onClick={() => setConsoleLink(undefined)}>{t('vmList.consoleFallback')}</a>} />;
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
    const selectionError = resource.error ? t('vmList.selectionReadFail') : invalidSelection.length ? t('vmList.selectionInvalid', { count: invalidSelection.length }) : '';
    if (showRecycleBin && !vmUuid) {
        return <RecycleBinPanel api={api} node={node} actor={actor} canManage={canManage} onBack={() => { setShowRecycleBin(false); resource.refresh(); }} onAccepted={onAccepted} />;
    }
    if (vmUuid) {
        return <div className="page-stack vm-details">
            <div className="detail-heading">
                <Button theme="borderless" aria-label={t('vmList.backToList')} icon={<IconArrowLeft aria-hidden="true" />} onClick={() => { onSelect(undefined); resource.refresh(); }}>{t('vmList.backToList')}</Button>
                {(!selected || resource.error) && <RefreshButton loading={resource.loading} onClick={resource.refresh} />}
            </div>
            {consoleNotice}
            <ErrorNotice message={resource.error} />
            {!hasPermission(actor, 'vm.read') ? <ErrorNotice message={t('vmList.noReadDetail')} />
                : selected ? <VmDetails key={`${selected.nodeId}:${selected.uuid}:${selected.name}`} api={api} node={node} vm={selected} listError={resource.error}
                    onConsole={() => { void openConsole(selected); }} consoleBusy={Boolean(consoleBusy)} renderPower={renderPower} canManage={canManage} actor={actor} onAccepted={onAccepted} />
                : resource.loading ? <LoadingPanel /> : !resource.error && <ErrorNotice message={t('vmList.bookmarkMismatch')} />}
        </div>;
    }
    const columns: ColumnProps<Vm>[] = [
        ...(can('vm.power') ? [{ title: t('vmList.colSelect'), key: 'selection', width: 64, render: (_: unknown, vm: Vm) => {
            const checked = batchSelection.some(item => vmIdentity(item) === vmIdentity(vm));
            return <Checkbox aria-label={t('vmList.selectVmAria', { name: vm.name })} checked={checked} disabled={Boolean(resource.error) || resource.loading || batchOpen || !checked && batchSelection.length >= 50} onChange={event => setBatchSelection(previous => event.target.checked ? [...previous.filter(item => item.uuid !== vm.uuid || item.nodeId !== vm.nodeId), vm] : previous.filter(item => vmIdentity(item) !== vmIdentity(vm)))} />;
        } }] : []),
        { title: t('vmList.colVm'), dataIndex: 'name', width: 240, render: (_, vm) => <CopyValue value={vm.uuid} label={t('vmList.uuidLabel')} display={<button className="resource-link" onClick={() => select(vm)}><span className="node-icon"><IconDesktop /></span><span>{vm.metadata?.displayName || vm.name}<small className="mono">{vm.name} · {vm.uuid.slice(0, 8)}</small></span></button>} /> },
        { title: t('vmList.colState'), dataIndex: 'state', width: 130, render: (_, vm) => <VmBadge state={vm.state} /> },
        { title: t('vmList.colIp'), dataIndex: 'primaryIp', width: 184, render: (_, vm) => <span className="mono"><CopyValue value={vm.primaryIp || ''} label={t('vmList.ipLabel')} display={vm.primaryIp || '—'} /></span> },
        { title: t('vmList.colVcpu'), dataIndex: 'virtualCpuCount', width: 90, render: (_, vm) => <span className="tabular">{t('vmList.coreValue', { count: vm.virtualCpuCount })}</span> },
        { title: t('vmList.colMemory'), dataIndex: 'memoryMiB', width: 130, render: (_, vm) => <span className="tabular">{formatBytes(vm.memoryMiB * 1024 * 1024)}</span> },
        { title: t('vmList.colConfig'), dataIndex: 'persistent', width: 160, render: (_, vm) => vm.fullAdopted ? <Tag color="green">{t('vmList.fullAdopted')}</Tag> : vm.configOnly ? <Tag>{t('vmList.configOnly')}</Tag> : <span className="muted">{t(vm.persistent ? 'vmList.persistent' : 'vmList.transient')}</span> },
        { title: t('vmList.colActions'), dataIndex: 'actions', width: canManage ? 310 : 110, render: (_, vm) => <div className="table-actions copy-value-actions">
            <Button theme="borderless" size="small" icon={<IconSetting />} onClick={() => select(vm)}>{t(can('vm.configure') ? 'vmList.configure' : 'vmList.details')}</Button>
            {canManage && <>
                {renderPower(vm)}
                {vm.configOnly && !vm.fullAdopted && canAdopt && <Button theme="borderless" size="small" disabled={Boolean(resource.error)} onClick={() => setUpgrade({ ...vm, eligible: true, reason: '' })}>{t('vmList.upgradeAdoption')}</Button>}
                {(!vm.configOnly || vm.fullAdopted) && <>{can('vm.console') && <Button theme="borderless" size="small" icon={<IconExternalOpen />} disabled={Boolean(resource.error) || vm.state !== 'running' || Boolean(consoleBusy)} loading={consoleBusy === vm.name} onClick={() => { void openConsole(vm); }}>VNC</Button>}
                    {can('vm.delete') && <Button theme="borderless" size="small" type="danger" icon={<IconDelete />} disabled={Boolean(resource.error)} aria-label={t('vmList.deleteAria', { name: vm.name })} onClick={() => setRemove(vm)} />}</>}
            </>}
        </div> },
    ];
    return <div className="page-stack vm-list">
        <SectionHeading title={t('vmList.title')} description={t('vmList.description', { node })}><RefreshButton loading={resource.loading} onClick={resource.refresh} />{hasPermission(actor, 'vm.read') && <Button onClick={() => setShowRecycleBin(true)}>{t('vmList.recycleBin')}</Button>}{canAdopt && <Button onClick={() => setAdopt(true)}>{t('vmList.adopt')}</Button>}{can('vm.create') && hasPermission(actor, 'images.use') && <Button theme="solid" icon={<IconPlus />} onClick={() => setCreate(true)}>{t('vmList.create')}</Button>}</SectionHeading>
        {!hasPermission(actor, 'vm.read') && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmList.noVmReadBanner')} />}
        {!hasPermission(actor, 'vm.read') && <DirectVmAction api={api} node={node} actor={actor} canManage={canManage} onAccepted={onAccepted} />}
        <ErrorNotice message={resource.error} />
        {consoleNotice}
        {can('vm.power') && hasPermission(actor, 'vm.read') && <div className="panel maintenance-selection vm-batch-selection"><div role="status"><strong>{t('vmList.batchSelected', { count: batchSelection.length })}</strong><small>{t('vmList.batchKeepNote')}{hiddenSelectionCount > 0 ? t('vmList.batchHidden', { count: hiddenSelectionCount }) : ''}{invalidSelection.length > 0 ? t('vmList.batchInvalid', { count: invalidSelection.length }) : ''}</small></div><div className="table-actions"><Button theme="solid" disabled={!batchSelection.length || batchSelection.length > 50 || Boolean(selectionError) || resource.loading || batchOpen} onClick={() => setBatchOpen(true)}>{t('vmList.batchPowerBtn')}</Button><Button disabled={!batchSelection.length || batchOpen} onClick={() => setBatchSelection([])}>{t('vmList.batchClear')}</Button></div></div>}
        {can('vm.power') && invalidSelection.length > 0 && <Banner type="warning" fullMode={false} closeIcon={null} description={<span>{selectionError}<Button disabled={batchOpen} onClick={() => setBatchSelection(previous => previous.filter(vm => currentIdentities.has(vmIdentity(vm))))}>{t('vmList.removeInvalid')}</Button></span>} />}
        {hasPermission(actor, 'vm.read') && <section className="panel vm-list-panel">
            <div className="vm-list-summary" aria-label={t('vmList.summaryAria')}><span>{t('vmList.summaryManaged')} <strong>{resource.data?.length ?? '—'}</strong></span><span><i className="vm-running-dot" />{t('vmList.summaryRunning')} <strong>{resource.data?.filter(vm => vm.state === 'running').length ?? '—'}</strong></span><span>{t('vmList.summaryShutoff')} <strong>{resource.data?.filter(vm => vm.state === 'shutoff').length ?? '—'}</strong></span></div>
            <div className="toolbar vm-list-toolbar"><Input className="vm-list-search" prefix={<IconSearch />} placeholder={t('vmList.searchPlaceholder')} aria-label={t('vmList.searchAria')} value={search} onChange={value => { setSearch(value); setPage(1); }} showClear /><span id="vm-state-label" className="vm-visually-hidden">{t('vmList.stateFilterAria')}</span><Select id="vm-state-filter" className="vm-list-state" aria-labelledby="vm-state-label" value={state} onChange={value => { setState(String(value)); setPage(1); }} optionList={[{ label: t('vmList.allStates'), value: 'all' }, ...(['running', 'shutoff', 'paused', 'crashed', 'blocked', 'shutdown', 'powerManagementSuspended', 'unspecified'] as const).map(value => ({ label: t(`vm.state.${value}`), value }))]} /><span className="toolbar-count" role="status">{resource.data ? t('vmList.countUnit', { filtered: filtered.length, total: resource.data.length }) : t(resource.loading ? 'vmList.loadingShort' : 'vmList.loadFailedShort')}</span></div>
            {resource.loading && !resource.data ? <LoadingPanel /> : resource.data ? <Table<Vm> rowKey={vm => vm ? vmIdentity(vm) : ''} columns={columns} dataSource={filtered.slice((Math.min(page, pageCount) - 1) * 10, Math.min(page, pageCount) * 10)} pagination={pagination} scroll={{ x: canManage ? 1244 : 1044 }} empty={<div className="vm-filter-empty"><EmptyPanel title={t(search.trim() || state !== 'all' ? 'vmList.emptyMatchTitle' : 'vmList.emptyTitle')} description={search.trim() || state !== 'all' ? t('vmList.emptyMatchDesc', { count: resource.data.length }) : t('vmList.emptyDesc')} />{(search.trim() || state !== 'all') && <Button onClick={() => { setSearch(''); setState('all'); setPage(1); }}>{t('vmList.clearFilters')}</Button>}</div>} /> : resource.error && <EmptyPanel title={t('vmList.listLoadFailed')} description={t('vmList.listLoadFailedDesc')} />}
        </section>}
        {canAdopt && adopt && <VmAdoptionDialog api={api} node={node} onCancel={() => setAdopt(false)} onAccepted={onAccepted} />}
        {batchOpen && can('vm.power') && hasPermission(actor, 'vm.read') && <BatchPower api={api} node={node} nodeId={nodeId || batchSelection[0]?.nodeId || ''} targets={batchSelection} canManage={can('vm.power') && !resource.loading && !selectionError} validationError={selectionError || (resource.loading ? t('vmList.refreshingForBatch') : '')} onClose={() => setBatchOpen(false)} onAccepted={reply => { setBatchOpen(false); setBatchSelection([]); onAccepted(reply); }} />}
        {canAdopt && upgrade && <VmAdoptionDialog api={api} node={node} initialCandidate={upgrade} onCancel={() => setUpgrade(undefined)} onAccepted={onAccepted} />}
        {can('vm.create') && hasPermission(actor, 'images.use') && create && <CreateVmDialog api={api} node={node} nodeId={nodeId} actor={actor} onCancel={() => setCreate(false)} onAccepted={reply => { setCreate(false); onAccepted(reply); }} />}
        {can('vm.delete') && remove && resource.data?.some(vm => vmIdentity(vm) === vmIdentity(remove)) && !resource.error && <DeleteVmDialog key={vmIdentity(remove)} api={api} node={node} vm={remove} onCancel={() => setRemove(undefined)} onAccepted={reply => { setRemove(undefined); onAccepted(reply); }} />}
    </div>;
}

function DirectVmAction({ api, node, actor, canManage, onAccepted }: { api: ApiClient; node: string; actor: AdminActor; canManage: boolean; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const powerLabel = (value: PowerAction) => t(`vmPower.${value}` as MessageKey);
    const [name, setName] = useState(''); const [action, setAction] = useState<PowerAction>('start'); const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit(console: boolean) {
        if (sending.current || !canManage || !hasPermission(actor, console ? 'vm.console' : 'vm.power')) return;
        if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(name)) { setError(t('vmList.directInvalidName')); return; }
        if (!console && !window.confirm(t('vmList.directConfirm', { node, name, action: powerLabel(action) }))) return;
        sending.current = true; setBusy(true); setError('');
        try {
            if (console) { const reply = await api.console(node, name); window.open(consoleUrl(reply.url, location.origin), '_blank', 'noopener,noreferrer'); }
            else onAccepted(await api.power(node, name, action, intent.key({ node, name, action })));
        } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <section className="panel panel-body"><Field label={t('vmList.directNameLabel')} htmlFor="direct-vm-name"><Input id="direct-vm-name" value={name} onChange={setName} disabled={busy} /></Field><div className="table-actions">{hasPermission(actor, 'vm.power') && <><Select aria-label={t('vmList.directPowerAria')} value={action} optionList={powerActions.map(value => ({ value, label: powerLabel(value) }))} onChange={value => setAction(value as PowerAction)} /><Button disabled={busy || !canManage} onClick={() => { void submit(false); }}>{t('vmList.directPowerSubmit')}</Button></>}{hasPermission(actor, 'vm.console') && <Button disabled={busy || !canManage} onClick={() => { void submit(true); }}>{t('vmList.directConsoleSubmit')}</Button>}</div><ErrorNotice message={error} /></section>;
}

function generateMac() {
    const bytes = crypto.getRandomValues(new Uint8Array(6));
    // Keep 46 random bits and set the local/unicast bits in the first octet.
    bytes[0] = (bytes[0]! & 0xfc) | 0x02;
    return Array.from(bytes, byte => byte.toString(16).padStart(2, '0')).join(':');
}

function CreateVmDialog({ api, node, nodeId, actor, onCancel, onAccepted }: { api: ApiClient; node: string; nodeId: string; actor: AdminActor; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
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
    const poolError = !form.pool ? '' : !canReadPools ? t('vmCreate.poolPermChanged')
        : pools.loading ? t('vmCreate.poolLoading') : pools.error ? t('vmCreate.poolError')
        : !selectedPool ? t('vmCreate.poolMissing')
        : !nodePoolBinding(selectedPool) ? t('vmCreate.poolUnbound')
        : selectedPool.availableAddresses < 1 ? t('vmCreate.poolEmpty') : '';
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
            if (!hasPermission(actor, 'vm.create') || !hasPermission(actor, 'images.use')) throw new Error(t('vmCreate.noPermission'));
            if (canReadInventory && !inventoryReady) throw new Error(t('vmCreate.inventoryUnavailable'));
            if (canReadImages && !catalogReady) throw new Error(t('vmCreate.catalogUnavailable'));
            if (canReadImages && !safeImages.some(image => image.versionId === form.baseImage)) throw new Error(t('vmCreate.selectImage'));
            if (!canReadImages && !/^[a-f0-9]{32}$/.test(directImage.trim())) throw new Error(t('vmCreate.directImageInvalid'));
            if (canReadInventory && !bridges.includes(bridgeName)) throw new Error(t('vmCreate.selectBridge'));
            if (!bridgeName) throw new Error(t('vmCreate.bridgeRequired'));
            if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(form.name)) throw new Error(t('vmCreate.nameInvalid'));
            if (!form.userName.trim()) throw new Error(t('vmCreate.userRequired'));
            if (!/^[0-9a-f][26ae](:[0-9a-f]{2}){5}$/i.test(form.mac)) throw new Error(t('vmCreate.macInvalid'));
            const sshAuthorizedKeys = form.sshKeys.split('\n').map(value => value.trim()).filter(Boolean);
            if (!sshAuthorizedKeys.length) throw new Error(t('vmCreate.sshRequired'));
            if (poolError) throw new Error(poolError);
            const request: CreateVmRequest = { name: form.name, memoryMiB: requireInteger(form.memory, t('vmCreate.fieldMemory'), 512, maxMemory), virtualCpuCount: requireInteger(form.cpu, 'vCPU', 1, maxCpu), imageVersionId: canReadImages ? form.baseImage : directImage.trim(), ...(selectedPool && form.pool ? { ipPoolId: selectedPool.id } : {}), bridgeName, macAddress: form.mac, start: form.start, cloudInit: { userName: form.userName.trim(), sshAuthorizedKeys, ipv4Address: form.pool ? '' : 'dhcp', ipv4Gateway: null, dnsServers: form.pool ? [] : lines(form.dns), searchDomain: form.pool ? '' : form.domain.trim() } };
            sending.current = true; setBusy(true);
            const reply = await api.createVm(node, request, intent.key({ node, request }));
            if (!active.current) return;
            intent.reset(); onAccepted(reply);
        } catch (reason) { if (active.current) setError(errorMessage(reason)); }
        finally { sending.current = false; if (active.current) setBusy(false); }
    }
    return <ActionDialog title={t('vmList.create')} visible busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmList.create')}>
        <div className="vm-create">
            <div className="vm-create-intro"><div><span className="vm-create-eyebrow">{t('vmCreate.deployTo')}</span><strong><IconDesktop aria-hidden="true" />{node}</strong></div>{(canReadInventory || canReadImages || canReadPools) && <Button theme="borderless" aria-label={t('vmCreate.refreshResourcesAria')} disabled={busy || resourcesLoading} onClick={refreshResources}>{t('vmCreate.refreshResources')}</Button>}</div>
            <section className="vm-create-section" aria-labelledby="vm-create-basics"><div className="vm-create-section-heading"><span aria-hidden="true">01</span><div><h3 id="vm-create-basics">{t('vmCreate.sec1Title')}</h3><p>{t('vmCreate.sec1Desc')}</p></div></div>
                {canReadInventory && <div className="vm-create-source"><span>{t('vmCreate.nodeResources')}{t(inventory.loading ? 'vmCreate.reading' : inventoryReady ? 'vmCreate.ready' : 'vmCreate.pending')}</span><Button theme="borderless" size="small" aria-label={t('vmCreate.refreshInventoryAria')} disabled={busy || inventory.loading} onClick={inventory.refresh}>{t('common.refresh')}</Button></div>}
                <ErrorNotice message={canReadInventory ? inventory.error : ''} />
                {canReadInventory && inventory.data && !inventory.loading && !inventory.error && !inventoryReady && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmCreate.inventoryWarn')} />}
                <div className="form-grid">
                    <Field label={t('vmCreate.fieldName')} htmlFor="vm-name" hint={t('vmCreate.fieldNameHint')}><Input id="vm-name" value={form.name} disabled={busy} onChange={value => field('name', value)} placeholder={t('vmCreate.fieldNamePlaceholder')} autoComplete="off" /></Field>
                    {canReadImages ? <Field label={t('vmCreate.fieldImage')} htmlFor="vm-image" hint={t('vmCreate.fieldImageHint')}><Select id="vm-image" aria-label={t('vmCreate.fieldImage')} value={form.baseImage || undefined} disabled={busy || !catalogReady} placeholder={t(catalog.loading ? 'vmCreate.imageLoading' : 'vmCreate.imagePlaceholder')} filter optionList={safeImages.map(image => ({ label: image.name + ' · ' + image.versionId.slice(0, 8) + ' · ' + image.sha256.slice(0, 12), value: image.versionId }))} onChange={value => field('baseImage', String(value))} /></Field>
                        : <Field label={t('vmCreate.fieldDirectImage')} htmlFor="vm-direct-image" hint={t('vmCreate.fieldDirectImageHint')}><Input id="vm-direct-image" value={directImage} onChange={value => { if (!sending.current) setDirectImage(value); }} disabled={busy} placeholder={t('vmCreate.fieldDirectImagePlaceholder')} /></Field>}
                </div>
                {canReadImages && <><div className="vm-create-source"><span>{t('vmCreate.imageVersions')}{catalog.loading ? t('vmCreate.reading') : catalog.error ? t('vmCreate.imageFail') : t('vmCreate.imageCount', { count: safeImages.length })}</span><Button theme="borderless" size="small" aria-label={t('vmCreate.refreshImagesAria')} disabled={busy || catalog.loading} onClick={catalog.refresh}>{t('common.refresh')}</Button></div><ErrorNotice message={catalog.error} />{catalogReady && !safeImages.length && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmCreate.noReadyImages')} />}</>}
                <div className="form-grid">
                    <Field label={t('vmCreate.fieldCpu')} htmlFor="vm-cpu"><InputNumber id="vm-cpu" min={1} max={maxCpu} precision={0} value={form.cpu} onChange={value => field('cpu', String(value ?? ''))} disabled={busy} /></Field>
                    <Field label={t('vmCreate.fieldMemory')} htmlFor="vm-memory"><InputNumber id="vm-memory" min={512} max={maxMemory} precision={0} step={512} value={form.memory} onChange={value => field('memory', String(value ?? ''))} disabled={busy} /></Field>
                </div>
            </section>
            <section className="vm-create-section" aria-labelledby="vm-create-network"><div className="vm-create-section-heading"><span aria-hidden="true">02</span><div><h3 id="vm-create-network">{t('vmCreate.sec2Title')}</h3><p>{t('vmCreate.sec2Desc')}</p></div></div>
                <div className="form-grid">
                    {canReadInventory ? <Field label={t('vmCreate.fieldBridge')} htmlFor="vm-bridge" hint={t('vmCreate.fieldBridgeHint')}><Select id="vm-bridge" aria-label={t('vmCreate.fieldBridge')} value={form.bridge || undefined} disabled={busy || !inventoryReady} placeholder={t('vmCreate.bridgePlaceholder')} optionList={bridges.map(bridge => ({ label: bridge, value: bridge }))} onChange={value => field('bridge', String(value))} /></Field>
                        : <Field label={t('vmCreate.fieldDirectBridge')} htmlFor="vm-direct-bridge" hint={t('vmCreate.fieldDirectBridgeHint')}><Input id="vm-direct-bridge" value={directBridge} onChange={value => { if (!sending.current) setDirectBridge(value); }} disabled={busy} placeholder={t('vmCreate.fieldDirectBridgePlaceholder')} /></Field>}
                    <Field label={t('vmCreate.fieldMac')} htmlFor="vm-mac" hint={t('vmCreate.fieldMacHint')}><div className="vm-mac-field"><Input id="vm-mac" value={form.mac} onChange={value => field('mac', value)} placeholder="52:54:00:12:34:56" disabled={busy} /><Button theme="borderless" size="small" disabled={busy} aria-label={t('vmCreate.regenMacAria')} onClick={() => field('mac', generateMac())}>{t('vmCreate.regenMac')}</Button></div></Field>
                </div>
                {canReadInventory && inventoryReady && !bridges.length && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmCreate.noBridgesWarn')} />}
                <Field label={t('vmCreate.fieldIp')} htmlFor="vm-ip" hint={t('vmCreate.fieldIpHint')}><Select id="vm-ip" aria-label={t('vmCreate.fieldIp')} value={form.pool} disabled={busy} optionList={[{ value: '', label: t('vmCreate.dhcpOption') }, ...(canReadPools ? pools.data?.items || [] : []).filter(pool => pool.enabled || pool.id === form.pool).map(pool => ({ value: pool.id, label: pool.name + ' · ' + pool.cidr + ' · ' + (!pool.enabled ? t('vmCreate.poolDisabled') : !bridgeName ? t('vmCreate.poolPickBridge') : !nodePoolBinding(pool) ? t('vmCreate.poolMismatch') : t('vmCreate.poolAvail', { count: pool.availableAddresses })), disabled: !pool.enabled || !nodePoolBinding(pool) || pool.availableAddresses < 1 || pools.loading || Boolean(pools.error) })), ...(form.pool && !pools.data?.items.some(pool => pool.id === form.pool) ? [{ value: form.pool, label: t('vmCreate.poolReselect'), disabled: true }] : [])]} onChange={value => field('pool', String(value))} /></Field>
                {canReadPools && <><div className="vm-create-source"><span>{t('vmCreate.poolsLabel')}{t(pools.loading ? 'vmCreate.reading' : 'vmCreate.poolsMatch')}</span><Button theme="borderless" size="small" aria-label={t('vmCreate.refreshPoolsAria')} disabled={busy || pools.loading} onClick={pools.refresh}>{t('common.refresh')}</Button></div><ErrorNotice message={pools.error} />{pools.data?.nextCursor && <p className="vm-create-hint">{t('vmCreate.poolsLimitHint')}</p>}</>}
                {poolError && <Banner type="warning" fullMode={false} closeIcon={null} description={poolError} />}
                {!canReadPools && <p className="vm-create-hint">{t('vmCreate.noPoolPermHint')}</p>}
                {!form.pool && <div className="form-grid"><Field label={t('vmCreate.fieldDns')} htmlFor="vm-dns"><Input id="vm-dns" value={form.dns} disabled={busy} onChange={value => field('dns', value)} placeholder={t('vmCreate.fieldDnsPlaceholder')} /></Field><Field label={t('vmCreate.fieldDomain')} htmlFor="vm-domain"><Input id="vm-domain" value={form.domain} disabled={busy} onChange={value => field('domain', value)} placeholder={t('vmCreate.fieldDomainPlaceholder')} /></Field></div>}
            </section>
            <section className="vm-create-section" aria-labelledby="vm-create-access"><div className="vm-create-section-heading"><span aria-hidden="true">03</span><div><h3 id="vm-create-access">{t('vmCreate.sec3Title')}</h3><p>{t('vmCreate.sec3Desc')}</p></div></div>
                <Field label={t('vmCreate.fieldUser')} htmlFor="vm-user"><Input id="vm-user" value={form.userName} disabled={busy} onChange={value => field('userName', value)} /></Field>
                <Field label={t('vmCreate.fieldSsh')} htmlFor="vm-ssh" hint={t('vmCreate.fieldSshHint')}><TextArea id="vm-ssh" rows={3} value={form.sshKeys} disabled={busy} onChange={value => field('sshKeys', value)} placeholder="ssh-ed25519 AAAA…" /></Field>
            </section>
            {(!canReadInventory || !canReadImages) && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmCreate.manualResourcesHint')} />}
            <div className="vm-create-launch"><Checkbox checked={form.start} disabled={busy} onChange={event => field('start', Boolean(event.target.checked))}>{t('vmCreate.startAfter')}</Checkbox><p>{t('vmCreate.launchNote')}</p></div>
        </div>
    </ActionDialog>;
}
function PowerButton({ api, node, vm, onAccepted }: { api: ApiClient; node: string; vm: Vm; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [open, setOpen] = useState(false);
    return <>
        <Button theme="borderless" size="small" aria-label={t('vmPower.button')} icon={<IconPlay aria-hidden="true" />} onClick={() => setOpen(true)}>{t('vmPower.button')}</Button>
        {open && <PowerDialog api={api} node={node} vm={vm} onCancel={() => setOpen(false)} onAccepted={reply => { setOpen(false); onAccepted(reply); }} />}
    </>;
}

function PowerDialog({ api, node, vm, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const powerLabel = (value: PowerAction) => t(`vmPower.${value}` as MessageKey);
    const [action, setAction] = useState<PowerAction>(vm.state === 'running' ? 'shutdown' : 'start');
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit() {
        if (sending.current) return;
        sending.current = true; setBusy(true); setError('');
        try { const reply = await api.power(node, vm.name, action, intent.key({ node, name: vm.name, action })); intent.reset(); onAccepted(reply); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={t('vmPower.dialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={powerLabel(action)} danger={action === 'force-off' || action === 'reset'}>
        <p className="dialog-description">{t('vmPower.targetPrefix')}<strong>{node} / {vm.name}</strong></p><Field label={t('vmPower.selectLabel')} htmlFor="power-action"><Select id="power-action" style={{ width: '100%' }} value={action} disabled={busy} onSelect={value => setAction(value as PowerAction)} optionList={powerActions.map(value => ({ value, label: powerLabel(value) }))} /></Field>
        <Banner type={action === 'force-off' || action === 'reset' ? 'danger' : 'info'} fullMode={false} closeIcon={null} description={t(action === 'force-off' ? 'vmPower.warnForceOff' : action === 'reset' ? 'vmPower.warnReset' : 'vmPower.warnNormal')} />
    </ActionDialog>;
}
function DeleteVmDialog({ api, node, vm, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [confirmation, setConfirmation] = useState(''); const [force, setForce] = useState(false); const [storage, setStorage] = useState(!vm.fullAdopted); const [useRecycleBin, setUseRecycleBin] = useState(true);
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false); const intent = useIntentKey();
    async function submit() {
        if (sending.current) return;
        if (confirmation !== vm.name) { setError(t('vmDel.nameMismatch')); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = useRecycleBin
                ? await api.recycleVm(node, vm.name, { expectedUuid: vm.uuid, force }, intent.key({ mode: 'recycle', node, name: vm.name, expectedUuid: vm.uuid, force }))
                : await api.deleteVm(node, vm.name, vm.uuid, force, storage, intent.key({ node, name: vm.name, expectedUuid: vm.uuid, force, storage }));
            intent.reset(); onAccepted(reply);
        }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={`${t(useRecycleBin ? 'vmDel.titleRecycle' : 'vmDel.titlePermanent')} · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t(useRecycleBin ? 'vmDel.submitRecycle' : 'vmDel.submitPermanent')} danger={!useRecycleBin}>
        {useRecycleBin
            ? <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmDel.bannerRecycle', { node, name: vm.name })} />
            : vm.fullAdopted
                ? <Banner type="danger" fullMode={false} closeIcon={null} description={t('vmDel.bannerAdopted')} />
                : <Banner type="danger" fullMode={false} closeIcon={null} description={t('vmDel.bannerNative', { node, name: vm.name })} />}
        <div className="checkbox-stack">
            <Checkbox checked={useRecycleBin} disabled={busy} onChange={event => setUseRecycleBin(Boolean(event.target.checked))}>{t('vmDel.checkRecycle')}</Checkbox>
            {!useRecycleBin && <Checkbox checked={storage} disabled={busy} onChange={event => setStorage(Boolean(event.target.checked))}>{t(vm.fullAdopted ? 'vmDel.checkStorageAdopted' : 'vmDel.checkStorageNative')}</Checkbox>}
            <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>{t('vmDel.checkForce')}</Checkbox>
        </div>
        <Field label={t('vmDel.confirmLabel', { name: vm.name })} htmlFor="delete-vm-confirm"><Input id="delete-vm-confirm" value={confirmation} onChange={setConfirmation} disabled={busy} autoComplete="off" /></Field>
    </ActionDialog>;
}
