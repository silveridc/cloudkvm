import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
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
    const { t } = useI18n();
    const [cursors, setCursors] = useState<string[]>([]);
    const [filterNode, setFilterNode] = useState('');
    const [selected, setSelected] = useState<IpPool>();
    const [editor, setEditor] = useState<{ record?: IpPool; deleting?: boolean }>();
    const cursor = cursors.at(-1) || '';
    const load = useCallback((signal: AbortSignal) => getPools(api, filterNode, cursor, signal), [api, filterNode, cursor]);
    const pools = useResource(load);
    const canManage = hasPermission(actor, 'ipam.manage') && actor.allNodes && actor.allIpPools;
    const columns: ColumnProps<IpPool>[] = [
        { title: t('ipam.colPool'), render: (_, pool) => <CopyValue value={pool.cidr} label={t('ipam.cidrLabel')} display={<button className="resource-link" onClick={() => setSelected(pool)}>{pool.name}<small className="mono">{pool.cidr}</small></button>} /> },
        { title: t('ipam.colStatus'), render: (_, pool) => t(pool.enabled ? 'images.enabled' : 'images.disabled') },
        { title: t('ipam.colCounts'), render: (_, pool) => `${pool.registeredAddresses} / ${pool.availableAddresses} / ${pool.occupiedAddresses}` },
        { title: t('ipam.colBindings'), render: (_, pool) => pool.nodeBindings.length ? pool.nodeBindings.map((binding, index) => <span key={`${binding.nodeId}:${binding.bridge}`}>{index > 0 && t('audit.listSep')}<CopyValue value={binding.nodeName} label={t('images.nodeNameLabel')} display={`${binding.nodeName} / ${binding.bridge}`} /></span>) : t('ipam.noBindings') },
        { title: t('ipam.colActions'), render: (_, pool) => <div className="table-actions"><Button theme="borderless" onClick={() => setSelected(pool)}>{t('ipam.btnDetails')}</Button>{canManage && <><Button theme="borderless" onClick={() => setEditor({ record: pool })}>{t('ipam.btnEdit')}</Button><Button theme="borderless" type="danger" onClick={() => setEditor({ record: pool, deleting: true })}>{t('common.delete')}</Button></>}</div> },
    ];
    return <div className="page-stack"><SectionHeading title={t('ipam.title')} description={t('ipam.desc')}><RefreshButton loading={pools.loading} onClick={pools.refresh} />{canManage && <Button theme="solid" onClick={() => setEditor({})}>{t('ipam.createPool')}</Button>}</SectionHeading>
        <Banner type="info" fullMode={false} closeIcon={null} description={t('ipam.banner')} />
        <section className="panel"><div className="toolbar"><Checkbox checked={Boolean(filterNode)} disabled={!node} onChange={event => { setFilterNode(event.target.checked ? node : ''); setCursors([]); }}>{t('ipam.onlyNode', { node })}</Checkbox></div><ErrorNotice message={pools.error} />{pools.loading && !pools.data ? <LoadingPanel /> : <Table<IpPool> rowKey="id" dataSource={pools.data?.items || []} columns={columns} pagination={false} scroll={{ x: 1000 }} empty={<EmptyPanel title={t('ipam.emptyTitle')} description={t('ipam.emptyDesc')} />} />}<div className="toolbar"><span className="muted">{t('ipam.pageHint')}</span><div className="table-actions">{cursor && <Button onClick={() => setCursors(value => value.slice(0, -1))}>{t('ipam.prevPage')}</Button>}<Button disabled={!pools.data?.nextCursor || pools.loading} onClick={() => { const next = pools.data?.nextCursor; if (next) setCursors(value => [...value, next]); }}>{t('ipam.nextPage')}</Button></div></div></section>
        {editor && <PoolEditor api={api} {...editor} onCancel={() => setEditor(undefined)} onSaved={() => { setEditor(undefined); pools.refresh(); }} />}
        <SideSheet visible={Boolean(selected)} title={selected?.name || t('ipam.poolFallback')} width="min(960px, 100vw)" onCancel={() => { setSelected(undefined); pools.refresh(); }} motion={false}>{selected && <PoolDetails key={`${selected.id}:${selected.revision}`} api={api} pool={selected} canManage={canManage} actor={actor} />}</SideSheet>
    </div>;
}
function PoolEditor({ api, record, deleting, onCancel, onSaved }: { api: ApiClient; record?: IpPool; deleting?: boolean; onCancel: () => void; onSaved: () => void }) {
    const { t } = useI18n();
    const [form, setForm] = useState({ name: record?.name || '', cidr: record?.cidr || '', gateway: record?.gateway || '', dns: record?.dnsServers.join('\n') || '', domains: record?.searchDomains.join('\n') || '', bindings: record?.nodeBindings.map(item => `${item.nodeId},${item.bridge}`).join('\n') || '', enabled: record?.enabled ?? true });
    const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    const field = (key: keyof typeof form, value: string | boolean) => setForm(current => ({ ...current, [key]: value }));
    async function save() {
        if (sending.current) return; sending.current = true; setBusy(true); setError('');
        try {
            if (deleting && record) await deletePool(api, record);
            else {
                if (!form.name.trim() || !form.cidr.trim()) throw new Error(t('ipam.poolRequired'));
                const nodeBindings = form.bindings.split('\n').map(value => value.trim()).filter(Boolean).map(line => { const [nodeId, bridge, extra] = line.split(',').map(value => value.trim()); if (!nodeId || !bridge || extra) throw new Error(t('ipam.bindingFormat')); return { nodeId, bridge }; });
                await savePool(api, { name: form.name.trim(), cidr: form.cidr.trim(), gateway: form.gateway.trim() || null, dnsServers: lines(form.dns), searchDomains: lines(form.domains), enabled: form.enabled, nodeBindings }, record);
            }
            onSaved();
        } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={t(deleting ? 'ipam.dialogDelete' : record ? 'ipam.dialogEdit' : 'ipam.createPool')} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void save(); }} submitText={t(deleting ? 'ipam.submitDelete' : 'ipam.submitSave')} danger={deleting}>{deleting ? <p>{t('ipam.deleteConfirm', { name: record?.name || '' })}</p> : <div className="page-stack"><div className="form-grid">{(['name', 'cidr', 'gateway'] as const).map(key => <Field key={key} label={{ name: t('ipam.fieldName'), cidr: 'IPv4 CIDR', gateway: t('ipam.fieldGateway') }[key]} htmlFor={`pool-${key}`}><Input id={`pool-${key}`} value={form[key]} disabled={busy} onChange={value => field(key, value)} /></Field>)}</div><Field label={t('ipam.fieldDns')} htmlFor="pool-dns"><TextArea id="pool-dns" value={form.dns} onChange={value => field('dns', value)} disabled={busy} /></Field><Field label={t('ipam.fieldDomains')} htmlFor="pool-domains"><TextArea id="pool-domains" value={form.domains} onChange={value => field('domains', value)} disabled={busy} /></Field><Field label={t('ipam.fieldBindings')} htmlFor="pool-bindings" hint={t('ipam.fieldBindingsHint')}><TextArea id="pool-bindings" value={form.bindings} onChange={value => field('bindings', value)} disabled={busy} rows={3} /></Field><Checkbox checked={form.enabled} disabled={busy} onChange={event => field('enabled', Boolean(event.target.checked))}>{t('images.enabled')}</Checkbox></div>}</ActionDialog>;
}
function PoolDetails({ api, pool, canManage, actor }: { api: ApiClient; pool: IpPool; canManage: boolean; actor: AdminActor }) {
    const { t } = useI18n();
    const [selectedBinding, setSelectedBinding] = useState<IpBinding>();
    const [livePool, setLivePool] = useState(pool);
    const [addressCursor, setAddressCursor] = useState<string[]>([]); const [bindingCursor, setBindingCursor] = useState<string[]>([]);
    const loadAddresses = useCallback((signal: AbortSignal) => getAddresses(api, pool.id, addressCursor.at(-1), signal), [api, pool.id, addressCursor]);
    const loadBindings = useCallback((signal: AbortSignal) => getBindings(api, pool.id, bindingCursor.at(-1), signal), [api, pool.id, bindingCursor]);
    const addresses = useResource(loadAddresses); const bindings = useResource(loadBindings);
    const [draft, setDraft] = useState(''); const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    async function mutate(action: () => Promise<unknown>) { if (sending.current) return; sending.current = true; setBusy(true); setError(''); try { await action(); setLivePool(await getPool(api, pool.id)); addresses.refresh(); bindings.refresh(); setDraft(''); } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); } }
    return <div className="page-stack"><dl className="detail-grid"><div><dt>{t('ipam.poolIdRev')}</dt><dd className="mono"><CopyValue value={pool.id} label={t('ipam.poolIdLabel')} /> / {pool.revision}</dd></div><div><dt>{t('ipam.cidrGw')}</dt><dd><CopyValue value={pool.cidr} label={t('ipam.cidrLabel')} /> / <CopyValue value={pool.gateway || ''} label={t('ipam.gwLabel')} display={pool.gateway || t('common.none')} /></dd></div></dl><ErrorNotice message={error} />
        {canManage && <section><Field label={t('ipam.regAddressesLabel')} htmlFor="register-addresses" hint={t('ipam.regAddressesHint')}><TextArea id="register-addresses" value={draft} onChange={setDraft} disabled={busy} rows={4} /></Field><Button disabled={busy || !draft.trim()} onClick={() => { const values = lines(draft); if (values.length > 256) { setError(t('ipam.regAddressesLimit')); return; } void mutate(() => registerAddresses(api, livePool, values)); }}>{t('ipam.regAddressesBtn')}</Button></section>}
        <h3>{t('ipam.addressesTitle')}</h3><ErrorNotice message={addresses.error} /><Table<IpAddress> rowKey="id" dataSource={addresses.data?.items || []} pagination={false} columns={[{ title: t('ipam.colAddr'), dataIndex: 'address', render: (_, record) => <CopyValue value={record.address} label={t('ipam.ipLabel')} /> }, { title: t('ipam.colStatus'), dataIndex: 'state' }, { title: t('ipam.colBindingId'), dataIndex: 'bindingId', render: (_, address) => <CopyValue value={address.bindingId || ''} label={t('ipam.colBindingId')} display={address.bindingId} /> }, { title: t('ipam.colActions'), render: (_, address) => canManage && address.state === 'available' ? <Button type="danger" theme="borderless" disabled={busy} onClick={() => { if (window.confirm(t('ipam.confirmDeleteAddr', { addr: address.address }))) void mutate(() => deleteAddress(api, address)); }}>{t('ipam.deleteAddrBtn')}</Button> : t('ipam.protectedAddr') }]} scroll={{ x: 620 }} />
        <div className="table-actions"><Button disabled={!addressCursor.length || addresses.loading} onClick={() => setAddressCursor(value => value.slice(0, -1))}>{t('ipam.prevPage')}</Button><Button disabled={!addresses.data?.nextCursor || addresses.loading} onClick={() => { const next = addresses.data?.nextCursor; if (next) setAddressCursor(value => [...value, next]); }}>{t('ipam.nextAddresses')}</Button><RefreshButton loading={addresses.loading} onClick={addresses.refresh} /></div>
        <h3>{t('ipam.bindingsTitle')}</h3><Banner type="warning" fullMode={false} closeIcon={null} description={t('ipam.bindingsWarn')} /><ErrorNotice message={bindings.error} /><Table<IpBinding> rowKey="id" dataSource={bindings.data?.items || []} pagination={false} columns={[{ title: t('ipam.colBindingId'), dataIndex: 'id', render: (_, binding) => <CopyValue value={binding.id} label={t('ipam.colBindingId')} /> }, { title: t('ipam.colAddr'), dataIndex: 'address', render: (_, record) => <CopyValue value={record.address} label={t('ipam.ipLabel')} /> }, { title: t('ipam.colNode'), dataIndex: 'nodeName', render: (_, binding) => <CopyValue value={binding.nodeName} label={t('images.nodeNameLabel')} /> }, { title: 'VM', dataIndex: 'name' }, { title: t('ipam.colStatus'), dataIndex: 'state' }, { title: t('ipam.colEvidence'), render: (_, binding) => hasPermission(actor, 'vm.read') && hasPermission(actor, 'images.read') ? <Button theme="borderless" onClick={() => setSelectedBinding(binding)}>{t('ipam.viewIntent')}</Button> : t('ipam.needPerms') }]} scroll={{ x: 800 }} /><div className="table-actions"><Button disabled={!bindingCursor.length || bindings.loading} onClick={() => setBindingCursor(value => value.slice(0, -1))}>{t('ipam.prevPage')}</Button><Button disabled={!bindings.data?.nextCursor || bindings.loading} onClick={() => { const next = bindings.data?.nextCursor; if (next) setBindingCursor(value => [...value, next]); }}>{t('ipam.nextBindings')}</Button><RefreshButton loading={bindings.loading} onClick={bindings.refresh} /></div>
        {selectedBinding && <section className="detail-section"><h3>{t('ipam.intentTitle', { name: selectedBinding.name })}</h3><Button onClick={() => setSelectedBinding(undefined)}>{t('ipam.closeIntent')}</Button><ProvisioningDetails api={api} node={selectedBinding.nodeName} id={selectedBinding.intentId} canTerminate={hasPermission(actor, 'vm.create') && hasPermission(actor, 'images.use') && hasPermission(actor, 'ipam.release')} /></section>}
    </div>;
}
