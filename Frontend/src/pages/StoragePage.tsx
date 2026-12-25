import { useCallback } from 'react';
import { Table, Tag } from '../semi';
import { IconDisc, IconLayers } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import type { IsoImage, StoragePool } from '../types';
import { CopyValue } from '../CopyValue';
import { ErrorNotice, LoadingPanel, RefreshButton, ResourceMeter } from '../components';
import { formatBytes, formatDate, usedRatio } from '../format';
import { useResource } from '../hooks';

interface StoragePageProps {
    api: ApiClient;
    node: string;
}

export default function StoragePage({ api, node }: StoragePageProps) {
    const loadPools = useCallback((signal: AbortSignal) => api.storagePools(node, signal), [api, node]);
    const loadIsos = useCallback((signal: AbortSignal) => api.isoImages(node, signal), [api, node]);
    const pools = useResource(loadPools, 30_000, Boolean(node));
    const isos = useResource(loadIsos, 30_000, Boolean(node));

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>存储与 ISO</h1>
                <p className="muted">节点 {node} 的受管存储池与 ISO 介质库只读视图（支持 Directory 与 LVM-Thin 自动探测）。</p>
            </div>
            <RefreshButton loading={pools.loading || isos.loading} onClick={() => { pools.refresh(); isos.refresh(); }} />
        </div>

        <section className="panel" aria-label="存储池列表">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconLayers aria-hidden="true" /></span>存储池</h2>
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={pools.error} />
                {pools.loading && !pools.data ? <LoadingPanel /> : (
                    <Table<StoragePool>
                        rowKey={row => row ? `${row.kind}:${row.name}` : ''}
                        size="small"
                        pagination={false}
                        dataSource={pools.data ?? []}
                        empty={<span className="muted">暂无可用存储池</span>}
                        scroll={{ x: 760 }}
                        columns={[
                            {
                                title: '存储池',
                                dataIndex: 'name',
                                render: (name: string) => <strong className="mono">{name}</strong>,
                            },
                            {
                                title: '类型',
                                dataIndex: 'kind',
                                width: 120,
                                render: (kind: string) => <Tag size="small" color={kind === 'lvm-thin' ? 'purple' : 'blue'}>{kind === 'lvm-thin' ? 'LVM-Thin' : 'Directory'}</Tag>,
                            },
                            {
                                title: '路径',
                                dataIndex: 'path',
                                render: (value: string) => value ? <CopyValue value={value} label="存储路径" /> : '—',
                            },
                            {
                                title: '内容类型',
                                dataIndex: 'contents',
                                render: (contents: string[]) => <span className="table-actions">{contents.map(item => <Tag key={item} size="small">{item}</Tag>)}</span>,
                            },
                            {
                                title: '状态',
                                dataIndex: 'available',
                                width: 90,
                                render: (available: boolean) => <Tag size="small" color={available ? 'green' : 'amber'}>{available ? '就绪' : '未创建'}</Tag>,
                            },
                            {
                                title: '容量使用',
                                key: 'usage',
                                width: 240,
                                render: (_: unknown, row: StoragePool) => {
                                    const ratio = usedRatio(row.totalBytes, row.availableBytes);
                                    if (ratio === undefined) return <span className="muted">—</span>;
                                    return <div>
                                        <ResourceMeter label={`${row.name} 使用率`} ratio={ratio} />
                                        <small className="muted">{formatBytes((row.totalBytes ?? 0) - (row.availableBytes ?? 0))} / {formatBytes(row.totalBytes)}</small>
                                    </div>;
                                },
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label="ISO 镜像库">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconDisc aria-hidden="true" /></span>ISO 镜像库</h2>
                {isos.data?.directory && <span className="muted mono">{isos.data.directory}</span>}
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={isos.error} />
                {isos.loading && !isos.data ? <LoadingPanel /> : (
                    <Table<IsoImage>
                        rowKey="fileName"
                        size="small"
                        pagination={false}
                        dataSource={isos.data?.images ?? []}
                        empty={<span className="muted">受管 ISO 目录中暂无 .iso 文件</span>}
                        scroll={{ x: 560 }}
                        columns={[
                            {
                                title: '文件名',
                                dataIndex: 'fileName',
                                render: (value: string) => <CopyValue value={value} label="ISO 文件名" />,
                            },
                            {
                                title: '大小',
                                dataIndex: 'sizeBytes',
                                width: 140,
                                render: (value: number) => formatBytes(value),
                            },
                            {
                                title: '修改时间',
                                dataIndex: 'modifiedAt',
                                width: 200,
                                render: (value: string) => formatDate(value),
                            },
                        ]}
                    />
                )}
            </div>
        </section>
    </div>;
}
