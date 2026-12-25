import { useCallback, useRef, useState } from 'react';
import { IconRefresh } from '@douyinfe/semi-icons';
import { ApiError, errorMessage, type ApiClient } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { requireInteger } from '../format';
import { useI18n } from '../i18n';
import { getVmPolicy, putVmPolicy } from '../maintenance-api';
import { useMaintenanceAbort, useMaintenanceResource } from '../maintenance-hooks';
import type { VmPolicy as Policy } from '../maintenance-types';
import { Banner, Button, Checkbox, InputNumber, Tag } from '../semi';
import type { Vm } from '../types';
import './maintenance.css';

type Props = { api: ApiClient; node: string; vm: Vm; canEdit: boolean };
type NumericKey = 'startupOrder' | 'startupDelaySeconds' | 'shutdownTimeoutSeconds';
type PolicyDraft = Omit<Policy, NumericKey> & Record<NumericKey, number | string>;

export default function VmPolicy(props: Props) {
    return <PolicyForm key={JSON.stringify([props.node, props.vm.nodeId, props.vm.name, props.vm.uuid])} {...props} />;
}

function PolicyForm({ api, node, vm, canEdit }: Props) {
    const { t } = useI18n();
    const { name, uuid } = vm;
    const load = useCallback((signal: AbortSignal) => getVmPolicy(api, node, { name, uuid } as Vm, signal), [api, node, name, uuid]);
    const resource = useMaintenanceResource(load);
    const [base, setBase] = useState<Policy>();
    const [draft, setDraft] = useState<PolicyDraft>();
    const [error, setError] = useState('');
    const [conflict, setConflict] = useState(false);
    const [saved, setSaved] = useState(false);
    const [busy, setBusy] = useState(false);
    const sending = useRef(false);
    const signal = useMaintenanceAbort();
    const value = draft || base || resource.data;
    function change<K extends keyof PolicyDraft>(key: K, next: PolicyDraft[K]) {
        if (value) setDraft({ ...value, [key]: next });
        setSaved(false);
        setError('');
    }
    function reset() {
        setDraft(undefined); setBase(undefined); setConflict(false); setError(''); setSaved(false);
        resource.refresh();
    }
    function refresh() {
        if (draft) setError(t('vmPol.dirtyRefreshErr'));
        else reset();
    }
    async function save() {
        if (!value || !canEdit || conflict || resource.error || resource.loading || sending.current) return;
        const abort = signal();
        sending.current = true; setBusy(true); setError(''); setSaved(false);
        try {
            const request = {
                expectedUuid: uuid, revision: value.revision, deleteProtection: value.deleteProtection, autoStart: value.autoStart,
                startupOrder: requireInteger(value.startupOrder, t('vmPol.fieldOrder'), 0, 999),
                startupDelaySeconds: requireInteger(value.startupDelaySeconds, t('vmPol.fieldDelay'), 0, 300),
                shutdownTimeoutSeconds: requireInteger(value.shutdownTimeoutSeconds, t('vmPol.fieldTimeout'), 1, 600),
            };
            const result = await putVmPolicy(api, node, vm, request, abort);
            if (abort.aborted) return;
            setBase(result); setDraft(undefined); setSaved(true);
        } catch (reason) {
            if (!abort.aborted) {
                setError(errorMessage(reason));
                if (reason instanceof ApiError && reason.httpStatus === 409) setConflict(true);
            }
        } finally { sending.current = false; if (!abort.aborted) setBusy(false); }
    }
    const disabled = busy || !canEdit || conflict || Boolean(resource.error) || resource.loading;
    return <section className="panel maintenance-panel maintenance-form" aria-label={t('vmPol.title')}>
        <div className="panel-heading"><h2>{t('vmPol.title')}</h2><div className="table-actions">
            {draft && <Tag color="blue">{t('vmPol.unsavedTag')}</Tag>}
            <Button icon={<IconRefresh />} theme="borderless" aria-label={t('common.refreshData')} loading={resource.loading} disabled={busy} onClick={refresh}>{t('common.refresh')}</Button>
        </div></div>
        <div className="panel-body page-stack">
            <ErrorNotice message={resource.error || error} />
            {resource.loading ? <LoadingPanel /> : value && <>
                <p className="maintenance-note maintenance-identity">{t('vmPol.intro', { name: value.name, uuid: value.uuid })}</p>
                <div className="maintenance-toggles">
                    <Checkbox checked={value.deleteProtection} disabled={disabled} onChange={event => change('deleteProtection', Boolean(event.target.checked))}>{t('vmPol.deleteProtection')}</Checkbox>
                    <Checkbox checked={value.autoStart} disabled={disabled} onChange={event => change('autoStart', Boolean(event.target.checked))}>{t('vmPol.autoStart')}</Checkbox>
                </div>
                <div className="maintenance-grid maintenance-policy-grid">{([['startupOrder', 'vmPol.fieldOrder', 0, 999], ['startupDelaySeconds', 'vmPol.delaySec', 0, 300], ['shutdownTimeoutSeconds', 'vmPol.timeoutSec', 1, 600]] as const).map(([key, labelKey, min, max]) => <Field key={key} label={t(labelKey)} htmlFor={'policy-' + key}>
                    <InputNumber id={'policy-' + key} value={value[key]} min={min} max={max} precision={0} disabled={disabled} onChange={next => change(key, next)} />
                </Field>)}</div>
                {conflict && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmPol.conflict')} />}
                {saved && <Banner type="success" fullMode={false} closeIcon={null} description={t('vmPol.saved')} />}
            </>}
            <div className="maintenance-form-actions">
                {value && canEdit && <Button theme="solid" disabled={disabled} loading={busy} onClick={() => { void save(); }}>{t('vmPol.saveBtn')}</Button>}
                <Button disabled={busy || resource.loading} onClick={reset}>{t('vmPol.discardBtn')}</Button>
            </div>
        </div>
    </section>;
}
