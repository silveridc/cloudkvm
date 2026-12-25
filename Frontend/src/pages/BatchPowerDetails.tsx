import type { Operation } from '../types';
import { useI18n, type MessageKey } from '../i18n';
import { Tag } from '../semi';
import './maintenance.css';

const statusKeys = new Set(['succeeded', 'failed', 'skipped', 'timedOut', 'cancelled', 'unknown', 'started', 'stopped', 'unchanged']);
export default function BatchPowerDetails({ operation }: { operation: Operation }) {
    const { t } = useI18n();
    const result = operation.result && 'results' in operation.result ? operation.result : undefined;
    const results = result && Array.isArray(result.results) ? result.results : undefined;
    const succeeded = results?.filter(item => item.status === 'succeeded').length ?? 0;
    const skipped = results?.filter(item => item.status === 'skipped').length ?? 0;
    return <section className="maintenance-panel" aria-label={t('batch.detailsTitle')}><h3>{t('batch.detailsTitle')}</h3>
        <p className="muted">{t('batch.detailsHint')}</p>
        {!results?.length ? <p>{t('batch.detailsEmpty')}</p> : <>
            <p role="status">{t('batch.detailsSummary', { total: results.length, succeeded, skipped, check: results.length - succeeded - skipped })}</p>
            <ul className="maintenance-list">{results.map(item => <li key={JSON.stringify([item.name, item.uuid])}><div className="detail-heading"><strong>{item.name}</strong><Tag color={item.status === 'succeeded' ? 'green' : item.status === 'failed' || item.status === 'timedOut' ? 'red' : 'grey'}>{t((statusKeys.has(item.status) ? `batch.status.${item.status}` : 'batch.status.unknown') as MessageKey)}</Tag></div><p className="mono">{item.uuid}</p><p>{item.message || t('batch.noMessage')}</p></li>)}</ul>
        </>}
    </section>;
}
