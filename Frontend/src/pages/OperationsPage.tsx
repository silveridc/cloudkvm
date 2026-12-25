import { useCallback, useEffect, useRef, useState } from 'react';
import { Banner, Button, Input, Select, SideSheet, Table } from '../semi';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, isTerminal } from '../api';
import { useI18n } from '../i18n';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, OperationBadge, RefreshButton, SectionHeading } from '../components';
import { formatDate, getOperationLabel, operationLabels } from '../format';
import { useResource } from '../hooks';
import type { Operation, OperationFilters, OperationSummary } from '../types';
import OperationTimeline from './OperationTimeline';
import OperationPending from './OperationPending';
import ProvisioningDetails from './ProvisioningDetails';
import OperationCancel from './OperationCancel';
import BatchPowerDetails from './BatchPowerDetails';
import './vm-task-workflow.css';

function OperationDetails({ api, node, id, onSelect, onChanged }: { api: ApiClient; node: string; id: string; onSelect: (id: string) => void; onChanged: () => void }) {
    const { locale, t } = useI18n();
    const [operation, setOperation] = useState<Operation>();
    const [expiredIntent, setExpiredIntent] = useState('');
    const [error, setError] = useState('');
    const [polling, setPolling] = useState(true);
    const [revision, setRevision] = useState(0);
    const activePoll = useRef<AbortController | undefined>(undefined);
    useEffect(() => {
        const controller = new AbortController();
        activePoll.current = controller;
        let timer: ReturnType<typeof setTimeout> | undefined;
        setError('');
        setExpiredIntent('');
        setPolling(true);
        const poll = async () => {
            if (controller.signal.aborted) return;
            try {
                const result = await api.operation(node, id, 0, controller.signal);
                if (controller.signal.aborted) return;
                if (result.node.toLowerCase() !== node.toLowerCase() || result.id !== id) throw new Error(t('operations.recordMismatch'));
                setOperation(result);
                if (isTerminal(result)) { setPolling(false); return; }
                timer = setTimeout(() => { void poll(); }, 2000);
            } catch (reason) {
                if (controller.signal.aborted) return;
                setOperation(undefined);
                setPolling(false);
                const data = reason instanceof ApiError && reason.httpStatus === 404 ? reason.details : null;
                if (data && typeof data === 'object' && 'provisioningIntentId' in data && typeof data.provisioningIntentId === 'string'
                    && /^[a-f0-9]{32}$/.test(data.provisioningIntentId)) {
                    setExpiredIntent(data.provisioningIntentId);
                } else {
                    setError(t('operations.loadError'));
                }
            }
        };
        void poll();
        return () => { controller.abort(); if (timer) clearTimeout(timer); };
    }, [api, node, id, revision, t]);
    const refresh = () => { activePoll.current?.abort(); setRevision(value => value + 1); };
    return <div className="page-stack">
        <ErrorNotice message={error} />
        {error && <Button onClick={() => setRevision(value => value + 1)}>{t('operations.retryDetails')}</Button>}
        {!operation && polling && <LoadingPanel />}
        {expiredIntent && <>
            <Banner type="info" fullMode={false} closeIcon={null} description={t('operations.expiredIntentBanner')} />
            <ProvisioningDetails api={api} node={node} id={expiredIntent} canTerminate={false} />
        </>}
        {operation && <>
            <div className="detail-heading"><h2>{operation.type === 'vm.power.batch' ? t('operations.batchPowerTitle') : Object.hasOwn(operationLabels, operation.type) ? getOperationLabel(operation.type, locale) : t('operations.otherOp')}</h2><div className="table-actions"><OperationBadge status={operation.status} /><Button aria-label={t('operations.refreshDetailsAria')} onClick={refresh}>{t('operations.refreshDetails')}</Button></div></div>
            <OperationCancel key={node + ':' + id} api={api} node={node} operation={operation} onChanged={result => {
                activePoll.current?.abort();
                if (result) { setOperation(result); setPolling(false); } else setRevision(value => value + 1);
                onChanged();
            }} />
            {polling && <p role="status" className="muted">{t('operations.trackingHint')}</p>}
            {operation.provisioningIntentId && <Button onClick={() => onSelect('intent-' + operation.provisioningIntentId)}>{t('operations.viewEvidence')}</Button>}
            <OperationTimeline operation={operation} />
            {operation.type === 'vm.power.batch' && <BatchPowerDetails operation={operation} />}
            <dl className="operation-details">
                <dt>{t('operations.id')}</dt><dd className="mono">{operation.id}</dd>
                <dt>{t('operations.nodeTarget')}</dt><dd>{operation.node} / {operation.target || t('operations.notProvided')}</dd>
                <dt>{t('operations.actorSnapshot')}</dt><dd>{operation.actor ? [operation.actor.displayName || operation.actor.userName, operation.actor.id, operation.actor.role].join(' · ') : t('operations.actorLegacyMissing')}</dd>
                <dt>{t('operations.createdAt')}</dt><dd>{formatDate(operation.createdAt, locale)}</dd>
                <dt>{t('operations.startedAt')}</dt><dd>{operation.startedAt ? formatDate(operation.startedAt, locale) : t('operations.notProvided')}</dd>
                <dt>{t(operation.status === 'aborted' ? 'operations.abortedAt' : 'operations.completedAt')}</dt><dd>{operation.completedAt ? formatDate(operation.completedAt, locale) : polling ? t('operations.notCompleted') : t('operations.notProvided')}</dd>
                <dt>{t('operations.statusCode')}</dt><dd>{operation.grpcStatusCode || t('operations.notProvided')}</dd>
            </dl>
            {isTerminal(operation) && <section><h3>{t('operations.resultTitle')}</h3>
                {operation.error ? <ErrorNotice message={operation.error} /> : <p className="muted">{t(operation.status === 'cancelled' ? 'operations.resultCancelled' : operation.status === 'succeeded' ? 'operations.resultSucceeded' : 'operations.resultFailed')}{t('operations.resultSuffix')}</p>}
            </section>}
        </>}
    </div>;
}

