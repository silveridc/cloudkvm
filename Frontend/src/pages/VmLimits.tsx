import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError, errorMessage, type ApiClient } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { requireInteger } from '../format';
import { useI18n } from '../i18n';
import { getVmLimits, putVmLimits } from '../maintenance-api';
import { useMaintenanceAbort, useMaintenanceResource } from '../maintenance-hooks';
import type { VmLimits as Limits, VmLimitsResult, VmLimitsWrite } from '../maintenance-types';
import { Banner, Button, Checkbox, InputNumber, Select } from '../semi';
import type { Vm } from '../types';
import './maintenance.css';

const fields = [
    ['inboundMbps', 'vmLim.inboundMbps', 1_000_000], ['outboundMbps', 'vmLim.outboundMbps', 1_000_000],
    ['totalBytesPerSecond', 'vmLim.totalBytesPerSecond', 1_125_899_906_842_624], ['readBytesPerSecond', 'vmLim.readBytesPerSecond', 1_125_899_906_842_624], ['writeBytesPerSecond', 'vmLim.writeBytesPerSecond', 1_125_899_906_842_624],
    ['totalIops', 'vmLim.totalIops', 1_000_000_000], ['readIops', 'vmLim.readIops', 1_000_000_000], ['writeIops', 'vmLim.writeIops', 1_000_000_000],
] as const;
type LimitKey = typeof fields[number][0];
type Props = { api: ApiClient; node: string; vm: Vm; canEdit: boolean; configOnly: boolean };
type SaveResult = VmLimitsResult & { requestedLive: boolean };

export default function VmLimits(props: Props) {
    return <LimitsForm key={JSON.stringify([props.node, props.vm.nodeId, props.vm.name, props.vm.uuid])} {...props} />;
}

