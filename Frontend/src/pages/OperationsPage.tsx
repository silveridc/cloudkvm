import { useCallback, useEffect, useRef, useState } from 'react';
import { Banner, Button, Input, Select, SideSheet, Table } from '../semi';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, isTerminal } from '../api';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, OperationBadge, RefreshButton, SectionHeading } from '../components';
import { formatDate, operationLabels } from '../format';
import { useResource } from '../hooks';
import type { Operation, OperationFilters, OperationSummary } from '../types';
import OperationTimeline from './OperationTimeline';
import OperationPending from './OperationPending';
import ProvisioningDetails from './ProvisioningDetails';
import OperationCancel from './OperationCancel';
import BatchPowerDetails from './BatchPowerDetails';
import './vm-task-workflow.css';

function OperationDetails({ api, node, id, onSelect, onChanged }: { api: ApiClient; node: string; id: string; onSelect: (id: string) => void; onChanged: () => void }) {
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
                if (result.node.toLowerCase() !== node.toLowerCase() || result.id !== id) throw new Error('记录不匹配');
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
                    setError('无法读取任务，记录可能已过期或当前无权查看。');
                }
            }
        };
        void poll();
        return () => { controller.abort(); if (timer) clearTimeout(timer); };
    }, [api, node, id, revision]);
    const refresh = () => { activePoll.current?.abort(); setRevision(value => value + 1); };
    return <div className="page-stack">
        <ErrorNotice message={error} />
        {error && <Button onClick={() => setRevision(value => value + 1)}>重试获取详情</Button>}
        {!operation && polling && <LoadingPanel />}
        {expiredIntent && <>
            <Banner type="info" fullMode={false} closeIcon={null} description="任务日志已不可用。可继续核对关联的持久创建记录。" />
            <ProvisioningDetails api={api} node={node} id={expiredIntent} canTerminate={false} />
        </>}
        {operation && <>
            <div className="detail-heading"><h2>{operation.type === 'vm.power.batch' ? '批量电源操作' : operationLabels[operation.type] || '其他操作'}</h2><div className="table-actions"><OperationBadge status={operation.status} /><Button aria-label="刷新操作详情" onClick={refresh}>刷新详情</Button></div></div>
            <OperationCancel key={node + ':' + id} api={api} node={node} operation={operation} onChanged={result => {
                activePoll.current?.abort();
                if (result) { setOperation(result); setPolling(false); } else setRevision(value => value + 1);
                onChanged();
            }} />
            {polling && <p role="status" className="muted">正在跟踪任务，每 2 秒更新。可刷新页面继续跟踪。</p>}
            {operation.provisioningIntentId && <Button onClick={() => onSelect('intent-' + operation.provisioningIntentId)}>查看创建业务证据</Button>}
            <OperationTimeline operation={operation} />
            {operation.type === 'vm.power.batch' && <BatchPowerDetails operation={operation} />}
            <dl className="operation-details">
                <dt>操作编号</dt><dd className="mono">{operation.id}</dd>
                <dt>节点 / 目标</dt><dd>{operation.node} / {operation.target || '未提供'}</dd>
                <dt>操作人（历史快照）</dt><dd>{operation.actor ? [operation.actor.displayName || operation.actor.userName, operation.actor.id, operation.actor.role].join(' · ') : '旧记录未提供'}</dd>
                <dt>创建时间</dt><dd>{formatDate(operation.createdAt)}</dd>
                <dt>Worker 开始处理</dt><dd>{operation.startedAt ? formatDate(operation.startedAt) : '未提供'}</dd>
                <dt>{operation.status === 'aborted' ? '发现中止' : '完成时间'}</dt><dd>{operation.completedAt ? formatDate(operation.completedAt) : polling ? '尚未完成' : '未提供'}</dd>
                <dt>状态码</dt><dd>{operation.grpcStatusCode || '未提供'}</dd>
            </dl>
            {isTerminal(operation) && <section><h3>执行结果</h3>
                {operation.error ? <ErrorNotice message={operation.error} /> : <p className="muted">{operation.status === 'cancelled' ? '排队任务已取消，尚未开始执行。' : operation.status === 'succeeded' ? '任务执行完成。' : '任务未成功完成。'}请以业务记录核对资源状态。</p>}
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
            if (page.items.some(item => item.node.toLowerCase() !== node.toLowerCase())) throw new Error('任务列表的节点身份不匹配，请重新选择节点并刷新。');
            return { cursor, refreshRevision, page, error: '' };
        } catch (reason) {
            if (reason instanceof ApiError && reason.httpStatus === 409 && !signal.aborted) setExpired(true);
            return { cursor, refreshRevision, page: undefined, error: errorMessage(reason) };
        }
    }, [api, node, filterKey, cursor, refreshRevision]);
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
        { title: '操作', width: 150, render: (_, item) => item.type === 'vm.power.batch' ? '批量电源操作' : operationLabels[item.type] || item.type },
        { title: '状态', width: 110, render: (_, item) => <OperationBadge status={item.status} /> },
        { title: '目标', dataIndex: 'target', width: 170 },
        { title: '操作人', width: 140, render: (_, item) => item.actor?.displayName || item.actor?.userName || '未提供' },
        { title: '创建 / 开始处理', width: 210, render: (_, item) => <span>{formatDate(item.createdAt)}<small className="muted"> / {item.startedAt ? formatDate(item.startedAt) : '未提供'}</small></span> },
        { title: '详情', width: compact ? 90 : 160, render: (_, item) => <div className="table-actions">
            <Button theme="borderless" onClick={() => onSelect?.(item.id)}>查看</Button>
            {!compact && item.provisioningIntentId && <Button theme="borderless" onClick={() => onSelect?.('intent-' + item.provisioningIntentId)}>创建证据</Button>}
        </div> },
    ];
    return <section className="panel"><div className="toolbar"><span>{compact ? '关联任务' : cursor ? '历史记录' : '最新记录'} · 当前页 {data?.items.length ?? '—'} 条</span>{compact ? <Button aria-label="刷新关联任务" loading={loading} theme="borderless" onClick={resource.refresh}>刷新</Button> : <RefreshButton loading={loading} onClick={resource.refresh} />}</div><ErrorNotice message={error} />
        {expired && <Banner type="warning" fullMode={false} closeIcon={null} description={<span>游标已过期；不会悄悄重启分页。<Button disabled={loading} onClick={() => { navigate([]); resource.refresh(); }}>返回最新记录</Button></span>} />}
        {loading && !data ? <LoadingPanel /> : !error && <Table<OperationSummary> rowKey="id" columns={columns} dataSource={data?.items || []} pagination={false} scroll={{ x: compact ? 930 : 1000 }} empty={<EmptyPanel title="本页没有匹配记录" description={data?.hasMore ? '仍有更早候选记录；空页不代表搜索已结束，可继续翻页。' : '没有更多匹配记录。'} />} />}
        {data?.scanLimitReached && <p className="muted panel-body">本次达到候选扫描上限，请继续翻页。不会提供不可靠的总条数。</p>}
        <div className="toolbar"><span className="muted">查询受 Redis 留存期限制，状态可随执行变化。</span><div className="table-actions">{cursor && <><Button disabled={loading} onClick={() => navigate([])}>返回最新</Button><Button disabled={loading} onClick={() => navigate(cursors.slice(0, -1))}>上一页</Button></>}<Button disabled={!canGoEarlier} onClick={() => { if (canGoEarlier && nextCursor) navigate([...cursors, nextCursor]); }}>更早记录</Button></div></div>
    </section>;
}

