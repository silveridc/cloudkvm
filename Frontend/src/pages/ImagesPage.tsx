import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n, type MessageKey } from '../i18n';
import type { AdminActor } from '../resource-types';
import type { ImageRegistration, ImageReplica, ImageUpload, ImageVersion } from '../management-api';
import { abortUpload, cancelUpload, getImageDirectory, getReplicas, getUpload, getVersions, reconcileUpload, registerImagePath, setVersionEnabled } from '../management-api';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { CopyValue } from '../CopyValue';
import { formatBytes, formatDate } from '../format';
import { useIntentKey, useResource } from '../hooks';
import { Banner, Button, Input, Radio, Select, SideSheet, Table, Tag } from '../semi';
import './ImagesPage.css';

const phaseKeys = new Set(['registered', 'pending', 'receiving', 'received', 'validating', 'validated', 'publishing', 'ready', 'unknown', 'quarantined', 'failed', 'cancelled']);
function Phase({ status }: { status: string }) {
    const { t } = useI18n();
    const label = phaseKeys.has(status) ? t(`images.phase.${status}` as MessageKey) : status;
    return <Tag color={status === 'ready' ? 'green' : ['unknown', 'quarantined'].includes(status) ? 'orange' : 'grey'}>{label}</Tag>;
}
export default function ImagesPage({ api, node, canManage, actor }: { api: ApiClient; node: string; canManage: boolean; actor: AdminActor }) {
    const { t } = useI18n();
    const load = useCallback((signal: AbortSignal) => getVersions(api, signal), [api]);
    const versions = useResource(load, 0, hasPermission(actor, 'images.read'));
    const [search, setSearch] = useState('');
    const [selected, setSelected] = useState<ImageVersion>();
    const canRegister = actor.role === 'administrator' && canManage && hasPermission(actor, 'images.upload') && hasPermission(actor, 'inventory.read');
    const [registering, setRegistering] = useState(false);
    const intent = useIntentKey();
    const [observedUpload, setObservedUpload] = useState<ImageUpload>();
    const [uploadId, setUploadId] = useState('');
    const [lookingUp, setLookingUp] = useState(false);
    const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    async function toggle(version: ImageVersion) {
        if (!canManage || sending.current) return; sending.current = true; setBusy(true); setError('');
        try { await setVersionEnabled(api, version, !version.enabled); versions.refresh(); } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    async function lookup() {
        if (lookingUp || !uploadId.trim()) return;
        setLookingUp(true);
        setError('');
        try { setObservedUpload(await getUpload(api, uploadId.trim())); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setLookingUp(false); }
    }
    const columns: ColumnProps<ImageVersion>[] = [
        { title: t('images.colVersion'), width: 240, render: (_, version) => <CopyValue value={version.versionId} label={t('images.versionIdLabel')} display={<button className="resource-link" onClick={() => setSelected(version)}>{version.name}<small className="mono">{version.versionId}</small></button>} /> },
        { title: t('images.colOsArch'), width: 140, render: (_, version) => `${version.osFamily} / ${version.architecture}` },
        { title: t('images.colStatus'), width: 170, render: (_, version) => <><Phase status={version.status} /> <span>{t(version.enabled ? 'images.enabled' : 'images.disabled')}</span></> },
        { title: t('images.colSize'), width: 170, render: (_, version) => `${formatBytes(version.sizeBytes)} / ${formatBytes(version.virtualSizeBytes)}` },
        { title: 'SHA-256', width: 200, render: (_, version) => <span className="mono" title={version.sha256}><CopyValue value={version.sha256} label={t('images.shaLabel')} display={`${version.sha256.slice(0, 16)}…`} /></span> },
        { title: t('images.colActions'), width: 200, render: (_, version) => <div className="table-actions copy-value-actions"><Button size="small" theme="borderless" onClick={() => setSelected(version)}>{t('images.replicas')}</Button>{canManage && <Button size="small" theme="borderless" disabled={busy} onClick={() => { void toggle(version); }}>{t(version.enabled ? 'images.disabled' : 'images.enabled')}</Button>}</div> },
    ];
    return <div className="page-stack">
        <SectionHeading title={t('images.title')} description={t('images.desc')}>
            <RefreshButton loading={versions.loading} onClick={versions.refresh} />
            {canRegister && <Button theme="solid" disabled={!node || lookingUp} onClick={() => setRegistering(true)}>{t('images.registerBtn')}</Button>}
        </SectionHeading>
        {canRegister && !node && <Banner type="info" fullMode={false} closeIcon={null} description={t('images.selectNodeHint')} />}
        <ErrorNotice message={error || versions.error} />
        <section className="panel">
            <div className="toolbar">
                <Input aria-label={t('images.searchAria')} placeholder={t('images.searchPlaceholder')} value={search} onChange={setSearch} style={{ width: 320 }} />
                <span className="muted">{t('images.limitHint')}</span>
            </div>
            {versions.loading && !versions.data ? <LoadingPanel /> : <Table<ImageVersion> rowKey="versionId" columns={columns}
                dataSource={(versions.data || []).filter(version => `${version.name} ${version.versionId} ${version.sha256}`.toLowerCase().includes(search.toLowerCase()))}
                pagination={{ pageSize: 10 }} scroll={{ x: 1120 }} empty={<EmptyPanel title={t('images.emptyTitle')} description={t('images.emptyDesc')} />} />}
        </section>
        <SideSheet visible={Boolean(selected)} title={selected?.name || t('images.replicas')} width="min(900px, 100vw)" onCancel={() => setSelected(undefined)} motion={false}>{selected && <ReplicaDetails key={selected.versionId} api={api} version={selected} />}</SideSheet>
        {(canRegister || hasPermission(actor, 'images.upload')) && <section className="panel panel-body image-lookup">
            <h2>{t('images.lookupTitle')}</h2>
            <div className="image-lookup-actions">
                <Input id="image-registration-id" aria-label={t('images.uploadIdLabel')} value={uploadId} onChange={setUploadId} placeholder={t('images.uploadIdPlaceholder')} disabled={lookingUp} onEnterPress={() => { void lookup(); }} />
                <Button loading={lookingUp} disabled={!uploadId.trim()} onClick={() => { void lookup(); }}>{t('images.lookupBtn')}</Button>
            </div>
        </section>}
        {observedUpload && <SideSheet visible title={t('images.statusTitle')} width="min(700px, 100vw)" motion={false} onCancel={() => { setObservedUpload(undefined); versions.refresh(); }}>
            <UploadStatus api={api} initial={observedUpload} />
        </SideSheet>}
        {canRegister && node && registering && <RegistrationDialog key={node} api={api} node={node} versions={versions.data || []}
            onCancel={() => setRegistering(false)} onRegister={async body => {
                const result = await registerImagePath(api, body, intent.key(body));
                intent.reset();
                setRegistering(false);
                setError('');
                setUploadId(result.uploadId);
                setObservedUpload(result);
                versions.refresh();
            }} />}
    </div>;
}
function UploadStatus({ api, initial }: { api: ApiClient; initial: ImageUpload }) {
    const { t } = useI18n();
    const load = useCallback((signal: AbortSignal) => getUpload(api, initial.uploadId, signal), [api, initial.uploadId]);
    const polled = useResource(load, ['ready', 'cancelled', 'failed'].includes(initial.status) ? 0 : 3000);
    const current = polled.data && polled.data.revision >= initial.revision ? polled.data : initial;
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false);
    async function mutate(kind: 'cancel' | 'reconcile' | 'abort') {
        if (sending.current) return;
        if (kind === 'abort' && !window.confirm(t('images.confirmAbort'))) return;
        sending.current = true; setBusy(true); setError('');
        try { await (kind === 'cancel' ? cancelUpload(api, current) : kind === 'abort' ? abortUpload(api, current) : reconcileUpload(api, current)); polled.refresh(); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <div className="page-stack">
        <ErrorNotice message={error || polled.error} />
        <div><Phase status={current.status} /></div>
        <dl className="operation-details">
            <dt>{t('images.uploadIdLabel')}</dt><dd className="mono"><CopyValue value={current.uploadId} label={t('images.uploadIdLabel')} /></dd>
            <dt>{t('images.attemptId')}</dt><dd className="mono"><CopyValue value={current.attemptId} label={t('images.attemptId')} /></dd>
            <dt>{t('images.versionId')}</dt><dd className="mono"><CopyValue value={current.versionId} label={t('images.versionIdLabel')} /></dd>
            <dt>{t('images.nodeAgent')}</dt><dd><CopyValue value={current.node} label={t('images.nodeNameLabel')} /> / <CopyValue value={current.agentId} label={t('images.agentIdLabel')} /></dd>
            <dt>SHA-256</dt><dd className="mono"><CopyValue value={current.sha256} label={t('images.shaLabel')} /></dd>
            <dt>{t('images.colSize')}</dt><dd>{formatBytes(current.sizeBytes)} / {formatBytes(current.virtualSizeBytes)}</dd>
            <dt>revision</dt><dd>{current.revision}</dd>
        </dl>
        <div className="table-actions">
            <RefreshButton loading={polled.loading} onClick={polled.refresh} />
            {current.status === 'pending' && <Button disabled={busy} onClick={() => { void mutate('cancel'); }}>{t('images.cancelPending')}</Button>}
            {!['pending', 'ready', 'cancelled', 'failed'].includes(current.status) && <Button disabled={busy} onClick={() => { void mutate('reconcile'); }}>{t('images.reconcile')}</Button>}
            {['receiving', 'validated', 'unknown'].includes(current.status) && <Button type="danger" disabled={busy} onClick={() => { void mutate('abort'); }}>{t('images.abortUnpublished')}</Button>}
        </div>
        <Banner type="info" fullMode={false} closeIcon={null} description={t('images.uploadHint')} />
    </div>;
}
function ReplicaDetails({ api, version }: { api: ApiClient; version: ImageVersion }) {
    const { locale, t } = useI18n();
    const load = useCallback((signal: AbortSignal) => getReplicas(api, version.versionId, signal), [api, version.versionId]);
    const replicas = useResource(load, 5000);
    return <div className="page-stack">
        <dl className="detail-grid">
            <div><dt>{t('images.versionId')}</dt><dd className="mono"><CopyValue value={version.versionId} label={t('images.versionIdLabel')} /></dd></div>
            <div><dt>SHA-256</dt><dd className="mono"><CopyValue value={version.sha256} label={t('images.shaLabel')} /></dd></div>
            <div><dt>{t('images.managedFile')}</dt><dd>{version.fileName}</dd></div>
            <div><dt>{t('images.updatedAt')}</dt><dd>{formatDate(version.updatedAt, locale)}</dd></div>
        </dl>
        <div className="detail-heading"><h3>{t('images.replicas')}</h3><RefreshButton loading={replicas.loading} onClick={replicas.refresh} /></div>
        <ErrorNotice message={replicas.error} />
        <Table<ImageReplica> rowKey="nodeId" dataSource={replicas.data || []} pagination={false} scroll={{ x: 960 }} columns={[
            { title: t('images.colNode'), dataIndex: 'node', render: (_, replica) => <CopyValue value={replica.node} label={t('images.nodeNameLabel')} /> },
            { title: t('images.colReplicaFile'), dataIndex: 'fileName' },
            { title: t('images.colAgent'), render: (_, replica) => <span className="mono"><CopyValue value={replica.agentId} label={t('images.agentIdLabel')} /></span> },
            { title: t('images.colStatus'), render: (_, replica) => <Phase status={replica.status} /> },
            { title: t('images.colValidationVer'), dataIndex: 'validationVersion' },
            { title: t('images.colObservedAt'), render: (_, replica) => formatDate(replica.observedAt, locale) },
        ]} />
    </div>;
}
function RegistrationDialog({ api, node, versions, onCancel, onRegister }: {
    api: ApiClient; node: string; versions: ImageVersion[]; onCancel: () => void;
    onRegister: (body: ImageRegistration) => Promise<void>;
}) {
    const { t } = useI18n();
    const pathError = (path: string, root: string) => {
        if (path.startsWith('/') && !path.startsWith(root)) return t('images.pathOutOfRoot', { root });
        const file = path.startsWith('/') ? path.slice(root.length) : path;
        if (!file || file.includes('/') || file.includes('\\') || file === '.' || file === '..') return t('images.pathDirectOnly');
        if (!/^.+\.qcow2$/.test(file)) return t('images.pathQcow2Only');
        if (!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,56}\.qcow2$/.test(file) || file.includes('..')) return t('images.pathInvalidName');
        return '';
    };
    const load = useCallback((signal: AbortSignal) => getImageDirectory(api, node, signal), [api, node]);
    const directory = useResource(load);
    const base = directory.data?.directory;
    const root = base?.startsWith('/') ? base.replace(/\/+$/, '') + '/' : '';
    const [path, setPath] = useState('');
    const [replica, setReplica] = useState(false);
    const [versionId, setVersionId] = useState('');
    const [customName, setCustomName] = useState<string>();
    const [customOs, setCustomOs] = useState<string>();
    const [architecture, setArchitecture] = useState('x86_64');
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const sending = useRef(false);
    const input = path.trim();
    const stem = (input.split('/').pop() || '').replace(/\.qcow2$/i, '');
    const name = customName ?? stem.slice(0, 100);
    const osFamily = customOs ?? (stem.split(/[-_.\s]/)[0]?.replace(/\d+$/, '').slice(0, 100) || 'Linux');
    const invalidPath = root && input && pathError(input, root);

    async function submit() {
        if (sending.current || directory.loading || invalidPath) return;
        if (directory.error || !root) { directory.refresh(); return; }
        if (!input) { setError(t('images.pathRequired')); return; }
        let body: ImageRegistration;
        if (replica) {
            const version = versions.find(item => item.versionId === versionId);
            if (!version) { setError(t('images.versionRequired')); return; }
            body = { node, path: input, versionId: version.versionId, versionRevision: version.revision };
        } else {
            if (!name.trim() || !osFamily.trim() || !architecture.trim()) { setError(t('images.metadataRequired')); return; }
            body = { node, path: input, name: name.trim(), osFamily: osFamily.trim(), architecture: architecture.trim() };
        }
        sending.current = true;
        setBusy(true);
        setError('');
        try { await onRegister(body); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }

    const directoryError = directory.error || (!root && !directory.loading ? t('images.rootMissing') : '');
    const submitText = directory.loading ? t('images.dirLoading') : directoryError ? t('images.dirReload') : t(replica ? 'images.submitReplica' : 'images.submitNew');
    return <ActionDialog visible title={t('images.registerTitle', { node })} busy={busy} error={directoryError || error} onCancel={onCancel}
        onSubmit={() => { void submit(); }} submitText={submitText}>
        {directory.loading ? <LoadingPanel /> : !directoryError && <div className="image-registration">
            <div className="image-directory">
                <div>{t('images.rootLabel')} <code className="mono">{base}</code></div>
                <p>{t('images.dirHint')}</p>
            </div>
            <Field label={t('images.fieldPath')} htmlFor="image-path" hint={t('images.fieldPathHint', { root })}>
                <Input id="image-path" value={path} placeholder={t('images.fieldPathPlaceholder')} disabled={busy}
                    validateStatus={invalidPath ? 'error' : 'default'} onChange={value => { setPath(value); setError(''); }} />
                {invalidPath && <span className="image-path-error" role="alert">{invalidPath}</span>}
            </Field>
            <Field label={t('images.fieldMode')} htmlFor="image-mode">
                <Radio.Group id="image-mode" aria-label={t('images.fieldMode')} type="button" value={replica ? 'replica' : 'new'} disabled={busy}
                    options={[{ label: t('images.modeNew'), value: 'new' }, { label: t('images.modeReplica'), value: 'replica' }]}
                    onChange={event => { setReplica(event.target.value === 'replica'); setError(''); }} />
            </Field>
            {replica ? <Field label={t('images.fieldVersion')} htmlFor="image-version" hint={t('images.fieldVersionHint')}>
                <Select id="image-version" aria-label={t('images.fieldVersion')} filter value={versionId || undefined} disabled={busy || !versions.length}
                    placeholder={t(versions.length ? 'images.fieldVersionPlaceholder' : 'images.noVersions')}
                    optionList={versions.map(item => ({ label: `${item.name} · ${item.versionId}`, value: item.versionId }))}
                    onSelect={value => { setVersionId(String(value)); setError(''); }} />
            </Field> : <div className="image-metadata">
                <Field label={t('images.fieldName')} htmlFor="image-name">
                    <Input id="image-name" value={name} placeholder={t('images.fieldNamePlaceholder')} disabled={busy} maxLength={100} onChange={value => { setCustomName(value); setError(''); }} />
                </Field>
                <Field label={t('images.fieldOs')} htmlFor="image-os">
                    <Input id="image-os" value={osFamily} disabled={busy} maxLength={100} onChange={value => { setCustomOs(value); setError(''); }} />
                </Field>
                <Field label={t('images.fieldArch')} htmlFor="image-architecture">
                    <Input id="image-architecture" value={architecture} disabled={busy} maxLength={32} onChange={value => { setArchitecture(value); setError(''); }} />
                </Field>
            </div>}
            <p className="muted" role="status">{t(busy ? 'images.validatingHint' : 'images.validateIdleHint')}</p>
        </div>}
    </ActionDialog>;
}
