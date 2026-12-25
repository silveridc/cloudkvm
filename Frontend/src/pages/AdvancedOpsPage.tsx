import { useCallback, useState } from 'react';
import { Banner, Button, Input, InputNumber, TabPane, Tabs, Table, Tag, Toast } from '../semi';
import { IconDelete, IconPlus, IconServerStroked, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
import type { AdminActor } from '../resource-types';
import type { BandwidthTemplate, FloatingIp, HaPolicy, HostPciDevice, HostUsbDevice, ReplicationJob } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { CopyValue } from '../CopyValue';
import { formatDate } from '../format';
import { useResource } from '../hooks';

interface AdvancedOpsPageProps {
    api: ApiClient;
    node: string;
    actor: AdminActor;
    canManage: boolean;
}

export default function AdvancedOpsPage({ api, node, actor, canManage }: AdvancedOpsPageProps) {
    const { locale, t } = useI18n();
    const canReadNetwork = hasPermission(actor, 'network.read');
    const canReadVm = hasPermission(actor, 'vm.read');
    const canReadPassthrough = hasPermission(actor, 'passthrough.read');
    const canFloatingIp = canManage && hasPermission(actor, 'floatingip.manage');
    const canBandwidth = canManage && hasPermission(actor, 'bandwidth.manage');
    const canHa = canManage && hasPermission(actor, 'ha.manage');

    const loadFips = useCallback((signal: AbortSignal) => api.floatingIps(node, signal), [api, node]);
    const loadTemplates = useCallback((signal: AbortSignal) => api.bandwidthTemplates(node, signal), [api, node]);
    const loadHa = useCallback((signal: AbortSignal) => api.haPolicies(node, signal), [api, node]);
    const loadRepl = useCallback((signal: AbortSignal) => api.replications(node, signal), [api, node]);
    const loadPci = useCallback((signal: AbortSignal) => api.pciDevices(node, signal), [api, node]);
    const loadUsb = useCallback((signal: AbortSignal) => api.usbDevices(node, signal), [api, node]);

    const fips = useResource(loadFips, 0, canReadNetwork);
    const templates = useResource(loadTemplates, 0, canReadNetwork);
    const ha = useResource(loadHa, 0, canReadVm);
    const repl = useResource(loadRepl, 0, canReadVm);
    const pci = useResource(loadPci, 0, canReadPassthrough);
    const usb = useResource(loadUsb, 0, canReadPassthrough);

    const [fipOpen, setFipOpen] = useState(false);
    const [bindTarget, setBindTarget] = useState<FloatingIp>();
    const [tplOpen, setTplOpen] = useState(false);
    const [error, setError] = useState('');

    async function removeFip(id: string) {
        setError('');
        try { await api.deleteFloatingIp(node, id); Toast.success(t('advOps.fipDeleted')); fips.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function unbindFip(id: string) {
        setError('');
        try { await api.unbindFloatingIp(node, id); Toast.success(t('advOps.fipUnbound')); fips.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function removeTemplate(id: string) {
        setError('');
        try { await api.deleteBandwidthTemplate(node, id); Toast.success(t('advOps.tplDeleted')); templates.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function removeReplication(id: string) {
        setError('');
        try { await api.deleteReplication(node, id); Toast.success(t('advOps.replDeleted')); repl.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>{t('advOps.title')}</h1>
                <p className="muted">{t('advOps.subtitle', { node })}</p>
            </div>
        </div>
        <ErrorNotice message={error} />
        <Tabs type="line" defaultActiveKey="network" tabPaneMotion={false}>
            <TabPane tab={t('advOps.tabNetwork')} itemKey="network">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>{t('advOps.fipsTitle')}</h2>
                            <div className="heading-actions">
                                {canFloatingIp && <Button theme="solid" icon={<IconPlus />} onClick={() => setFipOpen(true)}>{t('advOps.addFip')}</Button>}
                                <RefreshButton loading={fips.loading} onClick={fips.refresh} />
                            </div>
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={fips.error} />
                            {fips.loading && !fips.data ? <LoadingPanel /> : (
                                <Table<FloatingIp>
                                    rowKey="id"
                                    size="small"
                                    pagination={false}
                                    dataSource={fips.data ?? []}
                                    empty={<span className="muted">{t('advOps.noFips')}</span>}
                                    columns={[
                                        { title: t('advOps.colAddr'), dataIndex: 'address', render: (v: string) => <CopyValue value={v} label={t('advOps.fipLabel')} /> },
                                        { title: t('advOps.colStatus'), dataIndex: 'state', render: (v: string) => <Tag size="small" color={v === 'bound' ? 'green' : 'blue'}>{t(v === 'bound' ? 'advOps.bound' : 'advOps.idle')}</Tag> },
                                        { title: t('advOps.colVm'), dataIndex: 'vmName', render: (v?: string | null) => v ? <span className="mono">{v}</span> : '—' },
                                        { title: t('advOps.colNotes'), dataIndex: 'notes', render: (v: string) => v || '—' },
                                        {
                                            title: t('advOps.colActions'),
                                            key: 'actions',
                                            width: 190,
                                            render: (_: unknown, row?: FloatingIp) => row && canFloatingIp ? <div className="table-actions">
                                                {row.state === 'bound'
                                                    ? <Button size="small" onClick={() => { void unbindFip(row.id); }}>{t('advOps.unbind')}</Button>
                                                    : <Button size="small" onClick={() => setBindTarget(row)}>{t('advOps.bind')}</Button>}
                                                <Button size="small" type="danger" icon={<IconDelete />} disabled={row.state === 'bound'} onClick={() => { void removeFip(row.id); }}>{t('common.delete')}</Button>
                                            </div> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>{t('advOps.tplTitle')}</h2>
                            <div className="heading-actions">
                                {canBandwidth && <Button theme="solid" icon={<IconPlus />} onClick={() => setTplOpen(true)}>{t('advOps.newTpl')}</Button>}
                                <RefreshButton loading={templates.loading} onClick={templates.refresh} />
                            </div>
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={templates.error} />
                            {templates.loading && !templates.data ? <LoadingPanel /> : (
                                <Table<BandwidthTemplate>
                                    rowKey="id"
                                    size="small"
                                    pagination={false}
                                    dataSource={templates.data ?? []}
                                    empty={<span className="muted">{t('advOps.noTpl')}</span>}
                                    columns={[
                                        { title: t('advOps.colName'), dataIndex: 'name' },
                                        { title: t('advOps.colInMbps'), dataIndex: 'inboundMbps', render: (v?: number | null) => v ?? t('advOps.unlimited') },
                                        { title: t('advOps.colOutMbps'), dataIndex: 'outboundMbps', render: (v?: number | null) => v ?? t('advOps.unlimited') },
                                        { title: t('advOps.colDiskBps'), dataIndex: 'totalBytesPerSecond', render: (v?: number | null) => v ?? t('advOps.unlimited') },
                                        { title: t('advOps.colDiskIops'), dataIndex: 'totalIops', render: (v?: number | null) => v ?? t('advOps.unlimited') },
                                        {
                                            title: t('advOps.colActions'),
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: BandwidthTemplate) => row && canBandwidth ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeTemplate(row.id); }}>{t('common.delete')}</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>

            <TabPane tab={t('advOps.tabHa')} itemKey="ha">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2>{t('advOps.haTitle')}</h2>
                            <RefreshButton loading={ha.loading} onClick={ha.refresh} />
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={ha.error} />
                            {ha.loading && !ha.data ? <LoadingPanel /> : (
                                <Table<HaPolicy>
                                    rowKey="id"
                                    size="small"
                                    pagination={false}
                                    dataSource={ha.data ?? []}
                                    empty={<span className="muted">{t('advOps.noHa')}</span>}
                                    columns={[
                                        { title: t('advOps.colVmName'), dataIndex: 'vmName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: t('advOps.colStatus'), dataIndex: 'enabled', render: (v: boolean) => <Tag size="small" color={v ? 'green' : 'grey'}>{t(v ? 'common.enabled' : 'common.notEnabled')}</Tag> },
                                        { title: t('advOps.colPriority'), dataIndex: 'priority' },
                                        { title: t('advOps.colMaxRestarts'), dataIndex: 'maxRestarts' },
                                        { title: t('advOps.colQuorum'), dataIndex: 'requireQuorum', render: (v: boolean) => t(v ? 'advOps.quorumEnforced' : 'advOps.quorumOff') },
                                        { title: t('advOps.colUpdated'), dataIndex: 'updatedAt', render: (v: string) => formatDate(v, locale) },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>{t('advOps.replTitle')}</h2>
                            <RefreshButton loading={repl.loading} onClick={repl.refresh} />
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={repl.error} />
                            {repl.loading && !repl.data ? <LoadingPanel /> : (
                                <Table<ReplicationJob>
                                    rowKey="id"
                                    size="small"
                                    pagination={false}
                                    dataSource={repl.data ?? []}
                                    empty={<span className="muted">{t('advOps.noRepl')}</span>}
                                    columns={[
                                        { title: t('advOps.colVmName'), dataIndex: 'vmName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: t('advOps.colTargetNode'), dataIndex: 'targetNode', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: t('advOps.colIntervalHours'), dataIndex: 'intervalHours' },
                                        { title: t('advOps.colStatus'), dataIndex: 'lastStatus', render: (v?: string | null) => v || '—' },
                                        { title: t('advOps.colNextRun'), dataIndex: 'nextRunAt', render: (v: string) => formatDate(v, locale) },
                                        {
                                            title: t('advOps.colActions'),
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: ReplicationJob) => row && canHa ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeReplication(row.id); }}>{t('common.delete')}</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>

            <TabPane tab={t('advOps.tabPassthrough')} itemKey="passthrough">
                <div className="page-stack">
                    <Banner type="info" fullMode={false} closeIcon={null} description={t('advOps.ptBanner')} />
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconServerStroked aria-hidden="true" /></span>{t('advOps.pciTitle')}</h2>
                            <RefreshButton loading={pci.loading} onClick={pci.refresh} />
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={pci.error} />
                            {pci.loading && !pci.data ? <LoadingPanel /> : (
                                <Table<HostPciDevice>
                                    rowKey="address"
                                    size="small"
                                    pagination={{ pageSize: 15 }}
                                    dataSource={pci.data ?? []}
                                    empty={<span className="muted">{t('advOps.noPci')}</span>}
                                    scroll={{ x: 760 }}
                                    columns={[
                                        { title: t('advOps.colPciAddr'), dataIndex: 'address', render: (v: string) => <CopyValue value={v} label={t('advOps.colPciAddr')} /> },
                                        { title: t('advOps.colVendorDevice'), key: 'ids', render: (_: unknown, row?: HostPciDevice) => row ? <span className="mono">{row.vendorId}:{row.deviceId}</span> : '—' },
                                        { title: t('advOps.colPciClass'), dataIndex: 'pciClass', render: (v: string) => <span className="mono">{v || '—'}</span> },
                                        { title: t('advOps.colIommu'), dataIndex: 'iommuGroup', render: (v: string) => v || '—' },
                                        { title: t('advOps.colDriver'), dataIndex: 'driver', render: (v: string) => v || '—' },
                                        { title: 'vGPU/MDEV', dataIndex: 'isVgpuOrMdev', render: (v: boolean) => v ? <Tag size="small" color="red">{t('advOps.unsupported')}</Tag> : '—' },
                                        { title: t('advOps.colAssignedVm'), dataIndex: 'assignedVmName', render: (v: string) => v ? <Tag size="small" color="blue">{v}</Tag> : t('advOps.idle') },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>{t('advOps.usbTitle')}</h2>
                            <RefreshButton loading={usb.loading} onClick={usb.refresh} />
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={usb.error} />
                            {usb.loading && !usb.data ? <LoadingPanel /> : (
                                <Table<HostUsbDevice>
                                    rowKey={row => row ? `${row.busNum}:${row.devNum}:${row.vendorId}:${row.productId}` : ''}
                                    size="small"
                                    pagination={false}
                                    dataSource={usb.data ?? []}
                                    empty={<span className="muted">{t('advOps.noUsb')}</span>}
                                    columns={[
                                        { title: 'Vendor:Product', key: 'vp', render: (_: unknown, row?: HostUsbDevice) => row ? <CopyValue value={`${row.vendorId}:${row.productId}`} label="USB ID" /> : '—' },
                                        { title: 'Bus/Dev', key: 'bd', render: (_: unknown, row?: HostUsbDevice) => row ? `${row.busNum}/${row.devNum}` : '—' },
                                        { title: t('advOps.colUsbName'), dataIndex: 'productName', render: (v: string) => v || '—' },
                                        { title: t('advOps.colAssignedVm'), dataIndex: 'assignedVmName', render: (v: string) => v ? <Tag size="small" color="blue">{v}</Tag> : t('advOps.idle') },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>
        </Tabs>

        {fipOpen && <CreateFipDialog api={api} node={node} onClose={() => setFipOpen(false)} onDone={() => { setFipOpen(false); fips.refresh(); }} />}
        {bindTarget && <BindFipDialog api={api} node={node} fip={bindTarget} onClose={() => setBindTarget(undefined)} onDone={() => { setBindTarget(undefined); fips.refresh(); }} />}
        {tplOpen && <CreateTemplateDialog api={api} node={node} onClose={() => setTplOpen(false)} onDone={() => { setTplOpen(false); templates.refresh(); }} />}
    </div>;
}

function CreateFipDialog({ api, node, onClose, onDone }: { api: ApiClient; node: string; onClose: () => void; onDone: () => void }) {
    const { t } = useI18n();
    const [address, setAddress] = useState('');
    const [notes, setNotes] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try { await api.createFloatingIp(node, { address: address.trim(), notes: notes.trim() || undefined }); Toast.success(t('advOps.fipCreated')); onDone(); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('advOps.dialogFipTitle')} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('advOps.dialogFipSubmit')}>
        <Field label={t('advOps.fieldFipAddr')} htmlFor="fip-addr"><Input id="fip-addr" value={address} placeholder={t('advOps.fieldFipPlaceholder')} onChange={setAddress} /></Field>
        <Field label={t('advOps.colNotes')} htmlFor="fip-notes"><Input id="fip-notes" value={notes} maxLength={256} onChange={setNotes} /></Field>
    </ActionDialog>;
}

function BindFipDialog({ api, node, fip, onClose, onDone }: { api: ApiClient; node: string; fip: FloatingIp; onClose: () => void; onDone: () => void }) {
    const { t } = useI18n();
    const [vmUuid, setVmUuid] = useState('');
    const [vmName, setVmName] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try { await api.bindFloatingIp(node, fip.id, { vmUuid: vmUuid.trim(), vmName: vmName.trim() }); Toast.success(t('advOps.fipBound')); onDone(); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('advOps.dialogBindTitle', { address: fip.address })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('advOps.dialogBindSubmit')}>
        <Field label={t('advOps.fieldVmName')} htmlFor="bind-vm-name"><Input id="bind-vm-name" value={vmName} onChange={setVmName} /></Field>
        <Field label={t('advOps.fieldVmUuid')} htmlFor="bind-vm-uuid"><Input id="bind-vm-uuid" value={vmUuid} onChange={setVmUuid} /></Field>
    </ActionDialog>;
}

function CreateTemplateDialog({ api, node, onClose, onDone }: { api: ApiClient; node: string; onClose: () => void; onDone: () => void }) {
    const { t } = useI18n();
    const [name, setName] = useState('');
    const [inboundMbps, setInboundMbps] = useState<number | string>(100);
    const [outboundMbps, setOutboundMbps] = useState<number | string>(100);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try {
            await api.createBandwidthTemplate(node, {
                name: name.trim(),
                inboundMbps: Number(inboundMbps) || undefined,
                outboundMbps: Number(outboundMbps) || undefined,
            });
            Toast.success(t('advOps.tplCreated'));
            onDone();
        }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('advOps.dialogTplTitle')} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('advOps.dialogTplSubmit')}>
        <Field label={t('advOps.fieldTplName')} htmlFor="tpl-name"><Input id="tpl-name" value={name} maxLength={64} onChange={setName} /></Field>
        <Field label={t('advOps.fieldInLimit')} htmlFor="tpl-in"><InputNumber id="tpl-in" min={0} precision={0} value={inboundMbps} onChange={setInboundMbps} /></Field>
        <Field label={t('advOps.fieldOutLimit')} htmlFor="tpl-out"><InputNumber id="tpl-out" min={0} precision={0} value={outboundMbps} onChange={setOutboundMbps} /></Field>
    </ActionDialog>;
}
