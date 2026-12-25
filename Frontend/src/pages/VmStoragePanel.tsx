import { useCallback, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Table, Tag, Toast } from '../semi';
import { IconDelete, IconDisc, IconLayers, IconPlus } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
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
    const { t } = useI18n();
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
            description={t('vmStor.banner')}
        />}

        <section className="panel" aria-label={t('vmStor.disksAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconLayers aria-hidden="true" /></span>{t('vmStor.disksTitle')}</h2>
                <div className="heading-actions">
                    {canManageDisks && <Button theme="solid" icon={<IconPlus />} onClick={() => setAttachOpen(true)}>{t('vmStor.attachBtn')}</Button>}
                    <RefreshButton loading={disks.loading} onClick={disks.refresh} />
                </div>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmStor.disksDesc')}</p>
                <ErrorNotice message={disks.error} />
                {disks.loading && !disks.data ? <LoadingPanel /> : (
                    <Table<VmDataDisk>
                        rowKey="targetDevice"
                        size="small"
                        pagination={false}
                        dataSource={disks.data ?? []}
                        empty={<span className="muted">{t('vmStor.noDisks')}</span>}
                        scroll={{ x: 760 }}
                        columns={[
                            { title: t('vmStor.colDevice'), dataIndex: 'targetDevice', width: 90, render: (value: string) => <strong className="mono">{value}</strong> },
                            { title: t('vmStor.colFile'), dataIndex: 'fileName', render: (value: string) => <span className="mono">{value || '—'}</span> },
                            { title: t('vmStor.colFormat'), dataIndex: 'format', width: 90, render: (value: string) => <Tag size="small">{value}</Tag> },
                            { title: t('vmStor.colVirtual'), dataIndex: 'virtualSizeBytes', width: 130, render: (value: number) => formatBytes(value) },
                            { title: t('vmStor.colPhysical'), dataIndex: 'physicalSizeBytes', width: 130, render: (value: number) => formatBytes(value) },
                            {
                                title: t('vmList.colActions'),
                                key: 'actions',
                                width: 160,
                                render: (_: unknown, row: VmDataDisk) => canManageDisks && row.managed ? <div className="table-actions">
                                    <Button size="small" disabled={!row.canResize} onClick={() => setResizeTarget(row)}>{t('vmStor.resize')}</Button>
                                    <Button size="small" type="danger" icon={<IconDelete />} onClick={() => setDetachTarget(row)}>{t('vmStor.detach')}</Button>
                                </div> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label={t('vmStor.isoAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconDisc aria-hidden="true" /></span>{t('vmStor.isoTitle')}</h2>
                <RefreshButton loading={media.loading} onClick={media.refresh} />
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmStor.isoDesc')}</p>
                <ErrorNotice message={media.error} />
                {media.loading && !media.data ? <LoadingPanel /> : (
                    <>
                        <dl className="detail-grid">
                            <div><dt>{t('vmStor.deviceTarget')}</dt><dd className="mono">{media.data?.targetDevice || 'sdc'}</dd></div>
                            <div><dt>{t('vmStor.mountedIso')}</dt><dd>{media.data?.mountedIsoFileName ? <span className="mono">{media.data.mountedIsoFileName}</span> : t('vmStor.notMounted')}</dd></div>
                        </dl>
                        {canMountIso && <div className="table-actions">
                            <Button theme="solid" icon={<IconDisc />} onClick={() => setMountOpen(true)}>{t('vmStor.mountBtn')}</Button>
                            {media.data?.mountedIsoFileName && <Button type="danger" onClick={() => setEjectOpen(true)}>{t('vmStor.ejectBtn')}</Button>}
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
    const { t } = useI18n();
    const [sizeGiB, setSizeGiB] = useState<number | string>(20);
    const [diskId, setDiskId] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        const size = Math.round(Number(sizeGiB));
        if (!Number.isFinite(size) || size < 1 || size > 65536) { setError(t('vmStor.sizeRangeErr')); return; }
        setBusy(true); setError('');
        try {
            const accepted = await api.createDataDisk(
                node,
                vm.name,
                { expectedUuid: vm.uuid, sizeGiB: size, diskId: diskId.trim() || undefined },
                intent.key({ node, name: vm.name, uuid: vm.uuid, size, diskId: diskId.trim() }),
            );
            intent.reset();
            Toast.success(t('vmStor.attachAccepted'));
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={t('vmStor.attachTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('opsSecurity.dialogRuleSubmit')}>
        <Field label={t('vmStor.sizeLabel')} htmlFor="datadisk-size"><InputNumber id="datadisk-size" min={1} max={65536} precision={0} value={sizeGiB} disabled={busy} onChange={setSizeGiB} /></Field>
        <Field label={t('vmStor.diskIdOpt')} htmlFor="datadisk-id" hint={t('vmStor.diskIdHint')}><Input id="datadisk-id" value={diskId} maxLength={32} disabled={busy} onChange={setDiskId} /></Field>
    </ActionDialog>;
}

function ResizeDataDiskDialog({ api, node, vm, disk, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; disk: VmDataDisk; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const currentGiB = Math.max(1, Math.ceil(disk.virtualSizeBytes / (1024 * 1024 * 1024)));
    const [sizeGiB, setSizeGiB] = useState<number | string>(currentGiB + 10);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        const size = Math.round(Number(sizeGiB));
        if (!Number.isFinite(size) || size <= currentGiB) { setError(t('vmStor.resizeErr', { size: currentGiB })); return; }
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
            Toast.success(t('vmStor.resizeAccepted'));
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={t('vmStor.resizeTitle', { dev: disk.targetDevice })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmDetail.diskDialogSubmit')}>
        <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmStor.resizeWarn')} />
        <Field label={t('vmDetail.diskTargetLabel')} htmlFor="datadisk-resize"><InputNumber id="datadisk-resize" min={currentGiB + 1} max={65536} precision={0} value={sizeGiB} disabled={busy} onChange={setSizeGiB} /></Field>
    </ActionDialog>;
}

function DetachDataDiskDialog({ api, node, vm, disk, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; disk: VmDataDisk; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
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
            Toast.success(t('vmStor.detachAccepted'));
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={t('vmStor.detachTitle', { dev: disk.targetDevice })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmStor.detachSubmit')}>
        <p>{t('vmStor.detachConfirm', { vm: vm.name, file: disk.fileName })}</p>
        <Checkbox checked={deleteFile} disabled={busy} onChange={event => setDeleteFile(Boolean(event.target.checked))}>{t('vmStor.detachDeleteCheck')}</Checkbox>
    </ActionDialog>;
}

function MountIsoDialog({ api, node, vm, isoOptions, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; isoOptions: { label: string; value: string }[]; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [isoFileName, setIsoFileName] = useState(isoOptions[0]?.value || '');
    const [applyLive, setApplyLive] = useState(true);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    async function submit() {
        if (busy) return;
        if (!isoFileName.trim()) { setError(t('vmStor.isoRequired')); return; }
        setBusy(true); setError('');
        try {
            const accepted = await api.mountIso(
                node,
                vm.name,
                { expectedUuid: vm.uuid, isoFileName: isoFileName.trim(), applyLive },
                intent.key({ node, name: vm.name, uuid: vm.uuid, isoFileName: isoFileName.trim(), applyLive }),
            );
            intent.reset();
            Toast.success(t('vmStor.mountAccepted'));
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={t('vmStor.mountTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmStor.mountSubmit')}>
        <Field label={t('vmStor.isoFileLabel')} htmlFor="iso-select">
            {isoOptions.length > 0
                ? <Select id="iso-select" value={isoFileName} optionList={isoOptions} disabled={busy} style={{ width: '100%' }} onSelect={value => setIsoFileName(String(value))} />
                : <Input id="iso-select" value={isoFileName} placeholder="ubuntu-24.04.iso" disabled={busy} onChange={setIsoFileName} />}
        </Field>
        <Checkbox checked={applyLive} disabled={busy} onChange={event => setApplyLive(Boolean(event.target.checked))}>{t('vmStor.mountLiveCheck')}</Checkbox>
    </ActionDialog>;
}

function EjectIsoDialog({ api, node, vm, isoName, onClose, onAccepted }: { api: ApiClient; node: string; vm: Vm; isoName: string; onClose: () => void; onAccepted: (accepted: AcceptedOperation) => void }) {
    const { t } = useI18n();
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
            Toast.success(t('vmStor.ejectAccepted'));
            onAccepted(accepted);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <ActionDialog visible title={t('vmStor.ejectTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmStor.detachSubmit')}>
        <p>{t('vmStor.ejectConfirm', { file: isoName })}</p>
        <Checkbox checked={applyLive} disabled={busy} onChange={event => setApplyLive(Boolean(event.target.checked))}>{t('vmStor.ejectLiveCheck')}</Checkbox>
    </ActionDialog>;
}
