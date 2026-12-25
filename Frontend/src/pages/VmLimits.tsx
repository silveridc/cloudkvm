import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError, errorMessage, type ApiClient } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { requireInteger } from '../format';
import { getVmLimits, putVmLimits } from '../maintenance-api';
import { useMaintenanceAbort, useMaintenanceResource } from '../maintenance-hooks';
import type { VmLimits as Limits, VmLimitsResult, VmLimitsWrite } from '../maintenance-types';
import { Banner, Button, Checkbox, InputNumber, Select } from '../semi';
import type { Vm } from '../types';
import './maintenance.css';

const fields = [
    ['inboundMbps', '入站带宽（Mbps）', 1_000_000], ['outboundMbps', '出站带宽（Mbps）', 1_000_000],
    ['totalBytesPerSecond', '磁盘总吞吐（字节/秒）', 1_125_899_906_842_624], ['readBytesPerSecond', '读取吞吐（字节/秒）', 1_125_899_906_842_624], ['writeBytesPerSecond', '写入吞吐（字节/秒）', 1_125_899_906_842_624],
    ['totalIops', '磁盘总 IOPS', 1_000_000_000], ['readIops', '读取 IOPS', 1_000_000_000], ['writeIops', '写入 IOPS', 1_000_000_000],
] as const;
type LimitKey = typeof fields[number][0];
type Props = { api: ApiClient; node: string; vm: Vm; canEdit: boolean; configOnly: boolean };
type SaveResult = VmLimitsResult & { requestedLive: boolean };

export default function VmLimits(props: Props) {
    return <LimitsForm key={JSON.stringify([props.node, props.vm.nodeId, props.vm.name, props.vm.uuid])} {...props} />;
}

