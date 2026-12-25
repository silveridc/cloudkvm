import { useCallback, useState } from 'react';
import { Button, Tag, Table } from '../semi';
import { IconActivity, IconArrowRight, IconClock, IconDesktop, IconLayers, IconPulse, IconRefresh, IconServerStroked, IconTickCircle } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { useI18n } from '../i18n';
import type { ClusterNode } from '../types';
import { EmptyPanel, ErrorNotice, LoadingPanel, RefreshButton, ResourceMeter } from '../components';
import { finite, formatBytes, formatDate, formatNumber, formatUptime, usedRatio } from '../format';
import { useResource } from '../hooks';
import ResourceCharts from './ResourceCharts';
import './overview-layout.css';

export default function OverviewPage({ nodes, loading, error, updatedAt, refresh, onOpenNode, api, node }: {
    nodes?: ClusterNode[]; loading: boolean; error: string; updatedAt?: Date; refresh: () => void;
    onOpenNode: (node: string) => void; api: ApiClient; node: string;
}) {
    const { locale, t } = useI18n();
    const [hostRevision, setHostRevision] = useState(0);
    const refreshOverview = () => { refresh(); setHostRevision(value => value + 1); };
    const sampled = nodes?.filter(item => item.lastSeen) || [];
    const online = nodes?.filter(item => item.online).length || 0;
    const counted = sampled.filter(item => finite(item.virtualMachines.managedCount));
    const vmCount = counted.reduce((sum, item) => sum + item.virtualMachines.managedCount!, 0);
    const active = counted.length && counted.every(item => finite(item.virtualMachines.activeCount))
        ? counted.reduce((sum, item) => sum + item.virtualMachines.activeCount!, 0) : undefined;
    const knownAllocations = sampled.filter(item => finite(item.virtualMachines.allocatedMemoryMiB));
    const allocatedMemory = knownAllocations.length ? knownAllocations.reduce((sum, item) => sum + item.virtualMachines.allocatedMemoryMiB! * 1024 * 1024, 0) : undefined;
    const columns: ColumnProps<ClusterNode>[] = [
        { title: t('overview.colNode'), dataIndex: 'node', width: 190, render: (_, item) => <button type="button" className="resource-link" onClick={() => onOpenNode(item.node)}><span className="node-icon" aria-hidden="true"><IconServerStroked /></span><span>{item.node}</span></button> },
        { title: t('overview.colStatus'), dataIndex: 'online', width: 115, render: (_, item) => <Tag shape="circle" color={item.online ? 'green' : item.lastSeen ? 'grey' : 'amber'} prefixIcon={item.online ? <IconTickCircle aria-hidden="true" /> : <IconClock aria-hidden="true" />}>{item.online ? t('overview.statusOnline') : item.lastSeen ? t('overview.statusOffline') : t('overview.statusPending')}</Tag> },
        { title: t('overview.colCpu'), dataIndex: 'cpu', width: 170, render: (_, item) => <ResourceMeter label="CPU" ratio={item.host?.cpuUsageRatio} stale={!item.online} /> },
        { title: t('overview.colMemory'), dataIndex: 'memory', width: 170, render: (_, item) => <ResourceMeter label={t('overview.chartMemory')} ratio={usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes)} stale={!item.online} /> },
        { title: t('overview.colActiveManaged'), dataIndex: 'virtualMachines', width: 120, render: (_, item) => <span className="tabular">{formatNumber(item.lastSeen ? item.virtualMachines.activeCount : null)} / {formatNumber(item.lastSeen ? item.virtualMachines.managedCount : null)}</span> },
        { title: t('overview.colLastSample'), dataIndex: 'lastSeen', width: 190, render: (_, item) => <span className="muted tabular">{formatDate(item.lastSeen, locale)}</span> },
        { title: '', dataIndex: 'open', width: 110, render: (_, item) => <Button size="small" theme="borderless" icon={<IconArrowRight aria-hidden="true" />} iconPosition="right" onClick={() => onOpenNode(item.node)}>{t('overview.manage')}</Button> },
    ];
    return <div className="page-stack overview-page">
        <header className="section-heading overview-hero">
            <div className="overview-heading">
                <h1>{t('overview.title')}</h1>
                <p className="overview-summary">{t('overview.subtitle')}</p>
            </div>
            <div className="heading-actions">
                <span className="overview-refresh-note">{t('overview.autoRefresh')}</span>
                <Button className="overview-refresh-circle" theme="solid" icon={<IconRefresh />} loading={loading} onClick={refreshOverview} aria-label={t('common.refreshData')} title={t('common.refreshData')} />
            </div>
        </header>
        <ErrorNotice message={error} />
        <section className="stats-grid overview-metrics" aria-label={t('overview.ariaMetrics')}>
            <article className="stat-tile stat-card-blue">
                <div className="stat-card-title"><IconServerStroked aria-hidden="true" /><span>{t('overview.groupNodes')}</span></div>
                <div className="stat-card-body">
                    <div className="stat-row">
                        <span className="stat-icon tone-blue" aria-hidden="true"><IconServerStroked /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.onlineNodes')}</span>
                            <div className="stat-value tabular">{formatNumber(nodes ? online : undefined)}<small>/ {formatNumber(nodes?.length)}</small></div>
                        </div>
                        <Tag size="small" shape="circle" color={nodes && online === nodes.length && nodes.length ? 'green' : 'blue'}>{nodes ? t('overview.onlineRatio', { online: formatNumber(online), total: formatNumber(nodes.length) }) : '—'}</Tag>
                    </div>
                    <div className="stat-row stat-row-secondary">
                        <span className="stat-icon tone-indigo-soft" aria-hidden="true"><IconTickCircle /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.totalNodes')}</span>
                            <div className="stat-subvalue tabular">{formatNumber(nodes?.length)}</div>
                        </div>
                    </div>
                    <p className="stat-footnote">{t('overview.onlineNodesHint')}</p>
                </div>
            </article>
            <article className="stat-tile stat-card-green">
                <div className="stat-card-title"><IconDesktop aria-hidden="true" /><span>{t('overview.groupVms')}</span></div>
                <div className="stat-card-body">
                    <div className="stat-row">
                        <span className="stat-icon tone-green" aria-hidden="true"><IconDesktop /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.managedVms')}</span>
                            <div className="stat-value tabular">{formatNumber(counted.length ? vmCount : undefined)}<small>{t('overview.vmUnit')}</small></div>
                        </div>
                    </div>
                    <div className="stat-row stat-row-secondary">
                        <span className="stat-icon tone-cyan-soft" aria-hidden="true"><IconPulse /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.activeVms')}</span>
                            <div className="stat-subvalue tabular">{formatNumber(active)}</div>
                        </div>
                    </div>
                    <p className="stat-footnote">{t('overview.vmFootnote', { active: formatNumber(active), reported: formatNumber(nodes ? counted.length : undefined) })}</p>
                </div>
            </article>
            <article className="stat-tile stat-card-amber">
                <div className="stat-card-title"><IconLayers aria-hidden="true" /><span>{t('overview.groupMemory')}</span></div>
                <div className="stat-card-body">
                    <div className="stat-row">
                        <span className="stat-icon tone-amber" aria-hidden="true"><IconLayers /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.allocatedMemory')}</span>
                            <div className="stat-value stat-unit tabular">{formatBytes(allocatedMemory)}</div>
                        </div>
                    </div>
                    <div className="stat-row stat-row-secondary">
                        <span className="stat-icon tone-pink-soft" aria-hidden="true"><IconTickCircle /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.reportingNodes')}</span>
                            <div className="stat-subvalue tabular">{formatNumber(nodes ? knownAllocations.length : undefined)} / {formatNumber(nodes?.length)}</div>
                        </div>
                    </div>
                    <p className="stat-footnote">{t('overview.allocatedMemoryHint', { known: formatNumber(nodes ? knownAllocations.length : undefined), total: formatNumber(nodes?.length) })}</p>
                </div>
            </article>
            <article className="stat-tile stat-card-indigo">
                <div className="stat-card-title"><IconActivity aria-hidden="true" /><span>{t('overview.groupCoverage')}</span></div>
                <div className="stat-card-body">
                    <div className="stat-row">
                        <span className="stat-icon tone-purple" aria-hidden="true"><IconActivity /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.sampleCoverage')}</span>
                            <div className="stat-value tabular">{formatNumber(nodes ? sampled.length : undefined)}<small>/ {formatNumber(nodes?.length)}</small></div>
                        </div>
                    </div>
                    <div className="stat-row stat-row-secondary">
                        <span className="stat-icon tone-orange-soft" aria-hidden="true"><IconClock /></span>
                        <div className="stat-row-text">
                            <span className="stat-label">{t('overview.refreshInterval')}</span>
                            <div className="stat-subvalue tabular">{t('overview.refreshIntervalValue')}</div>
                        </div>
                    </div>
                    <p className="stat-footnote">{t('overview.sampleCoverageHint')}</p>
                </div>
            </article>
        </section>
        <section className="panel overview-nodes" aria-labelledby="overview-nodes-title">
            <div className="panel-heading">
                <div><h2 id="overview-nodes-title"><span className="panel-title-icon" aria-hidden="true"><IconServerStroked /></span>{t('overview.clusterNodes')}</h2><p>{t('overview.clusterNodesDesc')}</p></div>
                <div className="overview-status"><Tag shape="circle" color={nodes && online === nodes.length && nodes.length ? 'green' : 'grey'}>{nodes ? t('overview.onlineRatio', { online: formatNumber(online), total: formatNumber(nodes.length) }) : t('overview.waitingData')}</Tag><span className="meta-time">{t('overview.pageUpdated', { time: updatedAt?.toLocaleTimeString(locale, { hour12: false }) || '—' })}</span></div>
            </div>
            {loading && !nodes ? <LoadingPanel /> : <Table<ClusterNode> rowKey="node" columns={columns} dataSource={nodes || []} pagination={false} scroll={{ x: 1030 }} empty={<EmptyPanel title={error ? t('overview.emptyErrorTitle') : t('overview.emptyTitle')} description={error ? t('overview.emptyErrorDesc') : t('overview.emptyDesc')} />} />}
        </section>
        <div className="overview-analytics">
            <ResourceCharts nodes={nodes || []} />
            {node && <HostDetails key={node} api={api} node={node} revision={hostRevision} />}
        </div>
    </div>;
}

