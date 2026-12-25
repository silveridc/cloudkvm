import { useCallback } from 'react';
import { IconGlobe, IconRefresh } from '@douyinfe/semi-icons';
import { vmPath, type ApiClient } from '../api';
import { ErrorNotice, LoadingPanel } from '../components';
import { CopyValue } from '../CopyValue';
import { formatDate } from '../format';
import { useResource } from '../hooks';
import { Button, Tag } from '../semi';

const sources = { ipam: 'IPAM 地址池', dhcp: 'DHCP', static: '静态配置', unknown: '未知' };
const agents = { online: '在线', notConfigured: '未配置', unavailable: '不可用', offline: '离线' };

interface VmNetworkData {
    uuid: string;
    mac: string | null;
    bridge: string | null;
    source: keyof typeof sources | null;
    address: string | null;
    gateway: string | null;
    dnsServers: string[] | null;
    guestAgent: keyof typeof agents | null;
    interfaces: { name: string; mac: string | null; addresses: string[] | null }[] | null;
    observedAt: string | null;
}

function compareNetwork(data: VmNetworkData) {
    if (data.guestAgent !== 'online' || !data.interfaces?.length) return '暂无可对照的客户机网卡';
    const mac = data.mac?.toLowerCase().replaceAll('-', ':');
    if (!mac) return '未提供配置 MAC，无法定位网卡';
    const matched = data.interfaces.filter(item => item.mac?.toLowerCase().replaceAll('-', ':') === mac);
    if (!matched.length) return data.interfaces.some(item => !item.mac) ? '网卡 MAC 信息不完整' : '未找到匹配的 MAC';
    if (!data.address) return 'MAC 匹配，未提供配置地址';
    const addresses = matched.flatMap(item => item.addresses ?? []);
    if (!addresses.length) return 'MAC 匹配，未上报地址';
    const [ip, prefix] = data.address.toLowerCase().split('/');
    const sameIp = addresses.map(address => address.toLowerCase().split('/')).filter(([value]) => value === ip);
    if (!sameIp.length) return '匹配网卡上未见配置 IP';
    if (!prefix || sameIp.every(([, value]) => !value)) return 'MAC 与 IP 匹配，前缀无法对照';
    return sameIp.some(([, value]) => value === prefix) ? 'MAC、IP 与前缀匹配' : 'IP 匹配，前缀不同';
}

export default function VmNetwork({ api, node, name, uuid }: { api: ApiClient; node: string; name: string; uuid: string }) {
    const load = useCallback(async (signal: AbortSignal) => {
        const path = vmPath(node, name, '/network?uuid=' + encodeURIComponent(uuid));
        const { data } = await api.request<VmNetworkData>(path, 'GET', undefined, signal);
        if (data.uuid !== uuid) throw new Error('网络信息与当前虚拟机 UUID 不匹配。');
        return data;
    }, [api, node, name, uuid]);
    const { data, error, loading, refresh } = useResource(load);
    return <section className="panel" aria-labelledby="网络对照">
        <div className="panel-heading">
            <div>
                <h2 id="网络对照" tabIndex={-1}><span className="panel-title-icon"><IconGlobe aria-hidden="true" /></span>网络对照</h2>
                {data && !error && <p>{compareNetwork(data)} · 观测时间 {formatDate(data.observedAt)}</p>}
            </div>
            <Button theme="borderless" icon={<IconRefresh />} aria-label="刷新网络对照" loading={loading} onClick={refresh}>刷新</Button>
        </div>
        {error ? <div className="panel-body"><ErrorNotice message={error} /></div> : !data ? <LoadingPanel />
            : <div className="vm-network panel-body">
                <div>
                    <div className="detail-heading"><h3>网络配置</h3><Tag>{data.source ? sources[data.source] : '—'}</Tag></div>
                    <dl className="detail-grid">
                        <div><dt>MAC 地址</dt><dd className="mono"><CopyValue value={data.mac || ''} label="MAC 地址" display={data.mac || '—'} /></dd></div>
                        <div><dt>网桥</dt><dd className="mono">{data.bridge || '—'}</dd></div>
                        <div><dt>配置地址</dt><dd className="mono"><CopyValue value={data.address || ''} label="配置地址" display={data.address || '—'} /></dd></div>
                        <div><dt>网关</dt><dd className="mono"><CopyValue value={data.gateway || ''} label="网关" display={data.gateway || '—'} /></dd></div>
                        <div><dt>DNS 服务器</dt><dd className="mono"><CopyValue value={data.dnsServers?.join(' · ') || ''} label="DNS 服务器" display={data.dnsServers?.join(' · ') || '—'} /></dd></div>
                    </dl>
                </div>
                <div>
                    <div className="detail-heading"><h3>客户机上报</h3><Tag color={data.guestAgent === 'online' ? 'green' : 'grey'}>客户机代理 · {data.guestAgent ? agents[data.guestAgent] : '未知'}</Tag></div>
                    {data.interfaces?.length ? data.interfaces.map((item, index) =>
                        <dl className="detail-grid vm-interface" key={item.name + ':' + index}>
                            <div><dt>网卡 / MAC</dt><dd>{item.name || '—'}<br /><span className="mono"><CopyValue value={item.mac || ''} label="网卡 MAC" display={item.mac || '—'} /></span></dd></div>
                            <div><dt>上报地址</dt><dd className="mono"><CopyValue value={item.addresses?.join('\n') || ''} label="上报地址" display={item.addresses?.length ? item.addresses.join('\n') : '—'} /></dd></div>
                        </dl>) : <p className="muted">暂无客户机网卡数据，无法确认实际地址。</p>}
                </div>
            </div>}
    </section>;
}
