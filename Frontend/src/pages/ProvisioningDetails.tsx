import { useCallback, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { apiPath } from '../api';
import { useI18n } from '../i18n';
import { Banner, Button } from '../semi';
import { ErrorNotice, LoadingPanel, RefreshButton } from '../components';
import { formatDate } from '../format';
import { useResource } from '../hooks';

interface CreationIntent {
    id: string; creationId: string; plannedUuid: string; nodeName: string; agentId: string; name: string;
    imageVersionId: string; bindingId?: string | null; state: string; operationId?: string | null;
    revision: number; createdAt: string; updatedAt: string;
}
interface Props {
    api: ApiClient; node: string; id: string; canTerminate: boolean;
    onOperation?: (id: string) => void; onChanged?: () => void;
}

export default function ProvisioningDetails(props: Props) {
    return <IntentDetails key={props.node + ':' + props.id} {...props} />;
}

function IntentDetails({ api, node, id, canTerminate, onOperation, onChanged }: Props) {
    const { locale, t } = useI18n();
    const path = apiPath(node, '/provisioning/' + encodeURIComponent(id));
    const load = useCallback(async (signal: AbortSignal) => {
        const intent = (await api.request<CreationIntent>(path, 'GET', undefined, signal)).data;
        if (intent.id !== id || intent.nodeName.toLowerCase() !== node.toLowerCase()) throw new Error(t('prov.mismatch'));
        return intent;
    }, [api, path, id, node, t]);
    const resource = useResource(load, 5000);
    const intent = resource.error ? undefined : resource.data;
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [outcome, setOutcome] = useState('');
    const sending = useRef(false);
    const state = intent?.state.toLowerCase();
    const mayReconcile = state === 'provisioning' || state === 'quarantined' || state === 'bound';
    const mayTerminate = canTerminate && (state === 'reserved' || mayReconcile);
    async function mutate(terminate: boolean) {
        if (!intent || sending.current || resource.loading || !(terminate ? mayTerminate : mayReconcile)) return;
        if (terminate && !window.confirm(t('prov.confirmTerminate', { name: intent.name }))) return;
        sending.current = true;
        setBusy(true);
        setError('');
        setOutcome('');
        try {
            const response = await api.request<CreationIntent>(path + (terminate ? '/terminate' : '/reconcile'), 'POST');
            if (response.data.id !== id || response.data.nodeName.toLowerCase() !== node.toLowerCase()) throw new Error(t('prov.mismatch'));
            setOutcome(t('prov.outcomeText', { kind: t(terminate ? 'prov.outcomeTerminate' : 'prov.outcomeReconcile'), state: response.data.state }));
        } catch {
            setError(t('prov.mutateError'));
        } finally {
            sending.current = false;
            setBusy(false);
            resource.refresh();
            onChanged?.();
        }
    }
    return <div className="page-stack operation-evidence">
        <div className="detail-heading"><h3>{t('prov.title')}</h3><RefreshButton loading={resource.loading || busy} onClick={resource.refresh} /></div>
        <ErrorNotice message={resource.error ? t('prov.loadError') : error} />
        {resource.loading && !intent && <LoadingPanel />}
        {intent && <>
            <dl className="operation-details">
                <dt>{t('prov.state')}</dt><dd><strong>{intent.state}</strong> · {t('prov.stateVersion', { revision: intent.revision })}</dd>
                <dt>{t('prov.timestamps')}</dt><dd>{formatDate(intent.createdAt, locale)} / {formatDate(intent.updatedAt, locale)}</dd>
                <dt>{t('prov.identity')}</dt><dd>{intent.name} / {intent.plannedUuid}</dd>
                <dt>{t('prov.nodeAgent')}</dt><dd>{intent.nodeName} / {intent.agentId}</dd>
                <dt>{t('prov.intentId')}</dt><dd className="mono">{intent.id}</dd>
                <dt>{t('prov.creationId')}</dt><dd className="mono">{intent.creationId}</dd>
                <dt>{t('prov.bindingId')}</dt><dd>{intent.bindingId || t('prov.noBinding')}</dd>
                <dt>{t('prov.imageVersion')}</dt><dd>{intent.imageVersionId}</dd>
                <dt>{t('prov.operation')}</dt><dd>{intent.operationId || t('prov.noOperation')}{intent.operationId && onOperation && <Button theme="borderless" onClick={() => onOperation(intent.operationId!)}>{t('prov.viewTimeline')}</Button>}</dd>
            </dl>
            {state === 'reserved' && <p className="muted">{t('prov.reservedHint')}</p>}
            {mayReconcile && <p className="muted">{t('prov.reconcileHint')}</p>}
            <div className="table-actions">
                {mayReconcile && <Button disabled={busy || resource.loading} onClick={() => { void mutate(false); }}>{t('prov.reconcileBtn')}</Button>}
                {mayTerminate && <Button type="danger" disabled={busy || resource.loading} onClick={() => { void mutate(true); }}>{t('prov.terminateBtn')}</Button>}
            </div>
            {outcome && <p role="status">{outcome}</p>}
        </>}
        <Banner type="warning" fullMode={false} closeIcon={null} description={t('prov.warning')} />
    </div>;
}