function LimitsForm({ api, node, vm, canEdit, configOnly }: Props) {
    const { name, uuid, nodeId } = vm;
    const load = useCallback((signal: AbortSignal) => getVmLimits(api, node, { name, uuid, nodeId } as Vm, signal), [api, node, name, uuid, nodeId]);
    const resource = useMaintenanceResource(load);
    const [base, setBase] = useState<Limits>();
    const [draft, setDraft] = useState<Partial<Record<LimitKey, number | string>>>({});
    const [mac, setMac] = useState('');
    const [disk, setDisk] = useState('');
    const [live, setLive] = useState(false);
    const [result, setResult] = useState<SaveResult>();
    const [conflict, setConflict] = useState(false);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const sending = useRef(false);
    const signal = useMaintenanceAbort();
    const value = base || resource.data;
    const writable = canEdit && !configOnly && value?.configOnly === false;
    const disabled = !writable || busy || conflict || Boolean(resource.error) || resource.loading;
    const currentMac = mac || value?.interfaces[0]?.interfaceMac || '';
    const currentDisk = disk || value?.disks[0]?.diskTarget || '';
    const hasNetworkDraft = fields.slice(0, 2).some(([key]) => draft[key] !== undefined);
    const hasDiskDraft = fields.slice(2).some(([key]) => draft[key] !== undefined);
    const applyLive = live && vm.state === 'running';
    useEffect(() => setLive(false), [vm.state]);
    function change(key: LimitKey, next: string | number) {
        if (value && !base) setBase(value);
        setDraft(previous => {
            const updated = { ...previous };
            if (next === '') delete updated[key];
            else updated[key] = next;
            return updated;
        });
        setResult(undefined); setError('');
    }
    async function save() {
        if (!value || disabled || sending.current) return;
        const abort = signal();
        sending.current = true; setBusy(true); setError(''); setResult(undefined);
        try {
            const request: VmLimitsWrite = { expectedUuid: uuid, revision: value.revision, applyLive };
            for (const [key, label, max] of fields) {
                const next = draft[key];
                if (next === undefined || next === '') continue;
                request[key] = requireInteger(next, label, 0, max);
                if (key === 'inboundMbps' || key === 'outboundMbps') {
                    if (!currentMac) throw new Error('请选择目标网卡。');
                    request.interfaceMac = currentMac;
                } else {
                    if (!currentDisk) throw new Error('请选择目标磁盘。');
                    request.diskTarget = currentDisk;
                }
            }
            if (!request.interfaceMac && !request.diskTarget) throw new Error('请填写至少一个限速值。留空表示保持，0 表示解除对应限速。');
            if (request.interfaceMac && !value.interfaces.some(item => item.interfaceMac === request.interfaceMac)
                || request.diskTarget && !value.disks.some(item => item.diskTarget === request.diskTarget)) throw new Error('设备身份已变化，请重新读取。');
            const reply = await putVmLimits(api, node, vm, request, abort);
            if (abort.aborted) return;
            if (reply.limits.agentId !== value.agentId) { setConflict(true); throw new Error('代理身份已变化，请重新读取。'); }
            setResult({ ...reply, requestedLive: request.applyLive }); setBase(reply.limits); setDraft({});
        } catch (reason) {
            if (!abort.aborted) {
                setError(errorMessage(reason));
                if (reason instanceof ApiError && reason.httpStatus === 409) setConflict(true);
            }
        } finally { sending.current = false; if (!abort.aborted) setBusy(false); }
    }
    function reset() {
        setBase(undefined); setDraft({}); setMac(''); setDisk(''); setLive(false); setResult(undefined); setError(''); setConflict(false);
        resource.refresh();
    }
    function renderFields(selected: typeof fields[number][]) {
        return <div className="maintenance-grid">{selected.map(([key, label, max]) => <Field key={key} label={label} htmlFor={'limits-' + key}>
            <InputNumber id={'limits-' + key} value={draft[key] ?? ''} placeholder="保持当前值" min={0} max={max} precision={0} disabled={disabled} onChange={next => change(key, next)} />
        </Field>)}</div>;
    }
    return <section className="panel maintenance-panel maintenance-form" aria-label="VM 资源限速">
        <div className="panel-heading"><h2>VM 资源限速</h2></div>
        <div className="panel-body page-stack">
            <ErrorNotice message={resource.error || error} />
            {resource.loading ? <LoadingPanel /> : value && <>
                <p className="maintenance-note maintenance-identity">持久设备配置 · <span className="mono">{value.uuid}</span>。网络为十进制 Mbps，磁盘吞吐为字节/秒；当前值 0 为不限速。</p>
                {(configOnly || value.configOnly) && <Banner type="info" fullMode={false} closeIcon={null} description="仅配置接管虚拟机不开放限速写入。" />}
                {!value.interfaces.length && !value.disks.length && <p>没有返回可管理的网卡或磁盘。</p>}
                {result && <Banner className="maintenance-limit-result" type={result.persistentApplied && (!result.requestedLive || result.liveApplied) ? 'success' : 'warning'} fullMode={false} closeIcon={null} description={<div>
                    <strong>持久限速：{result.persistentApplied ? '已生效' : '未生效'} · 运行限速：{result.liveApplied ? '已生效' : '未应用'}</strong>
                    <p>{result.liveMessage || (result.requestedLive ? (result.liveApplied ? '运行限速已应用。' : '运行应用未完成；请核对运行状态。') : '本次未请求应用运行限速。')} 持久与运行结果独立；运行应用失败不会回滚已保存的持久限速。</p>
                </div>} />}
                {writable && <p className="maintenance-note">只提交填写的字段。留空保持当前值；填写 0 解除对应限速。总量与读写分项互斥时，请同时将不用的值设为 0。</p>}
                <div className="maintenance-limit-groups">
                    {value.interfaces.length > 0 && <fieldset className="maintenance-device-group"><legend>网络带宽</legend>
                        <div className="maintenance-device-values">{value.interfaces.map(item => <div key={item.interfaceMac}><strong className="mono">网卡 {item.interfaceMac}</strong><span>入站 {item.inboundMbps} Mbps / 出站 {item.outboundMbps} Mbps</span></div>)}</div>
                        {writable && <>
                            <Field label="目标网卡 MAC" htmlFor="limits-mac" hint={hasNetworkDraft ? '已绑定填写的网络字段；清空网络字段后可切换。' : undefined}>
                                <Select id="limits-mac" value={currentMac} disabled={disabled || hasNetworkDraft} optionList={value.interfaces.map(item => ({ value: item.interfaceMac, label: item.interfaceMac }))} onSelect={next => setMac(String(next))} />
                            </Field>
                            {renderFields(fields.slice(0, 2))}
                        </>}
                    </fieldset>}
                    {value.disks.length > 0 && <fieldset className="maintenance-device-group"><legend>磁盘 I/O</legend>
                        <div className="maintenance-device-values">{value.disks.map(item => <div key={item.diskTarget}><strong className="mono">磁盘 {item.diskTarget}</strong><span>吞吐 总 / 读 / 写：{item.totalBytesPerSecond} / {item.readBytesPerSecond} / {item.writeBytesPerSecond} 字节/秒</span><span>IOPS 总 / 读 / 写：{item.totalIops} / {item.readIops} / {item.writeIops}</span></div>)}</div>
                        {writable && <>
                            <Field label="目标磁盘" htmlFor="limits-disk" hint={hasDiskDraft ? '已绑定填写的磁盘字段；清空磁盘字段后可切换。' : undefined}>
                                <Select id="limits-disk" value={currentDisk} disabled={disabled || hasDiskDraft} optionList={value.disks.map(item => ({ value: item.diskTarget, label: item.diskTarget }))} onSelect={next => setDisk(String(next))} />
                            </Field>
                            {renderFields(fields.slice(2))}
                        </>}
                    </fieldset>}
                </div>
                {writable && <div className="maintenance-live-option"><Checkbox checked={applyLive} disabled={disabled || vm.state !== 'running'} onChange={event => setLive(Boolean(event.target.checked))}>同时尝试应用运行限速</Checkbox><span className="maintenance-note">{vm.state === 'running' ? '仅尝试应用到运行中的设备，结果单独报告。' : '虚拟机未运行，仅更新持久配置。'}</span></div>}
                {conflict && <Banner type="warning" fullMode={false} closeIcon={null} description="限速版本冲突，已保留草稿。请丢弃并读取最新配置后重新确认。" />}
            </>}
            <div className="maintenance-form-actions">
                {writable && <Button theme="solid" disabled={disabled} loading={busy} onClick={() => { void save(); }}>保存资源限速</Button>}
                <Button disabled={busy || resource.loading} onClick={reset}>丢弃草稿并重读限速</Button>
            </div>
        </div>
    </section>;
}
