import { useCallback, useState } from 'react';
import { Banner, Button, Input, InputNumber, TabPane, Tabs, Table, Tag, Toast } from '../semi';
import { IconDelete, IconPlus, IconServerStroked, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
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
        try { await api.deleteFloatingIp(node, id); Toast.success('弹性 IP 已删除'); fips.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function unbindFip(id: string) {
        setError('');
        try { await api.unbindFloatingIp(node, id); Toast.success('弹性 IP 已解绑'); fips.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function removeTemplate(id: string) {
        setError('');
        try { await api.deleteBandwidthTemplate(node, id); Toast.success('带宽模板已删除'); templates.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function removeReplication(id: string) {
        setError('');
        try { await api.deleteReplication(node, id); Toast.success('复制任务已删除'); repl.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>高可用与直通</h1>
                <p className="muted">节点 {node} 的弹性 IP、带宽限速模板、HA 策略、复制计划与硬件直通设备（不支持 vGPU）。</p>
            </div>
        </div>
        <ErrorNotice message={error} />
        <Tabs type="line" defaultActiveKey="network" tabPaneMotion={false}>
            <TabPane tab="弹性 IP 与带宽模板" itemKey="network">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>弹性 / 浮动 IP</h2>
                            <div className="heading-actions">
                                {canFloatingIp && <Button theme="solid" icon={<IconPlus />} onClick={() => setFipOpen(true)}>登记弹性 IP</Button>}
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
                                    empty={<span className="muted">暂无弹性 IP 记录</span>}
                                    columns={[
                                        { title: '地址', dataIndex: 'address', render: (v: string) => <CopyValue value={v} label="弹性 IP" /> },
                                        { title: '状态', dataIndex: 'state', render: (v: string) => <Tag size="small" color={v === 'bound' ? 'green' : 'blue'}>{v === 'bound' ? '已绑定' : '空闲'}</Tag> },
                                        { title: '绑定虚拟机', dataIndex: 'vmName', render: (v?: string | null) => v ? <span className="mono">{v}</span> : '—' },
                                        { title: '备注', dataIndex: 'notes', render: (v: string) => v || '—' },
                                        {
                                            title: '操作',
                                            key: 'actions',
                                            width: 190,
                                            render: (_: unknown, row?: FloatingIp) => row && canFloatingIp ? <div className="table-actions">
                                                {row.state === 'bound'
                                                    ? <Button size="small" onClick={() => { void unbindFip(row.id); }}>解绑</Button>
                                                    : <Button size="small" onClick={() => setBindTarget(row)}>绑定</Button>}
                                                <Button size="small" type="danger" icon={<IconDelete />} disabled={row.state === 'bound'} onClick={() => { void removeFip(row.id); }}>删除</Button>
                                            </div> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>带宽与 IOPS 限速模板</h2>
                            <div className="heading-actions">
                                {canBandwidth && <Button theme="solid" icon={<IconPlus />} onClick={() => setTplOpen(true)}>新建模板</Button>}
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
                                    empty={<span className="muted">暂无带宽限速模板</span>}
                                    columns={[
                                        { title: '名称', dataIndex: 'name' },
                                        { title: '入站 (Mbps)', dataIndex: 'inboundMbps', render: (v?: number | null) => v ?? '不限' },
                                        { title: '出站 (Mbps)', dataIndex: 'outboundMbps', render: (v?: number | null) => v ?? '不限' },
                                        { title: '磁盘限速 (B/s)', dataIndex: 'totalBytesPerSecond', render: (v?: number | null) => v ?? '不限' },
                                        { title: '磁盘 IOPS', dataIndex: 'totalIops', render: (v?: number | null) => v ?? '不限' },
                                        {
                                            title: '操作',
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: BandwidthTemplate) => row && canBandwidth ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeTemplate(row.id); }}>删除</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>

            <TabPane tab="HA 与定时复制" itemKey="ha">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2>高可用策略（HA）</h2>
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
                                    empty={<span className="muted">暂无 HA 策略（可在虚拟机详情「迁移与安全」配置）</span>}
                                    columns={[
                                        { title: '虚拟机', dataIndex: 'vmName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: '状态', dataIndex: 'enabled', render: (v: boolean) => <Tag size="small" color={v ? 'green' : 'grey'}>{v ? '已启用' : '已停用'}</Tag> },
                                        { title: '优先级', dataIndex: 'priority' },
                                        { title: '最大重启', dataIndex: 'maxRestarts' },
                                        { title: '仲裁保护', dataIndex: 'requireQuorum', render: (v: boolean) => v ? '强制 Quorum' : '关闭' },
                                        { title: '更新时间', dataIndex: 'updatedAt', render: (v: string) => formatDate(v) },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>定时复制任务</h2>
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
                                    empty={<span className="muted">暂无复制任务</span>}
                                    columns={[
                                        { title: '虚拟机', dataIndex: 'vmName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: '目标节点', dataIndex: 'targetNode', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: '间隔（小时）', dataIndex: 'intervalHours' },
                                        { title: '状态', dataIndex: 'lastStatus', render: (v?: string | null) => v || '—' },
                                        { title: '下次执行', dataIndex: 'nextRunAt', render: (v: string) => formatDate(v) },
                                        {
                                            title: '操作',
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: ReplicationJob) => row && canHa ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeReplication(row.id); }}>删除</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>

            <TabPane tab="硬件直通设备" itemKey="passthrough">
                <div className="page-stack">
                    <Banner type="info" fullMode={false} closeIcon={null} description="仅支持物理 PCI/USB 设备独占直通；已按规划排除 vGPU/MDEV。" />
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconServerStroked aria-hidden="true" /></span>宿主机 PCI 设备</h2>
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
                                    empty={<span className="muted">未发现 PCI 设备</span>}
                                    scroll={{ x: 760 }}
                                    columns={[
                                        { title: 'PCI 地址', dataIndex: 'address', render: (v: string) => <CopyValue value={v} label="PCI 地址" /> },
                                        { title: '厂商:设备', key: 'ids', render: (_: unknown, row?: HostPciDevice) => row ? <span className="mono">{row.vendorId}:{row.deviceId}</span> : '—' },
                                        { title: '类型码', dataIndex: 'pciClass', render: (v: string) => <span className="mono">{v || '—'}</span> },
                                        { title: 'IOMMU 组', dataIndex: 'iommuGroup', render: (v: string) => v || '—' },
                                        { title: '驱动', dataIndex: 'driver', render: (v: string) => v || '—' },
                                        { title: 'vGPU/MDEV', dataIndex: 'isVgpuOrMdev', render: (v: boolean) => v ? <Tag size="small" color="red">不支持</Tag> : '—' },
                                        { title: '占用虚拟机', dataIndex: 'assignedVmName', render: (v: string) => v ? <Tag size="small" color="blue">{v}</Tag> : '空闲' },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>宿主机 USB 设备</h2>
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
                                    empty={<span className="muted">未发现 USB 设备</span>}
                                    columns={[
                                        { title: 'Vendor:Product', key: 'vp', render: (_: unknown, row?: HostUsbDevice) => row ? <CopyValue value={`${row.vendorId}:${row.productId}`} label="USB ID" /> : '—' },
                                        { title: 'Bus/Dev', key: 'bd', render: (_: unknown, row?: HostUsbDevice) => row ? `${row.busNum}/${row.devNum}` : '—' },
                                        { title: '设备名', dataIndex: 'productName', render: (v: string) => v || '—' },
                                        { title: '占用虚拟机', dataIndex: 'assignedVmName', render: (v: string) => v ? <Tag size="small" color="blue">{v}</Tag> : '空闲' },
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
    const [address, setAddress] = useState('');
    const [notes, setNotes] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try { await api.createFloatingIp(node, { address: address.trim(), notes: notes.trim() || undefined }); Toast.success('弹性 IP 已登记'); onDone(); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title="登记弹性 IP" busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认登记">
        <Field label="IP 地址（IPv4/IPv6）" htmlFor="fip-addr"><Input id="fip-addr" value={address} placeholder="如 203.0.113.10 或 2001:db8::10" onChange={setAddress} /></Field>
        <Field label="备注" htmlFor="fip-notes"><Input id="fip-notes" value={notes} maxLength={256} onChange={setNotes} /></Field>
    </ActionDialog>;
}

function BindFipDialog({ api, node, fip, onClose, onDone }: { api: ApiClient; node: string; fip: FloatingIp; onClose: () => void; onDone: () => void }) {
    const [vmUuid, setVmUuid] = useState('');
    const [vmName, setVmName] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try { await api.bindFloatingIp(node, fip.id, { vmUuid: vmUuid.trim(), vmName: vmName.trim() }); Toast.success('弹性 IP 已绑定'); onDone(); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={`绑定弹性 IP · ${fip.address}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认绑定">
        <Field label="虚拟机技术名" htmlFor="bind-vm-name"><Input id="bind-vm-name" value={vmName} onChange={setVmName} /></Field>
        <Field label="虚拟机 UUID" htmlFor="bind-vm-uuid"><Input id="bind-vm-uuid" value={vmUuid} onChange={setVmUuid} /></Field>
    </ActionDialog>;
}

function CreateTemplateDialog({ api, node, onClose, onDone }: { api: ApiClient; node: string; onClose: () => void; onDone: () => void }) {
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
            Toast.success('带宽模板已创建');
            onDone();
        }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title="新建带宽限速模板" busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认创建">
        <Field label="模板名称" htmlFor="tpl-name"><Input id="tpl-name" value={name} maxLength={64} onChange={setName} /></Field>
        <Field label="入站上限 (Mbps)" htmlFor="tpl-in"><InputNumber id="tpl-in" min={0} precision={0} value={inboundMbps} onChange={setInboundMbps} /></Field>
        <Field label="出站上限 (Mbps)" htmlFor="tpl-out"><InputNumber id="tpl-out" min={0} precision={0} value={outboundMbps} onChange={setOutboundMbps} /></Field>
    </ActionDialog>;
}
