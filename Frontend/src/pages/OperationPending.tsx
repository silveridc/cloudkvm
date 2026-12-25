import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { apiPath, type ApiClient } from '../api';
import { useI18n, type MessageKey } from '../i18n';
import { Button, SideSheet, Table, Tag } from '../semi';
import { EmptyPanel, ErrorNotice, LoadingPanel, RefreshButton } from '../components';
import { formatDate } from '../format';
import { useResource } from '../hooks';
import { getUpload, reconcileUpload, type CursorPage } from '../management-api';
import ProvisioningDetails from './ProvisioningDetails';

interface PendingItem {
    id: string; target: string; state: string; revision: number; updatedAt: string; operationId?: string | null;
}
interface Props {
    api: ApiClient; node: string; kind: 'creation' | 'upload'; intentId?: string; onSelect: (id?: string) => void;
}
const stateKeys = new Set(['reserved', 'provisioning', 'quarantined', 'receiving', 'validated', 'publishing', 'unknown', 'ready', 'failed', 'cancelled']);

export default function OperationPending({ api, node, kind, onSelect, intentId }: Props) {
    const { locale, t } = useI18n();
    const stateLabel = (state: string) => t((stateKeys.has(state) ? `opPending.state.${state}` : 'opPending.state.unrecognized') as MessageKey);
    const [cursors, setCursors] = useState<string[]>([]);
    const after = cursors.at(-1);
    const load = useCallback(async (signal: AbortSignal) => {
        const query = new URLSearchParams({ kind, limit: '50' });
        if (after) query.set('after', after);
        return (await api.request<CursorPage<PendingItem>>(apiPath(node, '/operations/pending?' + query), 'GET', undefined, signal)).data;
    }, [api, node, kind, after]);
    const resource = useResource(load, 15000);
    const page = resource.error ? undefined : resource.data;
    const [busy, setBusy] = useState('');
    const [notice, setNotice] = useState('');
    const [error, setError] = useState('');
    const sending = useRef(false);
    const creation = kind === 'creation';
    async function checkUpload(item: PendingItem) {
        if (creation || sending.current || resource.loading || !page?.items.includes(item)) return;
        sending.current = true;
        setBusy(item.id);
        setError('');
        setNotice('');
        try {
            const latest = await getUpload(api, item.id);
            if (latest.uploadId !== item.id || latest.versionId !== item.target || latest.node.toLowerCase() !== node.toLowerCase()
                || latest.revision !== item.revision || latest.status.toLowerCase() !== item.state) {
                setNotice(t('opPending.changedNotice'));
                return;
            }
            const result = await reconcileUpload(api, latest);
            setNotice(t('opPending.reconcileNotice', { id: item.id, state: stateLabel(result.status.toLowerCase()) }));
        } catch {
            setError(t('opPending.reconcileError'));
        } finally {
            sending.current = false;
            setBusy('');
            resource.refresh();
        }
    }
    const columns: ColumnProps<PendingItem>[] = [
        { title: t(creation ? 'opPending.colCreation' : 'opPending.colUpload'), width: 290, render: (_, item) => <>
            <strong className="operation-reference">{item.target}</strong><span className="operation-reference muted mono">{item.id}</span>
        </> },
        { title: t('opPending.colState'), width: 120, render: (_, item) => <Tag color={['unknown', 'quarantined'].includes(item.state) ? 'orange' : 'blue'}>{stateLabel(item.state)}</Tag> },
        { title: t('opPending.colUpdated'), width: 180, render: (_, item) => formatDate(item.updatedAt, locale) },
        { title: t('opPending.colAction'), width: 210, render: (_, item) => creation ? <div className="table-actions">
            <Button theme="borderless" onClick={() => onSelect('intent-' + item.id)}>{t('opPending.viewEvidence')}</Button>
            {item.operationId && <Button theme="borderless" onClick={() => onSelect(item.operationId!)}>{t('opPending.taskLog')}</Button>}
        </div> : <Button theme="borderless" loading={busy === item.id} disabled={!!busy || resource.loading} onClick={() => { void checkUpload(item); }}>{t('opPending.checkReceipt')}</Button> },
    ];
    return <section className="panel">
        <div className="toolbar"><strong>{t(creation ? 'opPending.titleCreation' : 'opPending.titleUpload')}</strong><RefreshButton loading={resource.loading} onClick={resource.refresh} />
            <span className="muted">{t(creation ? 'opPending.hintCreation' : 'opPending.hintUpload')}</span>
        </div>
        <ErrorNotice message={resource.error ? t('opPending.loadError') : error} />
        {notice && !resource.error && <p className="panel-body operation-reference" role="status">{notice}</p>}
        {resource.loading && !page ? <LoadingPanel /> : page && <Table<PendingItem> rowKey="id" columns={columns} dataSource={page.items} pagination={false} scroll={{ x: 800 }}
            empty={<EmptyPanel title={t('opPending.emptyTitle')} description={t('opPending.emptyDesc')} />} />}
        <div className="toolbar"><span className="muted">{t('opPending.pageHint')}</span>
            {after && <Button disabled={!!busy || resource.loading} onClick={() => setCursors(current => current.slice(0, -1))}>{t('opPending.prevPage')}</Button>}
            <Button disabled={!!busy || resource.loading || !page?.nextCursor} onClick={() => { if (page?.nextCursor) setCursors(current => [...current, page.nextCursor!]); }}>{t('opPending.nextPage')}</Button>
        </div>
        <SideSheet title={t('common.provisioningIntentTitle')} visible={!!intentId} width="min(680px, 100vw)" motion={false} onCancel={() => onSelect('pending')}>
            {intentId && <ProvisioningDetails api={api} node={node} id={intentId} canTerminate={false} onOperation={onSelect} onChanged={resource.refresh} />}
        </SideSheet>
    </section>;
}
