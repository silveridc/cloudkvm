import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, errorMessage } from '../api';
import type { ApiClient } from '../api';
import { Banner, Button, Checkbox, Input, Modal, Radio, Table, Tag } from '../semi';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, VmBadge } from '../components';
import { formatBytes } from '../format';
import { useIntentKey, useResource } from '../hooks';
import type { AcceptedOperation, VmAdoptionCandidate, VmAdoptionRequest } from '../types';

type AdoptionMode = 'full' | 'configurationOnly';

export default function VmAdoptionDialog({ api, node, onCancel, onAccepted, initialCandidate }: {
    api: ApiClient; node: string; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void; initialCandidate?: VmAdoptionCandidate;
}) {
    // An upgrade opened from an already-adopted row needs only its explicit per-VM preview.
    const load = useCallback((signal: AbortSignal) => initialCandidate
        ? Promise.resolve({ enabled: true, candidates: [initialCandidate] })
        : api.adoptionCandidates(node, signal), [api, node, initialCandidate]);
    const resource = useResource(load);
    const [selected, setSelected] = useState<VmAdoptionCandidate | undefined>(initialCandidate);
    const [busy, setBusy] = useState(false);
    const columns: ColumnProps<VmAdoptionCandidate>[] = [
        { title: '现有虚拟机', dataIndex: 'name', width: 180, render: (_, candidate) => <span>{candidate.name}<small className="mono muted" style={{ display: 'block' }}>{candidate.uuid}</small></span> },
        { title: '状态', dataIndex: 'state', width: 110, render: (_, candidate) => <VmBadge state={candidate.state} /> },
        { title: '接管条件', dataIndex: 'eligible', width: 180, render: (_, candidate) => <span className="muted">{candidate.configOnly ? '可预览升级为完全接管' : candidate.eligible && candidate.persistent ? '可预览' : candidate.reason || (candidate.persistent ? '不符合接管条件' : '临时域不可接管')}</span> },
        { title: '操作', key: 'preview', width: 100, render: (_, candidate) => <Button size="small" disabled={busy || resource.loading || Boolean(resource.error) || !(candidate.configOnly || candidate.eligible) || !candidate.persistent} aria-label={`${candidate.configOnly ? '预览升级' : '预览接管'} ${candidate.name}`} onClick={() => setSelected(candidate)}>{candidate.configOnly ? '升级预览' : '预览'}</Button> },
    ];
    return <Modal title={initialCandidate ? `升级为完全接管 · ${initialCandidate.name}` : '接管现有虚拟机'} visible width={760} style={{ maxWidth: 'calc(100vw - 32px)' }} maskClosable={!busy} closeOnEsc={!busy} closable={!busy} onCancel={busy ? undefined : onCancel} footer={<Button disabled={busy} onClick={onCancel}>取消</Button>}>
        <div className="page-stack">
            <p className="dialog-description">仅由管理员显式选择现有持久虚拟机。配置接管只管理 CPU、内存和电源；完全接管会登记预览中的存储清单，按清单授予删除和磁盘扩容能力。</p>
            {!initialCandidate && <div className="detail-heading"><h3>{node} · 接管策略</h3><Button disabled={busy || resource.loading} onClick={() => { setSelected(undefined); resource.refresh(); }}>刷新候选</Button></div>}
            <ErrorNotice message={resource.error} />
            {resource.loading && !resource.data && <LoadingPanel />}
            {resource.data?.enabled === false && <Banner type="info" fullMode={false} closeIcon={null} description="节点默认禁用现有虚拟机接管。需在 Cluster 代理显式设置 Provisioning__AllowExistingVirtualMachineAdoption=true 后重试。" />}
            {resource.data?.enabled && !resource.error && <>
                {!initialCandidate && <Table<VmAdoptionCandidate> rowKey="uuid" columns={columns} dataSource={resource.data.candidates} pagination={{ pageSize: 5 }} scroll={{ x: 590 }} empty={<EmptyPanel title="没有可发现的现有虚拟机" description="受管虚拟机仍在普通列表中管理；不会自动接管任何域。" />} />}
                {selected && <AdoptionPreview key={`${selected.name}:${selected.uuid}`} api={api} node={node} candidate={selected} blocked={resource.loading} busy={busy} setBusy={setBusy} onAccepted={onAccepted} />}
            </>}
        </div>
    </Modal>;
}

