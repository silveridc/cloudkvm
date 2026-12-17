import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { apiPath, type ApiClient } from '../api';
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
const states: Record<string, string> = {
    reserved: '已预留', provisioning: '已登记派发', quarantined: '已隔离', receiving: '处理中', validated: '校验通过',
    publishing: '发布中', unknown: '结果未知', ready: '就绪', failed: '失败', cancelled: '已取消',
};

export default function OperationPending({ api, node, kind, onSelect, intentId }: Props) {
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
                setNotice('记录已变更，已重新读取列表，请核对后再操作。');
                return;
            }
            const result = await reconcileUpload(api, latest);
            setNotice('登记 ' + item.id + ' · 对账返回状态 ' + (states[result.status.toLowerCase()] || '未识别'));
        } catch {
            setError('未能确认镜像回执，请刷新并核对权限与当前版本。');
        } finally {
            sending.current = false;
            setBusy('');
            resource.refresh();
        }
    }
    const columns: ColumnProps<PendingItem>[] = [
        { title: creation ? '虚拟机 / 创建意图' : '镜像版本 / 登记编号', width: 290, render: (_, item) => <>
            <strong className="operation-reference">{item.target}</strong><span className="operation-reference muted mono">{item.id}</span>
        </> },
        { title: '业务状态', width: 120, render: (_, item) => <Tag color={['unknown', 'quarantined'].includes(item.state) ? 'orange' : 'blue'}>{states[item.state] || '未识别'}</Tag> },
        { title: '最近更新', width: 180, render: (_, item) => formatDate(item.updatedAt) },
        { title: '逐项核对', width: 210, render: (_, item) => creation ? <div className="table-actions">
            <Button theme="borderless" onClick={() => onSelect('intent-' + item.id)}>查看证据</Button>
            {item.operationId && <Button theme="borderless" onClick={() => onSelect(item.operationId!)}>任务日志</Button>}
        </div> : <Button theme="borderless" loading={busy === item.id} disabled={!!busy || resource.loading} onClick={() => { void checkUpload(item); }}>核对登记回执</Button> },
    ];
    return <section className="panel">
        <div className="toolbar"><strong>{creation ? '创建待核对' : '镜像待核对'}</strong><RefreshButton loading={resource.loading} onClick={resource.refresh} />
            <span className="muted">{creation ? '包含已预留、已派发和隔离中的创建意图。' : '显示已开始且尚未确认结果的登记。核对回执不会修改文件。'}进行中不代表异常。</span>
        </div>
        <ErrorNotice message={resource.error ? '读取待核对记录失败，请刷新。' : error} />
        {notice && !resource.error && <p className="panel-body operation-reference" role="status">{notice}</p>}
        {resource.loading && !page ? <LoadingPanel /> : page && <Table<PendingItem> rowKey="id" columns={columns} dataSource={page.items} pagination={false} scroll={{ x: 800 }}
            empty={<EmptyPanel title="本页没有可见的待核对记录" description="仅列出当前账号在此节点有权核对的记录。" />} />}
        <div className="toolbar"><span className="muted">每页最多 50 条，按编号分页，每 15 秒更新。</span>
            {after && <Button disabled={!!busy || resource.loading} onClick={() => setCursors(current => current.slice(0, -1))}>上一页</Button>}
            <Button disabled={!!busy || resource.loading || !page?.nextCursor} onClick={() => { if (page?.nextCursor) setCursors(current => [...current, page.nextCursor!]); }}>下一页</Button>
        </div>
        <SideSheet title="持久创建意图" visible={!!intentId} width="min(680px, 100vw)" motion={false} onCancel={() => onSelect('pending')}>
            {intentId && <ProvisioningDetails api={api} node={node} id={intentId} canTerminate={false} onOperation={onSelect} onChanged={resource.refresh} />}
        </SideSheet>
    </section>;
}
