import { StrictMode, useCallback, useLayoutEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { useResource } from '../../src/hooks';

type Pending = { source: string; signal: AbortSignal; resolve: (value: string) => void; reject: (reason: Error) => void };
const fixture = { pending: [] as Pending[], renders: [] as { source: string; data?: string; error: string; loading: boolean; updated: boolean }[] };
Object.assign(window, { resourceFixture: fixture });

function Harness() {
    const [source, setSource] = useState('A');
    const [enabled, setEnabled] = useState(true);
    const load = useCallback((signal: AbortSignal) => {
        if (source === 'sync-error') throw new Error('synchronous loader error');
        return new Promise<string>((resolve, reject) => fixture.pending.push({ source, signal, resolve, reject }));
    }, [source]);
    const resource = useResource(load, 0, enabled);
    useLayoutEffect(() => { fixture.renders.push({ source, data: resource.data, error: resource.error, loading: resource.loading, updated: Boolean(resource.updatedAt) }); });
    return <main>
        <button onClick={() => setSource('A')}>A</button>
        <button onClick={() => setSource('B')}>B</button>
        <button onClick={() => setSource('sync-error')}>Throw synchronously</button>
        <button onClick={() => setEnabled(value => !value)}>Toggle enabled</button>
        <button onClick={resource.refresh}>Refresh</button>
        <output aria-label="source">{source}</output>
        <output aria-label="data">{resource.data ?? 'unknown'}</output>
        <output aria-label="error">{resource.error || 'none'}</output>
        <output aria-label="loading">{String(resource.loading)}</output>
        <output aria-label="updated">{String(Boolean(resource.updatedAt))}</output>
    </main>;
}

createRoot(document.getElementById('root')!).render(<StrictMode><Harness /></StrictMode>);
