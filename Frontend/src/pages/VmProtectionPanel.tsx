import { useCallback, useEffect, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Switch, Table, Tag, Toast } from '../semi';
import { IconClock, IconDelete, IconHistory, IconPlus, IconRefresh, IconSave } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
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
            description={configOnly
                ? '仅配置接管的虚拟机不支持快照与独立备份变更操作。'
                : '完全接管的虚拟机暂不支持快照与独立备份变更操作；仅原生受管虚拟机可创建、回滚或恢复。'}
        />}

        <section className="panel" aria-label="虚拟机快照">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconHistory aria-hidden="true" /></span>快照管理</h2>
                <div className="heading-actions">
                    {canSnapshot && <Button theme="solid" icon={<IconPlus />} onClick={() => setSnapCreateOpen(true)}>创建快照</Button>}
                    <RefreshButton loading={snapshots.loading} onClick={snapshots.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">基于 libvirt 域快照快速保存与回滚当前状态；仅原生受管虚拟机支持快照变更。</p>
                <ErrorNotice message={snapshots.error} />
                {snapshots.loading && !snapshots.data ? <LoadingPanel /> : (
                    <Table<VmSnapshot>
                        rowKey="name"
                        size="small"
                        pagination={false}
                        dataSource={snapshots.data ?? []}
                        empty={<span className="muted">暂无快照记录</span>}
                        scroll={{ x: 680 }}
                        columns={[
                            {
                                title: '快照名称',
                                dataIndex: 'name',
                                render: (name: string, row: VmSnapshot) => <span className="table-actions">
                                    <span className="mono">{name}</span>
                                    {row.isCurrent && <Tag size="small" color="green">当前</Tag>}
                                </span>,
                            },
                            { title: '状态', dataIndex: 'state', render: (value: string) => value || '—' },
                            { title: '父快照', dataIndex: 'parentName', render: (value: string) => value ? <span className="mono">{value}</span> : '—' },
                            { title: '备注', dataIndex: 'description', render: (value: string) => value || '—' },
                            { title: '创建时间', dataIndex: 'createdAt', render: (value: string) => formatDate(value) },
                            {
                                title: '操作',
                                key: 'actions',
                                width: 150,
                                render: (_: unknown, row: VmSnapshot) => canSnapshot ? <div className="table-actions">
                                    <Button size="small" icon={<IconRefresh />} onClick={() => setSnapRevert(row)}>回滚</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setSnapDelete(row)}>删除</Button>
                                </div> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label="独立磁盘备份">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconSave aria-hidden="true" /></span>独立备份</h2>
                <div className="heading-actions">
                    {canBackup && <Button theme="solid" icon={<IconPlus />} onClick={() => setBackupCreateOpen(true)}>立即备份</Button>}
                    <RefreshButton loading={backups.loading} onClick={backups.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">通过 qemu-img 导出独立 qcow2 副本并校验 SHA-256；开启删除保护的虚拟机将阻止覆盖恢复。</p>
                <ErrorNotice message={backups.error} />
                {backups.loading && !backups.data ? <LoadingPanel /> : (
                    <Table<VmBackup>
                        rowKey="backupId"
                        size="small"
                        pagination={false}
                        dataSource={backups.data ?? []}
                        empty={<span className="muted">暂无备份副本</span>}
                        scroll={{ x: 820 }}
                        columns={[
                            {
                                title: '备份 ID',
                                dataIndex: 'backupId',
                                render: (value: string, row: VmBackup) => <span className="table-actions">
                                    <CopyValue value={value} label="备份 ID" display={value.slice(0, 12)} />
                                    {row.policyId && <Tag size="small" color="blue">定时</Tag>}
                                </span>,
                            },
                            { title: '大小', dataIndex: 'sizeBytes', render: (value: number) => formatBytes(value) },
                            {
                                title: 'SHA-256',
                                dataIndex: 'diskSha256',
                                render: (value: string) => <CopyValue value={value} label="SHA-256" display={value.slice(0, 12)} />,
                            },
                            { title: '备注', dataIndex: 'description', render: (value: string) => value || '—' },
                            { title: '创建者', dataIndex: 'actorName' },
                            { title: '创建时间', dataIndex: 'createdAt', render: (value: string) => formatDate(value) },
                            { title: '过期时间', dataIndex: 'expiresAt', render: (value?: string | null) => value ? formatDate(value) : '永久保留' },
                            {
                                title: '操作',
                                key: 'actions',
                                width: 150,
                                render: (_: unknown, row: VmBackup) => canBackup ? <div className="table-actions">
                                    <Button size="small" icon={<IconRefresh />} onClick={() => setBackupRestore(row)}>恢复</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setBackupDelete(row)}>删除</Button>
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
            Toast.success('定时备份策略已保存');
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
            Toast.success('定时备份策略已移除');
            onChanged();
        } catch (reason) {
            setActionError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <section className="panel" aria-label="定时备份策略">
        <div className="panel-heading">
            <h2><span className="panel-title-icon"><IconClock aria-hidden="true" /></span>定时备份策略</h2>
            <RefreshButton loading={loading} onClick={onChanged} />
        </div>
        <div className="panel-body page-stack">
            <ErrorNotice message={error || actionError} />
            {policy && <dl className="detail-grid">
                <div><dt>下次执行</dt><dd>{policy.enabled ? formatDate(policy.nextRunAt) : '已暂停'}</dd></div>
                <div><dt>上次执行</dt><dd>{policy.lastRunAt ? `${formatDate(policy.lastRunAt)}（${policy.lastStatus ?? '—'}）` : '尚未执行'}</dd></div>
            </dl>}
            <div className="form-grid">
                <Field label="启用定时备份" htmlFor="backup-policy-enabled">
                    <Switch id="backup-policy-enabled" checked={enabled} disabled={!canEdit || busy} onChange={setEnabled} />
                </Field>
                <Field label="执行间隔（小时）" htmlFor="backup-policy-interval">
                    <InputNumber id="backup-policy-interval" min={1} max={720} precision={0} value={intervalHours} disabled={!canEdit || busy} onChange={setIntervalHours} />
                </Field>
                <Field label="最多保留份数" htmlFor="backup-policy-count">
                    <InputNumber id="backup-policy-count" min={1} max={100} precision={0} value={retentionCount} disabled={!canEdit || busy} onChange={setRetentionCount} />
                </Field>
                <Field label="保留天数" htmlFor="backup-policy-days">
                    <InputNumber id="backup-policy-days" min={1} max={365} precision={0} value={retentionDays} disabled={!canEdit || busy} onChange={setRetentionDays} />
                </Field>
            </div>
            {canEdit && <div className="table-actions">
                <Button theme="solid" loading={busy} onClick={() => { void save(); }}>保存策略</Button>
                {policy && <Button type="danger" loading={busy} onClick={() => { void remove(); }}>删除策略</Button>}
            </div>}
        </div>
    </section>;
}

function CreateSnapshotDialog({ api, node, vm, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('快照创建任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`创建快照 · ${vm.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认创建">
        <Field label="快照名称" htmlFor="snapshot-name" hint="字母或数字开头，支持字母、数字、_、.、-，最长 63 位。">
            <Input id="snapshot-name" value={snapshotName} maxLength={63} disabled={busy} onChange={setSnapshotName} />
        </Field>
        <Field label="备注（可选）" htmlFor="snapshot-desc">
            <Input id="snapshot-desc" value={description} maxLength={256} disabled={busy} onChange={setDescription} />
        </Field>
    </ActionDialog>;
}

function RevertSnapshotDialog({ api, node, vm, snapshot, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; snapshot: VmSnapshot; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('快照回滚任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`回滚快照 · ${snapshot.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认回滚">
        <Banner type="warning" fullMode={false} closeIcon={null} description={`将虚拟机 ${vm.name} 的状态回滚到快照 ${snapshot.name}，此后的未保存更改可能丢失。`} />
    </ActionDialog>;
}

function DeleteSnapshotDialog({ api, node, vm, snapshot, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; snapshot: VmSnapshot; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('快照删除任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`删除快照 · ${snapshot.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认删除">
        <p>确认删除快照 <strong className="mono">{snapshot.name}</strong>？此操作不可撤销。</p>
    </ActionDialog>;
}

function CreateBackupDialog({ api, node, vm, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('备份任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`立即备份 · ${vm.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="开始备份">
        <Field label="备份备注（可选）" htmlFor="backup-desc">
            <Input id="backup-desc" value={description} maxLength={256} disabled={busy} onChange={setDescription} />
        </Field>
    </ActionDialog>;
}

function RestoreBackupDialog({ api, node, vm, backup, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; backup: VmBackup; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('备份恢复任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`恢复备份 · ${backup.backupId.slice(0, 12)}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认恢复">
        <Banner type="warning" fullMode={false} closeIcon={null} description="将使用此备份覆盖当前系统盘；若虚拟机开启了删除保护，宿主将拒绝覆盖恢复。" />
        <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>若虚拟机正在运行，先强制断电</Checkbox>
        <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>恢复完成后自动启动虚拟机</Checkbox>
    </ActionDialog>;
}

function DeleteBackupDialog({ api, node, vm, backup, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; backup: VmBackup; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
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
            Toast.success('备份删除任务已受理');
            onAccepted(accepted);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`删除备份 · ${backup.backupId.slice(0, 12)}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认删除">
        <p>确认删除备份 <strong className="mono">{backup.backupId}</strong>？宿主仅删除经过校验的受管备份文件。</p>
    </ActionDialog>;
}
