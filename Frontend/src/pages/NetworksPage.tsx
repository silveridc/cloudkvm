import { useCallback, useRef, useState } from 'react';
import { Button, Input, Select, Table, Tag, TextArea } from '../semi';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { getActiveLocale, translate, useI18n } from '../i18n';
import type { AdminActor } from '../resource-types';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { lines, requireInteger } from '../format';
import { useIntentKey, useResource } from '../hooks';
import type { AcceptedOperation, Bridge, BridgeType, CreateNatRequest, NatRule } from '../types';

type Dialog =
    | { kind: 'bridge-create' }
    | { kind: 'bridge-delete'; bridge: Bridge }
    | { kind: 'nat-create' }
    | { kind: 'nat-delete'; rule: NatRule };

type BridgeForm = { name: string; type: BridgeType | ''; ports: string };
type NatForm = { protocol: string; listenAddress: string; listenPort: string; targetAddress: string; targetPort: string };

function ipv4(value: string, label: string): string {
    const address = value.trim();
    const parts = address.split('.');
    if (parts.length !== 4 || !parts.every(part => /^\d{1,3}$/.test(part) && Number(part) <= 255)) {
        throw new Error(translate(getActiveLocale(), 'networks.invalidIpv4', { label }));
    }
    return address;
}

