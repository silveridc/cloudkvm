import { Banner, Button, Modal, Spin, Tag, Tooltip } from './semi';
import { IconInbox, IconRefresh, IconTickCircle, IconClock, IconAlertCircle } from '@douyinfe/semi-icons';
import { useEffect, useRef, type ReactNode } from 'react';
import { useI18n, type MessageKey } from './i18n';
import type { MaybeNumber, OperationStatus, VmState } from './types';
import { finite, formatPercent, getVmStateLabel } from './format';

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
    const { t } = useI18n();
    return <Button icon={<IconRefresh />} loading={loading} onClick={onClick} type="tertiary" theme="light" aria-label={t('common.refreshData')}>{t('common.refresh')}</Button>;
}
export function LoadingPanel() {
    const { t } = useI18n();
    return <div className="loading-panel"><Spin size="large" tip={t('common.loadingData')} /></div>;
}
export function Field({ label, htmlFor, hint, children }: { label: string; htmlFor: string; hint?: string; children: ReactNode }) {
    return <div className="form-field"><label htmlFor={htmlFor}>{label}</label>{children}{hint && <small>{hint}</small>}</div>;
}
export function VmBadge({ state }: { state: VmState }) {
    const { locale } = useI18n();
    const color = state === 'running' ? 'green' : state === 'crashed' ? 'red' : state === 'paused' ? 'orange' : 'grey';
    return <Tag color={color} prefixIcon={state === 'running' ? <IconTickCircle /> : <IconClock />}>{getVmStateLabel(state, locale)}</Tag>;
}
export function OperationBadge({ status }: { status: OperationStatus }) {
    const { t } = useI18n();
    const labelKey = `op.status.${status}` as MessageKey;
    const label = t(labelKey) || status;
    return <Tag color={status === 'succeeded' ? 'green' : status === 'failed' || status === 'aborted' ? 'red' : status === 'cancelled' ? 'grey' : 'blue'} prefixIcon={status === 'succeeded' ? <IconTickCircle /> : status === 'failed' || status === 'aborted' ? <IconAlertCircle /> : <IconClock />}>{label}</Tag>;
}
export function ResourceMeter({ label, ratio, detail, stale = false }: { label: string; ratio: MaybeNumber; detail?: string; stale?: boolean }) {
    const { t } = useI18n();
    const available = finite(ratio) && ratio >= 0 && ratio <= 1;
    const pct = available ? Math.min(100, ratio * 100) : 0;
    const tone = available && ratio >= 0.85 ? 'meter-danger' : available && ratio >= 0.7 ? 'meter-warn' : 'meter-ok';
    return <div className={`resource-meter ${stale ? 'is-stale' : ''}`}>
        <div className="meter-label"><span>{label}</span><strong>{available ? formatPercent(ratio) : t('common.unavailable')}</strong></div>
        <Tooltip content={available ? `${label}：${formatPercent(ratio)}${detail ? ` · ${detail}` : ''}` : t('common.noValidMetric')}>
            <div tabIndex={0} className={`meter-track ${available ? '' : 'meter-unknown'}`} role="meter" aria-label={label} aria-valuemin={0} aria-valuemax={100} aria-valuenow={available ? pct : undefined} aria-valuetext={available ? formatPercent(ratio) : t('common.metricUnavailable')}>
                {available && <span className={tone} style={{ width: `${pct}%` }} />}
            </div>
        </Tooltip>
        {detail && <small>{detail}{stale ? t('common.lastSuccessOffline') : ''}</small>}
    </div>;
}
export function ActionDialog({ title, visible, busy, error, onCancel, onSubmit, submitText, danger = false, children }: {
    title: string; visible: boolean; busy: boolean; error?: string; onCancel: () => void;
    onSubmit: () => void; submitText?: string; danger?: boolean; children: ReactNode;
}) {
    const { t } = useI18n();
    const body = useRef<HTMLDivElement>(null);
    useEffect(() => {
        // A long scrolled form must reveal the validation/server error after a failed save.
        if (visible && error) body.current?.parentElement?.scrollTo({ top: 0, behavior: 'instant' });
    }, [visible, error]);
    return <Modal className="action-dialog" title={title} visible={visible} width={680} style={{ maxWidth: 'calc(100% - 24px)' }} maskClosable={false} closeOnEsc={!busy} closable={!busy}
        onCancel={busy ? undefined : onCancel} footer={<div className="dialog-footer"><Button type="tertiary" autoFocus disabled={busy} onClick={onCancel}>{t('common.cancel')}</Button><Button theme="solid" type={danger ? 'danger' : 'primary'} loading={busy} onClick={onSubmit}>{submitText ?? t('common.submit')}</Button></div>}>
        <div ref={body}><ErrorNotice message={error} />{children}</div>
    </Modal>;
}
