import { useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import { ActionDialog } from '../components';
import { useIntentKey } from '../hooks';
import { useI18n } from '../i18n';
import { batchPower } from '../maintenance-api';
import { useMaintenanceAbort } from '../maintenance-hooks';
import { Banner, Select } from '../semi';
import type { AcceptedOperation, Vm } from '../types';
import './maintenance.css';

export default function BatchPower({ api, node, nodeId, targets, canManage, validationError, onClose, onAccepted }: { api: ApiClient; node: string; nodeId: string; targets: Vm[]; canManage: boolean; validationError?: string; onClose: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
    const [action, setAction] = useState<'start' | 'shutdown'>('start');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();
    const signal = useMaintenanceAbort();
    async function submit() {
        if (sending.current) return;
        if (!canManage || validationError) { setError(validationError || t('batch.noPermission')); return; }
        if (!targets.length || targets.length > 50 || !nodeId || targets.some(vm => vm.nodeId !== nodeId)
            || new Set(targets.map(vm => vm.uuid)).size !== targets.length || new Set(targets.map(vm => vm.name)).size !== targets.length) {
            setError(t('batch.invalidSelection')); return;
        }
        const abort = signal();
        sending.current = true; setBusy(true); setError('');
        try {
            const current = await api.vms(node, abort);
            if (abort.aborted) return;
            if (!targets.every(target => current.some(vm => vm.nodeId === nodeId && vm.uuid === target.uuid && vm.name === target.name))) {
                throw new Error(t('batch.identityChanged'));
            }
            // Preserve the explicit selection; the host applies the current policy order.
            const identities = targets.map(({ name, uuid }) => ({ name, uuid }));
            const reply = await batchPower(api, node, action, identities, intent.key({ node, action, targets: identities }), abort);
            if (!abort.aborted) { intent.reset(); onAccepted(reply); }
        } catch (reason) { if (!abort.aborted) setError(errorMessage(reason)); }
        finally { sending.current = false; if (!abort.aborted) setBusy(false); }
    }
    return <ActionDialog visible title={t('batch.dialogTitle')} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('batch.dialogSubmit')}>
        <div className="maintenance-panel page-stack"><p>{t('batch.dialogSummary', { node, count: targets.length })}</p>
            {validationError && <Banner type="warning" fullMode={false} closeIcon={null} description={validationError} />}
            <div className="form-field"><label id="batch-power-action-label" htmlFor="batch-power-action">{t('batch.actionLabel')}</label><Select id="batch-power-action" aria-labelledby="batch-power-action-label" value={action} disabled={busy} onSelect={value => setAction(value as 'start' | 'shutdown')} optionList={[{ value: 'start', label: t('batch.actionStart') }, { value: 'shutdown', label: t('batch.actionShutdown') }]} /></div>
            <Banner type="info" fullMode={false} closeIcon={null} description={t('batch.dialogHint')} />
            <ul className="maintenance-list" aria-label={t('batch.listAria')}>{targets.map(vm => <li key={vm.uuid}><strong>{vm.metadata?.displayName || vm.name}</strong><p>{vm.name} · {vm.uuid}</p></li>)}</ul>
        </div>
    </ActionDialog>;
}