export default function NetworksPage({ api, node, onAccepted, canManage, actor }: {
    api: ApiClient; node: string; onAccepted: (accepted: AcceptedOperation) => void; canManage: boolean; actor: AdminActor;
}) {
    const { t } = useI18n();
    const bridgeTypeLabel = (type: BridgeType) => t(type === 'linux' ? 'networks.typeLinux' : 'networks.typeOvs');
    const loadBridges = useCallback((signal: AbortSignal) => api.bridges(node, signal), [api, node]);
    const loadNat = useCallback((signal: AbortSignal) => api.natRules(node, signal), [api, node]);
    const bridges = useResource(loadBridges, 0, hasPermission(actor, 'network.read'));
    const nat = useResource(loadNat, 0, hasPermission(actor, 'network.read'));
    const [dialog, setDialog] = useState<Dialog | null>(null);
    const [bridgeForm, setBridgeForm] = useState<BridgeForm>({ name: '', type: '', ports: '' });
    const [natForm, setNatForm] = useState<NatForm>({ protocol: '', listenAddress: '', listenPort: '', targetAddress: '', targetPort: '' });
    const [busy, setBusy] = useState(false);
    const busyRef = useRef(false);
    const [error, setError] = useState('');
    const intent = useIntentKey();

    const permitted = (kind: Dialog['kind']) => canManage && hasPermission(actor, `network.${kind.startsWith('bridge') ? 'bridge' : 'nat'}.${kind.endsWith('create') ? 'create' : 'delete'}`);
    const open = (next: Dialog) => {
        if (!permitted(next.kind) || busyRef.current) return;
        setError('');
        if (next.kind === 'bridge-create') setBridgeForm({ name: '', type: '', ports: '' });
        if (next.kind === 'nat-create') setNatForm({ protocol: '', listenAddress: '', listenPort: '', targetAddress: '', targetPort: '' });
        setDialog(next);
    };
    const close = () => {
        if (!busyRef.current) setDialog(null);
    };
    const submit = async () => {
        if (!dialog || !permitted(dialog.kind) || busyRef.current) return;
        busyRef.current = true;
        setBusy(true);
        setError('');
        let accepted: AcceptedOperation | undefined;
        try {
            switch (dialog.kind) {
                case 'bridge-create': {
                    const name = bridgeForm.name.trim();
                    if (!name) throw new Error(t('networks.nameRequired'));
                    if (bridgeForm.type !== 'linux' && bridgeForm.type !== 'open-vswitch') throw new Error(t('networks.typeRequired'));
                    const request = { name, type: bridgeForm.type, ports: lines(bridgeForm.ports) };
                    accepted = await api.createBridge(node, request, intent.key({ node, action: dialog.kind, request }));
                    break;
                }
                case 'bridge-delete': {
                    const { name, type } = dialog.bridge;
                    accepted = await api.deleteBridge(node, dialog.bridge, intent.key({ node, action: dialog.kind, name, type }));
                    break;
                }
                case 'nat-create': {
                    if (natForm.protocol !== 'tcp' && natForm.protocol !== 'udp') throw new Error(t('networks.protocolRequired'));
                    const request: CreateNatRequest = {
                        protocol: natForm.protocol,
                        listenAddress: ipv4(natForm.listenAddress, t('networks.listenAddr')),
                        listenPort: requireInteger(natForm.listenPort, t('networks.listenPort'), 1, 65535),
                        targetAddress: ipv4(natForm.targetAddress, t('networks.targetAddr')),
                        targetPort: requireInteger(natForm.targetPort, t('networks.targetPort'), 1, 65535),
                    };
                    accepted = await api.createNat(node, request, intent.key({ node, action: dialog.kind, request }));
                    break;
                }
                case 'nat-delete':
                    accepted = await api.deleteNat(node, dialog.rule.id, intent.key({ node, action: dialog.kind, id: dialog.rule.id }));
                    break;
            }
            intent.reset();
            setDialog(null);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            busyRef.current = false;
            setBusy(false);
        }
        if (accepted) onAccepted(accepted);
    };

    const bridgeColumns: ColumnProps<Bridge>[] = [
        { title: t('networks.colBridgeName'), dataIndex: 'name', render: (_value, bridge) => <span className="mono">{bridge.name}</span> },
        { title: t('networks.colType'), dataIndex: 'type', render: (_value, bridge) => bridgeTypeLabel(bridge.type) },
        { title: t('networks.colPorts'), dataIndex: 'ports', render: (_value, bridge) => <span className="mono">{bridge.ports.length ? bridge.ports.join(t('audit.listSep')) : t('networks.noPorts')}</span> },
        { title: t('networks.colStatus'), dataIndex: 'up', render: (_value, bridge) => <Tag color={bridge.up ? 'green' : 'grey'}>{t(bridge.up ? 'common.enabled' : 'common.notEnabled')}</Tag> },
        ...(permitted('bridge-delete') ? [{ title: t('networks.colActions'), key: 'actions', width: 100, render: (_value: unknown, bridge: Bridge) => <div className="table-actions"><Button theme="borderless" type="danger" disabled={busy} onClick={() => open({ kind: 'bridge-delete', bridge })} aria-label={t('networks.deleteBridgeAria', { name: bridge.name })}>{t('common.delete')}</Button></div> }] : []),
    ];
    const natColumns: ColumnProps<NatRule>[] = [
        { title: t('networks.colProtocol'), dataIndex: 'protocol', render: (_value, rule) => rule.protocol.toUpperCase() },
        { title: t('networks.colListen'), key: 'listen', render: (_value, rule) => <span className="mono">{rule.listenAddress}:{rule.listenPort}</span> },
        { title: t('networks.colTarget'), key: 'target', render: (_value, rule) => <span className="mono">{rule.targetAddress}:{rule.targetPort}</span> },
        { title: t('networks.colRuleId'), dataIndex: 'id', render: (_value, rule) => <span className="mono">{rule.id}</span> },
        ...(permitted('nat-delete') ? [{ title: t('networks.colActions'), key: 'actions', width: 100, render: (_value: unknown, rule: NatRule) => <div className="table-actions"><Button theme="borderless" type="danger" disabled={busy} onClick={() => open({ kind: 'nat-delete', rule })} aria-label={t('networks.deleteNatAria', { id: rule.id })}>{t('common.delete')}</Button></div> }] : []),
    ];
    const title = t(dialog?.kind === 'bridge-create' ? 'networks.dialogBridgeCreate'
        : dialog?.kind === 'bridge-delete' ? 'networks.dialogBridgeDelete'
        : dialog?.kind === 'nat-create' ? 'networks.dialogNatCreate' : 'networks.dialogNatDelete');
    const deleting = dialog?.kind === 'bridge-delete' || dialog?.kind === 'nat-delete';

    return <div className="page-stack">
        <SectionHeading title={t('networks.title')} description={t('networks.description')} />
        <section className="panel" aria-labelledby="bridges-heading">
            <div className="toolbar">
                <h2 id="bridges-heading">{t('networks.bridgesTitle')}</h2>
                <div className="table-actions"><RefreshButton loading={bridges.loading} onClick={bridges.refresh} />{permitted('bridge-create') && <Button theme="solid" disabled={busy} onClick={() => open({ kind: 'bridge-create' })}>{t('networks.dialogBridgeCreate')}</Button>}</div>
            </div>
            <ErrorNotice message={bridges.error} />
            {bridges.loading && !bridges.data ? <LoadingPanel /> : bridges.data?.length === 0 ? <EmptyPanel title={t('networks.emptyBridgesTitle')} description={t('networks.emptyBridgesDesc')} /> : bridges.data && <Table<Bridge> rowKey="name" columns={bridgeColumns} dataSource={bridges.data} pagination={false} scroll={{ x: 720 }} />}
        </section>
        <section className="panel" aria-labelledby="nat-heading">
            <div className="toolbar">
                <h2 id="nat-heading">{t('networks.natTitle')}</h2>
                <div className="table-actions"><RefreshButton loading={nat.loading} onClick={nat.refresh} />{permitted('nat-create') && <Button theme="solid" disabled={busy} onClick={() => open({ kind: 'nat-create' })}>{t('networks.createNat')}</Button>}</div>
            </div>
            <ErrorNotice message={nat.error} />
            {nat.loading && !nat.data ? <LoadingPanel /> : nat.data?.length === 0 ? <EmptyPanel title={t('networks.emptyNatTitle')} description={t('networks.emptyNatDesc')} /> : nat.data && <Table<NatRule> rowKey="id" columns={natColumns} dataSource={nat.data} pagination={false} scroll={{ x: 760 }} />}
        </section>
        {canManage && dialog && <ActionDialog title={title} visible busy={busy} error={error} onCancel={close} onSubmit={() => { void submit(); }} submitText={t(deleting ? 'networks.submitDelete' : 'networks.submitCreate')} danger={deleting}>
            {dialog.kind === 'bridge-create' && <div className="page-stack">
                <div className="form-grid">
                    <Field label={t('networks.fieldBridgeName')} htmlFor="bridge-name"><Input id="bridge-name" value={bridgeForm.name} disabled={busy} onChange={name => setBridgeForm(current => ({ ...current, name }))} placeholder={t('networks.fieldBridgeNamePlaceholder')} /></Field>
                    <Field label={t('networks.fieldBridgeType')} htmlFor="bridge-type"><Select id="bridge-type" value={bridgeForm.type || undefined} disabled={busy} placeholder={t('networks.fieldBridgeTypePlaceholder')} style={{ width: '100%' }} optionList={[{ value: 'linux', label: t('networks.typeLinux') }, { value: 'open-vswitch', label: t('networks.typeOvs') }]} onSelect={value => setBridgeForm(current => ({ ...current, type: value === 'linux' || value === 'open-vswitch' ? value : '' }))} /></Field>
                </div>
                <Field label={t('networks.fieldPorts')} htmlFor="bridge-ports" hint={t('networks.fieldPortsHint')}><TextArea id="bridge-ports" rows={4} value={bridgeForm.ports} disabled={busy} onChange={ports => setBridgeForm(current => ({ ...current, ports }))} placeholder={t('networks.fieldPortsPlaceholder')} /></Field>
            </div>}
            {dialog.kind === 'bridge-delete' && <div className="page-stack">
                <p>{t('networks.deleteBridgeConfirm', { name: dialog.bridge.name, type: bridgeTypeLabel(dialog.bridge.type) })}</p>
                <p className="muted">{t('networks.deleteBridgeWarn')}</p>
            </div>}
            {dialog.kind === 'nat-create' && <div className="page-stack">
                <Field label={t('networks.fieldProtocol')} htmlFor="nat-protocol"><Select id="nat-protocol" value={natForm.protocol || undefined} disabled={busy} placeholder={t('networks.fieldProtocolPlaceholder')} style={{ width: '100%' }} optionList={[{ value: 'tcp', label: t('networks.protoTcp') }, { value: 'udp', label: t('networks.protoUdp') }]} onSelect={value => setNatForm(current => ({ ...current, protocol: value === 'tcp' || value === 'udp' ? value : '' }))} /></Field>
                <div className="form-grid">
                    <Field label={t('networks.fieldListenIpv4')} htmlFor="nat-listen-address"><Input id="nat-listen-address" value={natForm.listenAddress} disabled={busy} onChange={listenAddress => setNatForm(current => ({ ...current, listenAddress }))} placeholder={t('networks.fieldListenIpv4Placeholder')} /></Field>
                    <Field label={t('networks.listenPort')} htmlFor="nat-listen-port" hint={t('networks.portHint')}><Input id="nat-listen-port" value={natForm.listenPort} disabled={busy} onChange={listenPort => setNatForm(current => ({ ...current, listenPort }))} placeholder={t('networks.fieldListenPortPlaceholder')} /></Field>
                    <Field label={t('networks.fieldTargetIpv4')} htmlFor="nat-target-address"><Input id="nat-target-address" value={natForm.targetAddress} disabled={busy} onChange={targetAddress => setNatForm(current => ({ ...current, targetAddress }))} placeholder={t('networks.fieldTargetIpv4Placeholder')} /></Field>
                    <Field label={t('networks.targetPort')} htmlFor="nat-target-port" hint={t('networks.portHint')}><Input id="nat-target-port" value={natForm.targetPort} disabled={busy} onChange={targetPort => setNatForm(current => ({ ...current, targetPort }))} placeholder={t('networks.fieldTargetPortPlaceholder')} /></Field>
                </div>
            </div>}
            {dialog.kind === 'nat-delete' && <div className="page-stack">
                <p>{t('networks.deleteNatConfirm')}</p>
                <p className="mono">{dialog.rule.protocol.toUpperCase()}：{dialog.rule.listenAddress}:{dialog.rule.listenPort} → {dialog.rule.targetAddress}:{dialog.rule.targetPort}</p>
                <p className="muted">{t('networks.ruleIdPrefix')}<span className="mono">{dialog.rule.id}</span></p>
            </div>}
        </ActionDialog>}
    </div>;
}