function HostDetails({ api, node, revision }: { api: ApiClient; node: string; revision: number }) {
    const { locale, t } = useI18n();
    const load = useCallback((signal: AbortSignal) => { void revision; return api.host(node, signal); }, [api, node, revision]);
    const host = useResource(load);
    return <section className="panel host-details">
        <div className="panel-heading"><div><h2><span className="panel-title-icon" aria-hidden="true"><IconServerStroked /></span><span className="overview-host-name">{node}</span><span className="muted">{t('overview.hostInfo')}</span></h2><p>{t('overview.hostInfoDesc')}</p></div><RefreshButton loading={host.loading} onClick={host.refresh} /></div>
        <div className="panel-body"><ErrorNotice message={host.error} />{host.data ? <>
            <dl className="detail-grid host-detail-grid">
                <div><dt>{t('overview.hostName')}</dt><dd>{host.data.hostName}</dd></div><div><dt>{t('overview.hypervisor')}</dt><dd>{host.data.hypervisorVersion.length > 64
                    ? <details className="host-version"><summary>{host.data.hypervisorType} · {t('overview.viewVersion')}</summary><p className="mono">{host.data.hypervisorVersion}</p></details>
                    : <>{host.data.hypervisorType} · {host.data.hypervisorVersion}</>}</dd></div>
                <div><dt>libvirt URI</dt><dd className="mono">{host.data.libvirtUri}</dd></div><div><dt>{t('overview.uptime')}</dt><dd>{formatUptime(host.data.metrics?.uptimeSeconds, locale)}</dd></div>
                <div><dt>{t('overview.logicalCpu')}</dt><dd>{formatNumber(host.data.metrics?.logicalCpuCount)} {t('overview.cpuCoreUnit')}</dd></div><div><dt>{t('overview.vmDir')}</dt><dd className="mono">{host.data.metrics?.virtualMachineDirectory || '—'}</dd></div>
            </dl>
            <div className="meter-grid"><ResourceMeter label={t('overview.memoryUsage')} ratio={usedRatio(host.data.metrics?.memoryTotalBytes, host.data.metrics?.memoryAvailableBytes)} detail={t('overview.capacityDetail', { available: formatBytes(host.data.metrics?.memoryAvailableBytes), total: formatBytes(host.data.metrics?.memoryTotalBytes) })} /><ResourceMeter label={t('overview.storageUsage')} ratio={usedRatio(host.data.metrics?.diskTotalBytes, host.data.metrics?.diskAvailableBytes)} detail={t('overview.capacityDetail', { available: formatBytes(host.data.metrics?.diskAvailableBytes), total: formatBytes(host.data.metrics?.diskTotalBytes) })} /></div>
        </> : host.loading ? <LoadingPanel /> : <p className="muted">{t('overview.hostUnavailable')}</p>}</div>
    </section>;
}
