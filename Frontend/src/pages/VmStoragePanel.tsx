import { useCallback, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Table, Tag, Toast } from '../semi';
import { IconDelete, IconDisc, IconLayers, IconPlus } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import type { AcceptedOperation, Vm, VmDataDisk } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { formatBytes } from '../format';
import { useIntentKey, useResource } from '../hooks';

interface VmStoragePanelProps {
    api: ApiClient;
    node: string;
    vm: Vm;
    actor: AdminActor;
    canManage: boolean;
    configOnly: boolean;
    fullAdopted: boolean;
    onAccepted?: (accepted: AcceptedOperation) => void;
}

export default function VmStoragePanel({ api, node, vm, actor, canManage, configOnly, fullAdopted, onAccepted }: VmStoragePanelProps) {
    const canReadVm = hasPermission(actor, 'vm.read');
    const canReadStorage = hasPermission(actor, 'storage.read');
    const canManageDisks = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'storage.manage');
    const canMountIso = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'iso.mount');

    const loadDisks = useCallback((signal: AbortSignal) => api.vmDataDisks(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const loadMedia = useCallback((signal: AbortSignal) => api.vmMedia(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const loadIsos = useCallback((signal: AbortSignal) => api.isoImages(node, signal), [api, node]);

    const disks = useResource(loadDisks, 0, canReadVm);
    const media = useResource(loadMedia, 0, canReadVm);
    const isos = useResource(loadIsos, 0, canReadStorage);

    const [attachOpen, setAttachOpen] = useState(false);
    const [resizeTarget, setResizeTarget] = useState<VmDataDisk>();
    const [detachTarget, setDetachTarget] = useState<VmDataDisk>();
    const [mountOpen, setMountOpen] = useState(false);
    const [ejectOpen, setEjectOpen] = useState(false);

    return <div className="page-stack">
        {(configOnly || fullAdopted) && <Banner
            type="info"
            fullMode={false}
            closeIcon={null}
            description="仅原生受管虚拟机支持新增/扩容/卸载数据盘以及受管 ISO 光驱挂载。"
        />}

        <section className="panel" aria-label="数据盘管理">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconLayers aria-hidden="true" /></span>数据盘</h2>
                <div className="heading-actions">
                    {canManageDisks && <Button theme="solid" icon={<IconPlus />} onClick={() => setAttachOpen(true)}>挂载新数据盘</Button>}
                    <RefreshButton loading={disks.loading} onClick={disks.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">管理 virtio qcow2 数据盘（vdb–vdz），系统盘 vda 在「概览与配置」中管理。数据盘仅支持扩容。</p>
                <ErrorNotice message={disks.error} />
                {disks.loading && !disks.data ? <LoadingPanel /> : (
                    <Table<VmDataDisk>
                        rowKey="targetDevice"
                        size="small"
                        pagination={false}
                        dataSource={disks.data ?? []}
                        empty={<span className="muted">暂无附加数据盘</span>}
                        scroll={{ x: 760 }}
                        columns={[
                            { title: '设备', dataIndex: 'targetDevice', width: 90, render: (value: string) => <strong className="mono">{value}</strong> },
                            { title: '文件', dataIndex: 'fileName', render: (value: string) => <span className="mono">{value || '—'}</span> },
                            { title: '格式', dataIndex: 'format', width: 90, render: (value: string) => <Tag size="small">{value}</Tag> },
                            { title: '虚拟容量', dataIndex: 'virtualSizeBytes', width: 130, render: (value: number) => formatBytes(value) },
                            { title: '实际占用', dataIndex: 'physicalSizeBytes', width: 130, render: (value: number) => formatBytes(value) },
                            {
                                title: '操作',
                                key: 'actions',
                                width: 160,
                                render: (_: unknown, row: VmDataDisk) => canManageDisks && row.managed ? <div className="table-actions">
                                    <Button size="small" disabled={!row.canResize} onClick={() => setResizeTarget(row)}>扩容</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setDetachTarget(row)}>卸载</Button>
                                </div> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label="光驱与 ISO 挂载">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconDisc aria-hidden="true" /></span>光驱与 ISO 镜像（sdc）</h2>
                <RefreshButton loading={media.loading} onClick={media.refresh} />
            </div>
            <div className="panel-body page-stack">
                <p className="muted">使用独立 SATA 光驱 sdc 挂载受管目录 ISO，避免与 Cloud-Init 或救援模式（sdb）冲突。</p>
                <ErrorNotice message={media.error} />
                {media.loading && !media.data ? <LoadingPanel /> : (
                    <>
                        <dl className="detail-grid">
                            <div><dt>设备目标</dt><dd className="mono">{media.data?.targetDevice || 'sdc'}</dd></div>
                            <div><dt>当前挂载 ISO</dt><dd>{media.data?.mountedIsoFileName ? <span className="mono">{media.data.mountedIsoFileName}</span> : '未挂载'}</dd></div>
                        </dl>
                        {canMountIso && <div className="table-actions">
                            <Button theme="solid" icon={<IconDisc />} onClick={() => setMountOpen(true)}>挂载 ISO</Button>
                            {media.data?.mountedIsoFileName && <Button type="danger" onClick={() => setEjectOpen(true)}>卸载 ISO</Button>}
                        </div>}
                    </>
                )}
            </div>
        </section>

        {attachOpen && <AttachDataDiskDialog
            api={api}
            node={node}
            vm={vm}
            onClose={() => setAttachOpen(false)}
            onAccepted={accepted => { setAttachOpen(false); disks.refresh(); onAccepted?.(accepted); }}
        />}
        {resizeTarget && <ResizeDataDiskDialog
            api={api}
            node={node}
            vm={vm}
            disk={resizeTarget}
            onClose={() => setResizeTarget(undefined)}
            onAccepted={accepted => { setResizeTarget(undefined); disks.refresh(); onAccepted?.(accepted); }}
        />}
        {detachTarget && <DetachDataDiskDialog
            api={api}
            node={node}
            vm={vm}
            disk={detachTarget}
            onClose={() => setDetachTarget(undefined)}
            onAccepted={accepted => { setDetachTarget(undefined); disks.refresh(); onAccepted?.(accepted); }}
        />}
        {mountOpen && <MountIsoDialog
            api={api}
            node={node}
            vm={vm}
            isoOptions={(isos.data?.images ?? []).map(item => ({ label: `${item.fileName} (${formatBytes(item.sizeBytes)})`, value: item.fileName }))}
            onClose={() => setMountOpen(false)}
            onAccepted={accepted => { setMountOpen(false); media.refresh(); onAccepted?.(accepted); }}
        />}
        {ejectOpen && <EjectIsoDialog
            api={api}
            node={node}
            vm={vm}
            isoName={media.data?.mountedIsoFileName || ''}
            onClose={() => setEjectOpen(false)}
            onAccepted={accepted => { setEjectOpen(false); media.refresh(); onAccepted?.(accepted); }}
        />}
    </div>;
}

function AttachDataDiskDialog({ api, node, vm, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const [sizeGiB, setSizeGiB] = useState<number | string>(20);
    const [diskId, setDiskId] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        const size = Math.round(Number(sizeGiB));
        if (!Number.isFinite(size) || size < 1 || size > 65536) { setError('容量必须是 1–65536 GiB。'); return; }
        setBusy(true); setError('');
        try {
            const accepted = await api.createDataDisk(
                node,
                vm.name,
                { expectedUuid: vm.uuid, sizeGiB: size, diskId: diskId.trim() || undefined },
                intent.key({ node, name: vm.name, uuid: vm.uuid, size, diskId: diskId.trim() }),
            );
            intent.reset();
            Toast.success('数据盘创建并挂载任务已受理');
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={`挂载新数据盘 · ${vm.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认创建">
        <Field label="容量（GiB）" htmlFor="datadisk-size"><InputNumber id="datadisk-size" min={1} max={65536} precision={0} value={sizeGiB} disabled={busy} onChange={setSizeGiB} /></Field>
        <Field label="标识（可选）" htmlFor="datadisk-id" hint="留空自动生成，用于文件名 data-<id>.qcow2。"><Input id="datadisk-id" value={diskId} maxLength={32} disabled={busy} onChange={setDiskId} /></Field>
    </ActionDialog>;
}

function ResizeDataDiskDialog({ api, node, vm, disk, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; disk: VmDataDisk; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const currentGiB = Math.max(1, Math.ceil(disk.virtualSizeBytes / (1024 * 1024 * 1024)));
    const [sizeGiB, setSizeGiB] = useState<number | string>(currentGiB + 10);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        const size = Math.round(Number(sizeGiB));
        if (!Number.isFinite(size) || size <= currentGiB) { setError(`目标容量必须大于当前 ${currentGiB} GiB。`); return; }
        setBusy(true); setError('');
        try {
            const accepted = await api.resizeDataDisk(
                node,
                vm.name,
                disk.targetDevice,
                { expectedUuid: vm.uuid, sizeGiB: size },
                intent.key({ node, name: vm.name, uuid: vm.uuid, target: disk.targetDevice, size }),
            );
            intent.reset();
            Toast.success('数据盘扩容任务已受理');
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={`扩容数据盘 · ${disk.targetDevice}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认扩容">
        <Banner type="warning" fullMode={false} closeIcon={null} description="仅支持扩容，输入目标总容量。客户机内需自行扩展分区或文件系统。" />
        <Field label="目标总容量（GiB）" htmlFor="datadisk-resize"><InputNumber id="datadisk-resize" min={currentGiB + 1} max={65536} precision={0} value={sizeGiB} disabled={busy} onChange={setSizeGiB} /></Field>
    </ActionDialog>;
}

function DetachDataDiskDialog({ api, node, vm, disk, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; disk: VmDataDisk; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const [deleteFile, setDeleteFile] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true); setError('');
        try {
            const accepted = await api.detachDataDisk(
                node,
                vm.name,
                disk.targetDevice,
                vm.uuid,
                deleteFile,
                intent.key({ node, name: vm.name, uuid: vm.uuid, target: disk.targetDevice, deleteFile }),
            );
            intent.reset();
            Toast.success('数据盘卸载任务已受理');
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={`卸载数据盘 · ${disk.targetDevice}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认卸载">
        <p>将从虚拟机 <strong className="mono">{vm.name}</strong> 移除数据盘 <strong className="mono">{disk.fileName}</strong>。</p>
        <Checkbox checked={deleteFile} disabled={busy} onChange={event => setDeleteFile(Boolean(event.target.checked))}>同时删除磁盘文件（需虚拟机处于关机状态）</Checkbox>
    </ActionDialog>;
}

function MountIsoDialog({ api, node, vm, isoOptions, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; isoOptions: { label: string; value: string }[]; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const [isoFileName, setIsoFileName] = useState(isoOptions[0]?.value || '');
    const [applyLive, setApplyLive] = useState(true);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        if (!isoFileName.trim()) { setError('请选择要挂载的 ISO 镜像。'); return; }
        setBusy(true); setError('');
        try {
            const accepted = await api.mountIso(
                node,
                vm.name,
                { expectedUuid: vm.uuid, isoFileName: isoFileName.trim(), applyLive },
                intent.key({ node, name: vm.name, uuid: vm.uuid, isoFileName: isoFileName.trim(), applyLive }),
            );
            intent.reset();
            Toast.success('ISO 挂载任务已受理');
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={`挂载 ISO · ${vm.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认挂载">
        <Field label="ISO 文件名" htmlFor="iso-select">
            {isoOptions.length > 0
                ? <Select id="iso-select" value={isoFileName} optionList={isoOptions} disabled={busy} style={{ width: '100%' }} onSelect={value => setIsoFileName(String(value))} />
                : <Input id="iso-select" value={isoFileName} placeholder="例如 ubuntu-24.04.iso" disabled={busy} onChange={setIsoFileName} />}
        </Field>
        <Checkbox checked={applyLive} disabled={busy} onChange={event => setApplyLive(Boolean(event.target.checked))}>若虚拟机正在运行，同时热更新光驱介质</Checkbox>
    </ActionDialog>;
}

function EjectIsoDialog({ api, node, vm, isoName, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; isoName: string; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const [applyLive, setApplyLive] = useState(true);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        setBusy(true); setError('');
        try {
            const accepted = await api.ejectIso(
                node,
                vm.name,
                vm.uuid,
                applyLive,
                intent.key({ node, name: vm.name, uuid: vm.uuid, applyLive, op: 'eject' }),
            );
            intent.reset();
            Toast.success('ISO 卸载任务已受理');
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={`卸载 ISO · ${vm.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认卸载">
        <p>确认卸载当前挂载的 ISO <strong className="mono">{isoName}</strong>？</p>
        <Checkbox checked={applyLive} disabled={busy} onChange={event => setApplyLive(Boolean(event.target.checked))}>若虚拟机正在运行，同时热弹出介质</Checkbox>
    </ActionDialog>;
}