interface OperationHistoryProps { api: ApiClient; node: string; filters?: OperationFilters; onSelect?: (id: string) => void; compact?: boolean; refreshRevision?: number }

export function OperationHistory(props: OperationHistoryProps) {
    const { node, filters = {} } = props;
    return <OperationHistoryPage key={JSON.stringify([node, filters.status, filters.type, filters.target, filters.actorId, filters.from, filters.to])} {...props} />;
}

function OperationHistoryPage({ api, node, filters = {}, onSelect, compact = false, refreshRevision = 0 }: OperationHistoryProps) {
    const { locale, t } = useI18n();
    const [cursors, setCursors] = useState<string[]>([]);
    const [expired, setExpired] = useState(false);
    const navigating = useRef(false);
    const cursor = cursors.at(-1);
    const filterKey = JSON.stringify(filters);
    const load = useCallback(async (signal: AbortSignal) => {
        // A refreshed page carries its cursor so previous-page data is never actionable.
        const query: OperationFilters = JSON.parse(filterKey);
        try {
            const page = await api.operationsPage(node, query, cursor, signal);
            if (page.items.some(item => item.node.toLowerCase() !== node.toLowerCase())) throw new Error(t('operations.nodeMismatch'));
            return { cursor, refreshRevision, page, error: '' };
        } catch (reason) {
            if (reason instanceof ApiError && reason.httpStatus === 409 && !signal.aborted) setExpired(true);
            return { cursor, refreshRevision, page: undefined, error: errorMessage(reason) };
        }
    }, [api, node, filterKey, cursor, refreshRevision, t]);
    const resource = useResource(load, compact || expired ? 0 : 5000);
    const result = resource.data && resource.data.cursor === cursor && resource.data.refreshRevision === refreshRevision ? resource.data : undefined;
    const data = result?.page;
    const error = result?.error || resource.error;
    const loading = resource.loading || !result;
    useEffect(() => { if (!loading) navigating.current = false; }, [loading]);
    const navigate = (next: string[]) => {
        if (navigating.current || loading) return;
        navigating.current = true; setExpired(false); setCursors(next);
    };
    const nextCursor = data?.nextCursor;
    const canGoEarlier = !loading && !error && !expired && data?.hasMore && nextCursor && nextCursor !== cursor && !cursors.includes(nextCursor);
    const columns: ColumnProps<OperationSummary & { provisioningIntentId?: string | null }>[] = [
        { title: t('operations.colOp'), width: 150, render: (_, item) => item.type === 'vm.power.batch' ? t('operations.batchPowerTitle') : getOperationLabel(item.type, locale) },
        { title: t('operations.colStatus'), width: 110, render: (_, item) => <OperationBadge status={item.status} /> },
        { title: t('operations.colTarget'), dataIndex: 'target' },
        { title: t('operations.colActor'), width: 140, render: (_, item) => item.actor?.displayName || item.actor?.userName || t('operations.notProvided') },
        { title: t('operations.colTimes'), width: 210, render: (_, item) => <span>{formatDate(item.createdAt, locale)}<small className="muted"> / {item.startedAt ? formatDate(item.startedAt, locale) : t('operations.notProvided')}</small></span> },
        { title: t('operations.colDetails'), width: compact ? 90 : 160, render: (_, item) => <div className="table-actions">
            <Button theme="borderless" onClick={() => onSelect?.(item.id)}>{t('operations.view')}</Button>
            {!compact && item.provisioningIntentId && <Button theme="borderless" onClick={() => onSelect?.('intent-' + item.provisioningIntentId)}>{t('operations.evidence')}</Button>}
        </div> },
    ];
    const pageLabel = t(compact ? 'operations.compactTitle' : cursor ? 'operations.historyTitle' : 'operations.latestTitle');
    return <section className="panel"><div className="toolbar"><span>{t('operations.pageCount', { title: pageLabel, count: data?.items.length ?? '—' })}</span>{compact ? <Button aria-label={t('operations.refreshRelatedAria')} loading={loading} theme="borderless" onClick={resource.refresh}>{t('common.refresh')}</Button> : <RefreshButton loading={loading} onClick={resource.refresh} />}</div><ErrorNotice message={error} />
        {expired && <Banner type="warning" fullMode={false} closeIcon={null} description={<span>{t('operations.cursorExpired')}<Button disabled={loading} onClick={() => { navigate([]); resource.refresh(); }}>{t('operations.backToLatestFull')}</Button></span>} />}
        {loading && !data ? <LoadingPanel /> : !error && <Table<OperationSummary> rowKey="id" columns={columns} dataSource={data?.items || []} pagination={false} scroll={{ x: compact ? 930 : 1000 }} empty={<EmptyPanel title={t('operations.emptyTitle')} description={t(data?.hasMore ? 'operations.emptyHasMore' : 'operations.emptyDone')} />} />}
        {data?.scanLimitReached && <p className="muted panel-body">{t('operations.scanLimit')}</p>}
        <div className="toolbar"><span className="muted">{t('operations.retentionHint')}</span><div className="table-actions">{cursor && <><Button disabled={loading} onClick={() => navigate([])}>{t('operations.backToLatest')}</Button><Button disabled={loading} onClick={() => navigate(cursors.slice(0, -1))}>{t('operations.prevPage')}</Button></>}<Button disabled={!canGoEarlier} onClick={() => { if (canGoEarlier && nextCursor) navigate([...cursors, nextCursor]); }}>{t('operations.earlier')}</Button></div></div>
    </section>;
}

