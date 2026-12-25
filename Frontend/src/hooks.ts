import { useCallback, useEffect, useRef, useState } from 'react';
import { errorMessage } from './api';

export function useResource<T>(load: (signal: AbortSignal) => Promise<T>, interval = 0, enabled = true) {
    const [snapshot, setSnapshot] = useState<{ source: typeof load; data?: T; error: string; loading: boolean; updatedAt?: Date }>();
    const [revision, setRevision] = useState(0);
    const refresh = useCallback(() => setRevision(value => value + 1), []);
    useEffect(() => {
        if (!enabled) {
            setSnapshot(undefined);
            return;
        }
        const controller = new AbortController();
        let timer: ReturnType<typeof setTimeout> | undefined;
        const schedule = () => {
            if (interval <= 0 || controller.signal.aborted) return;
            if (timer) clearTimeout(timer);
            if (document.visibilityState !== 'hidden') timer = setTimeout(refresh, interval);
        };
        const onVisibilityChange = () => {
            if (controller.signal.aborted || interval <= 0) return;
            if (document.visibilityState === 'hidden') {
                if (timer) { clearTimeout(timer); timer = undefined; }
            } else {
                refresh();
            }
        };
        document.addEventListener('visibilitychange', onVisibilityChange);
        // A refresh can retain this resource, but a different loader must never expose the old identity.
        setSnapshot(previous => ({ ...(previous?.source === load ? previous : {}), source: load, error: previous?.source === load ? previous.error : '', loading: true }));
        void Promise.resolve().then(() => load(controller.signal)).then(value => {
            if (controller.signal.aborted) return;
            setSnapshot({ source: load, data: value, error: '', loading: false, updatedAt: new Date() });
        }).catch(reason => {
            if (!controller.signal.aborted) setSnapshot(previous => ({ ...previous, source: load, error: errorMessage(reason), loading: false }));
        }).finally(() => {
            if (controller.signal.aborted) return;
            schedule();
        });
        return () => {
            controller.abort();
            if (timer) clearTimeout(timer);
            document.removeEventListener('visibilitychange', onVisibilityChange);
        };
    }, [load, interval, revision, refresh, enabled]);
    const current = enabled && snapshot?.source === load ? snapshot : undefined;
    return { data: current?.data, error: current?.error || '', loading: enabled && (current?.loading ?? true), updatedAt: current?.updatedAt, refresh };
}

// A transport retry of the same intent reuses its key; edits start a new intent.
export function useIntentKey() {
    const intent = useRef<{ payload: string; key: string } | null>(null);
    const key = (payload: unknown) => {
        const serialized = JSON.stringify(payload);
        if (intent.current?.payload !== serialized) intent.current = { payload: serialized, key: crypto.randomUUID() };
        return intent.current.key;
    };
    const reset = () => { intent.current = null; };
    return { key, reset };
}

export function useHashRoute() {
    const read = () => {
        const [path = '', query = ''] = location.hash.slice(1).split('?');
        const parts = path.split('/').filter(Boolean);
        let operationId: string | undefined;
        try { operationId = parts[1] ? decodeURIComponent(parts[1]) : undefined; } catch { /* Malformed bookmarks fall back to the list. */ }
        const params = new URLSearchParams(query);
        return { page: parts[0] || 'overview', operationId, vmUuid: parts[0] === 'virtual-machines' ? operationId : undefined, node: params.get('node') || '', nodeId: params.get('nodeId') || '' };
    };
    const [route, setRoute] = useState(read);
    useEffect(() => {
        const change = () => setRoute(read());
        window.addEventListener('hashchange', change);
        return () => window.removeEventListener('hashchange', change);
    }, []);
    const navigate = useCallback((page: string, operationId?: string, node?: string, nodeId?: string) => {
        const query = new URLSearchParams();
        if (node) query.set('node', node);
        if (nodeId) query.set('nodeId', nodeId);
        location.hash = `/${page}${operationId ? `/${encodeURIComponent(operationId)}` : ''}${query.size ? `?${query}` : ''}`;
    }, []);
    return { ...route, navigate };
}
