import { useCallback } from 'react';
import { Button, Tag, Table } from '../semi';
import { IconActivity, IconArrowRight, IconClock, IconDesktop, IconLayers, IconServerStroked, IconTickCircle } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import type { ClusterNode } from '../types';
import { EmptyPanel, ErrorNotice, LoadingPanel, RefreshButton, ResourceMeter } from '../components';
import { finite, formatBytes, formatDate, formatNumber, formatUptime, usedRatio } from '../format';
import { useResource } from '../hooks';
import ResourceCharts from './ResourceCharts';

export default function OverviewPage({ nodes, loading, error, updatedAt, refresh, onOpenNode, api, node }: {
    nodes?: ClusterNode[]; loading: boolean; error: string; updatedAt?: Date; refresh: () => void;
    onOpenNode: (node: string) => void; api: ApiClient; node: string;
}) {
    const sampled = nodes?.filter(item => item.lastSeen) || [];
    const online = nodes?.filter(item => item.online).length || 0;
    const counted = sampled.filter(item => finite(item.virtualMachines.managedCount));
    const vmCount = counted.reduce((sum, item) => sum + item.virtualMachines.managedCount!, 0);
    const active = counted.length && counted.every(item => finite(item.virtualMachines.activeCount))
        ? counted.reduce((sum, item) => sum + item.virtualMachines.activeCount!, 0) : undefined;
    const knownAllocations = sampled.filter(item => finite(item.virtualMachines.allocatedMemoryMiB));
    const allocatedMemory = knownAllocations.length ? knownAllocations.reduce((sum, item) => sum + item.virtualMachines.allocatedMemoryMiB! * 1024 * 1024, 0) : undefined;
    const columns: ColumnProps<ClusterNode>[] = [
        { title: '节点', dataIndex: 'node', width: 190, render: (_, item) => <button type="button" className="resource-link" onClick={() => onOpenNode(item.node)}><span className="node-icon" aria-hidden="true"><IconServerStroked /></span><span>{item.node}</span></button> },
        { title: '连接状态', dataIndex: 'online', width: 115, render: (_, item) => <Tag shape="circle" color={item.online ? 'green' : item.lastSeen ? 'grey' : 'amber'} prefixIcon={item.online ? <IconTickCircle aria-hidden="true" /> : <IconClock aria-hidden="true" />}>{item.online ? '在线' : item.lastSeen ? '离线' : '等待采样'}</Tag> },
        { title: 'CPU 使用率', dataIndex: 'cpu', width: 170, render: (_, item) => <ResourceMeter label="CPU" ratio={item.host?.cpuUsageRatio} stale={!item.online} /> },
        { title: '内存使用率', dataIndex: 'memory', width: 170, render: (_, item) => <ResourceMeter label="内存" ratio={usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes)} stale={!item.online} /> },
        { title: '活动 / 受管', dataIndex: 'virtualMachines', width: 120, render: (_, item) => <span className="tabular">{formatNumber(item.lastSeen ? item.virtualMachines.activeCount : null)} / {formatNumber(item.lastSeen ? item.virtualMachines.managedCount : null)}</span> },
        { title: '最后成功采样', dataIndex: 'lastSeen', width: 190, render: (_, item) => <span className="muted tabular">{formatDate(item.lastSeen)}</span> },
        { title: '', dataIndex: 'open', width: 110, render: (_, item) => <Button size="small" theme="borderless" icon={<IconArrowRight aria-hidden="true" />} iconPosition="right" onClick={() => onOpenNode(item.node)}>管理</Button> },
    ];
    return <div className="page-stack">
        <div className="section-heading overview-hero">
            <div className="overview-heading">
                <p className="overview-eyebrow">欢迎回来 · 工作空间</p>
                <h1>基础设施概览</h1>
                <p className="overview-summary">从节点状态到资源分配，让每一次巡检一目了然。</p>
            </div>
            <div className="heading-actions"><RefreshButton loading={loading} onClick={refresh} /></div>
        </div>
        <ErrorNotice message={error} />
        <div className="stats-grid">
            <div className="stat-tile">
                <div className="stat-header"><span className="stat-label">在线节点</span><span className="stat-icon tone-blue" aria-hidden="true"><IconServerStroked size="large" /></span></div>
                <div className="stat-value tabular">{formatNumber(nodes ? online : undefined)}<small>/ {formatNumber(nodes?.length)}</small></div>
                <p className="stat-footnote">按最后成功采样时间判断</p>
            </div>
            <div className="stat-tile">
                <div className="stat-header"><span className="stat-label">受管虚拟机</span><span className="stat-icon tone-green" aria-hidden="true"><IconDesktop size="large" /></span></div>
                <div className="stat-value tabular">{formatNumber(counted.length ? vmCount : undefined)}<small>台</small></div>
                <p className="stat-footnote">活动 {formatNumber(active)} 台 · {formatNumber(nodes ? counted.length : undefined)} 个节点已上报总数</p>
            </div>
            <div className="stat-tile">
                <div className="stat-header"><span className="stat-label">已分配内存</span><span className="stat-icon tone-purple" aria-hidden="true"><IconLayers size="large" /></span></div>
                <div className="stat-value stat-unit tabular">{formatBytes(allocatedMemory)}</div>
                <p className="stat-footnote">{formatNumber(nodes ? knownAllocations.length : undefined)} / {formatNumber(nodes?.length)} 个节点提供分配量</p>
            </div>
            <div className="stat-tile">
                <div className="stat-header"><span className="stat-label">采样覆盖</span><span className="stat-icon tone-amber" aria-hidden="true"><IconActivity size="large" /></span></div>
                <div className="stat-value tabular">{formatNumber(nodes ? sampled.length : undefined)}<small>/ {formatNumber(nodes?.length)}</small></div>
                <p className="stat-footnote">未采样或缺失指标显示为 —</p>
            </div>
        </div>
        <ResourceCharts nodes={nodes || []} />
        <section className="panel">
            <div className="panel-heading">
                <div><h2><span className="panel-title-icon" aria-hidden="true"><IconServerStroked /></span>集群节点</h2><p>离线节点保留最后成功快照；刷新不会触发即时采集。</p></div>
                <div className="overview-status"><Tag shape="circle" color="grey">{nodes ? `${formatNumber(nodes.length)} 个节点` : '等待数据'}</Tag><span className="meta-time">页面更新 {updatedAt?.toLocaleTimeString('zh-CN', { hour12: false }) || '—'}</span></div>
            </div>
            {loading && !nodes ? <LoadingPanel /> : <Table<ClusterNode> rowKey="node" columns={columns} dataSource={nodes || []} pagination={false} scroll={{ x: 1030 }} empty={<EmptyPanel title="尚未配置节点" description="请先在“资源目录 -> 节点”中纳管节点，保存并启用后此处将显示节点状态。" />} />}
        </section>
        {node && <HostDetails key={node} api={api} node={node} />}
    </div>;
}

