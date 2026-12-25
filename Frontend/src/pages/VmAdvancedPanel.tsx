import { useCallback, useState } from 'react';
import { Banner, Button, Checkbox, Input, InputNumber, Select, Switch, Table, Tag, Toast } from '../semi';
import { IconDelete, IconPlus, IconServerStroked, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
import type { AdminActor } from '../resource-types';
import type { AcceptedOperation, MigrationPreflight, Vm, VmFirewallRule } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { useIntentKey, useResource } from '../hooks';

interface VmAdvancedPanelProps {
    api: ApiClient;
    node: string;
    vm: Vm;
    actor: AdminActor;
    canManage: boolean;
    configOnly: boolean;
    fullAdopted: boolean;
    onAccepted?: (accepted: AcceptedOperation) => void;
}

export default function VmAdvancedPanel({ api, node, vm, actor, canManage, configOnly, fullAdopted, onAccepted }: VmAdvancedPanelProps) {
    const { t } = useI18n();
    const canReadNetwork = hasPermission(actor, 'network.read');
    const canReadVm = hasPermission(actor, 'vm.read');
    const canFw = canManage && hasPermission(actor, 'firewall.manage');
    const canMigrate = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'vm.migrate');
    const canHa = canManage && hasPermission(actor, 'ha.manage');
    const canPassthrough = canManage && !configOnly && !fullAdopted && hasPermission(actor, 'passthrough.manage');

    const loadRules = useCallback((signal: AbortSignal) => api.firewallRules(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const loadPt = useCallback((signal: AbortSignal) => api.vmPassthrough(node, vm.name, vm.uuid, signal), [api, node, vm.name, vm.uuid]);
    const rules = useResource(loadRules, 0, canReadNetwork);
    const pt = useResource(loadPt, 0, canReadVm);

    const [fwOpen, setFwOpen] = useState(false);
    const [targetUri, setTargetUri] = useState('qemu+ssh://target-host/system');
    const [liveMigrate, setLiveMigrate] = useState(true);
    const [copyStorage, setCopyStorage] = useState(false);
    const [preflight, setPreflight] = useState<MigrationPreflight>();
    const [migBusy, setMigBusy] = useState(false);
    const [migError, setMigError] = useState('');
    const migIntent = useIntentKey();

    const [haEnabled, setHaEnabled] = useState(false);
    const [haPriority, setHaPriority] = useState<number | string>(100);
    const [haQuorum, setHaQuorum] = useState(true);
    const [haBusy, setHaBusy] = useState(false);

    const [pciAddr, setPciAddr] = useState('');
    const [usbVendor, setUsbVendor] = useState('');
    const [usbProduct, setUsbProduct] = useState('');
    const [ptError, setPtError] = useState('');
    const ptIntent = useIntentKey();

    async function removeRule(id: string) {
        try { await api.deleteFirewallRule(node, vm.name, id, vm.uuid); Toast.success(t('vmAdv.fwDeleted')); rules.refresh(); }
        catch (reason) { Toast.error(errorMessage(reason)); }
    }

    async function runPreflight() {
        setMigBusy(true); setMigError('');
        try { setPreflight(await api.preflightMigration(node, vm.name, vm.uuid, targetUri.trim(), liveMigrate)); }
        catch (reason) { setMigError(errorMessage(reason)); }
        finally { setMigBusy(false); }
    }

    async function startMigration() {
        setMigBusy(true); setMigError('');
        try {
            const accepted = await api.migrateVm(node, vm.name, { expectedUuid: vm.uuid, targetUri: targetUri.trim(), live: liveMigrate, copyStorageAll: copyStorage }, migIntent.key({ node, name: vm.name, uuid: vm.uuid, targetUri: targetUri.trim(), live: liveMigrate, copyStorage }));
            migIntent.reset();
            Toast.success(t('vmAdv.migAccepted'));
            onAccepted?.(accepted);
        } catch (reason) { setMigError(errorMessage(reason)); }
        finally { setMigBusy(false); }
    }

    async function saveHa() {
        setHaBusy(true);
        try {
            await api.upsertHaPolicy(node, vm.name, { expectedUuid: vm.uuid, enabled: haEnabled, priority: Number(haPriority) || 100, maxRestarts: 3, requireQuorum: haQuorum });
            Toast.success(t('vmAdv.haSaved'));
        } catch (reason) { Toast.error(errorMessage(reason)); }
        finally { setHaBusy(false); }
    }

    async function attachPci() {
        if (!pciAddr.trim()) return;
        setPtError('');
        try {
            const accepted = await api.attachPci(node, vm.name, { expectedUuid: vm.uuid, pciAddress: pciAddr.trim() }, ptIntent.key({ node, name: vm.name, pci: pciAddr.trim() }));
            ptIntent.reset(); setPciAddr(''); pt.refresh(); onAccepted?.(accepted);
        } catch (reason) { setPtError(errorMessage(reason)); }
    }

    async function detachPci(addr: string) {
        setPtError('');
        try {
            const accepted = await api.detachPci(node, vm.name, addr, vm.uuid, ptIntent.key({ node, name: vm.name, pci: addr, op: 'detach' }));
            ptIntent.reset(); pt.refresh(); onAccepted?.(accepted);
        } catch (reason) { setPtError(errorMessage(reason)); }
    }

    async function attachUsb() {
        if (!usbVendor.trim() || !usbProduct.trim()) return;
        setPtError('');
        try {
            const accepted = await api.attachUsb(node, vm.name, { expectedUuid: vm.uuid, vendorId: usbVendor.trim(), productId: usbProduct.trim() }, ptIntent.key({ node, name: vm.name, usb: `${usbVendor}:${usbProduct}` }));
            ptIntent.reset(); setUsbVendor(''); setUsbProduct(''); pt.refresh(); onAccepted?.(accepted);
        } catch (reason) { setPtError(errorMessage(reason)); }
    }

    async function detachUsb(vp: string) {
        setPtError('');
        try {
            const accepted = await api.detachUsb(node, vm.name, vp, vm.uuid, ptIntent.key({ node, name: vm.name, usb: vp, op: 'detach' }));
            ptIntent.reset(); pt.refresh(); onAccepted?.(accepted);
        } catch (reason) { setPtError(errorMessage(reason)); }
    }

    return <div className="page-stack">
        <section className="panel" aria-label={t('vmAdv.fwAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>{t('vmAdv.fwTitle')}</h2>
                <div className="heading-actions">
                    {canFw && <Button theme="solid" icon={<IconPlus />} onClick={() => setFwOpen(true)}>{t('vmAdv.fwAdd')}</Button>}
                    <RefreshButton loading={rules.loading} onClick={rules.refresh} />
                </div>
            </div>
            <div className="panel-body">
                <ErrorNotice message={rules.error} />
                {rules.loading && !rules.data ? <LoadingPanel /> : (
                    <Table<VmFirewallRule>
                        rowKey="id"
                        size="small"
                        pagination={false}
                        dataSource={rules.data ?? []}
                        empty={<span className="muted">{t('vmAdv.fwEmpty')}</span>}
                        columns={[
                            { title: t('vmAdv.colDir'), dataIndex: 'direction', render: (v: string) => t(v === 'in' ? 'vmAdv.dirIn' : 'vmAdv.dirOut') },
                            { title: t('networks.colProtocol'), dataIndex: 'protocol', render: (v: string) => v.toUpperCase() },
                            { title: t('vmAdv.colPort'), dataIndex: 'portRange', render: (v: string) => v || t('vmAdv.all') },
                            { title: 'CIDR', dataIndex: 'cidr', render: (v: string) => v ? <span className="mono">{v}</span> : t('vmAdv.any') },
                            { title: t('vmAdv.colAction'), dataIndex: 'action', render: (v: string) => <Tag size="small" color={v === 'accept' ? 'green' : 'red'}>{t(v === 'accept' ? 'vmAdv.allow' : 'vmAdv.drop')}</Tag> },
                            { title: t('advOps.colPriority'), dataIndex: 'priority' },
                            {
                                title: t('vmList.colActions'),
                                key: 'actions',
                                width: 100,
                                render: (_: unknown, row?: VmFirewallRule) => row && canFw ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeRule(row.id); }}>{t('common.delete')}</Button> : <span className="muted">—</span>,
                            },
                        ]}
                    />
                )}
            </div>
        </section>

        <section className="panel" aria-label={t('vmAdv.migAria')}>
            <div className="panel-heading"><h2>{t('vmAdv.migTitle')}</h2></div>
            <div className="panel-body page-stack">
                <ErrorNotice message={migError} />
                <div className="form-grid">
                    <Field label={t('vmAdv.migUri')} htmlFor="mig-uri"><Input id="mig-uri" value={targetUri} disabled={!canMigrate || migBusy} onChange={setTargetUri} /></Field>
                    <Field label={t('vmAdv.haPrio')} htmlFor="ha-prio"><InputNumber id="ha-prio" min={1} max={1000} precision={0} value={haPriority} disabled={!canHa || haBusy} onChange={setHaPriority} /></Field>
                </div>
                <div className="table-actions">
                    <Checkbox checked={liveMigrate} disabled={!canMigrate || migBusy} onChange={e => setLiveMigrate(Boolean(e.target.checked))}>{t('vmAdv.liveMigCheck')}</Checkbox>
                    <Checkbox checked={copyStorage} disabled={!canMigrate || migBusy} onChange={e => setCopyStorage(Boolean(e.target.checked))}>{t('vmAdv.copyStorageCheck')}</Checkbox>
                    {canMigrate && <Button loading={migBusy} onClick={() => { void runPreflight(); }}>{t('vmAdv.preflightBtn')}</Button>}
                    {canMigrate && <Button theme="solid" loading={migBusy} disabled={!preflight?.allowed} onClick={() => { void startMigration(); }}>{t('vmAdv.migrateBtn')}</Button>}
                </div>
                {preflight && <Banner type={preflight.allowed ? 'success' : 'warning'} fullMode={false} closeIcon={null} description={preflight.allowed ? t('vmAdv.preflightOk') : t('vmAdv.preflightBlocked', { reasons: preflight.blockers.join('；') })} />}
                {canHa && <div className="table-actions">
                    <Switch checked={haEnabled} disabled={haBusy} onChange={setHaEnabled} /> <span>{t('vmAdv.haEnable')}</span>
                    <Checkbox checked={haQuorum} disabled={haBusy} onChange={e => setHaQuorum(Boolean(e.target.checked))}>{t('vmAdv.haQuorum')}</Checkbox>
                    <Button loading={haBusy} onClick={() => { void saveHa(); }}>{t('vmAdv.haSaveBtn')}</Button>
                </div>}
            </div>
        </section>

        <section className="panel" aria-label={t('vmAdv.ptAria')}>
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconServerStroked aria-hidden="true" /></span>{t('vmAdv.ptTitle')}</h2>
                <RefreshButton loading={pt.loading} onClick={pt.refresh} />
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={pt.error || ptError} />
                <div className="table-actions">
                    <span>PCI：</span>
                    {(pt.data?.pciAddresses ?? []).length === 0 ? <span className="muted">{t('common.none')}</span> : (pt.data?.pciAddresses ?? []).map(addr => <Tag key={addr} size="small" closable={canPassthrough} onClose={() => { void detachPci(addr); }}>{addr}</Tag>)}
                    <span>USB：</span>
                    {(pt.data?.usbVendorProducts ?? []).length === 0 ? <span className="muted">{t('common.none')}</span> : (pt.data?.usbVendorProducts ?? []).map(vp => <Tag key={vp} size="small" closable={canPassthrough} onClose={() => { void detachUsb(vp); }}>{vp}</Tag>)}
                </div>
                {canPassthrough && <div className="form-grid">
                    <Field label={t('vmAdv.attachPciLabel')} htmlFor="pt-pci"><div className="table-actions"><Input id="pt-pci" value={pciAddr} placeholder="0000:03:00.0" onChange={setPciAddr} /><Button disabled={vm.state !== 'shutoff'} onClick={() => { void attachPci(); }}>{t('vmAdv.attachPciBtn')}</Button></div></Field>
                    <Field label={t('vmAdv.attachUsbLabel')} htmlFor="pt-usb"><div className="table-actions"><Input id="pt-usb" value={usbVendor} placeholder="046d" style={{ width: 90 }} onChange={setUsbVendor} /><Input value={usbProduct} placeholder="c52b" style={{ width: 90 }} onChange={setUsbProduct} /><Button disabled={vm.state !== 'shutoff'} onClick={() => { void attachUsb(); }}>{t('vmAdv.attachUsbBtn')}</Button></div></Field>
                </div>}
                {vm.state !== 'shutoff' && canPassthrough && <span className="muted">{t('vmAdv.ptShutoffHint')}</span>}
            </div>
        </section>

        {fwOpen && <CreateFirewallRuleDialog api={api} node={node} vm={vm} onClose={() => setFwOpen(false)} onDone={() => { setFwOpen(false); rules.refresh(); }} />}
    </div>;
}

function CreateFirewallRuleDialog({ api, node, vm, onClose, onDone }: { api: ApiClient; node: string; vm: Vm; onClose: () => void; onDone: () => void }) {
    const { t } = useI18n();
    const [direction, setDirection] = useState('in');
    const [protocol, setProtocol] = useState('tcp');
    const [portRange, setPortRange] = useState('22');
    const [cidr, setCidr] = useState('');
    const [action, setAction] = useState('accept');
    const [priority, setPriority] = useState<number | string>(100);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try {
            await api.addFirewallRule(node, vm.name, { expectedUuid: vm.uuid, direction, protocol, portRange: portRange.trim() || undefined, cidr: cidr.trim() || undefined, action, priority: Number(priority) || 100, enabled: true });
            Toast.success(t('vmAdv.fwAdded'));
            onDone();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('vmAdv.fwDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('vmAdv.fwDialogSubmit')}>
        <div className="form-grid">
            <Field label={t('vmAdv.colDir')} htmlFor="fw-dir"><Select id="fw-dir" value={direction} style={{ width: '100%' }} optionList={[{ label: t('vmAdv.dirIn'), value: 'in' }, { label: t('vmAdv.dirOut'), value: 'out' }]} onSelect={v => setDirection(String(v))} /></Field>
            <Field label={t('networks.colProtocol')} htmlFor="fw-proto"><Select id="fw-proto" value={protocol} style={{ width: '100%' }} optionList={[{ label: 'TCP', value: 'tcp' }, { label: 'UDP', value: 'udp' }, { label: 'ICMP', value: 'icmp' }, { label: t('vmAdv.all'), value: 'any' }]} onSelect={v => setProtocol(String(v))} /></Field>
            <Field label={t('vmAdv.fwPortRange')} htmlFor="fw-port"><Input id="fw-port" value={portRange} placeholder={t('vmAdv.fwPortPlaceholder')} onChange={setPortRange} /></Field>
            <Field label={t('vmAdv.fwCidrLabel')} htmlFor="fw-cidr"><Input id="fw-cidr" value={cidr} placeholder={t('vmAdv.fwCidrPlaceholder')} onChange={setCidr} /></Field>
            <Field label={t('vmAdv.colAction')} htmlFor="fw-act"><Select id="fw-act" value={action} style={{ width: '100%' }} optionList={[{ label: t('vmAdv.allow'), value: 'accept' }, { label: t('vmAdv.drop'), value: 'drop' }]} onSelect={v => setAction(String(v))} /></Field>
            <Field label={t('advOps.colPriority')} htmlFor="fw-prio"><InputNumber id="fw-prio" min={1} max={10000} precision={0} value={priority} onChange={setPriority} /></Field>
        </div>
    </ActionDialog>;
}
