import { useCallback, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { apiPath } from '../api';
import { Banner, Button } from '../semi';
import { ErrorNotice, LoadingPanel, RefreshButton } from '../components';
import { formatDate } from '../format';
import { useResource } from '../hooks';

interface CreationIntent {
    id: string; creationId: string; plannedUuid: string; nodeName: string; agentId: string; name: string;
    imageVersionId: string; bindingId?: string | null; state: string; operationId?: string | null;
    revision: number; createdAt: string; updatedAt: string;
}
interface Props {
    api: ApiClient; node: string; id: string; canTerminate: boolean;
    onOperation?: (id: string) => void; onChanged?: () => void;
}

export default function ProvisioningDetails(props: Props) {
    return <IntentDetails key={props.node + ':' + props.id} {...props} />;
}

function IntentDetails({ api, node, id, canTerminate, onOperation, onChanged }: Props) {
    const path = apiPath(node, '/provisioning/' + encodeURIComponent(id));
    const load = useCallback(async (signal: AbortSignal) => {
        const intent = (await api.request<CreationIntent>(path, 'GET', undefined, signal)).data;
        if (intent.id !== id || intent.nodeName.toLowerCase() !== node.toLowerCase()) throw new Error('记录不匹配');
        return intent;
    }, [api, path, id, node]);
    const resource = useResource(load, 5000);
    const intent = resource.error ? undefined : resource.data;
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [outcome, setOutcome] = useState('');
    const sending = useRef(false);
    const state = intent?.state.toLowerCase();
    const mayReconcile = state === 'provisioning' || state === 'quarantined' || state === 'bound';
    const mayTerminate = canTerminate && (state === 'reserved' || mayReconcile);
    async function mutate(terminate: boolean) {
        if (!intent || sending.current || resource.loading || !(terminate ? mayTerminate : mayReconcile)) return;
        if (terminate && !window.confirm('请求原代理终结 ' + intent.name + ' 的创建并清理对应资源？仅在取得持久终结与清理证明后才允许回收 IP。')) return;
        sending.current = true;
        setBusy(true);
        setError('');
        setOutcome('');
        try {
            const response = await api.request<CreationIntent>(path + (terminate ? '/terminate' : '/reconcile'), 'POST');
            if (response.data.id !== id || response.data.nodeName.toLowerCase() !== node.toLowerCase()) throw new Error('记录不匹配');
            setOutcome((terminate ? '终结请求' : '本次对账') + '返回状态 ' + response.data.state + '。');
        } catch {
            setError('未确认处理结果，请刷新业务记录核对状态和权限。');
        } finally {
            sending.current = false;
            setBusy(false);
            resource.refresh();
            onChanged?.();
        }
    }
    return <div className="page-stack operation-evidence">
        <div className="detail-heading"><h3>创建业务证据</h3><RefreshButton loading={resource.loading || busy} onClick={resource.refresh} /></div>
        <ErrorNotice message={resource.error ? '无法读取创建意图，请核对节点和访问权限。' : error} />
        {resource.loading && !intent && <LoadingPanel />}
        {intent && <>
            <dl className="operation-details">
                <dt>业务状态</dt><dd><strong>{intent.state}</strong> · 版本 {intent.revision}</dd>
                <dt>创建 / 最近更新</dt><dd>{formatDate(intent.createdAt)} / {formatDate(intent.updatedAt)}</dd>
                <dt>技术名 / 计划 UUID</dt><dd>{intent.name} / {intent.plannedUuid}</dd>
                <dt>节点 / 固定代理</dt><dd>{intent.nodeName} / {intent.agentId}</dd>
                <dt>创建意图 ID</dt><dd className="mono">{intent.id}</dd>
                <dt>创建 ID</dt><dd className="mono">{intent.creationId}</dd>
                <dt>IP 绑定 ID</dt><dd>{intent.bindingId || '无 IPAM 绑定'}</dd>
                <dt>镜像版本</dt><dd>{intent.imageVersionId}</dd>
                <dt>关联任务</dt><dd>{intent.operationId || '尚未关联'}{intent.operationId && onOperation && <Button theme="borderless" onClick={() => onOperation(intent.operationId!)}>查看任务时间线</Button>}</dd>
            </dl>
            {state === 'reserved' && <p className="muted">尚未登记派发，保留预留。请跟踪关联任务或联系有权终结创建的管理员。</p>}
            {mayReconcile && <p className="muted">对账会向原代理查询回执，按证据更新绑定或隔离状态。释放资源还需具备相应权限。</p>}
            <div className="table-actions">
                {mayReconcile && <Button disabled={busy || resource.loading} onClick={() => { void mutate(false); }}>核对创建回执</Button>}
                {mayTerminate && <Button type="danger" disabled={busy || resource.loading} onClick={() => { void mutate(true); }}>请求安全终结与清理</Button>}
            </div>
            {outcome && <p role="status">{outcome}</p>}
        </>}
        <Banner type="warning" fullMode={false} closeIcon={null} description="Unknown / Quarantined 持续占用已预留的地址。任务失败、中止或同名虚拟机消失均不能证明地址已释放。对账不会重新执行创建。" />
    </div>;
}
