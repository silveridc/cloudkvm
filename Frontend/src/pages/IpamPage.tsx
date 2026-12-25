import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import type { IpAddress, IpBinding, IpPool } from '../management-api';
import { deleteAddress, deletePool, getAddresses, getBindings, getPool, getPools, registerAddresses, savePool } from '../management-api';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { CopyValue } from '../CopyValue';
import { useResource } from '../hooks';
import { lines } from '../format';
import ProvisioningDetails from './ProvisioningDetails';
import { Banner, Button, Checkbox, Input, SideSheet, Table, TextArea } from '../semi';

export default function IpamPage({ api, actor, node }: { api: ApiClient; actor: AdminActor; node: string }) {
    const [cursors, setCursors] = useState<string[]>([]);
    const [filterNode, setFilterNode] = useState('');
    const [selected, setSelected] = useState<IpPool>();
    const [editor, setEditor] = useState<{ record?: IpPool; deleting?: boolean }>();
    const cursor = cursors.at(-1) || '';
    const load = useCallback((signal: AbortSignal) => getPools(api, filterNode, cursor, signal), [api, filterNode, cursor]);
    const pools = useResource(load);
    const canManage = hasPermission(actor, 'ipam.manage') && actor.allNodes && actor.allIpPools;
    const columns: ColumnProps<IpPool>[] = [
        { title: '地址池', render: (_, pool) => <CopyValue value={pool.cidr} label="地址池 CIDR" display={<button className="resource-link" onClick={() => setSelected(pool)}>{pool.name}<small className="mono">{pool.cidr}</small></button>} /> },
        { title: '状态', render: (_, pool) => pool.enabled ? '启用' : '停用' },
        { title: '已登记 / 可用 / 占用', render: (_, pool) => `${pool.registeredAddresses} / ${pool.availableAddresses} / ${pool.occupiedAddresses}` },
        { title: '适用节点 / 网桥', render: (_, pool) => pool.nodeBindings.length ? pool.nodeBindings.map((binding, index) => <span key={`${binding.nodeId}:${binding.bridge}`}>{index > 0 && '、'}<CopyValue value={binding.nodeName} label="节点技术名" display={`${binding.nodeName} / ${binding.bridge}`} /></span>) : '无关联' },
        { title: '操作', render: (_, pool) => <div className="table-actions"><Button theme="borderless" onClick={() => setSelected(pool)}>地址与绑定</Button>{canManage && <><Button theme="borderless" onClick={() => setEditor({ record: pool })}>编辑</Button><Button theme="borderless" type="danger" onClick={() => setEditor({ record: pool, deleting: true })}>删除</Button></>}</div> },
    ];
    return <div className="page-stack"><SectionHeading title="IP 地址台账" description="只管理 IPv4 台账与创建 VM 分配；不修改已有客户机网络，不创建桥、路由、NAT 或 DHCP。"><RefreshButton loading={pools.loading} onClick={pools.refresh} />{canManage && <Button theme="solid" onClick={() => setEditor({})}>创建地址池</Button>}</SectionHeading>
        <Banner type="info" fullMode={false} closeIcon={null} description="可用仅指已登记且可分配的地址；Reserved、Provisioning、Bound、Quarantined 均不能再次分配。平台不探测外部手动配置冲突。" />
        <section className="panel"><div className="toolbar"><Checkbox checked={Boolean(filterNode)} disabled={!node} onChange={event => { setFilterNode(event.target.checked ? node : ''); setCursors([]); }}>仅当前节点 {node}</Checkbox></div><ErrorNotice message={pools.error} />{pools.loading && !pools.data ? <LoadingPanel /> : <Table<IpPool> rowKey="id" dataSource={pools.data?.items || []} columns={columns} pagination={false} scroll={{ x: 1000 }} empty={<EmptyPanel title="没有获授权的地址池" description="动作权限、对象范围与节点范围分别校验。" />} />}<div className="toolbar"><span className="muted">每页最多 50 个地址池</span><div className="table-actions">{cursor && <Button onClick={() => setCursors(value => value.slice(0, -1))}>上一页</Button>}<Button disabled={!pools.data?.nextCursor || pools.loading} onClick={() => { const next = pools.data?.nextCursor; if (next) setCursors(value => [...value, next]); }}>下一页</Button></div></div></section>
        {editor && <PoolEditor api={api} {...editor} onCancel={() => setEditor(undefined)} onSaved={() => { setEditor(undefined); pools.refresh(); }} />}
        <SideSheet visible={Boolean(selected)} title={selected?.name || '地址池'} width="min(960px, 100vw)" onCancel={() => { setSelected(undefined); pools.refresh(); }} motion={false}>{selected && <PoolDetails key={`${selected.id}:${selected.revision}`} api={api} pool={selected} canManage={canManage} actor={actor} />}</SideSheet>
    </div>;
}
function PoolEditor({ api, record, deleting, onCancel, onSaved }: { api: ApiClient; record?: IpPool; deleting?: boolean; onCancel: () => void; onSaved: () => void }) {
    const [form, setForm] = useState({ name: record?.name || '', cidr: record?.cidr || '', gateway: record?.gateway || '', dns: record?.dnsServers.join('\n') || '', domains: record?.searchDomains.join('\n') || '', bindings: record?.nodeBindings.map(item => `${item.nodeId},${item.bridge}`).join('\n') || '', enabled: record?.enabled ?? true });
    const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    const field = (key: keyof typeof form, value: string | boolean) => setForm(current => ({ ...current, [key]: value }));
    async function save() {
        if (sending.current) return; sending.current = true; setBusy(true); setError('');
        try {
            if (deleting && record) await deletePool(api, record);
            else {
                if (!form.name.trim() || !form.cidr.trim()) throw new Error('请填写地址池名称和 IPv4 CIDR。');
                const nodeBindings = form.bindings.split('\n').map(value => value.trim()).filter(Boolean).map(line => { const [nodeId, bridge, extra] = line.split(',').map(value => value.trim()); if (!nodeId || !bridge || extra) throw new Error('节点关联格式应为：节点目录 ID,网桥。'); return { nodeId, bridge }; });
                await savePool(api, { name: form.name.trim(), cidr: form.cidr.trim(), gateway: form.gateway.trim() || null, dnsServers: lines(form.dns), searchDomains: lines(form.domains), enabled: form.enabled, nodeBindings }, record);
            }
            onSaved();
        } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={deleting ? '删除地址池' : record ? '编辑地址池' : '创建地址池'} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void save(); }} submitText={deleting ? '确认删除' : '保存地址池'} danger={deleting}>{deleting ? <p>确认删除 {record?.name}？存在地址或活跃绑定时服务端拒绝；删除不会强制释放占用地址。</p> : <div className="page-stack"><div className="form-grid">{(['name', 'cidr', 'gateway'] as const).map(key => <Field key={key} label={{ name: '名称', cidr: 'IPv4 CIDR', gateway: '网关（可选）' }[key]} htmlFor={`pool-${key}`}><Input id={`pool-${key}`} value={form[key]} disabled={busy} onChange={value => field(key, value)} /></Field>)}</div><Field label="DNS（每行或逗号分隔）" htmlFor="pool-dns"><TextArea id="pool-dns" value={form.dns} onChange={value => field('dns', value)} disabled={busy} /></Field><Field label="搜索域" htmlFor="pool-domains"><TextArea id="pool-domains" value={form.domains} onChange={value => field('domains', value)} disabled={busy} /></Field><Field label="节点关联" htmlFor="pool-bindings" hint="每行：不可变节点目录 ID,获准网桥名。此关联不会创建或验证上游网络。"><TextArea id="pool-bindings" value={form.bindings} onChange={value => field('bindings', value)} disabled={busy} rows={3} /></Field><Checkbox checked={form.enabled} disabled={busy} onChange={event => field('enabled', Boolean(event.target.checked))}>启用</Checkbox></div>}</ActionDialog>;
}
function PoolDetails({ api, pool, canManage, actor }: { api: ApiClient; pool: IpPool; canManage: boolean; actor: AdminActor }) {
    const [selectedBinding, setSelectedBinding] = useState<IpBinding>();
    const [livePool, setLivePool] = useState(pool);
    const [addressCursor, setAddressCursor] = useState<string[]>([]); const [bindingCursor, setBindingCursor] = useState<string[]>([]);
    const loadAddresses = useCallback((signal: AbortSignal) => getAddresses(api, pool.id, addressCursor.at(-1), signal), [api, pool.id, addressCursor]);
    const loadBindings = useCallback((signal: AbortSignal) => getBindings(api, pool.id, bindingCursor.at(-1), signal), [api, pool.id, bindingCursor]);
    const addresses = useResource(loadAddresses); const bindings = useResource(loadBindings);
    const [draft, setDraft] = useState(''); const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    async function mutate(action: () => Promise<unknown>) { if (sending.current) return; sending.current = true; setBusy(true); setError(''); try { await action(); setLivePool(await getPool(api, pool.id)); addresses.refresh(); bindings.refresh(); setDraft(''); } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); } }
    return <div className="page-stack"><dl className="detail-grid"><div><dt>池 ID / revision</dt><dd className="mono"><CopyValue value={pool.id} label="地址池 ID" /> / {pool.revision}</dd></div><div><dt>CIDR / 网关</dt><dd><CopyValue value={pool.cidr} label="地址池 CIDR" /> / <CopyValue value={pool.gateway || ''} label="网关" display={pool.gateway || '无'} /></dd></div></dl><ErrorNotice message={error} />
        {canManage && <section><Field label="登记明确地址列表" htmlFor="register-addresses" hint="每行一个 IPv4 地址，最多 256 个/次；不接受 CIDR 展开。"><TextArea id="register-addresses" value={draft} onChange={setDraft} disabled={busy} rows={4} /></Field><Button disabled={busy || !draft.trim()} onClick={() => { const values = lines(draft); if (values.length > 256) { setError('每次最多登记 256 个地址。'); return; } void mutate(() => registerAddresses(api, livePool, values)); }}>登记地址</Button></section>}
        <h3>已登记地址</h3><ErrorNotice message={addresses.error} /><Table<IpAddress> rowKey="id" dataSource={addresses.data?.items || []} pagination={false} columns={[{ title: '地址', dataIndex: 'address', render: (_, record) => <CopyValue value={record.address} label="IP 地址" /> }, { title: '状态', dataIndex: 'state' }, { title: '绑定 ID', dataIndex: 'bindingId', render: (_, address) => <CopyValue value={address.bindingId || ''} label="绑定 ID" display={address.bindingId} /> }, { title: '操作', render: (_, address) => canManage && address.state === 'available' ? <Button type="danger" theme="borderless" disabled={busy} onClick={() => { if (window.confirm(`删除未分配地址 ${address.address}？`)) void mutate(() => deleteAddress(api, address)); }}>删除登记</Button> : '受占用保护' }]} scroll={{ x: 620 }} />
        <div className="table-actions"><Button disabled={!addressCursor.length || addresses.loading} onClick={() => setAddressCursor(value => value.slice(0, -1))}>上一页</Button><Button disabled={!addresses.data?.nextCursor || addresses.loading} onClick={() => { const next = addresses.data?.nextCursor; if (next) setAddressCursor(value => [...value, next]); }}>下一页地址</Button><RefreshButton loading={addresses.loading} onClick={addresses.refresh} /></div>
        <h3>地址绑定</h3><Banner type="warning" fullMode={false} closeIcon={null} description="Unknown / Quarantined 需要可信代理与创建/终结证据对账。任务失败、查询不到同名 VM 或手动确认均不是释放证明；此处不提供强制空闲。" /><ErrorNotice message={bindings.error} /><Table<IpBinding> rowKey="id" dataSource={bindings.data?.items || []} pagination={false} columns={[{ title: '绑定 ID', dataIndex: 'id', render: (_, binding) => <CopyValue value={binding.id} label="绑定 ID" /> }, { title: '地址', dataIndex: 'address', render: (_, record) => <CopyValue value={record.address} label="IP 地址" /> }, { title: '节点', dataIndex: 'nodeName', render: (_, binding) => <CopyValue value={binding.nodeName} label="节点技术名" /> }, { title: 'VM', dataIndex: 'name' }, { title: '状态', dataIndex: 'state' }, { title: '证据', render: (_, binding) => hasPermission(actor, 'vm.read') && hasPermission(actor, 'images.read') ? <Button theme="borderless" onClick={() => setSelectedBinding(binding)}>创建意图</Button> : '需 vm.read / images.read' }]} scroll={{ x: 800 }} /><div className="table-actions"><Button disabled={!bindingCursor.length || bindings.loading} onClick={() => setBindingCursor(value => value.slice(0, -1))}>上一页</Button><Button disabled={!bindings.data?.nextCursor || bindings.loading} onClick={() => { const next = bindings.data?.nextCursor; if (next) setBindingCursor(value => [...value, next]); }}>下一页绑定</Button><RefreshButton loading={bindings.loading} onClick={bindings.refresh} /></div>
        {selectedBinding && <section className="detail-section"><h3>创建意图 · {selectedBinding.name}</h3><Button onClick={() => setSelectedBinding(undefined)}>关闭意图详情</Button><ProvisioningDetails api={api} node={selectedBinding.nodeName} id={selectedBinding.intentId} canTerminate={hasPermission(actor, 'vm.create') && hasPermission(actor, 'images.use') && hasPermission(actor, 'ipam.release')} /></section>}
    </div>;
}
