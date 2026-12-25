import { useCallback, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, TabPane, Tabs, TextArea } from '../semi';
import { IconDesktop, IconExternalOpen, IconSetting } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import { OperationHistory } from './OperationsPage';
import type { ConfigUpdate, UpdateConfigRequest, Vm, VmConfig } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton, ResourceMeter, VmBadge } from '../components';
import { CopyValue } from '../CopyValue';
import { formatBytes, requireInteger } from '../format';
import { useResource } from '../hooks';
import VmNetwork from './VmNetwork';
import VmHistory from './VmHistory';
import VmPolicy from './VmPolicy';
import VmLimits from './VmLimits';
import VmLifecycleActions from './VmLifecycleActions';
import VmProtectionPanel from './VmProtectionPanel';
import VmStoragePanel from './VmStoragePanel';
import VmAdvancedPanel from './VmAdvancedPanel';
import './vm-console-layout.css';

interface VmDetailsProps {
    api: ApiClient; node: string; vm: Vm; listError: string; onConsole: () => void; consoleBusy: boolean;
    renderPower: (vm: Vm) => ReactNode; canManage: boolean; actor: AdminActor; onAccepted?: (accepted: import('../types').AcceptedOperation) => void;
}
type VmMutation = <T>(permission: string, action: () => Promise<T>) => Promise<T>;

function matchesVm(actual: Vm, expected: Pick<Vm, 'name' | 'uuid' | 'nodeId'>) {
    return Boolean(expected.uuid && expected.nodeId) && actual.uuid === expected.uuid && actual.nodeId === expected.nodeId && actual.name === expected.name;
}
const identityMessage = '虚拟机或节点身份已替换。请返回列表重新选择，已禁止变更。';

export default function VmDetails(props: VmDetailsProps) {
    return <VmDetailsContent key={JSON.stringify([props.node, props.vm.nodeId, props.vm.uuid, props.vm.name, props.actor.id])} {...props} />;
}

