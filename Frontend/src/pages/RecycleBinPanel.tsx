import { useCallback, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Table, Tag } from '../semi';
import { IconArrowLeft, IconDelete, IconRefresh } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import type { AcceptedOperation, VmRecycleBinItem } from '../types';
import { ActionDialog, EmptyPanel, ErrorNotice, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { useIntentKey, useResource } from '../hooks';
import { useI18n, type MessageKey } from '../i18n';

interface RecycleBinPanelProps {
    api: ApiClient;
    node: string;
    actor: AdminActor;
    canManage: boolean;
    onBack: () => void;
    onAccepted: (accepted: AcceptedOperation) => void;
}

function formatRemaining(expiresAt: string, t: (key: MessageKey, params?: Record<string, string | number>) => string): string {
    const ms = new Date(expiresAt).getTime() - Date.now();
    if (Number.isNaN(ms)) return '—';
    if (ms <= 0) return t('recycle.expired');
    const hours = Math.floor(ms / 3_600_000);
    if (hours >= 24) return t('recycle.remainingDays', { d: Math.floor(hours / 24), h: hours % 24 });
    const minutes = Math.max(1, Math.floor((ms % 3_600_000) / 60_000));
    return t('recycle.remainingHours', { h: hours, m: minutes });
}

export default function RecycleBinPanel({ api, node, actor, canManage, onBack, onAccepted }: RecycleBinPanelProps) {
    const { locale, t } = useI18n();
    const [includeHistory, setIncludeHistory] = useState(false);
    const load = useCallback((signal: AbortSignal) => api.recycleBin(node, includeHistory, signal), [api, node, includeHistory]);
    const resource = useResource(load, 30_000, hasPermission(actor, 'vm.read'));
    const canDelete = canManage && hasPermission(actor, 'vm.delete');

    const [restoreTarget, setRestoreTarget] = useState<VmRecycleBinItem>();
    const [purgeTarget, setPurgeTarget] = useState<VmRecycleBinItem>();

    const columns: ColumnProps<VmRecycleBinItem>[] = [
        { title: t('vmList.colVm'), dataIndex: 'vmName', width: 220, render: (_, item) => <div><strong>{item.vmName}</strong><div className="mono muted">{item.vmUuid.slice(0, 8)}</div></div> },
        { title: t('recycle.colIp'), dataIndex: 'primaryIp', width: 150, render: (_, item) => <span className="mono">{item.primaryIp || '—'}</span> },
        { title: t('vmList.colState'), dataIndex: 'state', width: 110, render: (_, item) => <Tag color={item.state === 'recycled' ? 'orange' : item.state === 'restored' ? 'green' : item.state === 'purged' ? 'grey' : 'red'}>{item.state}</Tag> },
        { title: t('recycle.colExpires'), dataIndex: 'expiresAt', width: 150, render: (_, item) => item.state === 'recycled' ? formatRemaining(item.expiresAt, t) : '—' },
        { title: t('recycle.colRecycledAt'), dataIndex: 'recycledAt', width: 180, render: (_, item) => new Date(item.recycledAt).toLocaleString(locale) },
        { title: t('vmList.colActions'), key: 'actions', width: 190, render: (_, item) => <div className="table-actions">
            {canDelete && item.state === 'recycled' && <>
                <Button theme="borderless" size="small" icon={<IconRefresh />} onClick={() => setRestoreTarget(item)}>{t('recycle.restore')}</Button>
                <Button theme="borderless" size="small" type="danger" icon={<IconDelete />} onClick={() => setPurgeTarget(item)}>{t('recycle.purge')}</Button>
            </>}
        </div> },
    ];

    return <div className="page-stack">
        <div className="detail-heading">
            <Button theme="borderless" icon={<IconArrowLeft />} onClick={onBack}>{t('vmList.backToList')}</Button>
            <RefreshButton loading={resource.loading} onClick={resource.refresh} />
        </div>
        <SectionHeading title={t('recycle.title')} description={t('recycle.desc', { node })}>
            <Checkbox checked={includeHistory} onChange={event => setIncludeHistory(Boolean(event.target.checked))}>{t('recycle.showHistory')}</Checkbox>
        </SectionHeading>
        <ErrorNotice message={resource.error} />
        <section className="panel">
            {resource.loading && !resource.data ? <LoadingPanel />
                : <Table<VmRecycleBinItem> rowKey="id" columns={columns} dataSource={resource.data || []} pagination={{ pageSize: 10 }} empty={<EmptyPanel title={t('recycle.emptyTitle')} description={t('recycle.emptyDesc')} />} />}
        </section>
        {restoreTarget && <RestoreDialog api={api} node={node} item={restoreTarget} onCancel={() => setRestoreTarget(undefined)} onAccepted={reply => { setRestoreTarget(undefined); onAccepted(reply); }} />}
        {purgeTarget && <PurgeDialog api={api} node={node} item={purgeTarget} onCancel={() => setPurgeTarget(undefined)} onAccepted={reply => { setPurgeTarget(undefined); onAccepted(reply); }} />}
    </div>;
}

function RestoreDialog({ api, node, item, onCancel, onAccepted }: { api: ApiClient; node: string; item: VmRecycleBinItem; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [start, setStart] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();

    async function submit() {
        if (sending.current) return;
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = await api.restoreRecycledVm(node, item.id, start, intent.key({ node, id: item.id, start }));
            intent.reset();
            onAccepted(reply);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }

    return <ActionDialog visible title={t('recycle.restoreTitle', { name: item.vmName })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('recycle.restoreSubmit')}>
        <Banner type="info" fullMode={false} closeIcon={null} description={t('recycle.restoreInfo', { name: item.vmName, uuid: item.vmUuid.slice(0, 8), ip: item.primaryIp || '—' })} />
        <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>{t('recycle.restoreStart')}</Checkbox>
    </ActionDialog>;
}

function PurgeDialog({ api, node, item, onCancel, onAccepted }: { api: ApiClient; node: string; item: VmRecycleBinItem; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [deleteStorage, setDeleteStorage] = useState(item.ownershipKind !== 'fullAdopted');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();

    async function submit() {
        if (sending.current) return;
        sending.current = true; setBusy(true); setError('');
        try {
            const reply = await api.purgeRecycledVm(node, item.id, deleteStorage, intent.key({ node, id: item.id, deleteStorage }));
            intent.reset();
            onAccepted(reply);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }

    return <ActionDialog visible title={t('recycle.purgeTitle', { name: item.vmName })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmDel.submitPermanent')} danger>
        <Banner type="danger" fullMode={false} closeIcon={null} description={t('recycle.purgeWarn')} />
        <Checkbox checked={deleteStorage} disabled={busy} onChange={event => setDeleteStorage(Boolean(event.target.checked))}>{t('recycle.purgeStorage')}</Checkbox>
    </ActionDialog>;
}
