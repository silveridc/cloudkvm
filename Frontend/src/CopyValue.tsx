import { useCallback, useId, useRef, useState, type ReactNode } from 'react';
import { IconCopy } from '@douyinfe/semi-icons';
import { Button, Modal, Toast } from './semi';
import './copy-value.css';

export function CopyValue({ value, label, display }: { value: string; label?: string; display?: ReactNode }) {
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
    const copyLabel = `复制${label || '字段'}`;

    async function copy() {
        if (copying.current || !value.trim()) return;
        copying.current = true;
        setBusy(true);
        try {
            if (!window.isSecureContext || !navigator.clipboard?.writeText) {
                setFallback({ value, message: '当前浏览器未开放剪贴板。请使用 HTTPS 访问，或在下方选中文本手动复制。' });
                return;
            }
            await navigator.clipboard.writeText(value);
            Toast.success(label ? `${label}已复制` : '已复制');
        } catch {
            setFallback({ value, message: '复制失败。请允许此站点访问剪贴板后重试，或在下方选中文本手动复制。' });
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
        {fallback && <Modal visible title={`手动复制${label || '字段'}`} width="min(520px, calc(100vw - 32px))" motion={false} onCancel={closeFallback}
            footer={<Button onClick={closeFallback}>关闭</Button>}>
            <p id={helpId} className="copy-value-help">{fallback.message}使用 Ctrl+C（macOS 为 ⌘C）或系统复制菜单。</p>
            <textarea className="copy-value-manual" aria-label={`${label || '字段'}完整值`} aria-describedby={helpId} readOnly value={fallback.value} rows={3}
                ref={selectManualValue} onFocus={event => event.currentTarget.select()} />
        </Modal>}
    </span>;
}
