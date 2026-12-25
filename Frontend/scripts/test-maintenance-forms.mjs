/* global document, window */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));
const nodeId = '6'.repeat(32);
const vmA = { nodeId, name: 'web-01', uuid: '11111111-1111-4111-8111-111111111111', state: 'running' };
const vmB = { ...vmA, name: 'db-02', uuid: '22222222-2222-4222-8222-222222222222' };
const observedAt = '2026-12-22T12:00:00Z';
const policy = vm => ({ name: vm.name, uuid: vm.uuid, revision: 'a'.repeat(64), deleteProtection: false, autoStart: false, startupOrder: vm.name === vmA.name ? 20 : 40, startupDelaySeconds: 5, shutdownTimeoutSeconds: 60 });
const limits = vm => ({
    name: vm.name, uuid: vm.uuid, nodeId: vm.nodeId, agentId: '77777777-7777-4777-8777-777777777777', revision: 'b'.repeat(64), configOnly: false,
    interfaces: ['52:54:00:12:34:56', '52:54:00:12:34:58'].map(interfaceMac => ({ interfaceMac, inboundMbps: 8.003584, outboundMbps: 0, inboundKiBPerSecond: 977, outboundKiBPerSecond: 0 })),
    disks: ['vda', 'vdb'].map(diskTarget => ({ diskTarget, totalBytesPerSecond: 0, readBytesPerSecond: 0, writeBytesPerSecond: 0, totalIops: 0, readIops: 0, writeIops: 0 })),
});

// Served only by this fixture's dev server; no application entry point or build is changed.
const harness = [
    "import '@douyinfe/semi-ui/lib/es/react19-adapter';",
    "import { StrictMode, useState } from 'react';",
    "import { createRoot } from 'react-dom/client';",
    "import { ApiClient } from './src/api';",
    "import VmPolicy from './src/pages/VmPolicy';",
    "import VmLimits from './src/pages/VmLimits';",
    "import HostDiagnostics from './src/pages/HostDiagnostics';",
    "import './src/styles.css';",
    "const api = new ApiClient('isolated-maintenance-form-fixture');",
    'function Fixture() {',
    '  const [props, configure] = useState(' + JSON.stringify({ vm: vmA, node: 'node-a', canEdit: true, configOnly: false, diagnostics: false }) + ');',
    '  window.configureMaintenanceForm = next => configure(previous => ({ ...previous, ...next }));',
    "  return <main style={{ padding: 16, maxWidth: 1120, margin: 'auto' }}><div className='page-stack'>",
    '    <VmPolicy api={api} {...props} /><VmLimits api={api} {...props} />',
    '    {props.diagnostics && <HostDiagnostics api={api} node={props.node} onClose={() => configure(previous => ({ ...previous, diagnostics: false }))} />}',
    '  </div></main>;',
    '}',
    "createRoot(document.getElementById('root')).render(<StrictMode><Fixture /></StrictMode>);",
].join(String.fromCharCode(10));

