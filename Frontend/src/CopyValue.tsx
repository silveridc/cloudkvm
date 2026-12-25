import { useCallback, useId, useRef, useState, type ReactNode } from 'react';
import { IconCopy } from '@douyinfe/semi-icons';
import { useI18n } from './i18n';
import { Button, Modal, Toast } from './semi';
import './copy-value.css';

export function CopyValue({ value, label, display }: { value: string; label?: string; display?: ReactNode }) {
    const { t } = useI18n();
    const [busy, setBusy] = useState(false);
    const [fallback, setFallback] = useState<{ value: string; message: string }>();
    const copying = useRef(false);
    const trigger = useRef<HTMLButtonElement>(null);
    const helpId = useId();
    const selectManualValue = useCallback((element: HTMLTextAreaElement | null) => {
        if (element) {
            element.focus({ preventScroll: true });
            element.select();
        }
    }, []);
    const fieldName = label || t('copy.field');
    const copyLabel = t('copy.action', { label: fieldName });

    async function copy() {
        if (copying.current || !value.trim()) return;
        copying.current = true;
        setBusy(true);
        try {
            if (!window.isSecureContext || !navigator.clipboard?.writeText) {
                setFallback({ value, message: t('copy.clipboardUnavailable') });
                return;
            }
            await navigator.clipboard.writeText(value);
            Toast.success(label ? t('copy.copiedNamed', { label }) : t('copy.copied'));
        } catch {
            setFallback({ value, message: t('copy.failed') });
        } finally {
            copying.current = false;
            setBusy(false);
        }
    }

    function closeFallback() {
        setFallback(undefined);
        trigger.current?.focus({ preventScroll: true });
    }

    return <span className="copy-value" onClick={event => event.stopPropagation()} onPointerDown={event => event.stopPropagation()}
        onMouseDown={event => event.stopPropagation()} onMouseUp={event => event.stopPropagation()}
        onDoubleClick={event => event.stopPropagation()}
        onKeyDown={event => { if (event.key === 'Enter' || event.key === ' ') event.stopPropagation(); }}
        onKeyUp={event => { if (event.key === 'Enter' || event.key === ' ') event.stopPropagation(); }}>
        <span className="copy-value-text">{display === undefined ? value : display}</span>
        {/* Keep the native tab stop while the ref guard rejects duplicate activations. */}
        {Boolean(value.trim()) && <button ref={trigger} type="button" className="copy-value-button" aria-label={copyLabel} title={copyLabel} aria-busy={busy} aria-disabled={busy}
            onClick={event => { event.preventDefault(); event.stopPropagation(); void copy(); }}>
            <IconCopy size="small" aria-hidden="true" />
        </button>}
        {fallback && <Modal visible title={t('copy.manualTitle', { label: fieldName })} width="min(520px, calc(100vw - 32px))" motion={false} onCancel={closeFallback}
            footer={<Button onClick={closeFallback}>{t('copy.close')}</Button>}>
            <p id={helpId} className="copy-value-help">{t('copy.manualHint', { message: fallback.message })}</p>
            <textarea className="copy-value-manual" aria-label={t('copy.fullValueAria', { label: fieldName })} aria-describedby={helpId} readOnly value={fallback.value} rows={3}
                ref={selectManualValue} onFocus={event => event.currentTarget.select()} />
        </Modal>}
    </span>;
}
