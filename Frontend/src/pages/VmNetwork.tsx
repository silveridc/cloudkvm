import { useCallback } from 'react';
import { IconGlobe, IconRefresh } from '@douyinfe/semi-icons';
import { vmPath, type ApiClient } from '../api';
import { ErrorNotice, LoadingPanel } from '../components';
import { CopyValue } from '../CopyValue';
import { formatDate } from '../format';
import { useResource } from '../hooks';
import { useI18n, type MessageKey } from '../i18n';
import { Button, Tag } from '../semi';

type NetworkSource = 'ipam' | 'dhcp' | 'static' | 'unknown';
type GuestAgentState = 'online' | 'notConfigured' | 'unavailable' | 'offline';

interface VmNetworkData {
    uuid: string;
    mac: string | null;
    bridge: string | null;
    source: NetworkSource | null;
    address: string | null;
    gateway: string | null;
    dnsServers: string[] | null;
    guestAgent: GuestAgentState | null;
    interfaces: { name: string; mac: string | null; addresses: string[] | null }[] | null;
    observedAt: string | null;
}

function compareNetwork(data: VmNetworkData, t: (key: MessageKey) => string) {
    if (data.guestAgent !== 'online' || !data.interfaces?.length) return t('vmNet.cmp.noGuest');
    const mac = data.mac?.toLowerCase().replaceAll('-', ':');
    if (!mac) return t('vmNet.cmp.noMac');
    const matched = data.interfaces.filter(item => item.mac?.toLowerCase().replaceAll('-', ':') === mac);
    if (!matched.length) return data.interfaces.some(item => !item.mac) ? t('vmNet.cmp.incompleteMac') : t('vmNet.cmp.noMatch');
    if (!data.address) return t('vmNet.cmp.noCfgIp');
    const addresses = matched.flatMap(item => item.addresses ?? []);
    if (!addresses.length) return t('vmNet.cmp.noReportedIp');
    const [ip, prefix] = data.address.toLowerCase().split('/');
    const sameIp = addresses.map(address => address.toLowerCase().split('/')).filter(([value]) => value === ip);
    if (!sameIp.length) return t('vmNet.cmp.missingIp');
    if (!prefix || sameIp.every(([, value]) => !value)) return t('vmNet.cmp.noPrefix');
    return sameIp.some(([, value]) => value === prefix) ? t('vmNet.cmp.matched') : t('vmNet.cmp.diffPrefix');
}

export default function VmNetwork({ api, node, name, uuid }: { api: ApiClient; node: string; name: string; uuid: string }) {
    const { t } = useI18n();
    const load = useCallback(async (signal: AbortSignal) => {
        const path = vmPath(node, name, '/network?uuid=' + encodeURIComponent(uuid));
        const { data } = await api.request<VmNetworkData>(path, 'GET', undefined, signal);
        if (data.uuid !== uuid) throw new Error(t('vmNet.uuidMismatch'));
        return data;
    }, [api, node, name, uuid, t]);
    const { data, error, loading, refresh } = useResource(load);
    return <section className="panel" aria-labelledby="网络对照">
        <div className="panel-heading">
            <div>
                <h2 id="网络对照" tabIndex={-1}><span className="panel-title-icon"><IconGlobe aria-hidden="true" /></span>{t('vmNet.title')}</h2>
                {data && !error && <p>{t('vmNet.observed', { summary: compareNetwork(data, t), time: formatDate(data.observedAt) })}</p>}
            </div>
            <Button theme="borderless" icon={<IconRefresh />} aria-label={t('vmNet.refreshAria')} loading={loading} onClick={refresh}>{t('common.refresh')}</Button>
        </div>
        {error ? <div className="panel-body"><ErrorNotice message={error} /></div> : !data ? <LoadingPanel />
            : <div className="vm-network panel-body">
                <div>
                    <div className="detail-heading"><h3>{t('vmNet.cfgTitle')}</h3><Tag>{data.source ? t(`vmNet.source.${data.source}`) : '—'}</Tag></div>
                    <dl className="detail-grid">
                        <div><dt>{t('vmNet.macLabel')}</dt><dd className="mono"><CopyValue value={data.mac || ''} label={t('vmNet.macLabel')} display={data.mac || '—'} /></dd></div>
                        <div><dt>{t('vmNet.bridgeLabel')}</dt><dd className="mono">{data.bridge || '—'}</dd></div>
                        <div><dt>{t('vmNet.cfgAddrLabel')}</dt><dd className="mono"><CopyValue value={data.address || ''} label={t('vmNet.cfgAddrLabel')} display={data.address || '—'} /></dd></div>
                        <div><dt>{t('vmNet.gwLabel')}</dt><dd className="mono"><CopyValue value={data.gateway || ''} label={t('vmNet.gwLabel')} display={data.gateway || '—'} /></dd></div>
                        <div><dt>{t('vmNet.dnsLabel')}</dt><dd className="mono"><CopyValue value={data.dnsServers?.join(' · ') || ''} label={t('vmNet.dnsLabel')} display={data.dnsServers?.join(' · ') || '—'} /></dd></div>
                    </dl>
                </div>
                <div>
                    <div className="detail-heading"><h3>{t('vmNet.guestTitle')}</h3><Tag color={data.guestAgent === 'online' ? 'green' : 'grey'}>{t('vmNet.guestTag', { state: data.guestAgent ? t(`vmNet.agent.${data.guestAgent}`) : t('vmNet.source.unknown') })}</Tag></div>
                    {data.interfaces?.length ? data.interfaces.map((item, index) =>
                        <dl className="detail-grid vm-interface" key={item.name + ':' + index}>
                            <div><dt>{t('vmNet.nicMacLabel')}</dt><dd>{item.name || '—'}<br /><span className="mono"><CopyValue value={item.mac || ''} label={t('vmNet.nicMacCopy')} display={item.mac || '—'} /></span></dd></div>
                            <div><dt>{t('vmNet.reportedAddr')}</dt><dd className="mono"><CopyValue value={item.addresses?.join('\n') || ''} label={t('vmNet.reportedAddr')} display={item.addresses?.length ? item.addresses.join('\n') : '—'} /></dd></div>
                        </dl>) : <p className="muted">{t('vmNet.noGuestData')}</p>}
                </div>
            </div>}
    </section>;
}