function VmDetailsContent({ api, node, vm, listError, onConsole, consoleBusy, renderPower, canManage, actor, onAccepted }: VmDetailsProps) {
    const [identityChanged, setIdentityChanged] = useState(false);
    const [configVersion, setConfigVersion] = useState(0);
    const configVersionRef = useRef(0);
    const identity = useMemo(() => ({ name: vm.name, uuid: vm.uuid, nodeId: vm.nodeId }), [vm.name, vm.uuid, vm.nodeId]);
    const loadConfig = useCallback(async (signal: AbortSignal) => {
        const version = configVersionRef.current;
        const config = await api.config(node, identity.name, signal);
        if (config.name !== identity.name) throw new Error('配置与当前虚拟机名称不匹配，请刷新。');
        // The configuration endpoint has no UUID field; bind its response to a fresh identity read.
        const actual = await api.vm(node, identity.name, signal);
        if (!matchesVm(actual, identity)) {
            if (!signal.aborted) setIdentityChanged(true);
            throw new Error(identityMessage);
        }
        return { config, version };
    }, [api, node, identity]);
    const loadVm = useCallback(async (signal: AbortSignal) => {
        const result = await api.vm(node, identity.name, signal);
        if (!matchesVm(result, identity)) {
            if (!signal.aborted) setIdentityChanged(true);
            throw new Error(identityMessage);
        }
        return result;
    }, [api, node, identity]);
    const { data: detailData, error: detailError, loading, refresh: refreshVm } = useResource(loadVm, 15_000);
    const identityValid = Boolean(detailData && matchesVm(detailData, vm)) && !identityChanged && !detailError && !listError;
    const { data: configData, error: configError, loading: configLoading, refresh: refreshConfigData } = useResource(loadConfig, 0, identityValid);
    const configReady = configData?.version === configVersion && !configLoading && !configError;
    const canConfigure = canManage && identityValid && !configError && hasPermission(actor, 'vm.configure');
    const canResize = canManage && identityValid && !configError && hasPermission(actor, 'vm.resize');
    const canEditMetadata = identityValid && hasPermission(actor, 'vm.metadata.write');
    const [mutationBusy, setMutationBusy] = useState(false);
    const mutationLock = useRef(false);
    const actionScope = useRef<{ permissions: Set<string> } | undefined>(undefined);
    useLayoutEffect(() => {
        const scope = { permissions: new Set([
            ...(canConfigure && configReady ? ['vm.configure'] : []),
            ...(canResize && configReady ? ['vm.resize'] : []),
            ...(canEditMetadata ? ['vm.metadata.write'] : []),
        ]) };
        actionScope.current = scope;
        return () => { actionScope.current = undefined; };
    }, [api, canConfigure, canResize, canEditMetadata, configReady]);
    const mutate: VmMutation = async (permission, action) => {
        const scope = actionScope.current;
        const isCurrent = () => scope !== undefined && scope === actionScope.current && scope.permissions.has(permission);
        if (mutationLock.current || !isCurrent()) throw new Error('当前无法提交，请等待刷新或操作完成后重新核对。');
        mutationLock.current = true;
        setMutationBusy(true);
        try {
            const actual = await api.vm(node, vm.name);
            if (!isCurrent()) throw new Error('页面身份或权限已变化，请重新核对。');
            if (!matchesVm(actual, vm)) { setIdentityChanged(true); throw new Error(identityMessage); }
            const reply = await action();
            if (!isCurrent()) throw new Error('页面身份或权限已变化，未将旧请求结果应用到当前页面。请重新读取实际结果。');
            return reply;
        } finally {
            mutationLock.current = false;
            if (actionScope.current) setMutationBusy(false);
        }
    };
    const [historyId, setHistoryId] = useState<string>();
    const current = detailData || vm;
    const [configOverride, setConfigOverride] = useState<{ version: number; update: ConfigUpdate }>();
    const visibleConfig = configData && (configOverride?.version === configVersion
        ? { ...configData.config, ...configOverride.update } : configData.config);
    const fullAdopted = Boolean(vm.fullAdopted || current.fullAdopted || visibleConfig?.fullAdopted);
    const configOnly = !fullAdopted && Boolean(vm.configOnly || current.configOnly || visibleConfig?.configOnly);
    const refreshConfig = useCallback(() => {
        if (mutationLock.current) return;
        setConfigOverride(undefined);
        configVersionRef.current += 1;
        setConfigVersion(configVersionRef.current);
        refreshConfigData();
        refreshVm();
    }, [refreshConfigData, refreshVm]);
    const canReadHistory = hasPermission(actor, 'operation.read');
    const canConsole = canManage && identityValid && hasPermission(actor, 'vm.console') && !configOnly;
    // IPAM enriches the identity-bound list, not the individual host detail response.
    const primaryIp = identityValid ? vm.primaryIp || '' : '';
    const [tab, setTab] = useState('overview');
    const activeTab = !identityValid || tab === 'operations' && !canReadHistory ? 'overview' : tab;
    return <>
        <section className="panel vm-summary" aria-label="虚拟机摘要">
            <div className="section-heading vm-resource-heading">
                <div className="vm-resource-name">
                    <span className="vm-resource-icon" aria-hidden="true"><IconDesktop /></span>
                    <div className="vm-title"><h1>{current.metadata?.displayName || vm.name} <span className="muted">/ 虚拟机详情</span></h1><VmBadge state={current.state} /></div>
                </div>
                <div className="heading-actions vm-resource-actions">
                    {identityValid && <div className="vm-power-actions">{renderPower(current)}</div>}
                    {canConsole && <Button theme="solid" icon={<IconExternalOpen />} aria-label="打开 VNC 控制台" disabled={current.state !== 'running' || consoleBusy} loading={consoleBusy} onClick={onConsole}>打开 VNC 控制台</Button>}
                    <RefreshButton loading={loading || configLoading || mutationBusy} onClick={refreshConfig} />
                </div>
            </div>
            <div className="vm-identity muted">
                <span><span className="vm-identity-label">节点</span> <CopyValue value={node} label="节点名称" /></span>
                <span><span className="vm-identity-label">技术名</span> <span className="mono"><CopyValue value={vm.name} label="虚拟机技术名" /></span></span>
                <span className="vm-uuid"><span className="vm-identity-label">UUID</span> <span className="mono"><CopyValue value={vm.uuid} label="虚拟机 UUID" /></span></span>
            </div>
            <dl className="vm-summary-metrics">
                <div><dt>主 IP</dt><dd className="mono"><CopyValue value={primaryIp} label="主 IP" display={primaryIp || '—'} /></dd></div>
                <div><dt>vCPU</dt><dd>{identityValid ? `${current.virtualCpuCount} 核` : '—'}</dd></div>
                <div><dt>配置内存</dt><dd>{formatBytes(identityValid ? current.memoryMiB * 1024 * 1024 : null)}</dd></div>
                <div><dt>管理方式</dt><dd>{fullAdopted ? '完全接管' : configOnly ? '仅配置接管' : '原生受管'}</dd></div>
            </dl>
        </section>
        <ErrorNotice message={identityChanged ? identityMessage : detailError} />
        {configOnly && <Banner type="info" fullMode={false} closeIcon={null} description="仅配置接管：可管理 CPU、内存与电源，不取得存储管理权限；不允许删除、磁盘扩容或 VNC。" />}
        {fullAdopted && <Banner type="success" fullMode={false} closeIcon={null} description="完全接管：可管理 CPU、内存、电源、VNC 及接管清单内的存储。共享、只读和基础镜像仍受保护。" />}
        <Tabs className="vm-detail-tabs" type="line" size="medium" activeKey={activeTab} onChange={setTab} lazyRender keepDOM tabPaneMotion={false}>
            <TabPane tab="概览与配置" itemKey="overview">
                <div className="vm-columns vm-overview-layout">
                    <section className="panel vm-runtime-panel">
                        <div className="panel-heading"><h2><span className="panel-title-icon"><IconDesktop aria-hidden="true" /></span>运行概况</h2></div>
                        <div className="panel-body page-stack">
                            <div className="vm-runtime-metrics">
                                <ResourceMeter label="CPU 使用率" ratio={identityValid ? detailData?.metrics?.cpuUsageRatio : null} />
                                <div className="plain-metric"><span>客户机内存用量</span><strong>{formatBytes(identityValid ? detailData?.metrics?.memoryUsedBytes : null)}</strong></div>
                            </div>
                            <MetadataEditor api={api} node={node} vm={current} canEdit={canEditMetadata} blocked={mutationBusy || loading} mutate={mutate} onSaved={refreshVm} />
                            {canConsole && <p className="muted">noVNC 票据只能使用一次，重新连接需重新打开控制台。</p>}
                        </div>
                    </section>
                    <section className="panel vm-configuration-panel" aria-labelledby="持久与运行配置">
                        <div className="panel-heading">
                            <h2 id="持久与运行配置" tabIndex={-1}><span className="panel-title-icon"><IconSetting aria-hidden="true" /></span>持久与运行配置</h2>
                            {identityValid && <RefreshButton loading={configLoading || !configError && configData?.version !== configVersion || mutationBusy} onClick={refreshConfig} />}
                        </div>
                        <div className="panel-body page-stack">
                            <ErrorNotice message={configError} />
                            {!identityValid ? (loading ? <LoadingPanel /> : <p className="muted">暂时无法确认虚拟机身份。</p>)
                                : visibleConfig ? <ConfigEditor api={api} node={node} config={fullAdopted ? { ...visibleConfig, fullAdopted: true } : visibleConfig}
                                    configOnly={configOnly} version={configVersion} refresh={refreshConfig} canManage={canConfigure} canResize={canResize} blocked={mutationBusy || !configReady} mutate={mutate}
                                    onApplied={reply => { setConfigOverride({ version: configVersion, update: reply }); refreshVm(); }} />
                                : configLoading ? <LoadingPanel /> : <p className="muted">配置暂不可用，请重试。</p>}
                        </div>
                    </section>
                </div>
            </TabPane>
            <TabPane tab="网络对照" itemKey="network" disabled={!identityValid}>
                {identityValid && <VmNetwork api={api} node={node} name={vm.name} uuid={vm.uuid} />}
            </TabPane>
            <TabPane tab="历史监控" itemKey="history" disabled={!identityValid}>
                {identityValid && <VmHistory api={api} node={node} name={vm.name} uuid={vm.uuid} />}
            </TabPane>
            <TabPane tab="运维策略与限速" itemKey="maintenance" disabled={!identityValid}>
                {identityValid && <div className="page-stack vm-maintenance-layout">
                    <VmPolicy api={api} node={node} vm={current} canEdit={canConfigure} />
                    <VmLimits api={api} node={node} vm={current} canEdit={canConfigure} configOnly={configOnly} />
                </div>}
            </TabPane>
            <TabPane tab="生命周期" itemKey="lifecycle" disabled={!identityValid}>
                {identityValid && <VmLifecycleActions api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab="快照与备份" itemKey="protection" disabled={!identityValid}>
                {identityValid && <VmProtectionPanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab="磁盘与光驱" itemKey="storage" disabled={!identityValid}>
                {identityValid && <VmStoragePanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab="迁移与安全" itemKey="advanced" disabled={!identityValid}>
                {identityValid && <VmAdvancedPanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            {canReadHistory && <TabPane tab="关联操作" itemKey="operations" disabled={!identityValid}>
                {identityValid && <section className="panel vm-operations" aria-labelledby="关联操作">
                    <div className="panel-body page-stack">
                        <h2 id="关联操作" tabIndex={-1}>关联操作</h2>
                        <p className="muted">按当前节点与技术名精确关联，可能包含同名旧虚拟机，不含所有同步变更。</p>
                        <OperationHistory api={api} node={node} filters={{ target: `${node}/${vm.name}` }} onSelect={setHistoryId} compact />
                        {historyId && <a href={`#/operations/${encodeURIComponent(historyId)}?node=${encodeURIComponent(node)}`}>打开选中操作详情</a>}
                    </div>
                </section>}
            </TabPane>}
        </Tabs>
    </>;
}

function MetadataEditor({ api, node, vm, canEdit, blocked, mutate, onSaved }: { api: ApiClient; node: string; vm: Vm; canEdit: boolean; blocked: boolean; mutate: VmMutation; onSaved: () => void }) {
    const [draft, setDraft] = useState<{ displayName: string; notes: string; base: Vm }>();
    const [saved, setSaved] = useState<Vm['metadata']>();
    const metadata = saved && saved.revision > (vm.metadata?.revision ?? 0) ? saved : vm.metadata;
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const [conflict, setConflict] = useState(false);
    const [reloading, setReloading] = useState(false);
    const sending = useRef(false);
    const staleDraft = Boolean(draft && (draft.base.metadata?.revision ?? 0) !== (metadata?.revision ?? 0));
    async function save() {
        if (!draft || !canEdit || blocked || reloading || sending.current || conflict || staleDraft) return;
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = await mutate('vm.metadata.write', () => api.updateMetadata(node, draft.base, draft.displayName, draft.notes));
            setSaved(reply); setDraft(undefined); onSaved();
        }
        catch (reason) { setError(errorMessage(reason)); if (reason instanceof ApiError && reason.httpStatus === 409) setConflict(true); }
        finally { sending.current = false; setBusy(false); }
    }
    async function reload() {
        if (sending.current || blocked || !canEdit) return;
        sending.current = true; setReloading(true); setError('');
        try {
            const actual = await mutate('vm.metadata.write', () => api.vm(node, vm.name));
            if (!matchesVm(actual, vm)) { onSaved(); throw new Error(identityMessage); }
            // Keep the draft until a replacement base has actually arrived.
            setSaved(actual.metadata); setDraft(undefined); setConflict(false); onSaved();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setReloading(false); }
    }
    const disabled = busy || blocked || reloading || !canEdit;
    return <section className="detail-section vm-metadata-editor"><h3>展示信息</h3><p className="muted">显示名与备注只存于管理目录，不修改宿主技术名与配置。</p><ErrorNotice message={error} />
        {draft ? <div className="page-stack">
            <Field label="显示名称" htmlFor="vm-display-name"><Input id="vm-display-name" value={draft.displayName} maxLength={100} disabled={disabled} onChange={displayName => setDraft(current => current ? { ...current, displayName } : current)} /></Field>
            <Field label="备注" htmlFor="vm-notes"><TextArea id="vm-notes" value={draft.notes} maxLength={1000} rows={3} disabled={disabled} onChange={notes => setDraft(current => current ? { ...current, notes } : current)} /></Field>
            {(conflict || staleDraft) && <Banner type="warning" fullMode={false} closeIcon={null} description="版本冲突，草稿已保留。请先复制需要的内容，再明确丢弃草稿并重新读取最新版本。自动刷新不会覆盖草稿。" />}
            <div className="table-actions"><Button theme="solid" loading={busy} disabled={disabled || conflict || staleDraft} onClick={() => { void save(); }}>保存展示信息</Button><Button loading={reloading} disabled={disabled} onClick={() => { void reload(); }}>丢弃草稿并重载</Button></div>
        </div> : <><h4>{metadata?.displayName || '未设置显示名称'}</h4><p className="vm-notes">{metadata?.notes || '未设置备注'}</p>{canEdit && <Button disabled={disabled} onClick={() => { setError(''); setDraft({ displayName: metadata?.displayName || '', notes: metadata?.notes || '', base: { ...vm, metadata } }); }}>编辑展示信息</Button>}</>}
    </section>;
}

function configFingerprint(config: VmConfig) {
    return JSON.stringify([config.name, config.running, config.persistentVirtualCpuCount, config.persistentMemoryMiB, config.liveVirtualCpuCount, config.liveMemoryMiB, config.systemDisk]);
}

function ConfigEditor({ api, node, config, configOnly, version, onApplied, refresh, canManage, canResize, blocked, mutate }: { api: ApiClient; node: string; config: VmConfig; configOnly: boolean; version: number; onApplied: (config: ConfigUpdate) => void; refresh: () => void; canManage: boolean; canResize: boolean; blocked: boolean; mutate: VmMutation }) {
    const [cpu, setCpu] = useState<number | string>();
    const [memory, setMemory] = useState<number | string>();
    const [live, setLive] = useState(false);
    const [draftBase, setDraftBase] = useState<string>();
    const [busy, setBusy] = useState(false); const [error, setError] = useState('');
    const [result, setResult] = useState<ConfigUpdate & { requestedLive: boolean; wasRunning: boolean }>();
    const [confirm, setConfirm] = useState<{ request: UpdateConfigRequest; fingerprint: string; version: number }>();
    const [resizeOpen, setResizeOpen] = useState(false); const [size, setSize] = useState<number | string>('');
    const [resizeBusy, setResizeBusy] = useState(false); const [resizeError, setResizeError] = useState(''); const [diskMessage, setDiskMessage] = useState('');
    const submitting = useRef(false);
    const fingerprint = configFingerprint(config);
    const confirmCurrent = confirm?.fingerprint === fingerprint && confirm.version === version;
    const disabled = busy || resizeBusy || blocked;
    const dirty = cpu !== undefined || memory !== undefined || live;
    const draftChanged = dirty && draftBase !== undefined && draftBase !== fingerprint;
    const diskCanResize = Boolean(config.systemDisk && (config.fullAdopted || config.systemDisk.adopted
        ? config.systemDisk.adopted === true && config.systemDisk.canResize === true
        : config.systemDisk.canResize !== false));
    useLayoutEffect(() => {
        if (!canManage) setConfirm(undefined);
        if (!canResize) setResizeOpen(false);
    }, [canManage, canResize]);
    useLayoutEffect(() => {
        setResizeOpen(false); setSize('');
    }, [fingerprint, version]);
    function edit() {
        setDraftBase(current => current ?? fingerprint); setConfirm(undefined); setError('');
    }
    function discard() {
        if (disabled || submitting.current) return;
        setCpu(undefined); setMemory(undefined); setLive(false); setDraftBase(undefined); setConfirm(undefined); setResult(undefined); setError('');
        refresh();
    }
    function prepare() {
        if (!canManage || disabled || submitting.current || resizeOpen || confirmCurrent) return;
        setError('');
        try {
            const virtualCpuCount = requireInteger(cpu ?? config.persistentVirtualCpuCount, 'vCPU', 1, 256);
            const memoryMiB = requireInteger(memory ?? config.persistentMemoryMiB, '内存 MiB', 512, 1_048_576);
            const request: UpdateConfigRequest = { applyLive: live && config.running };
            // Untouched fields follow fresh configuration; live retries may resend persisted values.
            if (cpu !== undefined && virtualCpuCount !== config.persistentVirtualCpuCount || request.applyLive && virtualCpuCount !== config.liveVirtualCpuCount) request.virtualCpuCount = virtualCpuCount;
            if (memory !== undefined && memoryMiB !== config.persistentMemoryMiB || request.applyLive && memoryMiB !== config.liveMemoryMiB) request.memoryMiB = memoryMiB;
            if (request.virtualCpuCount === undefined && request.memoryMiB === undefined) throw new Error('请修改资源配置，或选择将尚未同步的持久配置应用到运行实例。');
            setConfirm({ request, fingerprint, version });
        } catch (reason) { setError(errorMessage(reason)); }
    }
    async function save() {
        if (!canManage || disabled || !confirm || !confirmCurrent || submitting.current) return;
        submitting.current = true; setBusy(true); setError(''); setResult(undefined);
        try {
            const reply = await mutate('vm.configure', () => api.updateConfig(node, config.name, confirm.request));
            onApplied(reply); setResult({ ...reply, requestedLive: confirm.request.applyLive, wasRunning: config.running });
            if (reply.persistentApplied) { setCpu(undefined); setMemory(undefined); setDraftBase(undefined); }
            setConfirm(undefined);
        }
        catch (reason) { setError(errorMessage(reason)); } finally { submitting.current = false; setBusy(false); }
    }
    async function resize() {
        if (!canResize || disabled || configOnly || !config.systemDisk || !diskCanResize || submitting.current || !resizeOpen) return;
        submitting.current = true;
        setResizeError('');
        try {
            const target = requireInteger(size, '目标容量 GiB', 1, 1_048_576);
            if (target <= config.systemDisk.sizeGiB) throw new Error('目标总容量必须大于当前容量，仅支持扩容。');
            setResizeBusy(true);
            const disk = await mutate('vm.resize', () => api.resize(node, config.name, target));
            setDiskMessage(`系统盘已扩容至 ${disk.sizeGiB} GiB。`); setResizeOpen(false); setSize(''); refresh();
        } catch (reason) { setResizeError(errorMessage(reason)); }
        finally { submitting.current = false; setResizeBusy(false); }
    }
    return <>
        <dl className="detail-grid"><div><dt>持久 vCPU / 内存</dt><dd>{config.persistentVirtualCpuCount} 核 / {formatBytes(config.persistentMemoryMiB * 1024 * 1024)}</dd></div><div><dt>运行 vCPU / 内存</dt><dd>{config.running ? `${config.liveVirtualCpuCount} 核 / ${formatBytes(config.liveMemoryMiB * 1024 * 1024)}` : '虚拟机未运行'}</dd></div></dl>
        {canManage && <section className="detail-section vm-config-editor"><h3>调整资源</h3><ErrorNotice message={error} />
            {result && <Banner fullMode={false} closeIcon={null} type={result.persistentApplied && (!result.requestedLive || result.liveApplied || !result.wasRunning) ? 'success' : 'warning'} description={<div><strong>持久配置：{result.persistentApplied ? '已生效' : '未生效'} · 运行配置：{result.liveApplied ? '已生效' : '未应用'}</strong><p>{result.liveMessage || '未应用到运行实例的配置将在下次启动时生效。'}</p><p>持久 {result.persistentVirtualCpuCount} 核 / {result.persistentMemoryMiB} MiB；运行 {result.liveVirtualCpuCount} 核 / {result.liveMemoryMiB} MiB</p></div>} />}
            {draftChanged && <Banner type="warning" fullMode={false} closeIcon={null} description="配置已刷新，输入草稿已保留；未编辑的字段会跟随最新配置。请重新核对后保存，或丢弃草稿并重读配置。" />}
            {confirm && !confirmCurrent && <Banner type="warning" fullMode={false} closeIcon={null} description="刷新使上次确认失效，请重新核对并点击保存配置。" />}
            <div className="form-grid"><Field label="vCPU（核）" htmlFor="edit-vm-cpu"><InputNumber id="edit-vm-cpu" min={1} max={256} precision={0} value={cpu ?? config.persistentVirtualCpuCount} onChange={value => { edit(); setCpu(value); }} disabled={disabled || confirmCurrent || resizeOpen} /></Field><Field label="内存（MiB）" htmlFor="edit-vm-memory"><InputNumber id="edit-vm-memory" min={512} max={1_048_576} precision={0} step={512} value={memory ?? config.persistentMemoryMiB} onChange={value => { edit(); setMemory(value); }} disabled={disabled || confirmCurrent || resizeOpen} /></Field></div>
            <Checkbox checked={live && config.running} disabled={!config.running || disabled || confirmCurrent || resizeOpen} onChange={event => { edit(); setLive(Boolean(event.target.checked)); }}>同时尝试应用到运行实例</Checkbox><p className="muted">持久配置和运行配置分别返回结果；运行配置应用失败不会回滚已保存的持久配置。</p>
            <div className="table-actions"><Button theme="solid" onClick={prepare} disabled={disabled || confirmCurrent || resizeOpen}>保存配置</Button>{(dirty || confirm) && <Button onClick={discard} disabled={disabled || resizeOpen}>丢弃草稿并重读配置</Button>}</div>
        </section>}
        {!configOnly && config.systemDisk && <section className="detail-section vm-disk-section"><h3>系统磁盘</h3><dl className="detail-grid"><div><dt>磁盘目标 / 文件</dt><dd>{config.systemDisk.target || '—'}<br /><span className="mono">{config.systemDisk.file}</span></dd></div><div><dt>当前容量</dt><dd>{config.systemDisk.sizeGiB} GiB</dd></div></dl>{diskMessage && <Banner type="success" fullMode={false} description={diskMessage} />}{!diskCanResize ? <Banner type="warning" fullMode={false} closeIcon={null} description={config.systemDisk.resizeReason || '此磁盘不符合扩容条件；可以查看磁盘，但不可扩容。'} /> : <><p className="muted">{config.systemDisk.adopted ? '仅扩容接管清单中已确认的磁盘。' : '仅支持扩大受管 qcow2 系统盘。'} 客户机内部文件系统可能仍需扩展。</p>{canResize && <Button onClick={() => { if (!disabled && !submitting.current && !confirm) { setResizeError(''); setResizeOpen(true); } }} disabled={disabled || Boolean(confirm)}>扩容系统盘</Button>}</>}</section>}
        {canManage && confirm && confirmCurrent && <ActionDialog visible title={`保存配置 · ${config.name}`} busy={busy || blocked} error={error} onCancel={() => { setConfirm(undefined); setError(''); }} onSubmit={() => { void save(); }} submitText="确认保存"><p>将更新 {node} / {config.name} 的持久配置：</p><ul>{confirm.request.virtualCpuCount !== undefined && <li>vCPU：{confirm.request.virtualCpuCount} 核</li>}{confirm.request.memoryMiB !== undefined && <li>内存：{confirm.request.memoryMiB} MiB</li>}<li>{confirm.request.applyLive ? '同时尝试应用运行配置' : '下次启动生效'}</li></ul></ActionDialog>}
        {canResize && !configOnly && config.systemDisk && diskCanResize && resizeOpen && <ActionDialog visible title={`扩容系统盘 · ${config.name}`} busy={resizeBusy || blocked} error={resizeError} onCancel={() => { setResizeOpen(false); setResizeError(''); }} onSubmit={() => { void resize(); }} submitText="确认扩容"><Banner type="warning" fullMode={false} closeIcon={null} description="扩容后无法通过本界面缩小磁盘。输入扩容后的总容量，不是增加的容量。" /><Field label="目标总容量（GiB）" htmlFor="disk-target" hint={`当前 ${config.systemDisk.sizeGiB} GiB，目标必须更大。`}><InputNumber id="disk-target" min={config.systemDisk.sizeGiB + 1} max={1_048_576} precision={0} value={size} onChange={setSize} disabled={resizeBusy || blocked} /></Field></ActionDialog>}
    </>;
}