function AdoptionPreview({ api, node, candidate, blocked, busy, setBusy, onAccepted }: {
    api: ApiClient; node: string; candidate: VmAdoptionCandidate; blocked: boolean; busy: boolean;
    setBusy: (busy: boolean) => void; onAccepted: (reply: AcceptedOperation) => void;
}) {
    const load = useCallback((signal: AbortSignal) => api.adoptionPreview(node, candidate.name, signal), [api, node, candidate.name]);
    const resource = useResource(load);
    const [confirmation, setConfirmation] = useState('');
    const [mode, setMode] = useState<AdoptionMode>('full');
    const [configurationConsent, setConfigurationConsent] = useState(false);
    const [fullConsent, setFullConsent] = useState(false);
    const [error, setError] = useState('');
    const [needsRefresh, setNeedsRefresh] = useState(false);
    const sending = useRef(false);
    const intent = useIntentKey();
    const preview = resource.data;
    const matches = preview?.candidate.name === candidate.name && preview.candidate.uuid === candidate.uuid;
    const upgrade = Boolean(candidate.configOnly || preview?.candidate.configOnly);
    const storageManifestAvailable = typeof preview?.storageFingerprint === 'string' && Boolean(preview.storageFingerprint.trim()) && Array.isArray(preview.storage) && preview.storage.every(entry => entry && typeof entry.target === 'string' && typeof entry.file === 'string' && typeof entry.kind === 'string' && typeof entry.managed === 'boolean' && typeof entry.canResize === 'boolean' && typeof entry.reason === 'string');
    const storageManifestReady = preview?.fullEligible === true && typeof preview.fullReason === 'string' && storageManifestAvailable;
    const identityEligible = Boolean(preview?.candidate.eligible || preview?.candidate.configOnly);
    const ready = !blocked && !resource.loading && !resource.error && !needsRefresh && matches && identityEligible && preview?.candidate.persistent && Boolean(preview.configurationFingerprint.trim());
    const canSubmit = Boolean(ready && (mode === 'configurationOnly' ? !upgrade : storageManifestReady));

    function changeMode(nextMode: AdoptionMode) {
        if (busy || needsRefresh || nextMode === mode || (upgrade && nextMode === 'configurationOnly')) return;
        setMode(nextMode);
        setConfirmation('');
        setConfigurationConsent(false);
        setFullConsent(false);
        setError('');
        intent.reset();
    }

    async function submit() {
        if (sending.current || !canSubmit || !preview) return;
        if (confirmation !== preview.candidate.name) { setError('输入的名称不匹配，请输入完整虚拟机名称。'); return; }
        if (mode === 'configurationOnly' && !configurationConsent) { setError('请明确确认仅接管配置，不接管磁盘。'); return; }
        if (mode === 'full' && !fullConsent) { setError('请明确确认完全接管及其管理、删除范围。'); return; }
        if (mode === 'full' && !storageManifestReady) { setError(preview.fullReason || '节点未提供有效的完全接管存储清单，无法完全接管。'); return; }
        const request: VmAdoptionRequest = {
            uuid: preview.candidate.uuid,
            configurationFingerprint: preview.configurationFingerprint,
            full: mode === 'full',
            ...(mode === 'full' ? { storageFingerprint: preview.storageFingerprint! } : {}),
        };
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = await api.adoptVm(node, preview.candidate.name, request, intent.key({ node, name: preview.candidate.name, request }));
            intent.reset(); onAccepted(reply);
        } catch (reason) {
            setError(errorMessage(reason));
            if (reason instanceof ApiError && (reason.httpStatus === 409 || reason.httpStatus === 412)) setNeedsRefresh(true);
        } finally { sending.current = false; setBusy(false); }
    }

    return <section className="detail-section page-stack adoption-preview" aria-label="接管预览">
        <div className="detail-heading"><h3>{upgrade ? '完全接管升级预览' : '接管预览'} · {candidate.name}</h3><RefreshButton loading={resource.loading || busy} onClick={() => {
            if (busy) return;
            setConfirmation(''); setMode('full'); setConfigurationConsent(false); setFullConsent(false); setNeedsRefresh(false); setError(''); intent.reset(); resource.refresh();
        }} /></div>
        <ErrorNotice message={resource.error || error} />
        {resource.loading && !preview && <LoadingPanel />}
        {preview && <>
            <dl className="detail-grid"><div><dt>虚拟机 / UUID</dt><dd>{preview.candidate.name}<br /><span className="mono">{preview.candidate.uuid}</span></dd></div><div><dt>持久 vCPU / 内存</dt><dd>{preview.persistentVirtualCpuCount} 核 / {formatBytes(preview.persistentMemoryMiB * 1024 * 1024)}</dd></div></dl>
            {!matches || !identityEligible || !preview.candidate.persistent
                ? <Banner type="warning" fullMode={false} closeIcon={null} description={!matches ? '虚拟机身份已改变，请刷新候选后重新预览。' : preview.candidate.reason || '当前虚拟机不符合接管条件。'} />
                : <>
                    <div className="form-field"><label htmlFor="adoption-mode">接管范围</label><Radio.Group id="adoption-mode" aria-label="接管范围" type="button" value={mode} disabled={busy || !ready || needsRefresh} onChange={event => changeMode(String(event.target.value) as AdoptionMode)} options={[
                        { label: '完全接管', value: 'full' },
                        { label: '仅配置接管', value: 'configurationOnly', disabled: upgrade },
                    ]} /></div>
                    {mode === 'full' ? <>
                        {!storageManifestReady
                            ? <Banner type="danger" fullMode={false} closeIcon={null} description={preview.fullReason || (upgrade ? '节点未返回可用的完全接管存储清单；暂时无法升级，请刷新预览。' : '节点未返回可用的完全接管存储清单；目前不能完全接管。可切换为仅配置接管。')} />
                            : <Banner type="warning" fullMode={false} closeIcon={null} description="完全接管将为存储清单中的资源授予删除和磁盘扩容能力。只删除清单中精确记录的文件，不递归删除目录；共享、只读和基础镜像不会被接管。" />}
                        {storageManifestAvailable && <div className="adoption-storage" aria-label="完全接管存储清单"><h4>存储清单</h4>
                            {preview.storage!.length ? <ul>{preview.storage!.map((entry, index) => <li key={`${entry.target}:${entry.file}:${index}`}>
                                <div><strong>{entry.target}</strong><small className="mono">{basename(entry.file)}</small><small>{entry.kind}</small></div>
                                <Tag color={entry.managed ? 'green' : 'grey'}>{entry.managed ? '可接管' : '保留'}</Tag>
                                <p className="muted">{entry.reason || (entry.managed ? '清单记录的文件可由受管操作管理。' : '共享或非受管存储不会被修改。')} {entry.canResize ? '可按记录扩容。' : ''}</p>
                            </li>)}</ul> : <p className="muted">节点清单未列出磁盘文件。</p>}
                        </div>}
                        <Checkbox checked={fullConsent} disabled={busy || !ready || !storageManifestReady || needsRefresh} onChange={event => setFullConsent(Boolean(event.target.checked))}>完全接管，允许管理与删除已确认资源</Checkbox>
                    </> : <>
                        <Banner type="info" fullMode={false} closeIcon={null} description="仅配置接管：允许 CPU、内存与电源管理；不接管存储，不允许删除、磁盘扩容或 VNC。" />
                        <Checkbox checked={configurationConsent} disabled={busy || !ready || needsRefresh} onChange={event => setConfigurationConsent(Boolean(event.target.checked))}>仅接管配置，不接管磁盘</Checkbox>
                    </>}
                    {upgrade && <p className="muted">此虚拟机已是仅配置接管；升级只会在当前存储清单可用并确认后提交，不会自动变更接管范围。</p>}
                    {needsRefresh && <p className="muted">接管条件已变化，请手动刷新预览并重新确认。</p>}
                    <div className="adoption-confirmation"><Field label={`输入 ${preview.candidate.name} 以确认接管`} htmlFor="adopt-vm-confirm"><Input id="adopt-vm-confirm" autoComplete="off" value={confirmation} disabled={busy || !ready} onChange={setConfirmation} /></Field></div>
                    <div><Button theme="solid" loading={busy} disabled={!canSubmit} onClick={() => { void submit(); }}>确认接管</Button></div>
                </>}
        </>}
    </section>;
}

function basename(path: string): string {
    return path.replaceAll('\\', '/').split('/').filter(Boolean).at(-1) || path;
}
