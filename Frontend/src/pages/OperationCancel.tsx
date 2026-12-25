import { useCallback, useRef, useState } from 'react';
import { ApiError, canAccessNode, errorMessage, hasPermission, type ApiClient } from '../api';
import { ActionDialog, ErrorNotice } from '../components';
import { useResource } from '../hooks';
import { useI18n } from '../i18n';
import { cancelOperation } from '../maintenance-api';
import { useMaintenanceAbort } from '../maintenance-hooks';
import { Button } from '../semi';
import type { Operation } from '../types';

const permissions: Record<string, string> = {
    'vm.create': 'vm.create', 'vm.power': 'vm.power', 'vm.power.batch': 'vm.power', 'vm.delete': 'vm.delete', 'vm.adopt': 'vm.adopt',
    'network.bridge.create': 'network.bridge.create', 'network.bridge.delete': 'network.bridge.delete',
    'network.nat.create': 'network.nat.create', 'network.nat.delete': 'network.nat.delete',
};

export default function OperationCancel({ api, node, operation, onChanged }: { api: ApiClient; node: string; operation: Operation; onChanged: (operation?: Operation) => void }) {
    const { t } = useI18n();
    const load = useCallback((signal: AbortSignal) => api.me(signal), [api]);
    const identity = useResource(load);
    const actor = identity.data?.actor;
    const permission = permissions[operation.type];
    const allowed = operation.node.toLowerCase() === node.toLowerCase() && !operation.provisioningIntentId && !identity.error && !identity.loading && actor && permission && canAccessNode(actor, node) && hasPermission(actor, 'operation.read')
        && hasPermission(actor, permission) && (actor.id === operation.actor?.id || actor.role === 'administrator');
    const [open, setOpen] = useState(false);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const [conflict, setConflict] = useState(false);
    const sending = useRef(false);
    const signal = useMaintenanceAbort();
    async function cancel() {
        if (!allowed || operation.status !== 'queued' || sending.current || conflict) return;
        const abort = signal();
        sending.current = true; setBusy(true); setError('');
        try {
            const result = await cancelOperation(api, node, operation.id, abort);
            if (!abort.aborted) { setOpen(false); onChanged(result); }
        } catch (reason) {
            if (!abort.aborted) { setError(errorMessage(reason)); if (reason instanceof ApiError && reason.httpStatus === 409) { setConflict(true); setOpen(false); onChanged(); } }
        } finally { sending.current = false; if (!abort.aborted) setBusy(false); }
    }
    const showDialog = open && allowed && operation.status === 'queued';
    return <div className="page-stack">{!showDialog && <ErrorNotice message={error} />}
        {allowed && operation.status === 'queued' && <Button disabled={busy || conflict} onClick={() => setOpen(true)}>{t('opCancel.button')}</Button>}
        {allowed && operation.status === 'running' && <p className="muted">{t('opCancel.runningHint')}</p>}
        {showDialog && <ActionDialog visible title={t('opCancel.dialogTitle')} busy={busy} error={error} onCancel={() => setOpen(false)} onSubmit={() => { void cancel(); }} submitText={t('opCancel.dialogTitle')}><p>{t('opCancel.onlyQueued', { id: operation.id })}</p><p>{t('opCancel.detail', { node: operation.node, target: operation.target || t('opCancel.notProvided') })}</p></ActionDialog>}
    </div>;
}
