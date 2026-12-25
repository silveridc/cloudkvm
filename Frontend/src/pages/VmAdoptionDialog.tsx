import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, errorMessage } from '../api';
import type { ApiClient } from '../api';
import { Banner, Button, Checkbox, Input, Modal, Radio, Table, Tag } from '../semi';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, VmBadge } from '../components';
import { formatBytes } from '../format';
import { useIntentKey, useResource } from '../hooks';
import { useI18n } from '../i18n';
import type { AcceptedOperation, VmAdoptionCandidate, VmAdoptionRequest } from '../types';

type AdoptionMode = 'full' | 'configurationOnly';

export default function VmAdoptionDialog({ api, node, onCancel, onAccepted, initialCandidate }: {
    api: ApiClient; node: string; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void; initialCandidate?: VmAdoptionCandidate;
}) {
    const { t } = useI18n();
    // An upgrade opened from an already-adopted row needs only its explicit per-VM preview.
    const load = useCallback((signal: AbortSignal) => initialCandidate
        ? Promise.resolve({ enabled: true, candidates: [initialCandidate] })
        : api.adoptionCandidates(node, signal), [api, node, initialCandidate]);
    const resource = useResource(load);
    const [selected, setSelected] = useState<VmAdoptionCandidate | undefined>(initialCandidate);
    const [busy, setBusy] = useState(false);
    const columns: ColumnProps<VmAdoptionCandidate>[] = [
        { title: t('vmAdopt.colName'), dataIndex: 'name', width: 180, render: (_, candidate) => <span>{candidate.name}<small className="mono muted" style={{ display: 'block' }}>{candidate.uuid}</small></span> },
        { title: t('vmList.colState'), dataIndex: 'state', width: 110, render: (_, candidate) => <VmBadge state={candidate.state} /> },
        { title: t('vmAdopt.colCond'), dataIndex: 'eligible', width: 180, render: (_, candidate) => <span className="muted">{candidate.configOnly ? t('vmAdopt.canUpgrade') : candidate.eligible && candidate.persistent ? t('vmAdopt.canPreview') : candidate.reason || (candidate.persistent ? t('vmAdopt.ineligible') : t('vmAdopt.transient'))}</span> },
        { title: t('vmList.colActions'), key: 'preview', width: 100, render: (_, candidate) => <Button size="small" disabled={busy || resource.loading || Boolean(resource.error) || !(candidate.configOnly || candidate.eligible) || !candidate.persistent} aria-label={candidate.configOnly ? t('vmAdopt.previewUpgradeAria', { name: candidate.name }) : t('vmAdopt.previewAdoptAria', { name: candidate.name })} onClick={() => setSelected(candidate)}>{candidate.configOnly ? t('vmAdopt.upgradePreview') : t('vmAdopt.preview')}</Button> },
    ];
    return <Modal title={initialCandidate ? t('vmAdopt.titleUpgrade', { name: initialCandidate.name }) : t('vmAdopt.titleNew')} visible width={760} style={{ maxWidth: 'calc(100vw - 32px)' }} maskClosable={!busy} closeOnEsc={!busy} closable={!busy} onCancel={busy ? undefined : onCancel} footer={<Button disabled={busy} onClick={onCancel}>{t('common.cancel')}</Button>}>
        <div className="page-stack">
            <p className="dialog-description">{t('vmAdopt.desc')}</p>
            {!initialCandidate && <div className="detail-heading"><h3>{t('vmAdopt.policyHeading', { node })}</h3><Button disabled={busy || resource.loading} onClick={() => { setSelected(undefined); resource.refresh(); }}>{t('vmAdopt.refreshCandidates')}</Button></div>}
            <ErrorNotice message={resource.error} />
            {resource.loading && !resource.data && <LoadingPanel />}
            {resource.data?.enabled === false && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmAdopt.disabledBanner')} />}
            {resource.data?.enabled && !resource.error && <>
                {!initialCandidate && <Table<VmAdoptionCandidate> rowKey="uuid" columns={columns} dataSource={resource.data.candidates} pagination={{ pageSize: 5 }} scroll={{ x: 590 }} empty={<EmptyPanel title={t('vmAdopt.emptyTitle')} description={t('vmAdopt.emptyDesc')} />} />}
                {selected && <AdoptionPreview key={`${selected.name}:${selected.uuid}`} api={api} node={node} candidate={selected} blocked={resource.loading} busy={busy} setBusy={setBusy} onAccepted={onAccepted} />}
            </>}
        </div>
    </Modal>;
}

function AdoptionPreview({ api, node, candidate, blocked, busy, setBusy, onAccepted }: {
    api: ApiClient; node: string; candidate: VmAdoptionCandidate; blocked: boolean; busy: boolean;
    setBusy: (busy: boolean) => void; onAccepted: (reply: AcceptedOperation) => void;
}) {
    const { t } = useI18n();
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
        if (confirmation !== preview.candidate.name) { setError(t('vmDel.nameMismatch')); return; }
        if (mode === 'configurationOnly' && !configurationConsent) { setError(t('vmAdopt.consentConfig')); return; }
        if (mode === 'full' && !fullConsent) { setError(t('vmAdopt.consentFull')); return; }
        if (mode === 'full' && !storageManifestReady) { setError(preview.fullReason || t('vmAdopt.manifestMissing')); return; }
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

    return <section className="detail-section page-stack adoption-preview" aria-label={t('vmAdopt.previewAria')}>
        <div className="detail-heading"><h3>{upgrade ? t('vmAdopt.previewTitleUpgrade', { name: candidate.name }) : t('vmAdopt.previewTitleNew', { name: candidate.name })}</h3><RefreshButton loading={resource.loading || busy} onClick={() => {
            if (busy) return;
            setConfirmation(''); setMode('full'); setConfigurationConsent(false); setFullConsent(false); setNeedsRefresh(false); setError(''); intent.reset(); resource.refresh();
        }} /></div>
        <ErrorNotice message={resource.error || error} />
        {resource.loading && !preview && <LoadingPanel />}
        {preview && <>
            <dl className="detail-grid"><div><dt>{t('vmAdopt.vmUuidLabel')}</dt><dd>{preview.candidate.name}<br /><span className="mono">{preview.candidate.uuid}</span></dd></div><div><dt>{t('vmDetail.cfgPersistent')}</dt><dd>{t('vmList.coreValue', { count: preview.persistentVirtualCpuCount })} / {formatBytes(preview.persistentMemoryMiB * 1024 * 1024)}</dd></div></dl>
            {!matches || !identityEligible || !preview.candidate.persistent
                ? <Banner type="warning" fullMode={false} closeIcon={null} description={!matches ? t('vmAdopt.identityChanged') : preview.candidate.reason || t('vmAdopt.ineligible')} />
                : <>
                    <div className="form-field"><label htmlFor="adoption-mode">{t('vmAdopt.scopeLabel')}</label><Radio.Group id="adoption-mode" aria-label={t('vmAdopt.scopeLabel')} type="button" value={mode} disabled={busy || !ready || needsRefresh} onChange={event => changeMode(String(event.target.value) as AdoptionMode)} options={[
                        { label: t('vmList.fullAdopted'), value: 'full' },
                        { label: t('vmList.configOnly'), value: 'configurationOnly', disabled: upgrade },
                    ]} /></div>
                    {mode === 'full' ? <>
                        {!storageManifestReady
                            ? <Banner type="danger" fullMode={false} closeIcon={null} description={preview.fullReason || (upgrade ? t('vmAdopt.fullMissingUpgrade') : t('vmAdopt.fullMissingNew'))} />
                            : <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmAdopt.fullWarn')} />}
                        {storageManifestAvailable && <div className="adoption-storage" aria-label={t('vmAdopt.manifestTitle')}><h4>{t('vmAdopt.manifestTitle')}</h4>
                            {preview.storage!.length ? <ul>{preview.storage!.map((entry, index) => <li key={`${entry.target}:${entry.file}:${index}`}>
                                <div><strong>{entry.target}</strong><small className="mono">{basename(entry.file)}</small><small>{entry.kind}</small></div>
                                <Tag color={entry.managed ? 'green' : 'grey'}>{entry.managed ? t('vmAdopt.adoptable') : t('vmAdopt.retained')}</Tag>
                                <p className="muted">{entry.reason || (entry.managed ? t('vmAdopt.reasonManaged') : t('vmAdopt.reasonShared'))} {entry.canResize ? t('vmAdopt.canResizeNote') : ''}</p>
                            </li>)}</ul> : <p className="muted">{t('vmAdopt.noDisksListed')}</p>}
                        </div>}
                        <Checkbox checked={fullConsent} disabled={busy || !ready || !storageManifestReady || needsRefresh} onChange={event => setFullConsent(Boolean(event.target.checked))}>{t('vmAdopt.fullConsentCheck')}</Checkbox>
                    </> : <>
                        <Banner type="info" fullMode={false} closeIcon={null} description={t('vmAdopt.configOnlyBanner')} />
                        <Checkbox checked={configurationConsent} disabled={busy || !ready || needsRefresh} onChange={event => setConfigurationConsent(Boolean(event.target.checked))}>{t('vmAdopt.configConsentCheck')}</Checkbox>
                    </>}
                    {upgrade && <p className="muted">{t('vmAdopt.upgradeHint')}</p>}
                    {needsRefresh && <p className="muted">{t('vmAdopt.needsRefreshHint')}</p>}
                    <div className="adoption-confirmation"><Field label={t('vmAdopt.confirmLabel', { name: preview.candidate.name })} htmlFor="adopt-vm-confirm"><Input id="adopt-vm-confirm" autoComplete="off" value={confirmation} disabled={busy || !ready} onChange={setConfirmation} /></Field></div>
                    <div><Button theme="solid" loading={busy} disabled={!canSubmit} onClick={() => { void submit(); }}>{t('vmAdopt.submitBtn')}</Button></div>
                </>}
        </>}
    </section>;
}

function basename(path: string): string {
    return path.replaceAll('\\', '/').split('/').filter(Boolean).at(-1) || path;
}