// Exported for the parent verifier. It starts an isolated dev server; it never runs a build.
export async function verifyMaintenanceForms(browser, evidence) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const escaped = [];
    const contexts = [];
    let page;
    const virtualModule = path.join(root, '__maintenance_forms.tsx').split(path.sep).join('/');
    const server = await createServer({
        configFile: false, root, base: '/ui/', logLevel: 'error',
        cacheDir: path.join(root, 'test-results', 'maintenance-forms-vite-cache-' + process.pid),
        plugins: [react(), {
            name: 'isolated-maintenance-forms',
            resolveId(id) { if (id.endsWith('/__maintenance_forms.tsx')) return virtualModule; },
            load(id) { if (id === virtualModule) return harness; },
            configureServer(dev) {
                dev.middlewares.use(async (request, response, next) => {
                    if (request.url?.split('?')[0] !== '/ui/__maintenance_forms.html') return next();
                    response.setHeader('Content-Type', 'text/html');
                    response.end(await dev.transformIndexHtml(request.url, '<!doctype html><html lang="zh-CN"><head><meta name="viewport" content="width=device-width, initial-scale=1"></head><body><div id="root"></div><script type="module" src="/ui/__maintenance_forms.tsx"></script></body></html>'));
                });
            },
        }],
        server: { host: '127.0.0.1', port: 0, proxy: {}, hmr: false, watch: null },
    });
    await server.listen();
    const origin = new URL(server.resolvedUrls.local[0]).origin;
    const record = description => observations.push(description);
    const check = (condition, description) => { assert.ok(condition, description); record(description); };
    const button = name => page.getByRole('button', { name, exact: true });
    const setLive = async checked => {
        const input = page.getByRole('checkbox', { name: '同时尝试应用运行限速', exact: true });
        if (await input.isChecked() !== checked) { await input.focus(); await input.press('Space'); }
        if (checked) await expect(input).toBeChecked();
        else await expect(input).not.toBeChecked();
    };
    const configure = next => page.evaluate(next => window.configureMaintenanceForm(next), next);
    async function fixture(options = {}) {
        const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, serviceWorkers: 'block' });
        contexts.push(context);
        const state = { policies: { [vmA.name]: policy(vmA), [vmB.name]: policy(vmB) }, limits: limits(vmA), calls: [], policyDelay: 0, policyPutDelay: 0, limitsPutDelay: 0, diagnosticsDelay: 0, policyError: false, diagnosticsError: false, conflict: false, ...options };
        await context.route('**/*', async route => {
            const request = route.request();
            const url = new URL(request.url());
            if (url.origin !== origin) { escaped.push(request.url()); return route.abort(); }
            if (!url.pathname.startsWith('/api/')) return route.continue();
            const method = request.method();
            const body = request.postData() ? request.postDataJSON() : undefined;
            state.calls.push({ method, path: url.pathname, query: Object.fromEntries(url.searchParams), body });
            const ok = async (data, delay = 0) => {
                const snapshot = structuredClone(data);
                if (delay) await new Promise(resolve => setTimeout(resolve, delay));
                await route.fulfill({ contentType: 'application/json', body: JSON.stringify({ status: 200100, message: 'ok', data: snapshot, time: 0 }) }).catch(() => {});
            };
            const fail = (status, message) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ status: 400100, message, data: null, time: 0 }) });
            const name = decodeURIComponent(url.pathname.split('/vms/')[1]?.split('/')[0] || vmA.name);
            if (url.pathname.endsWith('/policy')) {
                if (method === 'GET') {
                    if (state.policyError) return fail(503, '策略读取暂不可用');
                    return ok(state.policies[name], name === vmA.name ? state.policyDelay : 0);
                }
                if (state.conflict) return fail(409, '策略版本不一致');
                state.policies[name] = { ...state.policies[name], ...body, revision: 'c'.repeat(64) };
                return ok(state.policies[name], state.policyPutDelay);
            }
            if (url.pathname.endsWith('/limits')) {
                const expected = url.searchParams.get('uuid') === vmB.uuid ? vmB : vmA;
                if (method === 'GET') return ok({ ...state.limits, name: expected.name, uuid: expected.uuid });
                const updated = structuredClone({ ...state.limits, name: expected.name, uuid: expected.uuid, revision: 'd'.repeat(64) });
                for (const item of updated.interfaces) if (item.interfaceMac === body.interfaceMac) {
                    if (body.inboundMbps !== undefined) item.inboundMbps = body.inboundMbps;
                    if (body.outboundMbps !== undefined) item.outboundMbps = body.outboundMbps;
                }
                for (const item of updated.disks) if (item.diskTarget === body.diskTarget) for (const key of Object.keys(item)) if (typeof body[key] === 'number') item[key] = body[key];
                state.limits = updated;
                return ok({ limits: updated, persistentApplied: true, liveApplied: false, liveMessage: body.applyLive ? '运行设备应用失败' : '' }, state.limitsPutDelay);
            }
            if (url.pathname.endsWith('/diagnostics')) {
                if (state.diagnosticsError) return fail(503, '诊断暂不可用');
                const node = decodeURIComponent(url.pathname.split('/clusters/')[1].split('/')[0]);
                return ok({ node, observedAt, minutes: Number(url.searchParams.get('minutes')), lines: Number(url.searchParams.get('lines')), systemdStatus: 'available', journalStatus: 'available', truncated: true,
                    units: [{ unit: 'libvirtd.service', availability: 'available', loadState: 'loaded', activeState: 'active', subState: 'running', message: 'PRIVATE-MESSAGE' }],
                    journal: Array.from({ length: 200 }, () => ({ timestamp: observedAt, unit: 'libvirtd.service', priority: 0, category: 'critical', message: 'PRIVATE-MESSAGE' })),
                }, state.diagnosticsDelay);
            }
            escaped.push(request.url()); return route.abort();
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/__maintenance_forms.html');
        return { state, context };
    }
    const calls = (state, suffix, method = 'GET') => state.calls.filter(call => call.method === method && call.path.endsWith(suffix));
    try {
        let f = await fixture();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        await page.locator('#policy-startupOrder').fill('31');
        const reads = calls(f.state, '/policy').length;
        await page.getByLabel('VM 运维策略').getByRole('button', { name: '刷新数据' }).click();
        await expect(page.getByText(/有未保存的策略草稿/)).toBeVisible();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('31');
        check(calls(f.state, '/policy').length === reads, 'Policy refresh explains the unsaved draft and preserves it without a silent no-op or destructive reload');
        await page.locator('#policy-startupOrder').fill('');
        await button('保存运维策略').click();
        await expect(page.getByText('请输入启动顺序。', { exact: true })).toBeVisible();
        check(calls(f.state, '/policy', 'PUT').length === 0, 'Cleared required policy input stays empty and fails validation without sending NaN or zero');
        await page.locator('#policy-startupOrder').fill('32');
        await button('保存运维策略').click();
        await expect(page.getByText('运维策略已保存。', { exact: true })).toBeVisible();
        f.state.policies[vmA.name].startupOrder = 44;
        await page.getByLabel('VM 运维策略').getByRole('button', { name: '刷新数据' }).click();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('44');
        record('Successful policy save clears dirty state so header refresh fetches the latest revision');
        f.state.policyDelay = 300;
        await button('丢弃草稿并重读策略').click();
        await expect(page.locator('#policy-startupOrder')).toHaveCount(0);
        await expect(button('保存运维策略')).toHaveCount(0);
        await expect(page.locator('#policy-startupOrder')).toHaveValue('44');
        record('Explicit reload hides stale policy data and blocks writes until the fresh read completes');
        f.state.conflict = true;
        await page.locator('#policy-startupOrder').fill('33'); await button('保存运维策略').click();
        await expect(button('保存运维策略')).toBeDisabled();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('33');
        record('409 preserves the policy draft and blocks stale resubmission');
        await configure({ vm: vmB });
        await expect(page.locator('#policy-startupOrder')).toHaveValue('40');
        await expect(button('保存运维策略')).toBeEnabled();
        record('Changing VM identity resets draft, conflict and saved state');
        await f.context.close();

        f = await fixture({ policyPutDelay: 700 });
        await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        await page.locator('#policy-startupOrder').fill('70'); await button('保存运维策略').click();
        await expect.poll(() => calls(f.state, '/policy', 'PUT').length).toBe(1);
        await configure({ vm: vmB });
        await expect(page.locator('#policy-startupOrder')).toHaveValue('40');
        await page.waitForTimeout(800);
        await expect(page.locator('#policy-startupOrder')).toHaveValue('40');
        await expect(page.getByText('运维策略已保存。', { exact: true })).toHaveCount(0);
        check(calls(f.state, '/policy', 'PUT')[0].body.expectedUuid === vmA.uuid, 'An obsolete policy write response cannot replace the newly selected VM or claim it was saved');
        await f.context.close();

        f = await fixture({ policyDelay: 700 });
        await expect.poll(() => calls(f.state, '/policy').length).toBeGreaterThan(0);
        await configure({ vm: vmB });
        await expect(page.locator('#policy-startupOrder')).toHaveValue('40');
        await page.waitForTimeout(800);
        await expect(page.locator('#policy-startupOrder')).toHaveValue('40');
        record('A delayed read for the previous VM cannot overwrite the new identity');
        await f.context.close();

        f = await fixture();
        await expect(page.locator('#limits-inboundMbps')).toBeVisible();
        await page.locator('#limits-inboundMbps').fill('100');
        await expect(page.locator('#limits-mac')).toHaveClass(/semi-select-disabled/);
        await expect(page.locator('#limits-disk')).not.toHaveClass(/semi-select-disabled/);
        await page.locator('#limits-inboundMbps').fill('');
        await expect(page.locator('#limits-mac')).not.toHaveClass(/semi-select-disabled/);
        await page.locator('#limits-mac').click(); await page.getByRole('option').filter({ hasText: '52:54:00:12:34:58' }).click();
        await page.locator('#limits-disk').click(); await page.getByRole('option').filter({ hasText: 'vdb' }).click();
        await page.locator('#limits-outboundMbps').fill('0'); await page.locator('#limits-writeIops').fill('200');
        await setLive(true);
        await button('保存资源限速').click();
        await expect(page.getByText('持久限速：已生效 · 运行限速：未应用', { exact: true })).toBeVisible();
        const request = calls(f.state, '/limits', 'PUT')[0].body;
        check(request.expectedUuid === vmA.uuid && request.revision === 'b'.repeat(64) && request.interfaceMac === '52:54:00:12:34:58' && request.diskTarget === 'vdb' && request.outboundMbps === 0 && request.writeIops === 200 && !('inboundMbps' in request) && !('readIops' in request), 'Clearing a draft unlocks its selector; another device group stays selectable; zero and omitted values stay distinct and bind exact device IDs');
        await expect(page.locator('.maintenance-limit-result')).toHaveClass(/semi-banner-warning/);
        await setLive(false);
        await expect(page.locator('.maintenance-limit-result')).toHaveClass(/semi-banner-warning/);
        record('Partial persistent/live result retains warning severity after changing the next-save live option');
        await setLive(true);
        await configure({ vm: { ...vmA, state: 'shutoff' } });
        await expect(page.getByRole('checkbox', { name: '同时尝试应用运行限速', exact: true })).not.toBeChecked();
        await page.locator('#limits-totalIops').fill('0'); await button('保存资源限速').click();
        await expect.poll(() => calls(f.state, '/limits', 'PUT').length).toBe(2);
        check(calls(f.state, '/limits', 'PUT').at(-1).body.applyLive === false, 'A VM becoming stopped clears the live choice and sends only the persistent update');
        await button('丢弃草稿并重读限速').click();
        await expect(page.locator('#limits-inboundMbps')).toBeVisible();
        await page.locator('#limits-inboundMbps').fill('88');
        await configure({ node: 'node-b' });
        await expect(page.locator('#limits-inboundMbps')).toHaveValue('');
        record('Changing node with the same VM UUID clears limit draft, selectors and previous results');
        await configure({ canEdit: false });
        await expect(button('保存资源限速')).toHaveCount(0); await expect(button('保存运维策略')).toHaveCount(0);
        record('Read-only props expose no mutation actions');
        await configure({ canEdit: true, configOnly: true });
        await expect(page.getByText('仅配置接管虚拟机不开放限速写入。', { exact: true })).toBeVisible();
        await expect(button('保存资源限速')).toHaveCount(0);
        record('configOnly still hides device limit inputs and mutation actions');
        await f.context.close();

        f = await fixture({ limitsPutDelay: 700 });
        await expect(page.locator('#limits-inboundMbps')).toBeVisible();
        await page.locator('#limits-inboundMbps').fill('55'); await button('保存资源限速').click();
        await expect.poll(() => calls(f.state, '/limits', 'PUT').length).toBe(1);
        await configure({ vm: vmB });
        await expect(page.locator('#limits-inboundMbps')).toHaveValue('');
        await page.waitForTimeout(800);
        await expect(page.locator('.maintenance-limit-result')).toHaveCount(0);
        await expect(page.locator('#limits-inboundMbps')).toHaveValue('');
        record('An obsolete limits write response cannot populate the next VM draft or report its result');
        await f.context.close();

        f = await fixture({ policyError: true });
        await expect(page.getByText('策略读取暂不可用', { exact: true })).toBeVisible();
        f.state.policyError = false;
        await button('丢弃草稿并重读策略').click();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        record('Initial read failure offers a working reload action');
        await f.context.close();

        f = await fixture();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        const desktopPolicy = await page.getByLabel('VM 运维策略').boundingBox();
        check(desktopPolicy.height < 420, 'Policy panel uses a compact desktop layout without stacked default field margins');
        await page.evaluate(() => window.scrollTo(0, 0));
        await page.screenshot({ path: path.join(evidence, 'maintenance-forms-desktop.png'), fullPage: true });
        await configure({ diagnostics: true });
        await expect(page.getByText('固定服务', { exact: true })).toBeVisible();
        await page.locator('#diagnostics-minutes').fill('60'); await page.locator('#diagnostics-lines').fill('200'); await button('读取宿主诊断').click();
        await expect(page.getByText('60 分钟 / 最多 200 条', { exact: true })).toBeVisible();
        const journal = page.getByRole('region', { name: '诊断日志分类' });
        check(await journal.locator('li').count() === 200 && (await journal.boundingBox()).height <= 362, '200 journal categories remain in a bounded, keyboard-focusable scroll region');
        check(!(await page.getByLabel('宿主诊断', { exact: true }).innerText()).includes('PRIVATE-MESSAGE'), 'Diagnostics render only allowlisted structure and preserve priority zero');
        await expect(journal.locator('li').first()).toContainText('priority 0');
        f.state.diagnosticsDelay = 350;
        await button('读取宿主诊断').click();
        await expect(page.getByText('固定服务', { exact: true })).toHaveCount(0);
        await expect(page.getByText('固定服务', { exact: true })).toBeVisible();
        record('Recollecting diagnostics hides old service and journal observations during loading');
        await page.setViewportSize({ width: 390, height: 844 });
        await page.evaluate(() => document.body.setAttribute('theme-mode', 'dark'));
        check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Dark mobile diagnostics fit 390px without document overflow');
        await page.evaluate(() => window.scrollTo(0, 0));
        const sheet = await page.locator('.semi-sidesheet-inner').boundingBox();
        check(sheet.x >= 0 && sheet.x + sheet.width <= 391, 'Mobile diagnostics sheet stays inside the viewport even with a document scrollbar');
        await page.screenshot({ path: path.join(evidence, 'maintenance-forms-diagnostics-mobile.png'), fullPage: false });
        await configure({ diagnostics: false });
        check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Policy and limits forms fit 390px without horizontal overflow');
        await page.evaluate(() => window.scrollTo(0, 0));
        await page.screenshot({ path: path.join(evidence, 'maintenance-forms-mobile.png'), fullPage: true });
        await configure({ diagnostics: true });
        await expect(page.getByText('固定服务', { exact: true })).toBeVisible();
        f.state.diagnosticsError = true; await button('读取宿主诊断').click();
        await expect(page.getByText('诊断暂不可用', { exact: true })).toBeVisible();
        await expect(page.getByText('固定服务', { exact: true })).toHaveCount(0);
        record('Failed diagnostics collection cannot present stale service state as current');
        await f.context.close();
        check(errors.length === 0 && escaped.length === 0, 'Isolated real Chromium scenarios have no uncaught errors or external/API escapes');
        await writeFile(path.join(evidence, 'maintenance-forms-report.json'), JSON.stringify({ verdict: 'PASS', observations, errors, escaped, sourceDevServer: true }, null, 2));
        return observations;
    } catch (error) {
        if (page && !page.isClosed()) await page.screenshot({ path: path.join(evidence, 'maintenance-forms-failure.png'), fullPage: true });
        await writeFile(path.join(evidence, 'maintenance-forms-report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, escaped }, null, 2));
        throw error;
    } finally {
        await Promise.all(contexts.map(context => context.close()));
        await server.close();
    }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const browser = await chromium.launch();
    try { console.log(JSON.stringify({ verdict: 'PASS', observations: await verifyMaintenanceForms(browser, path.join(root, 'test-results/browser')) }, null, 2)); }
    finally { await browser.close(); }
}
