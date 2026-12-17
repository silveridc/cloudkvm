import { useCallback, useRef, useState } from 'react';
import { Button, Input, Select, Table, Tag, TextArea } from '../semi';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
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
        throw new Error(`请输入有效的${label}（IPv4 地址）。`);
    }
    return address;
}

function bridgeTypeLabel(type: BridgeType): string {
    return type === 'linux' ? 'Linux 网桥' : 'Open vSwitch 网桥';
}

export default function NetworksPage({ api, node, onAccepted, canManage, actor }: {
    api: ApiClient; node: string; onAccepted: (accepted: AcceptedOperation) => void; canManage: boolean; actor: AdminActor;
}) {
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
                    if (!name) throw new Error('请输入网桥名称。');
                    if (bridgeForm.type !== 'linux' && bridgeForm.type !== 'open-vswitch') throw new Error('请选择网桥类型。');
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
                    if (natForm.protocol !== 'tcp' && natForm.protocol !== 'udp') throw new Error('请选择传输协议。');
                    const request: CreateNatRequest = {
                        protocol: natForm.protocol,
                        listenAddress: ipv4(natForm.listenAddress, '监听地址'),
                        listenPort: requireInteger(natForm.listenPort, '监听端口', 1, 65535),
                        targetAddress: ipv4(natForm.targetAddress, '目标地址'),
                        targetPort: requireInteger(natForm.targetPort, '目标端口', 1, 65535),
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
        { title: '网桥名称', dataIndex: 'name', render: (_value, bridge) => <span className="mono">{bridge.name}</span> },
        { title: '类型', dataIndex: 'type', render: (_value, bridge) => bridgeTypeLabel(bridge.type) },
        { title: '端口', dataIndex: 'ports', render: (_value, bridge) => <span className="mono">{bridge.ports.length ? bridge.ports.join('、') : '未绑定端口'}</span> },
        { title: '状态', dataIndex: 'up', render: (_value, bridge) => <Tag color={bridge.up ? 'green' : 'grey'}>{bridge.up ? '已启用' : '未启用'}</Tag> },
        ...(permitted('bridge-delete') ? [{ title: '操作', key: 'actions', width: 100, render: (_value: unknown, bridge: Bridge) => <div className="table-actions"><Button theme="borderless" type="danger" disabled={busy} onClick={() => open({ kind: 'bridge-delete', bridge })} aria-label={`删除网桥 ${bridge.name}`}>删除</Button></div> }] : []),
    ];
    const natColumns: ColumnProps<NatRule>[] = [
        { title: '协议', dataIndex: 'protocol', render: (_value, rule) => rule.protocol.toUpperCase() },
        { title: '监听地址', key: 'listen', render: (_value, rule) => <span className="mono">{rule.listenAddress}:{rule.listenPort}</span> },
        { title: '目标地址', key: 'target', render: (_value, rule) => <span className="mono">{rule.targetAddress}:{rule.targetPort}</span> },
        { title: '规则编号', dataIndex: 'id', render: (_value, rule) => <span className="mono">{rule.id}</span> },
        ...(permitted('nat-delete') ? [{ title: '操作', key: 'actions', width: 100, render: (_value: unknown, rule: NatRule) => <div className="table-actions"><Button theme="borderless" type="danger" disabled={busy} onClick={() => open({ kind: 'nat-delete', rule })} aria-label={`删除转发规则 ${rule.id}`}>删除</Button></div> }] : []),
    ];
    const title = dialog?.kind === 'bridge-create' ? '创建网桥'
        : dialog?.kind === 'bridge-delete' ? '删除网桥'
        : dialog?.kind === 'nat-create' ? '创建 NAT 转发规则' : '删除 NAT 转发规则';
    const deleting = dialog?.kind === 'bridge-delete' || dialog?.kind === 'nat-delete';

    return <div className="page-stack">
        <SectionHeading title="网络管理" description="管理当前节点的网桥与 NAT 转发规则。变更提交后可在操作记录中查看执行结果。" />
        <section className="panel" aria-labelledby="bridges-heading">
            <div className="toolbar">
                <h2 id="bridges-heading">网桥</h2>
                <div className="table-actions"><RefreshButton loading={bridges.loading} onClick={bridges.refresh} />{permitted('bridge-create') && <Button theme="solid" disabled={busy} onClick={() => open({ kind: 'bridge-create' })}>创建网桥</Button>}</div>
            </div>
            <ErrorNotice message={bridges.error} />
            {bridges.loading && !bridges.data ? <LoadingPanel /> : bridges.data?.length === 0 ? <EmptyPanel title="暂无网桥" description="当前节点尚未返回网桥，可创建新的网桥。" /> : bridges.data && <Table<Bridge> rowKey="name" columns={bridgeColumns} dataSource={bridges.data} pagination={false} scroll={{ x: 720 }} />}
        </section>
        <section className="panel" aria-labelledby="nat-heading">
            <div className="toolbar">
                <h2 id="nat-heading">NAT 转发规则</h2>
                <div className="table-actions"><RefreshButton loading={nat.loading} onClick={nat.refresh} />{permitted('nat-create') && <Button theme="solid" disabled={busy} onClick={() => open({ kind: 'nat-create' })}>创建转发规则</Button>}</div>
            </div>
            <ErrorNotice message={nat.error} />
            {nat.loading && !nat.data ? <LoadingPanel /> : nat.data?.length === 0 ? <EmptyPanel title="暂无转发规则" description="当前节点尚未返回 NAT 规则，可添加 IPv4 端口转发。" /> : nat.data && <Table<NatRule> rowKey="id" columns={natColumns} dataSource={nat.data} pagination={false} scroll={{ x: 760 }} />}
        </section>
        {canManage && dialog && <ActionDialog title={title} visible busy={busy} error={error} onCancel={close} onSubmit={() => { void submit(); }} submitText={deleting ? '确认删除并提交' : '提交创建'} danger={deleting}>
            {dialog.kind === 'bridge-create' && <div className="page-stack">
                <div className="form-grid">
                    <Field label="网桥名称" htmlFor="bridge-name"><Input id="bridge-name" value={bridgeForm.name} disabled={busy} onChange={name => setBridgeForm(current => ({ ...current, name }))} placeholder="输入网桥名称" /></Field>
                    <Field label="网桥类型" htmlFor="bridge-type"><Select id="bridge-type" value={bridgeForm.type || undefined} disabled={busy} placeholder="请选择网桥类型" style={{ width: '100%' }} optionList={[{ value: 'linux', label: 'Linux 网桥' }, { value: 'open-vswitch', label: 'Open vSwitch 网桥' }]} onSelect={value => setBridgeForm(current => ({ ...current, type: value === 'linux' || value === 'open-vswitch' ? value : '' }))} /></Field>
                </div>
                <Field label="绑定端口" htmlFor="bridge-ports" hint="每行输入一个网卡名称；无需绑定端口时留空。"><TextArea id="bridge-ports" rows={4} value={bridgeForm.ports} disabled={busy} onChange={ports => setBridgeForm(current => ({ ...current, ports }))} placeholder="输入网卡名称，每行一个" /></Field>
            </div>}
            {dialog.kind === 'bridge-delete' && <div className="page-stack">
                <p>确认删除网桥 <strong className="mono">{dialog.bridge.name}</strong>（{bridgeTypeLabel(dialog.bridge.type)}）？</p>
                <p className="muted">删除网桥可能中断相连虚拟机或主机的网络。提交后请查看操作记录确认执行结果。</p>
            </div>}
            {dialog.kind === 'nat-create' && <div className="page-stack">
                <Field label="传输协议" htmlFor="nat-protocol"><Select id="nat-protocol" value={natForm.protocol || undefined} disabled={busy} placeholder="请选择协议" style={{ width: '100%' }} optionList={[{ value: 'tcp', label: 'TCP 协议' }, { value: 'udp', label: 'UDP 协议' }]} onSelect={value => setNatForm(current => ({ ...current, protocol: value === 'tcp' || value === 'udp' ? value : '' }))} /></Field>
                <div className="form-grid">
                    <Field label="监听 IPv4 地址" htmlFor="nat-listen-address"><Input id="nat-listen-address" value={natForm.listenAddress} disabled={busy} onChange={listenAddress => setNatForm(current => ({ ...current, listenAddress }))} placeholder="输入监听地址" /></Field>
                    <Field label="监听端口" htmlFor="nat-listen-port" hint="请输入 1–65535 范围内的整数。"><Input id="nat-listen-port" value={natForm.listenPort} disabled={busy} onChange={listenPort => setNatForm(current => ({ ...current, listenPort }))} placeholder="输入监听端口" /></Field>
                    <Field label="目标 IPv4 地址" htmlFor="nat-target-address"><Input id="nat-target-address" value={natForm.targetAddress} disabled={busy} onChange={targetAddress => setNatForm(current => ({ ...current, targetAddress }))} placeholder="输入目标地址" /></Field>
                    <Field label="目标端口" htmlFor="nat-target-port" hint="请输入 1–65535 范围内的整数。"><Input id="nat-target-port" value={natForm.targetPort} disabled={busy} onChange={targetPort => setNatForm(current => ({ ...current, targetPort }))} placeholder="输入目标端口" /></Field>
                </div>
            </div>}
            {dialog.kind === 'nat-delete' && <div className="page-stack">
                <p>确认删除以下 NAT 转发规则？删除后将停止该端口的转发。</p>
                <p className="mono">{dialog.rule.protocol.toUpperCase()}：{dialog.rule.listenAddress}:{dialog.rule.listenPort} → {dialog.rule.targetAddress}:{dialog.rule.targetPort}</p>
                <p className="muted">规则编号：<span className="mono">{dialog.rule.id}</span></p>
            </div>}
        </ActionDialog>}
    </div>;
}
