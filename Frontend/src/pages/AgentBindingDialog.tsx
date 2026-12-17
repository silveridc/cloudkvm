import { useCallback, useRef, useState } from 'react';
import { ADMIN_API_PREFIX, apiPath, errorMessage } from '../api';
import type { ApiClient } from '../api';
import type { ManagedNode } from '../resource-types';
import { useResource } from '../hooks';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { Banner, Input } from '../semi';
interface Capabilities { nodeId: string; agentId: string; boundAgentId: string | null; identityMatches: boolean; protocolVersion: number; provisioningReceipts: boolean; expectedUuidDelete: boolean; imageTransfer: boolean }
export default function AgentBindingDialog({ api, node, canBind, onClose }: { api: ApiClient; node: ManagedNode; canBind: boolean; onClose: () => void }) {
    const load = useCallback(async (signal: AbortSignal) => (await api.request<Capabilities>(apiPath(node.name, '/capabilities'), 'GET', undefined, signal)).data, [api, node.name]);
    const capabilities = useResource(load);
    const [confirmation, setConfirmation] = useState(''); const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    const current = capabilities.data;
    async function bind() {
        if (sending.current || !canBind || !current || current.nodeId !== node.id || current.agentId !== confirmation) { setError('请准确输入已发现的代理 ID 并确认当前节点身份。'); return; }
        sending.current = true; setBusy(true); setError('');
        try { await api.request(`${ADMIN_API_PREFIX}/resources/nodes/${encodeURIComponent(node.id)}/agentbinding`, 'PUT', { agentId: current.agentId, revision: node.revision }); onClose(); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={`代理身份 · ${node.name}`} busy={busy} error={error} onCancel={onClose} onSubmit={() => { if (!canBind || current?.identityMatches) onClose(); else void bind(); }} submitText={!canBind || current?.identityMatches ? '关闭' : '确认绑定代理身份'}>
        <ErrorNotice message={capabilities.error} /><RefreshButton loading={capabilities.loading} onClick={capabilities.refresh} />{capabilities.loading && !current && <LoadingPanel />}{current && <div className="page-stack"><dl className="operation-details"><dt>节点目录 ID</dt><dd className="mono">{current.nodeId}</dd><dt>发现代理 ID</dt><dd className="mono">{current.agentId}</dd><dt>当前绑定 ID</dt><dd className="mono">{current.boundAgentId || '尚未绑定'}</dd><dt>身份一致</dt><dd>{current.identityMatches ? '是' : '否'}</dd><dt>协议能力</dt><dd>v{current.protocolVersion} · 创建回执 {String(current.provisioningReceipts)} · UUID 删除 {String(current.expectedUuidDelete)} · 镜像登记 {String(current.imageTransfer)}</dd></dl><Banner type="warning" fullMode={false} closeIcon={null} description="更换地址不自动信任新的代理身份。重新绑定可能隔离在途资源；请先核实节点部署和证据，不凭名称相同确认。" />{canBind && !current.identityMatches && <Field label="输入发现的代理 ID 以确认" htmlFor="agent-confirm"><Input id="agent-confirm" value={confirmation} onChange={setConfirmation} disabled={busy} autoComplete="off" /></Field>}</div>}
    </ActionDialog>;
}