function LimitsForm({ api, node, vm, canEdit, configOnly }: Props) {
    const { t } = useI18n();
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
            for (const [key, labelKey, max] of fields) {
                const next = draft[key];
                if (next === undefined || next === '') continue;
                request[key] = requireInteger(next, t(labelKey), 0, max);
                if (key === 'inboundMbps' || key === 'outboundMbps') {
                    if (!currentMac) throw new Error(t('vmLim.pickNic'));
                    request.interfaceMac = currentMac;
                } else {
                    if (!currentDisk) throw new Error(t('vmLim.pickDisk'));
                    request.diskTarget = currentDisk;
                }
            }
            if (!request.interfaceMac && !request.diskTarget) throw new Error(t('vmLim.atLeastOne'));
            if (request.interfaceMac && !value.interfaces.some(item => item.interfaceMac === request.interfaceMac)
                || request.diskTarget && !value.disks.some(item => item.diskTarget === request.diskTarget)) throw new Error(t('vmLim.deviceChanged'));
            const reply = await putVmLimits(api, node, vm, request, abort);
            if (abort.aborted) return;
            if (reply.limits.agentId !== value.agentId) { setConflict(true); throw new Error(t('vmLim.agentChanged')); }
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
        return <div className="maintenance-grid">{selected.map(([key, labelKey, max]) => <Field key={key} label={t(labelKey)} htmlFor={'limits-' + key}>
            <InputNumber id={'limits-' + key} value={draft[key] ?? ''} placeholder={t('vmLim.keepPlaceholder')} min={0} max={max} precision={0} disabled={disabled} onChange={next => change(key, next)} />
        </Field>)}</div>;
    }
    return <section className="panel maintenance-panel maintenance-form" aria-label={t('vmLim.title')}>
        <div className="panel-heading"><h2>{t('vmLim.title')}</h2></div>
        <div className="panel-body page-stack">
            <ErrorNotice message={resource.error || error} />
            {resource.loading ? <LoadingPanel /> : value && <>
                <p className="maintenance-note maintenance-identity">{t('vmLim.intro', { uuid: value.uuid })}</p>
                {(configOnly || value.configOnly) && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmLim.configOnlyBanner')} />}
                {!value.interfaces.length && !value.disks.length && <p>{t('vmLim.noDevices')}</p>}
                {result && <Banner className="maintenance-limit-result" type={result.persistentApplied && (!result.requestedLive || result.liveApplied) ? 'success' : 'warning'} fullMode={false} closeIcon={null} description={<div>
                    <strong>{t('vmLim.resultHeader', { persistent: result.persistentApplied ? t('vmDetail.applied') : t('vmDetail.notApplied'), live: result.liveApplied ? t('vmDetail.applied') : t('vmDetail.liveNotApplied') })}</strong>
                    <p>{result.liveMessage || (result.requestedLive ? (result.liveApplied ? t('vmLim.liveOk') : t('vmLim.liveIncomplete')) : t('vmLim.liveSkipped'))}{t('vmLim.resultSuffix')}</p>
                </div>} />}
                {writable && <p className="maintenance-note">{t('vmLim.hint')}</p>}
                <div className="maintenance-limit-groups">
                    {value.interfaces.length > 0 && <fieldset className="maintenance-device-group"><legend>{t('vmLim.netLegend')}</legend>
                        <div className="maintenance-device-values">{value.interfaces.map(item => <div key={item.interfaceMac}><strong className="mono">{t('vmLim.nicLabel', { mac: item.interfaceMac })}</strong><span>{t('vmLim.nicValues', { inMbps: item.inboundMbps, outMbps: item.outboundMbps })}</span></div>)}</div>
                        {writable && <>
                            <Field label={t('vmLim.targetMac')} htmlFor="limits-mac" hint={hasNetworkDraft ? t('vmLim.targetMacHint') : undefined}>
                                <Select id="limits-mac" value={currentMac} disabled={disabled || hasNetworkDraft} optionList={value.interfaces.map(item => ({ value: item.interfaceMac, label: item.interfaceMac }))} onSelect={next => setMac(String(next))} />
                            </Field>
                            {renderFields(fields.slice(0, 2))}
                        </>}
                    </fieldset>}
                    {value.disks.length > 0 && <fieldset className="maintenance-device-group"><legend>{t('vmLim.diskLegend')}</legend>
                        <div className="maintenance-device-values">{value.disks.map(item => <div key={item.diskTarget}><strong className="mono">{t('vmLim.diskLabel', { target: item.diskTarget })}</strong><span>{t('vmLim.diskBpsValues', { total: item.totalBytesPerSecond, read: item.readBytesPerSecond, write: item.writeBytesPerSecond })}</span><span>{t('vmLim.diskIopsValues', { total: item.totalIops, read: item.readIops, write: item.writeIops })}</span></div>)}</div>
                        {writable && <>
                            <Field label={t('vmLim.targetDisk')} htmlFor="limits-disk" hint={hasDiskDraft ? t('vmLim.targetDiskHint') : undefined}>
                                <Select id="limits-disk" value={currentDisk} disabled={disabled || hasDiskDraft} optionList={value.disks.map(item => ({ value: item.diskTarget, label: item.diskTarget }))} onSelect={next => setDisk(String(next))} />
                            </Field>
                            {renderFields(fields.slice(2))}
                        </>}
                    </fieldset>}
                </div>
                {writable && <div className="maintenance-live-option"><Checkbox checked={applyLive} disabled={disabled || vm.state !== 'running'} onChange={event => setLive(Boolean(event.target.checked))}>{t('vmLim.applyLiveCheck')}</Checkbox><span className="maintenance-note">{vm.state === 'running' ? t('vmLim.applyLiveOn') : t('vmLim.applyLiveOff')}</span></div>}
                {conflict && <Banner type="warning" fullMode={false} closeIcon={null} description={t('vmLim.conflict')} />}
            </>}
            <div className="maintenance-form-actions">
                {writable && <Button theme="solid" disabled={disabled} loading={busy} onClick={() => { void save(); }}>{t('vmLim.saveBtn')}</Button>}
                <Button disabled={busy || resource.loading} onClick={reset}>{t('vmLim.discardBtn')}</Button>
            </div>
        </div>
    </section>;
}