function HostDetails({ api, node }: { api: ApiClient; node: string }) {
    const load = useCallback((signal: AbortSignal) => api.host(node, signal), [api, node]);
    const host = useResource(load);
    return <section className="panel">
        <div className="panel-heading"><div><h2><span className="panel-title-icon" aria-hidden="true"><IconServerStroked /></span>{node} <span className="muted">/ 宿主信息</span></h2><p>节点身份按需获取，资源用量来自后台快照。</p></div><RefreshButton loading={host.loading} onClick={host.refresh} /></div>
        <div className="panel-body"><ErrorNotice message={host.error} />{host.data ? <>
            <dl className="detail-grid">
                <div><dt>主机名称</dt><dd>{host.data.hostName}</dd></div><div><dt>虚拟化平台</dt><dd>{host.data.hypervisorType} · {host.data.hypervisorVersion}</dd></div>
                <div><dt>libvirt URI</dt><dd className="mono">{host.data.libvirtUri}</dd></div><div><dt>运行时间</dt><dd>{formatUptime(host.data.metrics?.uptimeSeconds)}</dd></div>
                <div><dt>逻辑 CPU</dt><dd>{formatNumber(host.data.metrics?.logicalCpuCount)} 核</dd></div><div><dt>VM 存储目录</dt><dd className="mono">{host.data.metrics?.virtualMachineDirectory || '—'}</dd></div>
            </dl>
            <div className="meter-grid"><ResourceMeter label="内存使用率" ratio={usedRatio(host.data.metrics?.memoryTotalBytes, host.data.metrics?.memoryAvailableBytes)} detail={`可用 ${formatBytes(host.data.metrics?.memoryAvailableBytes)} / 总计 ${formatBytes(host.data.metrics?.memoryTotalBytes)}`} /><ResourceMeter label="存储使用率" ratio={usedRatio(host.data.metrics?.diskTotalBytes, host.data.metrics?.diskAvailableBytes)} detail={`可用 ${formatBytes(host.data.metrics?.diskAvailableBytes)} / 总计 ${formatBytes(host.data.metrics?.diskTotalBytes)}`} /></div>
        </> : host.loading ? <LoadingPanel /> : <p className="muted">暂时无法获取该节点的宿主信息。</p>}</div>
    </section>;
}
