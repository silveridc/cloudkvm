import { useCallback } from 'react';
import { Table, Tag } from '../semi';
import { IconDisc, IconLayers } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { useI18n } from '../i18n';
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
    const { locale, t } = useI18n();
    const loadPools = useCallback((signal: AbortSignal) => api.storagePools(node, signal), [api, node]);
    const loadIsos = useCallback((signal: AbortSignal) => api.isoImages(node, signal), [api, node]);
    const pools = useResource(loadPools, 30_000, Boolean(node));
    const isos = useResource(loadIsos, 30_000, Boolean(node));

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>{t('storage.title')}</h1>
                <p className="muted">{t('storage.subtitle', { node })}</p>
            </div>
            <RefreshButton loading={pools.loading || isos.loading} onClick={() => { pools.refresh(); isos.refresh(); }} />
        </div>

        <section className="panel" aria-label={t('storage.ariaPools')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconLayers aria-hidden="true" /></span>{t('storage.poolsTitle')}</h2>
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={pools.error} />
                {pools.loading && !pools.data ? <LoadingPanel /> : (
                    <Table<StoragePool>
                        rowKey={row => row ? `${row.kind}:${row.name}` : ''}
                        size="small"
                        pagination={false}
                        dataSource={pools.data ?? []}
                        empty={<span className="muted">{t('storage.poolsEmpty')}</span>}
                        scroll={{ x: 760 }}
                        columns={[
                            {
                                title: t('storage.colPool'),
                                dataIndex: 'name',
                                render: (name: string) => <strong className="mono">{name}</strong>,
                            },
                            {
                                title: t('storage.colKind'),
                                dataIndex: 'kind',
                                width: 120,
                                render: (kind: string) => <Tag size="small" color={kind === 'lvm-thin' ? 'purple' : 'blue'}>{kind === 'lvm-thin' ? 'LVM-Thin' : 'Directory'}</Tag>,
                            },
                            {
                                title: t('storage.colPath'),
                                dataIndex: 'path',
                                render: (value: string) => value ? <CopyValue value={value} label={t('storage.copyPath')} /> : '—',
                            },
                            {
                                title: t('storage.colContents'),
                                dataIndex: 'contents',
                                render: (contents: string[]) => <span className="table-actions">{contents.map(item => <Tag key={item} size="small">{item}</Tag>)}</span>,
                            },
                            {
                                title: t('storage.colStatus'),
                                dataIndex: 'available',
                                width: 90,
                                render: (available: boolean) => <Tag size="small" color={available ? 'green' : 'amber'}>{available ? t('common.available') : t('common.notCreated')}</Tag>,
                            },
                            {
                                title: t('storage.colUsage'),
                                key: 'usage',
                                width: 240,
                                render: (_: unknown, row: StoragePool) => {
                                    const ratio = usedRatio(row.totalBytes, row.availableBytes);
                                    if (ratio === undefined) return <span className="muted">—</span>;
                                    return <div>
                                        <ResourceMeter label={t('storage.meterLabel', { name: row.name })} ratio={ratio} />
                                        <small className="muted">{formatBytes((row.totalBytes ?? 0) - (row.availableBytes ?? 0))} / {formatBytes(row.totalBytes)}</small>
                                    </div>;
                                },
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label={t('storage.ariaIsos')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconDisc aria-hidden="true" /></span>{t('storage.isosTitle')}</h2>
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
                        empty={<span className="muted">{t('storage.isosEmpty')}</span>}
                        scroll={{ x: 560 }}
                        columns={[
                            {
                                title: t('storage.colFileName'),
                                dataIndex: 'fileName',
                                render: (value: string) => <CopyValue value={value} label={t('storage.copyIso')} />,
                            },
                            {
                                title: t('storage.colSize'),
                                dataIndex: 'sizeBytes',
                                width: 140,
                                render: (value: number) => formatBytes(value),
                            },
                            {
                                title: t('storage.colModifiedAt'),
                                dataIndex: 'modifiedAt',
                                width: 200,
                                render: (value: string) => formatDate(value, locale),
                            },
                        ]}
                    />
                )}
            </div>
        </section>
    </div>;
}
