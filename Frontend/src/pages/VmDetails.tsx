import { useCallback, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, TabPane, Tabs, TextArea } from '../semi';
import { IconDesktop, IconExternalOpen, IconSetting } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, hasPermission } from '../api';
import { getActiveLocale, translate, useI18n } from '../i18n';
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
function identityError() { return translate(getActiveLocale(), 'vmDetail.identityReplaced'); }

export default function VmDetails(props: VmDetailsProps) {
    return <VmDetailsContent key={JSON.stringify([props.node, props.vm.nodeId, props.vm.uuid, props.vm.name, props.actor.id])} {...props} />;
}

function VmDetailsContent({ api, node, vm, listError, onConsole, consoleBusy, renderPower, canManage, actor, onAccepted }: VmDetailsProps) {
    const { t } = useI18n();
    const [identityChanged, setIdentityChanged] = useState(false);
    const [configVersion, setConfigVersion] = useState(0);
    const configVersionRef = useRef(0);
    const identity = useMemo(() => ({ name: vm.name, uuid: vm.uuid, nodeId: vm.nodeId }), [vm.name, vm.uuid, vm.nodeId]);
    const loadConfig = useCallback(async (signal: AbortSignal) => {
        const version = configVersionRef.current;
        const config = await api.config(node, identity.name, signal);
        if (config.name !== identity.name) throw new Error(t('vmDetail.configMismatch'));
        // The configuration endpoint has no UUID field; bind its response to a fresh identity read.
        const actual = await api.vm(node, identity.name, signal);
        if (!matchesVm(actual, identity)) {
            if (!signal.aborted) setIdentityChanged(true);
            throw new Error(identityError());
        }
        return { config, version };
    }, [api, node, identity, t]);
    const loadVm = useCallback(async (signal: AbortSignal) => {
        const result = await api.vm(node, identity.name, signal);
        if (!matchesVm(result, identity)) {
            if (!signal.aborted) setIdentityChanged(true);
            throw new Error(identityError());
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
        if (mutationLock.current || !isCurrent()) throw new Error(t('vmDetail.cannotSubmit'));
        mutationLock.current = true;
        setMutationBusy(true);
        try {
            const actual = await api.vm(node, vm.name);
            if (!isCurrent()) throw new Error(t('vmDetail.identityChanged'));
            if (!matchesVm(actual, vm)) { setIdentityChanged(true); throw new Error(identityError()); }
            const reply = await action();
            if (!isCurrent()) throw new Error(t('vmDetail.staleSkipped'));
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
        <section className="panel vm-summary" aria-label={t('vmDetail.summaryAria')}>
            <div className="section-heading vm-resource-heading">
                <div className="vm-resource-name">
                    <span className="vm-resource-icon" aria-hidden="true"><IconDesktop /></span>
                    <div className="vm-title"><h1>{current.metadata?.displayName || vm.name} <span className="muted">{t('vmDetail.titleSuffix')}</span></h1><VmBadge state={current.state} /></div>
                </div>
                <div className="heading-actions vm-resource-actions">
                    {identityValid && <div className="vm-power-actions">{renderPower(current)}</div>}
                    {canConsole && <Button theme="solid" icon={<IconExternalOpen />} aria-label={t('vmDetail.openConsole')} disabled={current.state !== 'running' || consoleBusy} loading={consoleBusy} onClick={onConsole}>{t('vmDetail.openConsole')}</Button>}
                    <RefreshButton loading={loading || configLoading || mutationBusy} onClick={refreshConfig} />
                </div>
            </div>
            <div className="vm-identity muted">
                <span><span className="vm-identity-label">{t('vmDetail.nodeLabel')}</span> <CopyValue value={node} label={t('vmDetail.nodeNameLabel')} /></span>
                <span><span className="vm-identity-label">{t('vmDetail.techNameLabel')}</span> <span className="mono"><CopyValue value={vm.name} label={t('vmDetail.vmTechNameLabel')} /></span></span>
                <span className="vm-uuid"><span className="vm-identity-label">UUID</span> <span className="mono"><CopyValue value={vm.uuid} label={t('vmList.uuidLabel')} /></span></span>
            </div>
            <dl className="vm-summary-metrics">
                <div><dt>{t('vmList.colIp')}</dt><dd className="mono"><CopyValue value={primaryIp} label={t('vmList.ipLabel')} display={primaryIp || '—'} /></dd></div>
                <div><dt>vCPU</dt><dd>{identityValid ? t('vmList.coreValue', { count: current.virtualCpuCount }) : '—'}</dd></div>
                <div><dt>{t('vmDetail.allocMemory')}</dt><dd>{formatBytes(identityValid ? current.memoryMiB * 1024 * 1024 : null)}</dd></div>
                <div><dt>{t('vmDetail.ownership')}</dt><dd>{t(fullAdopted ? 'vmList.fullAdopted' : configOnly ? 'vmList.configOnly' : 'vmDetail.nativeManaged')}</dd></div>
            </dl>
        </section>
        <ErrorNotice message={identityChanged ? identityError() : detailError} />
        {configOnly && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmDetail.configOnlyBanner')} />}
        {fullAdopted && <Banner type="success" fullMode={false} closeIcon={null} description={t('vmDetail.fullAdoptedBanner')} />}
        <Tabs className="vm-detail-tabs" type="line" size="medium" activeKey={activeTab} onChange={setTab} lazyRender keepDOM tabPaneMotion={false}>
            <TabPane tab={t('vmDetail.tabOverview')} itemKey="overview">
                <div className="vm-columns vm-overview-layout">
                    <section className="panel vm-runtime-panel">
                        <div className="panel-heading"><h2><span className="panel-title-icon"><IconDesktop aria-hidden="true" /></span>{t('vmDetail.runtimeTitle')}</h2></div>
                        <div className="panel-body page-stack">
                            <div className="vm-runtime-metrics">
                                <ResourceMeter label={t('vmDetail.cpuUsage')} ratio={identityValid ? detailData?.metrics?.cpuUsageRatio : null} />
                                <div className="plain-metric"><span>{t('vmDetail.guestMem')}</span><strong>{formatBytes(identityValid ? detailData?.metrics?.memoryUsedBytes : null)}</strong></div>
                            </div>
                            <MetadataEditor api={api} node={node} vm={current} canEdit={canEditMetadata} blocked={mutationBusy || loading} mutate={mutate} onSaved={refreshVm} />
                            {canConsole && <p className="muted">{t('vmDetail.vncOnceHint')}</p>}
                        </div>
                    </section>
                    <section className="panel vm-configuration-panel" aria-labelledby="vm-config-heading">
                        <div className="panel-heading">
                            <h2 id="vm-config-heading" tabIndex={-1}><span className="panel-title-icon"><IconSetting aria-hidden="true" /></span>{t('vmDetail.configTitle')}</h2>
                            {identityValid && <RefreshButton loading={configLoading || !configError && configData?.version !== configVersion || mutationBusy} onClick={refreshConfig} />}
                        </div>
                        <div className="panel-body page-stack">
                            <ErrorNotice message={configError} />
                            {!identityValid ? (loading ? <LoadingPanel /> : <p className="muted">{t('vmDetail.identityPending')}</p>)
                                : visibleConfig ? <ConfigEditor api={api} node={node} config={fullAdopted ? { ...visibleConfig, fullAdopted: true } : visibleConfig}
                                    configOnly={configOnly} version={configVersion} refresh={refreshConfig} canManage={canConfigure} canResize={canResize} blocked={mutationBusy || !configReady} mutate={mutate}
                                    onApplied={reply => { setConfigOverride({ version: configVersion, update: reply }); refreshVm(); }} />
                                : configLoading ? <LoadingPanel /> : <p className="muted">{t('vmDetail.configUnavailable')}</p>}
                        </div>
                    </section>
                </div>
            </TabPane>
            <TabPane tab={t('vmDetail.tabNetwork')} itemKey="network" disabled={!identityValid}>
                {identityValid && <VmNetwork api={api} node={node} name={vm.name} uuid={vm.uuid} />}
            </TabPane>
            <TabPane tab={t('vmDetail.tabHistory')} itemKey="history" disabled={!identityValid}>
                {identityValid && <VmHistory api={api} node={node} name={vm.name} uuid={vm.uuid} />}
            </TabPane>
            <TabPane tab={t('vmDetail.tabMaintenance')} itemKey="maintenance" disabled={!identityValid}>
                {identityValid && <div className="page-stack vm-maintenance-layout">
                    <VmPolicy api={api} node={node} vm={current} canEdit={canConfigure} />
                    <VmLimits api={api} node={node} vm={current} canEdit={canConfigure} configOnly={configOnly} />
                </div>}
            </TabPane>
            <TabPane tab={t('vmDetail.tabLifecycle')} itemKey="lifecycle" disabled={!identityValid}>
                {identityValid && <VmLifecycleActions api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab={t('vmDetail.tabProtection')} itemKey="protection" disabled={!identityValid}>
                {identityValid && <VmProtectionPanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab={t('vmDetail.tabStorage')} itemKey="storage" disabled={!identityValid}>
                {identityValid && <VmStoragePanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            <TabPane tab={t('vmDetail.tabAdvanced')} itemKey="advanced" disabled={!identityValid}>
                {identityValid && <VmAdvancedPanel api={api} node={node} vm={current} actor={actor} canManage={canManage} configOnly={configOnly} fullAdopted={fullAdopted} onAccepted={onAccepted} />}
            </TabPane>
            {canReadHistory && <TabPane tab={t('vmDetail.tabOperations')} itemKey="operations" disabled={!identityValid}>
                {identityValid && <section className="panel vm-operations" aria-labelledby="vm-operations-heading">
                    <div className="panel-body page-stack">
                        <h2 id="vm-operations-heading" tabIndex={-1}>{t('vmDetail.tabOperations')}</h2>
                        <p className="muted">{t('vmDetail.opsHint')}</p>
                        <OperationHistory api={api} node={node} filters={{ target: `${node}/${vm.name}` }} onSelect={setHistoryId} compact />
                        {historyId && <a href={`#/operations/${encodeURIComponent(historyId)}?node=${encodeURIComponent(node)}`}>{t('vmDetail.openOpDetails')}</a>}
                    </div>
                </section>}
            </TabPane>}
        </Tabs>
    </>;
}

function MetadataEditor({ api, node, vm, canEdit, blocked, mutate, onSaved }: { api: ApiClient; node: string; vm: Vm; canEdit: boolean; blocked: boolean; mutate: VmMutation; onSaved: () => void }) {
    const { t } = useI18n();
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
            if (!matchesVm(actual, vm)) { onSaved(); throw new Error(identityError()); }
            // Keep the draft until a replacement base has actually arrived.
            setSaved(actual.metadata); setDraft(undefined); setConflict(false); onSaved();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setReloading(false); }
    }
    const disabled = busy || blocked || reloading || !canEdit;
    return <section className="detail-section vm-metadata-editor"><h3>{t('vmDetail.metaTitle')}</h3><p className="muted">{t('vmDetail.metaDesc')}</p><ErrorNotice message={error} />
        {draft ? <div className="page-stack">
            <Field label={t('vmDetail.metaDisplayLabel')} htmlFor="vm-display-name"><Input id="vm-display-name" value={draft.displayName} maxLength={100} disabled={disabled} onChange={displayName => setDraft(current => current ? { ...current, displayName } : current)} /></Field>
            <Field label={t('vmDetail.metaNotesLabel')} htmlFor="vm-notes"><TextArea id="vm-notes" value={draft.notes} maxLength={1000} rows={3} disabled={disabled} onChange={notes => setDraft(current => current ? { ...current, notes } : current)} /></Field>
            {(conflict || staleDraft) && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmDetail.metaConflict')} />}
            <div className="table-actions"><Button theme="solid" loading={busy} disabled={disabled || conflict || staleDraft} onClick={() => { void save(); }}>{t('vmDetail.metaSave')}</Button><Button loading={reloading} disabled={disabled} onClick={() => { void reload(); }}>{t('vmDetail.metaDiscard')}</Button></div>
        </div> : <><h4>{metadata?.displayName || t('vmDetail.metaNoDisplay')}</h4><p className="vm-notes">{metadata?.notes || t('vmDetail.metaNoNotes')}</p>{canEdit && <Button disabled={disabled} onClick={() => { setError(''); setDraft({ displayName: metadata?.displayName || '', notes: metadata?.notes || '', base: { ...vm, metadata } }); }}>{t('vmDetail.metaEdit')}</Button>}</>}
    </section>;
}

function configFingerprint(config: VmConfig) {
    return JSON.stringify([config.name, config.running, config.persistentVirtualCpuCount, config.persistentMemoryMiB, config.liveVirtualCpuCount, config.liveMemoryMiB, config.systemDisk]);
}

function ConfigEditor({ api, node, config, configOnly, version, onApplied, refresh, canManage, canResize, blocked, mutate }: { api: ApiClient; node: string; config: VmConfig; configOnly: boolean; version: number; onApplied: (config: ConfigUpdate) => void; refresh: () => void; canManage: boolean; canResize: boolean; blocked: boolean; mutate: VmMutation }) {
    const { t } = useI18n();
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
            const memoryMiB = requireInteger(memory ?? config.persistentMemoryMiB, t('vmCreate.fieldMemory'), 512, 1_048_576);
            const request: UpdateConfigRequest = { applyLive: live && config.running };
            // Untouched fields follow fresh configuration; live retries may resend persisted values.
            if (cpu !== undefined && virtualCpuCount !== config.persistentVirtualCpuCount || request.applyLive && virtualCpuCount !== config.liveVirtualCpuCount) request.virtualCpuCount = virtualCpuCount;
            if (memory !== undefined && memoryMiB !== config.persistentMemoryMiB || request.applyLive && memoryMiB !== config.liveMemoryMiB) request.memoryMiB = memoryMiB;
            if (request.virtualCpuCount === undefined && request.memoryMiB === undefined) throw new Error(t('vmDetail.cfgNoChange'));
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
            const target = requireInteger(size, t('vmDetail.diskTargetLabel'), 1, 1_048_576);
            if (target <= config.systemDisk.sizeGiB) throw new Error(t('vmDetail.diskTargetMustGrow'));
            setResizeBusy(true);
            const disk = await mutate('vm.resize', () => api.resize(node, config.name, target));
            setDiskMessage(t('vmDetail.diskResized', { size: disk.sizeGiB })); setResizeOpen(false); setSize(''); refresh();
        } catch (reason) { setResizeError(errorMessage(reason)); }
        finally { submitting.current = false; setResizeBusy(false); }
    }
    return <>
        <dl className="detail-grid"><div><dt>{t('vmDetail.cfgPersistent')}</dt><dd>{t('vmList.coreValue', { count: config.persistentVirtualCpuCount })} / {formatBytes(config.persistentMemoryMiB * 1024 * 1024)}</dd></div><div><dt>{t('vmDetail.cfgLive')}</dt><dd>{config.running ? `${t('vmList.coreValue', { count: config.liveVirtualCpuCount })} / ${formatBytes(config.liveMemoryMiB * 1024 * 1024)}` : t('vmDetail.notRunning')}</dd></div></dl>
        {canManage && <section className="detail-section vm-config-editor"><h3>{t('vmDetail.adjustTitle')}</h3><ErrorNotice message={error} />
            {result && <Banner fullMode={false} closeIcon={null} type={result.persistentApplied && (!result.requestedLive || result.liveApplied || !result.wasRunning) ? 'success' : 'warning'} description={<div><strong>{t('vmDetail.cfgResultHeader', { persistent: t(result.persistentApplied ? 'vmDetail.applied' : 'vmDetail.notApplied'), live: t(result.liveApplied ? 'vmDetail.applied' : 'vmDetail.liveNotApplied') })}</strong><p>{result.liveMessage || t('vmDetail.cfgLiveFallback')}</p><p>{t('vmDetail.cfgResultDetail', { pCpu: result.persistentVirtualCpuCount, pMem: result.persistentMemoryMiB, lCpu: result.liveVirtualCpuCount, lMem: result.liveMemoryMiB })}</p></div>} />}
            {draftChanged && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmDetail.cfgDraftChanged')} />}
            {confirm && !confirmCurrent && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmDetail.cfgConfirmExpired')} />}
            <div className="form-grid"><Field label={t('vmCreate.fieldCpu')} htmlFor="edit-vm-cpu"><InputNumber id="edit-vm-cpu" min={1} max={256} precision={0} value={cpu ?? config.persistentVirtualCpuCount} onChange={value => { edit(); setCpu(value); }} disabled={disabled || confirmCurrent || resizeOpen} /></Field><Field label={t('vmCreate.fieldMemory')} htmlFor="edit-vm-memory"><InputNumber id="edit-vm-memory" min={512} max={1_048_576} precision={0} step={512} value={memory ?? config.persistentMemoryMiB} onChange={value => { edit(); setMemory(value); }} disabled={disabled || confirmCurrent || resizeOpen} /></Field></div>
            <Checkbox checked={live && config.running} disabled={!config.running || disabled || confirmCurrent || resizeOpen} onChange={event => { edit(); setLive(Boolean(event.target.checked)); }}>{t('vmDetail.cfgApplyLive')}</Checkbox><p className="muted">{t('vmDetail.cfgApplyHint')}</p>
            <div className="table-actions"><Button theme="solid" onClick={prepare} disabled={disabled || confirmCurrent || resizeOpen}>{t('vmDetail.cfgSave')}</Button>{(dirty || confirm) && <Button onClick={discard} disabled={disabled || resizeOpen}>{t('vmDetail.cfgDiscard')}</Button>}</div>
        </section>}
        {!configOnly && config.systemDisk && <section className="detail-section vm-disk-section"><h3>{t('vmDetail.sysDiskTitle')}</h3><dl className="detail-grid"><div><dt>{t('vmDetail.diskTargetFile')}</dt><dd>{config.systemDisk.target || '—'}<br /><span className="mono">{config.systemDisk.file}</span></dd></div><div><dt>{t('vmDetail.diskCurSize')}</dt><dd>{config.systemDisk.sizeGiB} GiB</dd></div></dl>{diskMessage && <Banner type="success" fullMode={false} description={diskMessage} />}{!diskCanResize ? <Banner type="warning" fullMode={false} closeIcon={null} description={config.systemDisk.resizeReason || t('vmDetail.diskNoResize')} /> : <><p className="muted">{t(config.systemDisk.adopted ? 'vmDetail.diskHintAdopted' : 'vmDetail.diskHintNative')}{t('vmDetail.diskHintFs')}</p>{canResize && <Button onClick={() => { if (!disabled && !submitting.current && !confirm) { setResizeError(''); setResizeOpen(true); } }} disabled={disabled || Boolean(confirm)}>{t('vmDetail.diskResizeBtn')}</Button>}</>}</section>}
        {canManage && confirm && confirmCurrent && <ActionDialog visible title={t('vmDetail.cfgDialogTitle', { name: config.name })} busy={busy || blocked} error={error} onCancel={() => { setConfirm(undefined); setError(''); }} onSubmit={() => { void save(); }} submitText={t('vmDetail.cfgDialogSubmit')}><p>{t('vmDetail.cfgDialogDesc', { node, name: config.name })}</p><ul>{confirm.request.virtualCpuCount !== undefined && <li>vCPU：{t('vmList.coreValue', { count: confirm.request.virtualCpuCount })}</li>}{confirm.request.memoryMiB !== undefined && <li>{t('vmList.colMemory')}：{confirm.request.memoryMiB} MiB</li>}<li>{t(confirm.request.applyLive ? 'vmDetail.cfgDialogLive' : 'vmDetail.cfgDialogNextBoot')}</li></ul></ActionDialog>}
        {canResize && !configOnly && config.systemDisk && diskCanResize && resizeOpen && <ActionDialog visible title={t('vmDetail.diskDialogTitle', { name: config.name })} busy={resizeBusy || blocked} error={resizeError} onCancel={() => { setResizeOpen(false); setResizeError(''); }} onSubmit={() => { void resize(); }} submitText={t('vmDetail.diskDialogSubmit')}><Banner type="warning" fullMode={false} closeIcon={null} description={t('vmDetail.diskDialogWarn')} /><Field label={t('vmDetail.diskTargetLabel')} htmlFor="disk-target" hint={t('vmDetail.diskTargetHint', { size: config.systemDisk.sizeGiB })}><InputNumber id="disk-target" min={config.systemDisk.sizeGiB + 1} max={1_048_576} precision={0} value={size} onChange={setSize} disabled={resizeBusy || blocked} /></Field></ActionDialog>}
    </>;
}
