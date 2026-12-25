import { useCallback, useRef, useState } from 'react';
import { IconRefresh } from '@douyinfe/semi-icons';
import { ApiError, errorMessage, type ApiClient } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { requireInteger } from '../format';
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
        if (draft) setError('有未保存的策略草稿。请先保存，或点击“丢弃草稿并重读策略”重新读取。');
        else reset();
    }
    async function save() {
        if (!value || !canEdit || conflict || resource.error || resource.loading || sending.current) return;
        const abort = signal();
        sending.current = true; setBusy(true); setError(''); setSaved(false);
        try {
            const request = {
                expectedUuid: uuid, revision: value.revision, deleteProtection: value.deleteProtection, autoStart: value.autoStart,
                startupOrder: requireInteger(value.startupOrder, '启动顺序', 0, 999),
                startupDelaySeconds: requireInteger(value.startupDelaySeconds, '启动延迟', 0, 300),
                shutdownTimeoutSeconds: requireInteger(value.shutdownTimeoutSeconds, '关机超时', 1, 600),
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
    return <section className="panel maintenance-panel maintenance-form" aria-label="VM 运维策略">
        <div className="panel-heading"><h2>VM 运维策略</h2><div className="table-actions">
            {draft && <Tag color="blue">未保存</Tag>}
            <Button icon={<IconRefresh />} theme="borderless" aria-label="刷新数据" loading={resource.loading} disabled={busy} onClick={refresh}>刷新</Button>
        </div></div>
        <div className="panel-body page-stack">
            <ErrorNotice message={resource.error || error} />
            {resource.loading ? <LoadingPanel /> : value && <>
                <p className="maintenance-note maintenance-identity">绑定 {value.name} · <span className="mono">{value.uuid}</span>。顺序越小越先启动，批量关机按相反顺序；关机超时后不会强制断电。</p>
                <div className="maintenance-toggles">
                    <Checkbox checked={value.deleteProtection} disabled={disabled} onChange={event => change('deleteProtection', Boolean(event.target.checked))}>删除保护</Checkbox>
                    <Checkbox checked={value.autoStart} disabled={disabled} onChange={event => change('autoStart', Boolean(event.target.checked))}>宿主启动时自动启动</Checkbox>
                </div>
                <div className="maintenance-grid maintenance-policy-grid">{([['startupOrder', '启动顺序', 0, 999], ['startupDelaySeconds', '启动延迟（秒）', 0, 300], ['shutdownTimeoutSeconds', '关机超时（秒）', 1, 600]] as const).map(([key, label, min, max]) => <Field key={key} label={label} htmlFor={'policy-' + key}>
                    <InputNumber id={'policy-' + key} value={value[key]} min={min} max={max} precision={0} disabled={disabled} onChange={next => change(key, next)} />
                </Field>)}</div>
                {conflict && <Banner type="warning" fullMode={false} closeIcon={null} description="策略版本冲突，已保留草稿。请丢弃草稿并重新读取，确认后保存。" />}
                {saved && <Banner type="success" fullMode={false} closeIcon={null} description="运维策略已保存。" />}
            </>}
            <div className="maintenance-form-actions">
                {value && canEdit && <Button theme="solid" disabled={disabled} loading={busy} onClick={() => { void save(); }}>保存运维策略</Button>}
                <Button disabled={busy || resource.loading} onClick={reset}>丢弃草稿并重读策略</Button>
            </div>
        </div>
    </section>;
}
