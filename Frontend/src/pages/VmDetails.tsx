import { useCallback, useRef, useState, type ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, TextArea } from '../semi';
import { IconDesktop, IconExternalOpen, IconSetting } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import { OperationHistory } from './OperationsPage';
import type { ConfigUpdate, UpdateConfigRequest, Vm, VmConfig } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton, ResourceMeter, VmBadge } from '../components';
import { formatBytes, requireInteger } from '../format';
import { useResource } from '../hooks';
import VmNetwork from './VmNetwork';
import VmHistory from './VmHistory';

export default function VmDetails({ api, node, vm, listError, onConsole, consoleBusy, renderPower, canManage, actor }: {
    api: ApiClient; node: string; vm: Vm; listError: string; onConsole: () => void; consoleBusy: boolean;
    renderPower: (vm: Vm) => ReactNode; canManage: boolean; actor: AdminActor;
}) {
    const loadConfig = useCallback(async (signal: AbortSignal) => {
        const config = await api.config(node, vm.name, signal);
        if (config.name !== vm.name) throw new Error('配置与当前虚拟机名称不匹配，请刷新。');
        return config;
    }, [api, node, vm.name]);
    const loadVm = useCallback(async (signal: AbortSignal) => {
        const result = await api.vm(node, vm.name, signal);
        if (result.uuid !== vm.uuid || result.nodeId !== vm.nodeId || result.name !== vm.name) throw new Error('虚拟机或节点身份已替换。请返回列表重新选择，已禁止变更。');
        return result;
    }, [api, node, vm.name, vm.uuid, vm.nodeId]);
    const { data: detailData, error: detailError, loading, refresh: refreshVm } = useResource(loadVm, 15_000);
    const identityValid = Boolean(detailData) && !detailError && !listError;
    const { data: configData, error: configError, loading: configLoading, refresh: refreshConfigData } = useResource(loadConfig, 0, identityValid);
    const canConfigure = canManage && identityValid && !configError && hasPermission(actor, 'vm.configure');
    const canResize = canManage && identityValid && !configError && hasPermission(actor, 'vm.resize');
    const [historyId, setHistoryId] = useState<string>();
    const current = detailData || vm;
    const [configOverride, setConfigOverride] = useState<VmConfig>();
    const visibleConfig = configOverride?.name === vm.name ? { ...configData, ...configOverride } as VmConfig : configData;
    const fullAdopted = Boolean(vm.fullAdopted || current.fullAdopted || visibleConfig?.fullAdopted);
    const configOnly = !fullAdopted && Boolean(vm.configOnly || current.configOnly || visibleConfig?.configOnly);
    const refreshConfig = useCallback(() => {
        setConfigOverride(undefined);
        refreshConfigData();
        refreshVm();
    }, [refreshConfigData, refreshVm]);
    const canReadHistory = hasPermission(actor, 'operation.read');
    const canConsole = canManage && identityValid && hasPermission(actor, 'vm.console') && !configOnly;
    return <>
        <div className="section-heading">
            <div>
                <div className="vm-title"><h1>{current.metadata?.displayName || vm.name} <span className="muted">/ 虚拟机详情</span></h1><VmBadge state={current.state} /></div>
                <p>{node} / {vm.name} · <span className="mono">{vm.uuid}</span></p>
            </div>
            <div className="heading-actions">
                {identityValid && renderPower(current)}
                {canConsole && <Button theme="solid" icon={<IconExternalOpen />} aria-label="打开 VNC 控制台" disabled={current.state !== 'running' || consoleBusy} loading={consoleBusy} onClick={onConsole}>打开 VNC 控制台</Button>}
                <RefreshButton loading={loading} onClick={refreshVm} />
            </div>
        </div>
        <ErrorNotice message={detailError} />
        {identityValid && <nav aria-label="虚拟机详情导航" className="vm-jump">
            {['持久与运行配置', '网络对照', '历史监控', ...(canReadHistory ? ['关联操作'] : [])].map(title =>
                <Button key={title} size="small" theme="borderless" onClick={() => {
                    const heading = document.getElementById(title);
                    heading?.focus({ preventScroll: true });
                    heading?.scrollIntoView({ block: 'start' });
                }}>{title === '持久与运行配置' ? '资源配置' : title}</Button>)}
        </nav>}
        {configOnly && <Banner type="info" fullMode={false} closeIcon={null} description="仅配置接管：可管理 CPU、内存与电源，不取得存储管理权限；不允许删除、磁盘扩容或 VNC。" />}
        {fullAdopted && <Banner type="success" fullMode={false} closeIcon={null} description="完全接管：可管理 CPU、内存、电源、VNC 及接管清单内的存储。共享、只读和基础镜像仍受保护。" />}
        <div className="vm-columns">
            <section className="panel">
                <div className="panel-heading"><h2><span className="panel-title-icon"><IconDesktop aria-hidden="true" /></span>运行概况</h2></div>
                <div className="panel-body page-stack">
                    <ResourceMeter label="CPU 使用率" ratio={identityValid ? detailData?.metrics?.cpuUsageRatio : null} />
                    <div className="plain-metric"><span>客户机内存用量</span><strong>{formatBytes(identityValid ? detailData?.metrics?.memoryUsedBytes : null)}</strong></div>
                    <MetadataEditor api={api} node={node} vm={current} canEdit={identityValid && hasPermission(actor, 'vm.metadata.write')} onSaved={refreshVm} />
                    {canConsole && <p className="muted">noVNC 票据只能使用一次，重新连接需重新打开控制台。</p>}
                </div>
            </section>
            <section className="panel" aria-labelledby="持久与运行配置">
                <div className="panel-heading">
                    <h2 id="持久与运行配置" tabIndex={-1}><span className="panel-title-icon"><IconSetting aria-hidden="true" /></span>持久与运行配置</h2>
                    {identityValid && <RefreshButton loading={configLoading} onClick={refreshConfig} />}
                </div>
                <div className="panel-body page-stack">
                    <ErrorNotice message={configError} />
                    {!identityValid ? (loading ? <LoadingPanel /> : <p className="muted">暂时无法确认虚拟机身份。</p>)
                        : visibleConfig ? <ConfigEditor api={api} node={node} config={fullAdopted ? { ...visibleConfig, fullAdopted: true } : visibleConfig}
                            configOnly={configOnly} refresh={refreshConfig} canManage={canConfigure} canResize={canResize}
                            onApplied={reply => setConfigOverride({ ...visibleConfig, persistentVirtualCpuCount: reply.persistentVirtualCpuCount, persistentMemoryMiB: reply.persistentMemoryMiB, liveVirtualCpuCount: reply.liveVirtualCpuCount, liveMemoryMiB: reply.liveMemoryMiB })} />
                        : configLoading ? <LoadingPanel /> : <p className="muted">配置暂不可用，请重试。</p>}
                </div>
            </section>
        </div>
        {identityValid && <>
            <VmNetwork api={api} node={node} name={vm.name} uuid={vm.uuid} />
            <VmHistory api={api} node={node} name={vm.name} uuid={vm.uuid} />
            {canReadHistory && <section className="vm-operations" aria-labelledby="关联操作">
                <h2 id="关联操作" tabIndex={-1}>关联操作</h2>
                <p className="muted">按当前节点与技术名精确关联，可能包含同名旧虚拟机，不含所有同步变更。</p>
                <OperationHistory api={api} node={node} filters={{ target: `${node}/${vm.name}` }} onSelect={setHistoryId} compact />
                {historyId && <a href={`#/operations/${encodeURIComponent(historyId)}?node=${encodeURIComponent(node)}`}>打开选中操作详情</a>}
            </section>}
        </>}
    </>;
}