export default function OperationsPage({ api, node, operationId, onSelect }: { api: ApiClient; node: string; operationId?: string; onSelect: (id?: string) => void }) {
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
            for (const key of ['from', 'to'] as const) if (draft[key]) { const date = new Date(draft[key]); if (Number.isNaN(date.getTime())) throw new Error('请输入有效日期。'); next[key] = date.toISOString(); }
            if (next.from && next.to && next.from > next.to) throw new Error('开始时间不能晚于结束时间。');
            setFilters(next);
            setAppliedDraft(JSON.stringify(draft));
            setFilterRevision(value => value + 1);
        } catch (reason) { setError(errorMessage(reason)); }
    }
    const intentId = /^intent-([a-f0-9]{32})$/.exec(operationId || '')?.[1];
    const pending = operationId === 'pending' || !!intentId;
    const uploads = operationId === 'pending-uploads';
    return <div className="page-stack"><SectionHeading title="操作记录" description="任务历史每 5 秒更新。创建和镜像的待核对记录来自持久业务记录，可在任务日志过期后继续查询。" />
        <nav className="operation-views" aria-label="操作视图">
            <Button theme={!pending && !uploads ? 'solid' : 'light'} aria-pressed={!pending && !uploads} onClick={() => onSelect()}>任务历史</Button>
            <Button theme={pending ? 'solid' : 'light'} aria-pressed={pending} onClick={() => onSelect('pending')}>创建待核对</Button>
            <Button theme={uploads ? 'solid' : 'light'} aria-pressed={uploads} onClick={() => onSelect('pending-uploads')}>镜像待核对</Button>
        </nav>
        {pending || uploads ? <OperationPending key={node + ':' + uploads} api={api} node={node} kind={uploads ? 'upload' : 'creation'} intentId={intentId} onSelect={onSelect} /> : <>
        <form className="panel panel-body operation-filters" onSubmit={event => { event.preventDefault(); apply(); }}>
            <div className="form-grid">
                <div className="form-field"><label id="operation-status-label" htmlFor="operation-status">任务状态</label><Select id="operation-status" aria-labelledby="operation-status-label" value={draft.status} optionList={[{ value: '', label: '全部状态' }, ...Object.entries({ queued: '排队中', running: '执行中', succeeded: '已成功', failed: '已失败', aborted: '已中止', cancelled: '已取消' }).map(([value, label]) => ({ value, label }))]} onChange={value => setDraft(current => ({ ...current, status: String(value) }))} /></div>
                <div className="form-field"><label id="operation-type-label" htmlFor="operation-type">任务类型</label><Select id="operation-type" aria-labelledby="operation-type-label" value={draft.type} optionList={[{ value: '', label: '全部类型' }, ...Object.entries({ ...operationLabels, 'vm.power.batch': '批量电源操作' }).map(([value, label]) => ({ value, label }))]} onChange={value => setDraft(current => ({ ...current, type: String(value) }))} /></div>
                <Field label="精确目标" htmlFor="operation-target"><Input id="operation-target" aria-label="精确目标" placeholder="例如 node-a/web-01" value={draft.target} onChange={target => setDraft(current => ({ ...current, target }))} showClear /></Field>
                <Field label="操作人 ID" htmlFor="operation-actor"><Input id="operation-actor" aria-label="操作人 ID" placeholder="精确操作人 ID" value={draft.actorId} onChange={actorId => setDraft(current => ({ ...current, actorId }))} showClear /></Field>
                <Field label="创建时间自" htmlFor="operation-from"><input id="operation-from" type="datetime-local" aria-label="创建时间自" value={draft.from} onChange={event => setDraft(current => ({ ...current, from: event.target.value }))} /></Field>
                <Field label="创建时间至" htmlFor="operation-to"><input id="operation-to" type="datetime-local" aria-label="创建时间至" value={draft.to} onChange={event => setDraft(current => ({ ...current, to: event.target.value }))} /></Field>
            </div>
            <div className="operation-filter-actions"><div className="table-actions"><Button htmlType="submit" theme="solid">应用筛选</Button><Button onClick={() => {
                const empty = { status: '', type: '', target: '', actorId: '', from: '', to: '' };
                setDraft(empty); setAppliedDraft(JSON.stringify(empty)); setFilters({}); setError(''); setFilterRevision(value => value + 1);
            }}>清空筛选</Button></div><p className="muted" role="status">{JSON.stringify(draft) !== appliedDraft ? '筛选已修改，应用后更新结果。' : '当前条件已应用，每 5 秒更新。'}时间按本地时区输入。</p></div>
            <ErrorNotice message={error} />
        </form>
        <OperationHistory key={`${node}:${filterRevision}`} api={api} node={node} filters={filters} onSelect={onSelect} refreshRevision={historyRevision} />
        <SideSheet title="操作详情" placement="right" visible={Boolean(operationId)} onCancel={() => onSelect(undefined)} width="min(680px, 100vw)" motion={false}>
            {operationId && <OperationDetails key={node + ':' + operationId} api={api} node={node} id={operationId} onSelect={onSelect} onChanged={() => setHistoryRevision(value => value + 1)} />}
        </SideSheet>
        </>}
    </div>;
}
