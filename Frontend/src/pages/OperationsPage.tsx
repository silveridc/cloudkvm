import { useCallback, useEffect, useState } from 'react';
import { Banner, Button, Input, Select, SideSheet, Table } from '../semi';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { ApiError, errorMessage, isTerminal } from '../api';
import { EmptyPanel, ErrorNotice, LoadingPanel, OperationBadge, RefreshButton, SectionHeading } from '../components';
import { formatDate, operationLabels } from '../format';
import { useResource } from '../hooks';
import type { Operation, OperationFilters, OperationSummary } from '../types';
import OperationTimeline from './OperationTimeline';
import OperationPending from './OperationPending';
import ProvisioningDetails from './ProvisioningDetails';

function OperationDetails({ api, node, id, onSelect }: { api: ApiClient; node: string; id: string; onSelect: (id: string) => void }) {
    const [operation, setOperation] = useState<Operation>();
    const [expiredIntent, setExpiredIntent] = useState('');
    const [error, setError] = useState('');
    const [polling, setPolling] = useState(true);
    const [revision, setRevision] = useState(0);
    useEffect(() => {
        const controller = new AbortController();
        let timer: ReturnType<typeof setTimeout> | undefined;
        setError('');
        setExpiredIntent('');
        setPolling(true);
        const poll = async () => {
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
    return <div className="page-stack">
        <ErrorNotice message={error} />
        {error && <Button onClick={() => setRevision(value => value + 1)}>重试获取详情</Button>}
        {!operation && polling && <LoadingPanel />}
        {expiredIntent && <>
            <Banner type="info" fullMode={false} closeIcon={null} description="任务日志已不可用。可继续核对关联的持久创建记录。" />
            <ProvisioningDetails api={api} node={node} id={expiredIntent} canTerminate={false} />
        </>}
        {operation && <>
            <div className="detail-heading"><h2>{operationLabels[operation.type] || '其他操作'}</h2><OperationBadge status={operation.status} /></div>
            {polling && <p role="status" className="muted">正在跟踪任务，每 2 秒更新。可刷新页面继续跟踪。</p>}
            {operation.provisioningIntentId && <Button onClick={() => onSelect('intent-' + operation.provisioningIntentId)}>查看创建业务证据</Button>}
            <OperationTimeline operation={operation} />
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
                {operation.error ? <ErrorNotice message={operation.error} /> : <p className="muted">{operation.status === 'succeeded' ? '任务执行完成。' : '任务未成功完成。'}请以业务记录核对资源状态。</p>}
            </section>}
        </>}
    </div>;
}

export function OperationHistory({ api, node, filters = {}, onSelect, compact = false }: { api: ApiClient; node: string; filters?: OperationFilters; onSelect?: (id: string) => void; compact?: boolean }) {
    const [cursors, setCursors] = useState<string[]>([]);
    const [expired, setExpired] = useState(false);
    const cursor = cursors.at(-1);
    const filterKey = JSON.stringify(filters);
    const load = useCallback(async (signal: AbortSignal) => {
        try { return await api.operationsPage(node, JSON.parse(filterKey) as OperationFilters, cursor, signal); }
        catch (reason) { if (reason instanceof ApiError && reason.httpStatus === 409 && !signal.aborted) setExpired(true); throw reason; }
    }, [api, node, filterKey, cursor]);
    const resource = useResource(load, compact ? 0 : 5000);
    const columns: ColumnProps<OperationSummary & { provisioningIntentId?: string | null }>[] = [
        { title: '操作', width: 150, render: (_, item) => operationLabels[item.type] || item.type },
        { title: '状态', width: 110, render: (_, item) => <OperationBadge status={item.status} /> },
        { title: '目标', dataIndex: 'target', width: 170 },
        { title: '操作人', width: 140, render: (_, item) => item.actor?.displayName || item.actor?.userName || '未提供' },
        { title: '创建 / 开始处理', width: 210, render: (_, item) => <span>{formatDate(item.createdAt)}<small className="muted"> / {item.startedAt ? formatDate(item.startedAt) : '未提供'}</small></span> },
        { title: '详情', width: compact ? 90 : 160, render: (_, item) => <div className="table-actions">
            <Button theme="borderless" onClick={() => onSelect?.(item.id)}>查看</Button>
            {!compact && item.provisioningIntentId && <Button theme="borderless" onClick={() => onSelect?.('intent-' + item.provisioningIntentId)}>创建证据</Button>}
        </div> },
    ];
    return <section className="panel"><div className="toolbar"><span>{compact ? '关联任务' : cursor ? '历史记录' : '最新记录'} · 当前页 {resource.data?.items.length ?? '—'} 条</span>{compact ? <Button aria-label="刷新关联任务" loading={resource.loading} theme="borderless" onClick={resource.refresh}>刷新</Button> : <RefreshButton loading={resource.loading} onClick={resource.refresh} />}</div><ErrorNotice message={resource.error} />
        {expired && <Banner type="warning" fullMode={false} closeIcon={null} description={<span>游标已过期；不会悄悄重启分页。<Button onClick={() => { setCursors([]); setExpired(false); resource.refresh(); }}>返回最新记录</Button></span>} />}
        {resource.loading && !resource.data ? <LoadingPanel /> : !resource.error && <Table<OperationSummary> rowKey="id" columns={columns} dataSource={resource.data?.items || []} pagination={false} scroll={{ x: compact ? 930 : 1000 }} empty={<EmptyPanel title="本页没有匹配记录" description={resource.data?.hasMore ? '仍有更早候选记录；空页不代表搜索已结束，可继续翻页。' : '没有更多匹配记录。'} />} />}
        {resource.data?.scanLimitReached && <p className="muted panel-body">本次达到候选扫描上限，请继续翻页。不会提供不可靠的总条数。</p>}
        <div className="toolbar"><span className="muted">查询受 Redis 留存期限制，状态可随执行变化。</span><div className="table-actions">{cursor && <><Button disabled={resource.loading} onClick={() => { setCursors([]); setExpired(false); }}>返回最新</Button><Button disabled={resource.loading} onClick={() => { setCursors(value => value.slice(0, -1)); setExpired(false); }}>上一页</Button></>}<Button disabled={resource.loading || expired || !resource.data?.hasMore || !resource.data.nextCursor} onClick={() => { const next = resource.data?.nextCursor; if (next) setCursors(value => [...value, next]); }}>更早记录</Button></div></div>
    </section>;
}

export default function OperationsPage({ api, node, operationId, onSelect }: { api: ApiClient; node: string; operationId?: string; onSelect: (id?: string) => void }) {
    const [draft, setDraft] = useState({ status: '', type: '', target: '', actorId: '', from: '', to: '' });
    const [filters, setFilters] = useState<OperationFilters>({});
    const [error, setError] = useState('');
    function apply() {
        setError('');
        try {
            const next: OperationFilters = { ...draft };
            for (const key of ['from', 'to'] as const) if (draft[key]) { const date = new Date(draft[key]); if (Number.isNaN(date.getTime())) throw new Error('请输入有效日期。'); next[key] = date.toISOString(); }
            if (next.from && next.to && next.from > next.to) throw new Error('开始时间不能晚于结束时间。');
            setFilters(next);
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
        <section className="panel panel-body"><div className="form-grid"><Select aria-label="任务状态" value={draft.status} optionList={[{ value: '', label: '全部状态' }, ...['queued', 'running', 'succeeded', 'failed', 'aborted'].map(value => ({ value, label: value }))]} onChange={value => setDraft(current => ({ ...current, status: String(value) }))} /><Select aria-label="任务类型" value={draft.type} optionList={[{ value: '', label: '全部类型' }, ...Object.entries(operationLabels).map(([value, label]) => ({ value, label }))]} onChange={value => setDraft(current => ({ ...current, type: String(value) }))} /><Input aria-label="精确目标" placeholder="精确目标技术名" value={draft.target} onChange={target => setDraft(current => ({ ...current, target }))} /><Input aria-label="操作人 ID" placeholder="精确操作人 ID" value={draft.actorId} onChange={actorId => setDraft(current => ({ ...current, actorId }))} /><label>创建时间自 <input type="datetime-local" aria-label="创建时间自" value={draft.from} onChange={event => setDraft(current => ({ ...current, from: event.target.value }))} /></label><label>创建时间至 <input type="datetime-local" aria-label="创建时间至" value={draft.to} onChange={event => setDraft(current => ({ ...current, to: event.target.value }))} /></label></div><div className="table-actions"><Button theme="solid" onClick={apply}>应用筛选</Button><Button onClick={() => { setDraft({ status: '', type: '', target: '', actorId: '', from: '', to: '' }); setFilters({}); setError(''); }}>清空筛选</Button></div><ErrorNotice message={error} /></section>
        <OperationHistory key={`${node}:${JSON.stringify(filters)}`} api={api} node={node} filters={filters} onSelect={onSelect} />
        <SideSheet title="操作详情" placement="right" visible={Boolean(operationId)} onCancel={() => onSelect(undefined)} width="min(680px, 100vw)" motion={false}>
            {operationId && <OperationDetails key={node + ':' + operationId} api={api} node={node} id={operationId} onSelect={onSelect} />}
        </SideSheet>
        </>}
    </div>;
}