function MetadataEditor({ api, node, vm, canEdit, onSaved }: { api: ApiClient; node: string; vm: Vm; canEdit: boolean; onSaved: () => void }) {
    const [draft, setDraft] = useState<{ displayName: string; notes: string; base: Vm }>();
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const [conflict, setConflict] = useState(false);
    const sending = useRef(false);
    async function save() {
        if (!draft || !canEdit || sending.current || conflict) return;
        sending.current = true; setBusy(true); setError('');
        try { await api.updateMetadata(node, draft.base, draft.displayName, draft.notes); setDraft(undefined); onSaved(); }
        catch (reason) { setError(errorMessage(reason)); if (reason instanceof ApiError && reason.httpStatus === 409) setConflict(true); }
        finally { sending.current = false; setBusy(false); }
    }
    return <section className="detail-section"><h3>展示信息</h3><p className="muted">技术名：<span className="mono">{vm.name}</span>。显示名与备注只存于管理目录，不修改宿主配置。</p><ErrorNotice message={error} />
        {draft ? <div className="page-stack"><Field label="显示名称" htmlFor="vm-display-name"><Input id="vm-display-name" value={draft.displayName} maxLength={100} disabled={busy || !canEdit} onChange={displayName => setDraft(current => current ? { ...current, displayName } : current)} /></Field><Field label="备注" htmlFor="vm-notes"><TextArea id="vm-notes" value={draft.notes} maxLength={1000} rows={4} disabled={busy || !canEdit} onChange={notes => setDraft(current => current ? { ...current, notes } : current)} /></Field>{conflict && <Banner type="warning" fullMode={false} closeIcon={null} description="版本冲突，草稿已保留。请先复制需要的内容，再明确丢弃草稿并重新读取最新版本。自动刷新不会覆盖草稿。" />}<div className="table-actions"><Button theme="solid" loading={busy} disabled={conflict || !canEdit} onClick={() => { void save(); }}>保存展示信息</Button><Button disabled={busy} onClick={() => { setDraft(undefined); setConflict(false); setError(''); onSaved(); }}>丢弃草稿并重载</Button></div></div>
            : <><h4>{vm.metadata?.displayName || '未设置显示名称'}</h4><p style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{vm.metadata?.notes || '未设置备注'}</p>{canEdit && <Button onClick={() => setDraft({ displayName: vm.metadata?.displayName || '', notes: vm.metadata?.notes || '', base: vm })}>编辑展示信息</Button>}</>}
    </section>;
}

