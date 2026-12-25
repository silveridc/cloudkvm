import { useCallback, useEffect, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Switch, Table, Tag, Toast } from '../semi';
import { IconClock, IconDelete, IconHistory, IconPlus, IconRefresh, IconSave } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
import type { AdminActor } from '../resource-types';
import type { AcceptedOperation, Vm, VmBackup, VmBackupPolicy, VmSnapshot } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { CopyValue } from '../CopyValue';
import { formatBytes, formatDate } from '../format';
import { useIntentKey, useResource } from '../hooks';

interface VmProtectionPanelProps {
    api: ApiClient;
    node: string;
    vm: Vm;
    actor: AdminActor;
    canManage: boolean;
    configOnly: boolean;
    fullAdopted: boolean;
    onAccepted?: (accepted: AcceptedOperation) => void;
}

export default function VmProtectionPanel({ api, node, vm, actor, canManage, configOnly, fullAdopted, onAccepted }: VmProtectionPanelProps) {
    const { locale, t } = useI18n();
    const canRead = hasPermission(actor, 'vm.read');
    const canSnapshot = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'vm.snapshot');
    const canBackup = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'vm.backup');

    const loadSnapshots = useCallback((signal: AbortSignal) => api.snapshots(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const loadBackups = useCallback((signal: AbortSignal) => api.backups(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const loadPolicy = useCallback((signal: AbortSignal) => api.backupPolicy(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);

    const snapshots = useResource(loadSnapshots, 0, canRead);
    const backups = useResource(loadBackups, 0, canRead);
    const policy = useResource(loadPolicy, 0, canRead);

    const [snapCreateOpen, setSnapCreateOpen] = useState(false);
    const [snapRevert, setSnapRevert] = useState<VmSnapshot>();
    const [snapDelete, setSnapDelete] = useState<VmSnapshot>();

    const [backupCreateOpen, setBackupCreateOpen] = useState(false);
    const [backupRestore, setBackupRestore] = useState<VmBackup>();
    const [backupDelete, setBackupDelete] = useState<VmBackup>();

    return <div className="page-stack">
        {(configOnly || fullAdopted) && <Banner
            type="info"
            fullMode={false}
            closeIcon={null}
            description={t(configOnly ? 'vmProt.configOnlyBanner' : 'vmProt.adoptedBanner')}
        />}

        <section className="panel" aria-label={t('vmProt.snapAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconHistory aria-hidden="true" /></span>{t('vmProt.snapTitle')}</h2>
                <div className="heading-actions">
                    {canSnapshot && <Button theme="solid" icon={<IconPlus />} onClick={() => setSnapCreateOpen(true)}>{t('vmProt.createSnap')}</Button>}
                    <RefreshButton loading={snapshots.loading} onClick={snapshots.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmProt.snapDesc')}</p>
                <ErrorNotice message={snapshots.error} />
                {snapshots.loading && !snapshots.data ? <LoadingPanel /> : (
                    <Table<VmSnapshot>
                        rowKey="name"
                        size="small"
                        pagination={false}
                        dataSource={snapshots.data ?? []}
                        empty={<span className="muted">{t('vmProt.noSnaps')}</span>}
                        scroll={{ x: 680 }}
                        columns={[
                            {
                                title: t('vmProt.colSnapName'),
                                dataIndex: 'name',
                                render: (name: string, row: VmSnapshot) => <span className="table-actions">
                                    <span className="mono">{name}</span>
                                    {row.isCurrent && <Tag size="small" color="green">{t('vmProt.currentTag')}</Tag>}
                                </span>,
                            },
                            { title: t('vmList.colState'), dataIndex: 'state', render: (value: string) => value || '—' },
                            { title: t('vmProt.colParent'), dataIndex: 'parentName', render: (value: string) => value ? <span className="mono">{value}</span> : '—' },
                            { title: t('advOps.colNotes'), dataIndex: 'description', render: (value: string) => value || '—' },
                            { title: t('operations.createdAt'), dataIndex: 'createdAt', render: (value: string) => formatDate(value, locale) },
                            {
                                title: t('vmList.colActions'),
                                key: 'actions',
                                width: 150,
                                render: (_: unknown, row: VmSnapshot) => canSnapshot ? <div className="table-actions">
                                    <Button size="small" icon={<IconRefresh />} onClick={() => setSnapRevert(row)}>{t('vmProt.revert')}</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setSnapDelete(row)}>{t('common.delete')}</Button>
                                </div> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label={t('vmProt.backupAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconSave aria-hidden="true" /></span>{t('vmProt.backupTitle')}</h2>
                <div className="heading-actions">
                    {canBackup && <Button theme="solid" icon={<IconPlus />} onClick={() => setBackupCreateOpen(true)}>{t('vmProt.backupNow')}</Button>}
                    <RefreshButton loading={backups.loading} onClick={backups.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmProt.backupDesc')}</p>
                <ErrorNotice message={backups.error} />
                {backups.loading && !backups.data ? <LoadingPanel /> : (
                    <Table<VmBackup>
                        rowKey="backupId"
                        size="small"
                        pagination={false}
                        dataSource={backups.data ?? []}
                        empty={<span className="muted">{t('vmProt.noBackups')}</span>}
                        scroll={{ x: 820 }}
                        columns={[
                            {
                                title: t('vmProt.colBackupId'),
                                dataIndex: 'backupId',
                                render: (value: string, row: VmBackup) => <span className="table-actions">
                                    <CopyValue value={value} label={t('vmProt.colBackupId')} display={value.slice(0, 12)} />
                                    {row.policyId && <Tag size="small" color="blue">{t('vmProt.scheduledTag')}</Tag>}
                                </span>,
                            },
                            { title: t('storage.colSize'), dataIndex: 'sizeBytes', render: (value: number) => formatBytes(value) },
                            {
                                title: 'SHA-256',
                                dataIndex: 'diskSha256',
                                render: (value: string) => <CopyValue value={value} label="SHA-256" display={value.slice(0, 12)} />,
                            },
                            { title: t('advOps.colNotes'), dataIndex: 'description', render: (value: string) => value || '—' },
                            { title: t('vmProt.colCreator'), dataIndex: 'actorName' },
                            { title: t('operations.createdAt'), dataIndex: 'createdAt', render: (value: string) => formatDate(value, locale) },
                            { title: t('vmProt.colExpires'), dataIndex: 'expiresAt', render: (value?: string | null) => value ? formatDate(value, locale) : t('vmProt.neverExpire') },
                            {
                                title: t('vmList.colActions'),
                                key: 'actions',
                                width: 150,
                                render: (_: unknown, row: VmBackup) => canBackup ? <div className="table-actions">
                                    <Button size="small" icon={<IconRefresh />} onClick={() => setBackupRestore(row)}>{t('vmProt.restore')}</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setBackupDelete(row)}>{t('common.delete')}</Button>
                                </div> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <BackupPolicyCard
            api={api}
            node={node}
            vm={vm}
            policy={policy.data ?? null}
            loading={policy.loading}
            error={policy.error}
            canEdit={canBackup}
            onChanged={policy.refresh}
        />

        {snapCreateOpen && <CreateSnapshotDialog
            api={api}
            node={node}
            vm={vm}
            onClose={() => setSnapCreateOpen(false)}
            onAccepted={accepted => { setSnapCreateOpen(false); snapshots.refresh(); onAccepted?.(accepted); }}
        />}
        {snapRevert && <RevertSnapshotDialog
            api={api}
            node={node}
            vm={vm}
            snapshot={snapRevert}
            onClose={() => setSnapRevert(undefined)}
            onAccepted={accepted => { setSnapRevert(undefined); snapshots.refresh(); onAccepted?.(accepted); }}
        />}
        {snapDelete && <DeleteSnapshotDialog
            api={api}
            node={node}
            vm={vm}
            snapshot={snapDelete}
            onClose={() => setSnapDelete(undefined)}
            onAccepted={accepted => { setSnapDelete(undefined); snapshots.refresh(); onAccepted?.(accepted); }}
        />}
        {backupCreateOpen && <CreateBackupDialog
            api={api}
            node={node}
            vm={vm}
            onClose={() => setBackupCreateOpen(false)}
            onAccepted={accepted => { setBackupCreateOpen(false); backups.refresh(); onAccepted?.(accepted); }}
        />}
        {backupRestore && <RestoreBackupDialog
            api={api}
            node={node}
            vm={vm}
            backup={backupRestore}
            onClose={() => setBackupRestore(undefined)}
            onAccepted={accepted => { setBackupRestore(undefined); backups.refresh(); onAccepted?.(accepted); }}
        />}
        {backupDelete && <DeleteBackupDialog
            api={api}
            node={node}
            vm={vm}
            backup={backupDelete}
            onClose={() => setBackupDelete(undefined)}
            onAccepted={accepted => { setBackupDelete(undefined); backups.refresh(); onAccepted?.(accepted); }}
        />}
    </div>;
}

function BackupPolicyCard({ api, node, vm, policy, loading, error, canEdit, onChanged }: {
    api: ApiClient;
    node: string;
    vm: Vm;
    policy: VmBackupPolicy | null;
    loading: boolean;
    error: string;
    canEdit: boolean;
    onChanged: () => void;
}) {
    const { locale, t } = useI18n();
    const [enabled, setEnabled] = useState(policy?.enabled ?? false);
    const [intervalHours, setIntervalHours] = useState<number | string>(policy?.intervalHours ?? 24);
    const [retentionCount, setRetentionCount] = useState<number | string>(policy?.retentionCount ?? 7);
    const [retentionDays, setRetentionDays] = useState<number | string>(policy?.retentionDays ?? 30);
    const [busy, setBusy] = useState(false);
    const [actionError, setActionError] = useState('');

    useEffect(() => {
        setEnabled(policy?.enabled ?? false);
        setIntervalHours(policy?.intervalHours ?? 24);
        setRetentionCount(policy?.retentionCount ?? 7);
        setRetentionDays(policy?.retentionDays ?? 30);
    }, [policy]);

    async function save() {
        if (!canEdit || busy) return;
        setBusy(true);
        setActionError('');
        try {
            await api.upsertBackupPolicy(node, vm.name, {
                expectedUuid: vm.uuid,
                enabled,
                intervalHours: Math.max(1, Math.min(720, Math.round(Number(intervalHours) || 24))),
                retentionCount: Math.max(1, Math.min(100, Math.round(Number(retentionCount) || 7))),
                retentionDays: Math.max(1, Math.min(365, Math.round(Number(retentionDays) || 30))),
            });
            Toast.success(t('vmProt.policySaved'));
            onChanged();
        } catch (reason) {
            setActionError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    async function remove() {
        if (!canEdit || busy || !policy) return;
        setBusy(true);
        setActionError('');
        try {
            await api.deleteBackupPolicy(node, vm.name, vm.uuid);
            Toast.success(t('vmProt.policyRemoved'));
            onChanged();
        } catch (reason) {
            setActionError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <section className="panel" aria-label={t('vmProt.policyTitle')}>
        <div className="panel-heading">
            <h2><span className="panel-title-icon"><IconClock aria-hidden="true" /></span>{t('vmProt.policyTitle')}</h2>
            <RefreshButton loading={loading} onClick={onChanged} />
        </div>
        <div className="panel-body page-stack">
            <ErrorNotice message={error || actionError} />
            {policy && <dl className="detail-grid">
                <div><dt>{t('vmProt.nextRun')}</dt><dd>{policy.enabled ? formatDate(policy.nextRunAt, locale) : t('vmProt.paused')}</dd></div>
                <div><dt>{t('vmProt.lastRun')}</dt><dd>{policy.lastRunAt ? `${formatDate(policy.lastRunAt, locale)}（${policy.lastStatus ?? '—'}）` : t('vmProt.neverRun')}</dd></div>
            </dl>}
            <div className="form-grid">
                <Field label={t('vmProt.enablePolicy')} htmlFor="backup-policy-enabled">
                    <Switch id="backup-policy-enabled" checked={enabled} disabled={!canEdit || busy} onChange={setEnabled} />
                </Field>
                <Field label={t('vmProt.intervalLabel')} htmlFor="backup-policy-interval">
                    <InputNumber id="backup-policy-interval" min={1} max={720} precision={0} value={intervalHours} disabled={!canEdit || busy} onChange={setIntervalHours} />
                </Field>
                <Field label={t('vmProt.countLabel')} htmlFor="backup-policy-count">
                    <InputNumber id="backup-policy-count" min={1} max={100} precision={0} value={retentionCount} disabled={!canEdit || busy} onChange={setRetentionCount} />
                </Field>
                <Field label={t('vmProt.daysLabel')} htmlFor="backup-policy-days">
                    <InputNumber id="backup-policy-days" min={1} max={365} precision={0} value={retentionDays} disabled={!canEdit || busy} onChange={setRetentionDays} />
                </Field>
            </div>
            {canEdit && <div className="table-actions">
                <Button theme="solid" loading={busy} onClick={() => { void save(); }}>{t('vmProt.savePolicy')}</Button>
                {policy && <Button type="danger" loading={busy} onClick={() => { void remove(); }}>{t('vmProt.deletePolicy')}</Button>}
            </div>}
        </div>
    </section>;
}

function CreateSnapshotDialog({ api, node, vm, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [snapshotName, setSnapshotName] = useState(`snap-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '')}`);
    const [description, setDescription] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.createSnapshot(
                node,
                vm.name,
                { expectedUuid: vm.uuid, snapshotName: snapshotName.trim(), description: description.trim() || undefined },
                intent.key({ node, name: vm.name, uuid: vm.uuid, snapshotName: snapshotName.trim(), description: description.trim() }),
            );
            intent.reset();
            Toast.success(t('vmProt.snapCreated'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.snapDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('opsSecurity.dialogRuleSubmit')}>
        <Field label={t('vmProt.snapNameLabel')} htmlFor="snapshot-name" hint={t('vmProt.snapNameHint')}>
            <Input id="snapshot-name" value={snapshotName} maxLength={63} disabled={busy} onChange={setSnapshotName} />
        </Field>
        <Field label={t('vmProt.descOpt')} htmlFor="snapshot-desc">
            <Input id="snapshot-desc" value={description} maxLength={256} disabled={busy} onChange={setDescription} />
        </Field>
    </ActionDialog>;
}

function RevertSnapshotDialog({ api, node, vm, snapshot, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; snapshot: VmSnapshot; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.revertSnapshot(
                node,
                vm.name,
                snapshot.name,
                vm.uuid,
                intent.key({ node, name: vm.name, uuid: vm.uuid, snapshot: snapshot.name }),
            );
            intent.reset();
            Toast.success(t('vmProt.snapReverted'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.revertTitle', { name: snapshot.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmProt.revertSubmit')}>
        <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmProt.revertWarn', { vm: vm.name, snap: snapshot.name })} />
    </ActionDialog>;
}

function DeleteSnapshotDialog({ api, node, vm, snapshot, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; snapshot: VmSnapshot; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.deleteSnapshot(
                node,
                vm.name,
                snapshot.name,
                vm.uuid,
                intent.key({ node, name: vm.name, uuid: vm.uuid, snapshot: snapshot.name, op: 'delete' }),
            );
            intent.reset();
            Toast.success(t('vmProt.snapDeleted'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.delSnapTitle', { name: snapshot.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('ipam.submitDelete')}>
        <p>{t('vmProt.delSnapConfirm', { name: snapshot.name })}</p>
    </ActionDialog>;
}

function CreateBackupDialog({ api, node, vm, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [description, setDescription] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.createBackup(
                node,
                vm.name,
                { expectedUuid: vm.uuid, description: description.trim() || undefined },
                intent.key({ node, name: vm.name, uuid: vm.uuid, description: description.trim() }),
            );
            intent.reset();
            Toast.success(t('vmProt.backupCreated'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.backupDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmProt.backupDialogSubmit')}>
        <Field label={t('vmProt.backupDescOpt')} htmlFor="backup-desc">
            <Input id="backup-desc" value={description} maxLength={256} disabled={busy} onChange={setDescription} />
        </Field>
    </ActionDialog>;
}

function RestoreBackupDialog({ api, node, vm, backup, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; backup: VmBackup; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [force, setForce] = useState(false);
    const [start, setStart] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.restoreBackup(
                node,
                vm.name,
                backup.backupId,
                { expectedUuid: vm.uuid, force, start },
                intent.key({ node, name: vm.name, uuid: vm.uuid, backupId: backup.backupId, force, start }),
            );
            intent.reset();
            Toast.success(t('vmProt.backupRestored'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.restoreTitle', { id: backup.backupId.slice(0, 12) })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmProt.restoreSubmit')}>
        <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmProt.restoreWarn')} />
        <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>{t('vmProt.restoreForce')}</Checkbox>
        <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>{t('vmProt.restoreStart')}</Checkbox>
    </ActionDialog>;
}

function DeleteBackupDialog({ api, node, vm, backup, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; backup: VmBackup; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true);
        setError('');
        try {
            const accepted = await api.deleteBackup(
                node,
                vm.name,
                backup.backupId,
                vm.uuid,
                intent.key({ node, name: vm.name, uuid: vm.uuid, backupId: backup.backupId, op: 'delete' }),
            );
            intent.reset();
            Toast.success(t('vmProt.backupDeleted'));
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmProt.delBackupTitle', { id: backup.backupId.slice(0, 12) })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('ipam.submitDelete')}>
        <p>{t('vmProt.delBackupConfirm', { id: backup.backupId })}</p>
    </ActionDialog>;
}
