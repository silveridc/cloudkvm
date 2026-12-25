import { useCallback, useEffect, useRef, useState } from 'react';
import { errorMessage } from './api';
import { getActiveLocale, translate } from './i18n';

// Forms require a fresh revision after an explicit reload, including its loading render.
export function useMaintenanceResource<T>(load: (signal: AbortSignal) => Promise<T>) {
    const [revision, setRevision] = useState(0);
    const [state, setState] = useState<{ load: typeof load; revision: number; data?: T; error?: string }>();
    const refresh = useCallback(() => setRevision(value => value + 1), []);
    useEffect(() => {
        const controller = new AbortController();
        void load(controller.signal).then(data => {
            if (!controller.signal.aborted) setState({ load, revision, data });
        }).catch(reason => {
            if (!controller.signal.aborted) setState({ load, revision, error: errorMessage(reason) });
        });
        return () => controller.abort();
    }, [load, revision]);
    const current = state?.load === load && state.revision === revision ? state : undefined;
    return { data: current?.data, error: current?.error || '', loading: !current, refresh };
}

export function useMaintenanceAbort() {
    const controller = useRef<AbortController | undefined>(undefined);
    useEffect(() => {
        const owned = new AbortController();
        controller.current = owned;
        return () => owned.abort();
    }, []);
    return () => {
        if (!controller.current || controller.current.signal.aborted) throw new DOMException(translate(getActiveLocale(), 'maint.pageClosed'), 'AbortError');
        return controller.current.signal;
    };
}
