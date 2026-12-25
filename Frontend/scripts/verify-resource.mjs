/* global window */
import assert from 'node:assert/strict';
import { fileURLToPath } from 'node:url';
import { expect } from '@playwright/test';
import { createServer } from 'vite';

// Supplement the production UI checks with a real React/StrictMode hook lifecycle harness.
export async function verifyResourceLifecycle(browser) {
    const server = await createServer({ root: fileURLToPath(new URL('../', import.meta.url)), cacheDir: fileURLToPath(new URL('../test-results/resource-vite-cache-' + process.pid, import.meta.url)), server: { host: '127.0.0.1', port: 0, strictPort: false, hmr: false, proxy: {} }, logLevel: 'error' });
    let context;
    const observations = [];
    const errors = [];
    try {
        await server.listen();
        const origin = new URL(server.resolvedUrls.local[0]).origin;
        const html = await server.transformIndexHtml('/ui/resource-harness', '<!doctype html><div id="root"></div><script type="module" src="/scripts/fixtures/resource-harness.tsx"></script>');
        context = await browser.newContext({ ignoreHTTPSErrors: true, serviceWorkers: 'block' });
        await context.route('**/*', route => {
            const url = new URL(route.request().url());
            if (url.origin !== origin) return route.abort();
            if (url.pathname === '/ui/resource-harness') return route.fulfill({ contentType: 'text/html', body: html });
            return route.continue();
        });
        const page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/resource-harness');
        const pending = () => page.evaluate(() => window.resourceFixture?.pending.length || 0);
        const resolve = value => page.evaluate(value => window.resourceFixture.pending.at(-1).resolve(value), value);
        const data = page.getByLabel('data', { exact: true });
        const loading = page.getByLabel('loading', { exact: true });
        await expect.poll(pending).toBeGreaterThan(0);
        await resolve('value-A');
        await expect(data).toHaveText('value-A');
        await page.getByRole('button', { name: 'Refresh', exact: true }).click();
        await expect(loading).toHaveText('true');
        await expect(data).toHaveText('value-A');
        observations.push('Refreshing the same resource retains its last known data while pending');
        await page.getByRole('button', { name: 'B', exact: true }).click();
        await expect(data).toHaveText('unknown');
        await expect(page.getByLabel('updated')).toHaveText('false');
        assert.equal(await page.evaluate(() => window.resourceFixture.renders.some(render => render.source === 'B' && (render.data === 'value-A' || render.updated))), false);
        observations.push('Changing resource identity hides old data and timestamps on the very first render');
        await page.evaluate(() => window.resourceFixture.pending.filter(request => request.source === 'A').forEach(request => request.resolve('late-A')));
        await expect(data).toHaveText('unknown');
        await resolve('value-B');
        await expect(data).toHaveText('value-B');
        observations.push('A late response from an aborted resource cannot overwrite the new identity');
        await page.getByRole('button', { name: 'Toggle enabled', exact: true }).click();
        await expect(data).toHaveText('unknown');
        await expect(loading).toHaveText('false');
        await page.getByRole('button', { name: 'Toggle enabled', exact: true }).click();
        await expect(loading).toHaveText('true');
        await expect(data).toHaveText('unknown');
        await resolve('fresh-B');
        await expect(data).toHaveText('fresh-B');
        observations.push('Disabling and re-enabling a resource never revives its stale snapshot');
        await page.getByRole('button', { name: 'Refresh', exact: true }).click();
        await expect(loading).toHaveText('true');
        await page.evaluate(() => window.resourceFixture.pending.at(-1).reject(new Error('temporary failure')));
        await expect(page.getByLabel('error', { exact: true })).toHaveText('temporary failure');
        await expect(data).toHaveText('fresh-B');
        await expect(loading).toHaveText('false');
        await page.getByRole('button', { name: 'A', exact: true }).click();
        await expect(page.getByLabel('error', { exact: true })).toHaveText('none');
        await expect(data).toHaveText('unknown');
        observations.push('A same-identity refresh failure preserves data; a new identity clears both data and error');
        await page.getByRole('button', { name: 'Throw synchronously', exact: true }).click();
        await expect(page.getByLabel('error', { exact: true })).toHaveText('synchronous loader error');
        await expect(loading).toHaveText('false');
        assert.deepEqual(errors, []);
        observations.push('Synchronous loader failures become recoverable errors instead of crashing the workspace');
        return observations;
    } finally {
        try { await context?.close(); } finally { await server.close(); }
    }
}
