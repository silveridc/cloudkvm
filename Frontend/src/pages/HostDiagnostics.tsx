import { useCallback, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { formatDate, requireInteger } from '../format';
import { useI18n, type MessageKey } from '../i18n';
import { getHostDiagnostics } from '../maintenance-api';
import { useMaintenanceResource } from '../maintenance-hooks';
import { Banner, Button, InputNumber, SideSheet, Tag } from '../semi';
import './maintenance.css';

const units = ['libvirtd.service', 'virtqemud.service', 'virtnetworkd.service', 'websockify.service'];
const availabilityKeys = new Set(['available', 'unavailable', 'timedOut', 'notFound']);
const categories = ['critical', 'error', 'warning', 'notice', 'info', 'debug', 'unknown'];
type Props = { api: ApiClient; node: string; onClose: () => void };

export default function HostDiagnostics(props: Props) {
    return <DiagnosticsSheet key={props.node} {...props} />;
}

function DiagnosticsSheet({ api, node, onClose }: Props) {
    const { locale, t } = useI18n();
    const status = (value: string) => t((availabilityKeys.has(value) ? `diag.avail.${value}` : 'diag.avail.unknown') as MessageKey);
    const [minutes, setMinutes] = useState<number | string>(15);
    const [lines, setLines] = useState<number | string>(100);
    const [query, setQuery] = useState({ minutes: 15, lines: 100 });
    const [error, setError] = useState('');
    const load = useCallback((signal: AbortSignal) => getHostDiagnostics(api, node, query.minutes, query.lines, signal), [api, node, query]);
    const resource = useMaintenanceResource(load);
    function refresh() {
        try {
            setQuery({ minutes: requireInteger(minutes, t('diag.fieldMinutes'), 1, 60), lines: requireInteger(lines, t('diag.fieldLines'), 1, 200) });
            setError('');
        } catch (reason) { setError(errorMessage(reason)); }
    }
    const data = resource.data;
    const journal = data?.journal.filter(entry => units.includes(entry.unit)).slice(0, data.lines) || [];
    return <SideSheet visible className="maintenance-diagnostics-sheet" title={t('diag.title', { node })} width="min(840px, 100%)" bodyStyle={{ padding: 16 }} motion={false} onCancel={onClose}>
        <div className="maintenance-panel maintenance-diagnostics page-stack" aria-label={t('diag.aria')}>
            <p className="maintenance-note">{t('diag.note')}</p>
            <div className="maintenance-diagnostics-query">
                <Field label={t('diag.minutesLabel')} htmlFor="diagnostics-minutes"><InputNumber id="diagnostics-minutes" min={1} max={60} precision={0} value={minutes} onChange={setMinutes} /></Field>
                <Field label={t('diag.linesLabel')} htmlFor="diagnostics-lines"><InputNumber id="diagnostics-lines" min={1} max={200} precision={0} value={lines} onChange={setLines} /></Field>
                <Button theme="solid" loading={resource.loading} onClick={refresh}>{t('diag.readBtn')}</Button>
            </div>
            <ErrorNotice message={error || resource.error} />
            {resource.loading && <LoadingPanel />}
            {data && <>
                <dl className="maintenance-grid maintenance-diagnostics-summary">
                    <div><dt>{t('diag.observedAt')}</dt><dd>{formatDate(data.observedAt, locale)}</dd></div>
                    <div><dt>{t('diag.actualRange')}</dt><dd>{t('diag.rangeValue', { minutes: data.minutes, lines: data.lines })}</dd></div>
                    <div><dt>{t('diag.systemd')}</dt><dd><Tag color={data.systemdStatus === 'available' ? 'grey' : 'orange'}>{status(data.systemdStatus)}</Tag></dd></div>
                    <div><dt>{t('diag.journal')}</dt><dd><Tag color={data.journalStatus === 'available' ? 'grey' : 'orange'}>{status(data.journalStatus)}</Tag></dd></div>
                </dl>
                {data.truncated && <Banner type="warning" fullMode={false} closeIcon={null} description={t('diag.truncated')} />}
                <section className="maintenance-diagnostics-section"><h3>{t('diag.unitsTitle')}</h3>
                    <ul className="maintenance-list maintenance-unit-list">{units.map(unit => {
                        const entry = data.units.find(item => item.unit === unit);
                        return <li key={unit}><div><strong className="mono">{unit}</strong><Tag color={entry?.availability === 'available' ? 'grey' : 'orange'}>{status(entry?.availability || 'unavailable')}</Tag></div><p>{entry?.loadState || '—'} / {entry?.activeState || '—'} / {entry?.subState || '—'}</p></li>;
                    })}</ul>
                </section>
                <section className="maintenance-diagnostics-section"><h3>{t('diag.journalTitle')}</h3>
                    {data.journalStatus !== 'available' ? <p>{t('diag.journalUnavailable', { status: status(data.journalStatus) })}</p>
                        : !journal.length ? <p className="maintenance-note">{t('diag.journalEmpty')}</p>
                        : <div className="maintenance-journal-scroll" role="region" aria-label={t('diag.journalAria')} tabIndex={0}><ul className="maintenance-list maintenance-journal-list">{journal.map((entry, index) => <li key={index}>
                            <time>{formatDate(entry.timestamp, locale)}</time><span className="mono">{entry.unit}</span>
                            <span>priority {entry.priority ?? '—'} · {categories.includes(entry.category) ? entry.category : 'unknown'}</span>
                        </li>)}</ul></div>}
                </section>
            </>}
        </div>
    </SideSheet>;
}
