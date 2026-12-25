import { useCallback, useRef, useState } from 'react';
import { ADMIN_API_PREFIX, apiPath, errorMessage } from '../api';
import type { ApiClient } from '../api';
import { useI18n } from '../i18n';
import type { ManagedNode } from '../resource-types';
import { useResource } from '../hooks';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { Banner, Input } from '../semi';
interface Capabilities { nodeId: string; agentId: string; boundAgentId: string | null; identityMatches: boolean; protocolVersion: number; provisioningReceipts: boolean; expectedUuidDelete: boolean; imageTransfer: boolean }
export default function AgentBindingDialog({ api, node, canBind, onClose }: { api: ApiClient; node: ManagedNode; canBind: boolean; onClose: () => void }) {
    const { t } = useI18n();
    const load = useCallback(async (signal: AbortSignal) => (await api.request<Capabilities>(apiPath(node.name, '/capabilities'), 'GET', undefined, signal)).data, [api, node.name]);
    const capabilities = useResource(load);
    const [confirmation, setConfirmation] = useState(''); const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    const current = capabilities.data;
    async function bind() {
        if (sending.current || !canBind || !current || current.nodeId !== node.id || current.agentId !== confirmation) { setError(t('agent.mismatchError')); return; }
        sending.current = true; setBusy(true); setError('');
        try { await api.request(`${ADMIN_API_PREFIX}/resources/nodes/${encodeURIComponent(node.id)}/agentbinding`, 'PUT', { agentId: current.agentId, revision: node.revision }); onClose(); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={t('agent.title', { node: node.name })} busy={busy} error={error} onCancel={onClose} onSubmit={() => { if (!canBind || current?.identityMatches) onClose(); else void bind(); }} submitText={!canBind || current?.identityMatches ? t('agent.close') : t('agent.confirmBind')}>
        <ErrorNotice message={capabilities.error} /><RefreshButton loading={capabilities.loading} onClick={capabilities.refresh} />{capabilities.loading && !current && <LoadingPanel />}{current && <div className="page-stack"><dl className="operation-details"><dt>{t('agent.nodeId')}</dt><dd className="mono">{current.nodeId}</dd><dt>{t('agent.discoveredId')}</dt><dd className="mono">{current.agentId}</dd><dt>{t('agent.boundId')}</dt><dd className="mono">{current.boundAgentId || t('agent.unbound')}</dd><dt>{t('agent.match')}</dt><dd>{t(current.identityMatches ? 'audit.yes' : 'audit.no')}</dd><dt>{t('agent.capabilities')}</dt><dd>{t('agent.capabilitiesValue', { version: current.protocolVersion, receipts: String(current.provisioningReceipts), uuidDelete: String(current.expectedUuidDelete), transfer: String(current.imageTransfer) })}</dd></dl><Banner type="warning" fullMode={false} closeIcon={null} description={t('agent.warning')} />{canBind && !current.identityMatches && <Field label={t('agent.confirmLabel')} htmlFor="agent-confirm"><Input id="agent-confirm" value={confirmation} onChange={setConfirmation} disabled={busy} autoComplete="off" /></Field>}</div>}
    </ActionDialog>;
}
