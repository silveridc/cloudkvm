import { useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import { ActionDialog } from '../components';
import { useIntentKey } from '../hooks';
import { batchPower } from '../maintenance-api';
import { useMaintenanceAbort } from '../maintenance-hooks';
import { Banner, Select } from '../semi';
import type { AcceptedOperation, Vm } from '../types';
import './maintenance.css';

export default function BatchPower({ api, node, nodeId, targets, canManage, validationError, onClose, onAccepted }: { api: ApiClient; node: string; nodeId: string; targets: Vm[]; canManage: boolean; validationError?: string; onClose: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const [action, setAction] = useState<'start' | 'shutdown'>('start');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();
    const signal = useMaintenanceAbort();
    async function submit() {
        if (sending.current) return;
        if (!canManage || validationError) { setError(validationError || '当前无权提交批量电源操作。'); return; }
        if (!targets.length || targets.length > 50 || !nodeId || targets.some(vm => vm.nodeId !== nodeId)
            || new Set(targets.map(vm => vm.uuid)).size !== targets.length || new Set(targets.map(vm => vm.name)).size !== targets.length) {
            setError('请选择同一节点下 1–50 台身份明确且不重复的虚拟机。'); return;
        }
        const abort = signal();
        sending.current = true; setBusy(true); setError('');
        try {
            const current = await api.vms(node, abort);
            if (abort.aborted) return;
            if (!targets.every(target => current.some(vm => vm.nodeId === nodeId && vm.uuid === target.uuid && vm.name === target.name))) {
                throw new Error('所选虚拟机已不存在或 UUID / 节点身份已变化，未提交操作。请关闭确认框，刷新列表后重新选择。');
            }
            // Preserve the explicit selection; the host applies the current policy order.
            const identities = targets.map(({ name, uuid }) => ({ name, uuid }));
            const reply = await batchPower(api, node, action, identities, intent.key({ node, action, targets: identities }), abort);
            if (!abort.aborted) { intent.reset(); onAccepted(reply); }
        } catch (reason) { if (!abort.aborted) setError(errorMessage(reason)); }
        finally { sending.current = false; if (!abort.aborted) setBusy(false); }
    }
    return <ActionDialog visible title="确认批量电源操作" busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="提交所选虚拟机">
        <div className="maintenance-panel page-stack"><p>节点 {node} · 明确选择 {targets.length} 台</p>
            {validationError && <Banner type="warning" fullMode={false} closeIcon={null} description={validationError} />}
            <div className="form-field"><label id="batch-power-action-label" htmlFor="batch-power-action">批量电源动作</label><Select id="batch-power-action" aria-labelledby="batch-power-action-label" value={action} disabled={busy} onSelect={value => setAction(value as 'start' | 'shutdown')} optionList={[{ value: 'start', label: '按策略顺序启动' }, { value: 'shutdown', label: '按策略逆序正常关机' }]} /></div>
            <Banner type="info" fullMode={false} closeIcon={null} description="仅处理下列名单。由宿主按当前策略排序并应用延迟与超时；不启动未选中的虚拟机，关机超时不会强制断电。202 仅表示已受理，请查看操作终态及逐台结果。" />
            <ul className="maintenance-list" aria-label="批量电源确认名单">{targets.map(vm => <li key={vm.uuid}><strong>{vm.metadata?.displayName || vm.name}</strong><p>{vm.name} · {vm.uuid}</p></li>)}</ul>
        </div>
    </ActionDialog>;
}