export default function OperationsPage({ api, node, operationId, onSelect }: { api: ApiClient; node: string; operationId?: string; onSelect: (id?: string) => void }) {
    const { locale, t } = useI18n();
    const [draft, setDraft] = useState({ status: '', type: '', target: '', actorId: '', from: '', to: '' });
    const [filters, setFilters] = useState<OperationFilters>({});
    const [error, setError] = useState('');
    const [filterRevision, setFilterRevision] = useState(0);
    const [historyRevision, setHistoryRevision] = useState(0);
    const [appliedDraft, setAppliedDraft] = useState(JSON.stringify(draft));
    function apply() {
        setError('');
        try {
            const next: OperationFilters = { ...draft, target: draft.target.trim(), actorId: draft.actorId.trim() };
            for (const key of ['from', 'to'] as const) if (draft[key]) { const date = new Date(draft[key]); if (Number.isNaN(date.getTime())) throw new Error(t('operations.invalidDate')); next[key] = date.toISOString(); }
            if (next.from && next.to && next.from > next.to) throw new Error(t('operations.invalidRange'));
            setFilters(next);
            setAppliedDraft(JSON.stringify(draft));
            setFilterRevision(value => value + 1);
        } catch (reason) { setError(errorMessage(reason)); }
    }
    const intentId = /^intent-([a-f0-9]{32})$/.exec(operationId || '')?.[1];
    const pending = operationId === 'pending' || !!intentId;
    const uploads = operationId === 'pending-uploads';
    const typeOptions = [
        { value: '', label: t('operations.allTypes') },
        ...Object.keys(operationLabels).map(value => ({ value, label: getOperationLabel(value, locale) })),
        { value: 'vm.power.batch', label: t('operations.batchPowerTitle') },
    ];
    return <div className="page-stack"><SectionHeading title={t('operations.title')} description={t('operations.description')} />
        <nav className="operation-views" aria-label={t('operations.viewsAria')}>
            <Button theme={!pending && !uploads ? 'solid' : 'light'} aria-pressed={!pending && !uploads} onClick={() => onSelect()}>{t('operations.tabHistory')}</Button>
            <Button theme={pending ? 'solid' : 'light'} aria-pressed={pending} onClick={() => onSelect('pending')}>{t('operations.tabPendingCreation')}</Button>
            <Button theme={uploads ? 'solid' : 'light'} aria-pressed={uploads} onClick={() => onSelect('pending-uploads')}>{t('operations.tabPendingUpload')}</Button>
        </nav>
        {pending || uploads ? <OperationPending key={node + ':' + uploads} api={api} node={node} kind={uploads ? 'upload' : 'creation'} intentId={intentId} onSelect={onSelect} /> : <>
        <form className="panel panel-body operation-filters" onSubmit={event => { event.preventDefault(); apply(); }}>
            <div className="form-grid">
                <div className="form-field"><label id="operation-status-label" htmlFor="operation-status">{t('operations.filterStatus')}</label><Select id="operation-status" aria-labelledby="operation-status-label" value={draft.status} optionList={[{ value: '', label: t('operations.allStatuses') }, ...(['queued', 'running', 'succeeded', 'failed', 'aborted', 'cancelled'] as const).map(value => ({ value, label: t(`op.status.${value}`) }))]} onChange={value => setDraft(current => ({ ...current, status: String(value) }))} /></div>
                <div className="form-field"><label id="operation-type-label" htmlFor="operation-type">{t('operations.filterType')}</label><Select id="operation-type" aria-labelledby="operation-type-label" value={draft.type} optionList={typeOptions} onChange={value => setDraft(current => ({ ...current, type: String(value) }))} /></div>
                <Field label={t('operations.filterTarget')} htmlFor="operation-target"><Input id="operation-target" aria-label={t('operations.filterTarget')} placeholder={t('operations.filterTargetPlaceholder')} value={draft.target} onChange={target => setDraft(current => ({ ...current, target }))} showClear /></Field>
                <Field label={t('operations.filterActor')} htmlFor="operation-actor"><Input id="operation-actor" aria-label={t('operations.filterActor')} placeholder={t('operations.filterActorPlaceholder')} value={draft.actorId} onChange={actorId => setDraft(current => ({ ...current, actorId }))} showClear /></Field>
                <Field label={t('operations.filterFrom')} htmlFor="operation-from"><input id="operation-from" type="datetime-local" aria-label={t('operations.filterFrom')} value={draft.from} onChange={event => setDraft(current => ({ ...current, from: event.target.value }))} /></Field>
                <Field label={t('operations.filterTo')} htmlFor="operation-to"><input id="operation-to" type="datetime-local" aria-label={t('operations.filterTo')} value={draft.to} onChange={event => setDraft(current => ({ ...current, to: event.target.value }))} /></Field>
            </div>
            <div className="operation-filter-actions"><div className="table-actions"><Button htmlType="submit" theme="solid">{t('operations.applyFilters')}</Button><Button onClick={() => {
                const empty = { status: '', type: '', target: '', actorId: '', from: '', to: '' };
                setDraft(empty); setAppliedDraft(JSON.stringify(empty)); setFilters({}); setError(''); setFilterRevision(value => value + 1);
            }}>{t('operations.clearFilters')}</Button></div><p className="muted" role="status">{t(JSON.stringify(draft) !== appliedDraft ? 'operations.filtersDirty' : 'operations.filtersClean')}{t('operations.tzHint')}</p></div>
            <ErrorNotice message={error} />
        </form>
        <OperationHistory key={`${node}:${filterRevision}`} api={api} node={node} filters={filters} onSelect={onSelect} refreshRevision={historyRevision} />
        <SideSheet title={t('operations.detailsTitle')} placement="right" visible={Boolean(operationId)} onCancel={() => onSelect(undefined)} width="min(680px, 100vw)" motion={false}>
            {operationId && <OperationDetails key={node + ':' + operationId} api={api} node={node} id={operationId} onSelect={onSelect} onChanged={() => setHistoryRevision(value => value + 1)} />}
        </SideSheet>
        </>}
    </div>;
}
