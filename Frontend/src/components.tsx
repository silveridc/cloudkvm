import { Banner, Button, Modal, Spin, Tag, Tooltip } from './semi';
import { IconInbox, IconRefresh, IconTickCircle, IconClock, IconAlertCircle } from '@douyinfe/semi-icons';
import { useEffect, useRef, type ReactNode } from 'react';
import type { MaybeNumber, OperationStatus, VmState } from './types';
import { finite, formatPercent, vmStateLabels } from './format';

export function ErrorNotice({ message }: { message?: string }) {
    return message ? <Banner className="error-notice" type="danger" fullMode={false} closeIcon={null} description={<span style={{ whiteSpace: 'pre-line' }}>{message}</span>} /> : null;
}
export function EmptyPanel({ title, description }: { title: string; description: string }) {
    return <div className="empty-panel"><IconInbox size="large" aria-hidden="true" /><h3>{title}</h3><p>{description}</p></div>;
}
export function SectionHeading({ title, description, children }: { title: string; description?: string; children?: ReactNode }) {
    return <div className="section-heading"><div><h1>{title}</h1>{description && <p>{description}</p>}</div><div className="heading-actions">{children}</div></div>;
}
export function RefreshButton({ loading, onClick }: { loading: boolean; onClick: () => void }) {
    return <Button icon={<IconRefresh />} loading={loading} onClick={onClick} type="tertiary" theme="light" aria-label="刷新数据">刷新</Button>;
}
export function LoadingPanel() { return <div className="loading-panel"><Spin size="large" tip="正在获取数据…" /></div>; }
export function Field({ label, htmlFor, hint, children }: { label: string; htmlFor: string; hint?: string; children: ReactNode }) {
    return <div className="form-field"><label htmlFor={htmlFor}>{label}</label>{children}{hint && <small>{hint}</small>}</div>;
}
export function VmBadge({ state }: { state: VmState }) {
    const color = state === 'running' ? 'green' : state === 'crashed' ? 'red' : state === 'paused' ? 'orange' : 'grey';
    return <Tag color={color} prefixIcon={state === 'running' ? <IconTickCircle /> : <IconClock />}>{vmStateLabels[state] || state}</Tag>;
}
export function OperationBadge({ status }: { status: OperationStatus }) {
    const labels: Record<OperationStatus, string> = { queued: '排队中', running: '执行中', succeeded: '已成功', failed: '已失败', aborted: '已中止', cancelled: '已取消' };
    return <Tag color={status === 'succeeded' ? 'green' : status === 'failed' || status === 'aborted' ? 'red' : status === 'cancelled' ? 'grey' : 'blue'} prefixIcon={status === 'succeeded' ? <IconTickCircle /> : status === 'failed' || status === 'aborted' ? <IconAlertCircle /> : <IconClock />}>{labels[status] || status}</Tag>;
}
export function ResourceMeter({ label, ratio, detail, stale = false }: { label: string; ratio: MaybeNumber; detail?: string; stale?: boolean }) {
    const available = finite(ratio) && ratio >= 0 && ratio <= 1;
    const pct = available ? Math.min(100, ratio * 100) : 0;
    const tone = available && ratio >= 0.85 ? 'meter-danger' : available && ratio >= 0.7 ? 'meter-warn' : 'meter-ok';
    return <div className={`resource-meter ${stale ? 'is-stale' : ''}`}>
        <div className="meter-label"><span>{label}</span><strong>{available ? formatPercent(ratio) : '不可用'}</strong></div>
        <Tooltip content={available ? `${label}：${formatPercent(ratio)}${detail ? ` · ${detail}` : ''}` : '节点未提供有效测量值。'}>
            <div tabIndex={0} className={`meter-track ${available ? '' : 'meter-unknown'}`} role="meter" aria-label={label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={available ? pct : undefined} aria-valuetext={available ? formatPercent(ratio) : '测量值不可用'}>
                {available && <span className={tone} style={{ width: `${pct}%` }} />}
            </div>
        </Tooltip>
        {detail && <small>{detail}{stale ? ' · 最后成功采样（离线）' : ''}</small>}
    </div>;
}
export function ActionDialog({ title, visible, busy, error, onCancel, onSubmit, submitText = '提交', danger = false, children }: {
    title: string; visible: boolean; busy: boolean; error?: string; onCancel: () => void;
    onSubmit: () => void; submitText?: string; danger?: boolean; children: ReactNode;
}) {
    const body = useRef<HTMLDivElement>(null);
    useEffect(() => {
        // A long scrolled form must reveal the validation/server error after a failed save.
        if (visible && error) body.current?.parentElement?.scrollTo({ top: 0, behavior: 'instant' });
    }, [visible, error]);
    return <Modal className="action-dialog" title={title} visible={visible} width={680} style={{ maxWidth: 'calc(100% - 24px)' }} maskClosable={false} closeOnEsc={!busy} closable={!busy}
        onCancel={busy ? undefined : onCancel} footer={<div className="dialog-footer"><Button type="tertiary" autoFocus disabled={busy} onClick={onCancel}>取消</Button><Button theme="solid" type={danger ? 'danger' : 'primary'} loading={busy} onClick={onSubmit}>{submitText}</Button></div>}>
        <div ref={body}><ErrorNotice message={error} />{children}</div>
    </Modal>;
}
