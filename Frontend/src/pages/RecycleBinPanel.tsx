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

interface RecycleBinPanelProps {
    api: ApiClient;
    node: string;
    actor: AdminActor;
    canManage: boolean;
    onBack: () => void;
    onAccepted: (accepted: AcceptedOperation) => void;
}

function formatRemaining(expiresAt: string): string {
    const ms = new Date(expiresAt).getTime() - Date.now();
    if (Number.isNaN(ms)) return '—';
    if (ms <= 0) return '已到期';
    const hours = Math.floor(ms / 3_600_000);
    if (hours >= 24) return `${Math.floor(hours / 24)} 天 ${hours % 24} 小时`;
    const minutes = Math.max(1, Math.floor((ms % 3_600_000) / 60_000));
    return `${hours} 小时 ${minutes} 分钟`;
}

export default function RecycleBinPanel({ api, node, actor, canManage, onBack, onAccepted }: RecycleBinPanelProps) {
    const [includeHistory, setIncludeHistory] = useState(false);
    const load = useCallback((signal: AbortSignal) => api.recycleBin(node, includeHistory, signal), [api, node, includeHistory]);
    const resource = useResource(load, 30_000, hasPermission(actor, 'vm.read'));
    const canDelete = canManage && hasPermission(actor, 'vm.delete');

    const [restoreTarget, setRestoreTarget] = useState<VmRecycleBinItem>();
    const [purgeTarget, setPurgeTarget] = useState<VmRecycleBinItem>();

    const columns: ColumnProps<VmRecycleBinItem>[] = [
        { title: '虚拟机', dataIndex: 'vmName', width: 220, render: (_, item) => <div><strong>{item.vmName}</strong><div className="mono muted">{item.vmUuid.slice(0, 8)}</div></div> },
        { title: '原 IP（保留占用）', dataIndex: 'primaryIp', width: 150, render: (_, item) => <span className="mono">{item.primaryIp || '—'}</span> },
        { title: '状态', dataIndex: 'state', width: 110, render: (_, item) => <Tag color={item.state === 'recycled' ? 'orange' : item.state === 'restored' ? 'green' : item.state === 'purged' ? 'grey' : 'red'}>{item.state}</Tag> },
        { title: '保留期限', dataIndex: 'expiresAt', width: 150, render: (_, item) => item.state === 'recycled' ? formatRemaining(item.expiresAt) : '—' },
        { title: '移入时间', dataIndex: 'recycledAt', width: 180, render: (_, item) => new Date(item.recycledAt).toLocaleString('zh-CN') },
        { title: '操作', key: 'actions', width: 190, render: (_, item) => <div className="table-actions">
            {canDelete && item.state === 'recycled' && <>
                <Button theme="borderless" size="small" icon={<IconRefresh />} onClick={() => setRestoreTarget(item)}>恢复</Button>
                <Button theme="borderless" size="small" type="danger" icon={<IconDelete />} onClick={() => setPurgeTarget(item)}>永久删除</Button>
            </>}
        </div> },
    ];

    return <div className="page-stack">
        <div className="detail-heading">
            <Button theme="borderless" icon={<IconArrowLeft />} onClick={onBack}>返回虚拟机列表</Button>
            <RefreshButton loading={resource.loading} onClick={resource.refresh} />
        </div>
        <SectionHeading title="回收站" description={`${node} 上已移入回收站的虚拟机。保留期内原磁盘与 IP 绑定继续占用，可无冲突恢复。`}>
            <Checkbox checked={includeHistory} onChange={event => setIncludeHistory(Boolean(event.target.checked))}>显示历史记录</Checkbox>
        </SectionHeading>
        <ErrorNotice message={resource.error} />
        <section className="panel">
            {resource.loading && !resource.data ? <LoadingPanel />
                : <Table<VmRecycleBinItem> rowKey="id" columns={columns} dataSource={resource.data || []} pagination={{ pageSize: 10 }} empty={<EmptyPanel title="回收站为空" description="软删除的虚拟机将暂存在此处，默认不会自动清除，除非显式启用自动清理。" />} />}
        </section>
        {restoreTarget && <RestoreDialog api={api} node={node} item={restoreTarget} onCancel={() => setRestoreTarget(undefined)} onAccepted={reply => { setRestoreTarget(undefined); onAccepted(reply); }} />}
        {purgeTarget && <PurgeDialog api={api} node={node} item={purgeTarget} onCancel={() => setPurgeTarget(undefined)} onAccepted={reply => { setPurgeTarget(undefined); onAccepted(reply); }} />}
    </div>;
}

function RestoreDialog({ api, node, item, onCancel, onAccepted }: { api: ApiClient; node: string; item: VmRecycleBinItem; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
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

    return <ActionDialog visible title={`恢复虚拟机 · ${item.vmName}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="确认恢复">
        <Banner type="info" fullMode={false} closeIcon={null} description={`将恢复 ${item.vmName}（${item.vmUuid.slice(0, 8)}）及其原始配置和存储，保留原 IP ${item.primaryIp || '—'}。`} />
        <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>恢复后立即开机</Checkbox>
    </ActionDialog>;
}

function PurgeDialog({ api, node, item, onCancel, onAccepted }: { api: ApiClient; node: string; item: VmRecycleBinItem; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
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

    return <ActionDialog visible title={`永久删除 · ${item.vmName}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="确认永久删除" danger>
        <Banner type="danger" fullMode={false} closeIcon={null} description="此操作不可恢复。彻底清除存储后，关联的 IPAM 地址绑定将被安全释放。" />
        <Checkbox checked={deleteStorage} disabled={busy} onChange={event => setDeleteStorage(Boolean(event.target.checked))}>同时永久删除磁盘与存储文件</Checkbox>
    </ActionDialog>;
}