function ConfigEditor({ api, node, config, configOnly, onApplied, refresh, canManage, canResize }: { api: ApiClient; node: string; config: VmConfig; configOnly: boolean; onApplied: (config: ConfigUpdate) => void; refresh: () => void; canManage: boolean; canResize: boolean }) {
    const [cpu, setCpu] = useState<number | string>();
    const [memory, setMemory] = useState<number | string>();
    const [live, setLive] = useState(false);
    const [busy, setBusy] = useState(false); const [error, setError] = useState('');
    const [result, setResult] = useState<ConfigUpdate & { requestedLive: boolean }>(); const [confirm, setConfirm] = useState<UpdateConfigRequest>();
    const [resizeOpen, setResizeOpen] = useState(false); const [size, setSize] = useState<number | string>('');
    const [resizeBusy, setResizeBusy] = useState(false); const [resizeError, setResizeError] = useState(''); const [diskMessage, setDiskMessage] = useState('');
    const submitting = useRef(false);
    const diskCanResize = Boolean(config.systemDisk && (config.fullAdopted || config.systemDisk.adopted
        ? config.systemDisk.adopted === true && config.systemDisk.canResize === true
        : config.systemDisk.canResize !== false));
    function prepare() {
        if (!canManage) return;
        setError('');
        try {
            const virtualCpuCount = requireInteger(cpu ?? config.persistentVirtualCpuCount, 'vCPU', 1, 256);
            const memoryMiB = requireInteger(memory ?? config.persistentMemoryMiB, '内存 MiB', 512, 1_048_576);
            const request: UpdateConfigRequest = { applyLive: live };
            // Untouched fields follow fresh configuration; live retries may resend persisted values.
            if (cpu !== undefined && virtualCpuCount !== config.persistentVirtualCpuCount || live && config.running && virtualCpuCount !== config.liveVirtualCpuCount) request.virtualCpuCount = virtualCpuCount;
            if (memory !== undefined && memoryMiB !== config.persistentMemoryMiB || live && config.running && memoryMiB !== config.liveMemoryMiB) request.memoryMiB = memoryMiB;
            if (request.virtualCpuCount === undefined && request.memoryMiB === undefined) throw new Error('请修改资源配置，或选择将尚未同步的持久配置应用到运行实例。');
            setConfirm(request);
        } catch (reason) { setError(errorMessage(reason)); }
    }
    async function save() {
        if (!canManage || !confirm || submitting.current) return;
        submitting.current = true; setBusy(true); setError('');
        try { const reply = await api.updateConfig(node, config.name, confirm); onApplied(reply); setResult({ ...reply, requestedLive: confirm.applyLive }); setCpu(undefined); setMemory(undefined); setConfirm(undefined); }
        catch (reason) { setError(errorMessage(reason)); } finally { submitting.current = false; setBusy(false); }
    }
    async function resize() {
        if (!canResize || configOnly || !config.systemDisk || !diskCanResize || submitting.current) return;
        setResizeError('');
        try {
            const target = requireInteger(size, '目标容量 GiB', 1, 1_048_576);
            if (target <= config.systemDisk.sizeGiB) throw new Error('目标总容量必须大于当前容量，仅支持扩容。');
            submitting.current = true; setResizeBusy(true);
            const disk = await api.resize(node, config.name, target);
            setDiskMessage(`系统盘已扩容至 ${disk.sizeGiB} GiB。`); setResizeOpen(false); setSize(''); refresh();
        } catch (reason) { setResizeError(errorMessage(reason)); }
        finally { submitting.current = false; setResizeBusy(false); }
    }
    return <>
        <dl className="detail-grid"><div><dt>持久 vCPU / 内存</dt><dd>{config.persistentVirtualCpuCount} 核 / {formatBytes(config.persistentMemoryMiB * 1024 * 1024)}</dd></div><div><dt>运行 vCPU / 内存</dt><dd>{config.running ? `${config.liveVirtualCpuCount} 核 / ${formatBytes(config.liveMemoryMiB * 1024 * 1024)}` : '虚拟机未运行'}</dd></div></dl>
        {canManage && <section className="detail-section"><h3>调整资源</h3><ErrorNotice message={error} />
            {result && <Banner fullMode={false} closeIcon={null} type={result.persistentApplied && (!result.requestedLive || result.liveApplied || !config.running) ? 'success' : 'warning'} description={<div><strong>持久配置：{result.persistentApplied ? '已生效' : '未生效'} · 运行配置：{result.liveApplied ? '已生效' : '未应用'}</strong><p>{result.liveMessage || '未应用到运行实例的配置将在下次启动时生效。'}</p><p>持久 {result.persistentVirtualCpuCount} 核 / {result.persistentMemoryMiB} MiB；运行 {result.liveVirtualCpuCount} 核 / {result.liveMemoryMiB} MiB</p></div>} />}
            <div className="form-grid"><Field label="vCPU（核）" htmlFor="edit-vm-cpu"><InputNumber id="edit-vm-cpu" min={1} max={256} precision={0} value={cpu ?? config.persistentVirtualCpuCount} onChange={setCpu} disabled={busy} /></Field><Field label="内存（MiB）" htmlFor="edit-vm-memory"><InputNumber id="edit-vm-memory" min={512} max={1_048_576} precision={0} step={512} value={memory ?? config.persistentMemoryMiB} onChange={setMemory} disabled={busy} /></Field></div>
            <Checkbox checked={live} disabled={!config.running || busy} onChange={event => setLive(Boolean(event.target.checked))}>同时尝试应用到运行实例</Checkbox><p className="muted">持久配置和运行配置分别返回结果；运行配置应用失败不会回滚已保存的持久配置。</p><Button theme="solid" onClick={prepare} disabled={busy}>保存配置</Button>
        </section>}
        {!configOnly && config.systemDisk && <section className="detail-section"><h3>系统磁盘</h3><dl className="detail-grid"><div><dt>磁盘目标 / 文件</dt><dd>{config.systemDisk.target || '—'}<br /><span className="mono">{config.systemDisk.file}</span></dd></div><div><dt>当前容量</dt><dd>{config.systemDisk.sizeGiB} GiB</dd></div></dl>{diskMessage && <Banner type="success" fullMode={false} description={diskMessage} />}{!diskCanResize ? <Banner type="warning" fullMode={false} closeIcon={null} description={config.systemDisk.resizeReason || '此磁盘不符合扩容条件；可以查看磁盘，但不可扩容。'} /> : <><p className="muted">{config.systemDisk.adopted ? '仅扩容接管清单中已确认的磁盘。' : '仅支持扩大受管 qcow2 系统盘。'} 客户机内部文件系统可能仍需扩展。</p>{canResize && <Button onClick={() => setResizeOpen(true)} disabled={busy}>扩容系统盘</Button>}</>}</section>}
        {canManage && confirm && <ActionDialog visible title={`保存配置 · ${config.name}`} busy={busy} error={error} onCancel={() => { setConfirm(undefined); setError(''); }} onSubmit={() => { void save(); }} submitText="确认保存"><p>将更新 {node} / {config.name} 的持久配置：</p><ul>{confirm.virtualCpuCount !== undefined && <li>vCPU：{confirm.virtualCpuCount} 核</li>}{confirm.memoryMiB !== undefined && <li>内存：{confirm.memoryMiB} MiB</li>}<li>{confirm.applyLive ? '同时尝试应用运行配置' : '下次启动生效'}</li></ul></ActionDialog>}
        {canResize && !configOnly && config.systemDisk && diskCanResize && resizeOpen && <ActionDialog visible title={`扩容系统盘 · ${config.name}`} busy={resizeBusy} error={resizeError} onCancel={() => { setResizeOpen(false); setResizeError(''); }} onSubmit={() => { void resize(); }} submitText="确认扩容"><Banner type="warning" fullMode={false} closeIcon={null} description="扩容后无法通过本界面缩小磁盘。输入扩容后的总容量，不是增加的容量。" /><Field label="目标总容量（GiB）" htmlFor="disk-target" hint={`当前 ${config.systemDisk.sizeGiB} GiB，目标必须更大。`}><InputNumber id="disk-target" min={config.systemDisk.sizeGiB + 1} max={1_048_576} precision={0} value={size} onChange={setSize} disabled={resizeBusy} /></Field></ActionDialog>}
    </>;
}
