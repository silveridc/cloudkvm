/* global document, window */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));
const harness = `
import '@douyinfe/semi-ui/lib/es/react19-adapter';
import { useState } from 'react';
import { createRoot } from 'react-dom/client';
import { ActionDialog, Field, OperationBadge, ResourceMeter } from './src/components';
import { Button, Input } from './src/semi';
import OverviewPage from './src/pages/OverviewPage';
import WorkspaceShell from './src/WorkspaceShell';
import { workspaceNavigation } from './src/workspace-navigation';
import { ApiClient } from './src/api';
import './src/styles.css';
const api = new ApiClient('design-system-fixture');
function Fixture() {
    const [state, configure] = useState({ ratio: 1.4, busy: false, overview: false, shell: false, error: '' });
    const [open, setOpen] = useState(false);
    window.configureDesignSystem = next => configure(previous => ({ ...previous, ...next }));
    if (state.shell) return <WorkspaceShell actor={{ userName: 'fixture', displayName: '管理员' }} roleLabel='管理员' groups={workspaceNavigation} selected={workspaceNavigation.at(-1).items.at(-1)} collapsed={false} onCollapse={() => {}} onNavigate={() => {}} brand={<div className='brand'>KvmControl</div>} logout={() => {}} dark={false} toggleTheme={() => {}}><h1>导航缩放夹具</h1></WorkspaceShell>;
    return <main style={{ padding: 12 }}>
        {state.overview ? <OverviewPage nodes={undefined} loading={false} error='Fixture unavailable' refresh={() => {}} api={api} node='node-a' onOpenNode={() => {}} /> : <>
            <ResourceMeter label='测试使用率' ratio={state.ratio} />
            <OperationBadge status='cancelled' />
            <Button onClick={() => setOpen(true)}>打开长表单</Button>
            <ActionDialog title='长表单' visible={open} busy={state.busy} error={state.error} onCancel={() => setOpen(false)} onSubmit={() => configure(previous => ({ ...previous, busy: true }))} submitText='保存'>
                {Array.from({ length: 24 }, (_, index) => <Field key={index} label={'配置字段 ' + index} htmlFor={'field-' + index}><Input id={'field-' + index} /></Field>)}
            </ActionDialog>
        </>}
    </main>;
}
createRoot(document.getElementById('root')).render(<Fixture />);
`;

export async function verifyDesignSystem(browser, evidence) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const moduleId = path.join(root, '__design_system.tsx').split(path.sep).join('/');
    const server = await createServer({
        configFile: false, root, base: '/ui/', logLevel: 'error',
        cacheDir: path.join(root, 'test-results', 'design-system-vite-cache-' + process.pid),
        plugins: [react(), {
            name: 'design-system-fixture',
            resolveId(id) { if (id.endsWith('/__design_system.tsx')) return moduleId; },
            load(id) { if (id === moduleId) return harness; },
            configureServer(dev) {
                dev.middlewares.use(async (request, response, next) => {
                    if (request.url?.split('?')[0] !== '/ui/__design_system.html') return next();
                    response.setHeader('Content-Type', 'text/html');
                    response.end(await dev.transformIndexHtml(request.url, '<!doctype html><html lang="zh-CN"><head><meta name="viewport" content="width=device-width, initial-scale=1"></head><body theme-mode="light"><div id="root"></div><script type="module" src="/ui/__design_system.tsx"></script></body></html>'));
                });
            },
        }],
        server: { host: '127.0.0.1', port: 0, hmr: false, watch: null, proxy: {} },
    });
    let context;
    try {
        await server.listen();
        const origin = new URL(server.resolvedUrls.local[0]).origin;
        context = await browser.newContext({ serviceWorkers: 'block', viewport: { width: 390, height: 568 } });
        let hostReads = 0;
        await context.route('**/*', route => {
            const url = new URL(route.request().url());
            if (url.origin !== origin) { errors.push('Request escaped the fixture origin'); return route.abort(); }
            if (!url.pathname.startsWith('/api/')) return route.continue();
            if (url.pathname !== '/api/v1/admin/clusters/node-a' || route.request().method() !== 'GET') { errors.push('Unexpected API request'); return route.abort(); }
            hostReads++;
            return route.fulfill({ contentType: 'application/json', body: JSON.stringify({ status: 200100, message: 'ok', time: 0, data: {
                node: 'node-a', hostName: 'host-revision-' + hostReads, hypervisorType: 'QEMU', hypervisorVersion: '10.1', libvirtUri: 'qemu:///system', metrics: {},
            } }) });
        });
        const page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/__design_system.html');
        const meter = page.getByRole('meter', { name: '测试使用率' });
        await expect(meter).toHaveAttribute('aria-valuetext', '测量值不可用');
        await expect(meter).not.toHaveAttribute('aria-valuenow');
        observations.push('Out-of-range resource ratios remain unknown instead of contradicting a clamped 100% bar');
        await page.evaluate(() => window.configureDesignSystem({ ratio: 0 }));
        await expect(meter).toHaveAttribute('aria-valuenow', '0');
        await page.evaluate(() => window.configureDesignSystem({ ratio: 1 }));
        await expect(meter).toHaveAttribute('aria-valuenow', '100');
        observations.push('Valid 0% and 100% resource measurements retain their exact accessible values');
        await expect(page.getByText('已取消', { exact: true })).toHaveClass(/semi-tag-content/);
        await expect(page.locator('.semi-tag')).toHaveClass(/semi-tag-grey/);
        observations.push('Cancelled operations use a neutral terminal badge rather than the active-job color');
        const open = page.getByRole('button', { name: '打开长表单', exact: true });
        await open.click();
        const dialog = page.getByRole('dialog', { name: '长表单' });
        await expect(dialog).toBeVisible();
        await page.locator('#field-0').fill('retained draft');
        await page.locator('.semi-modal-wrap').click({ position: { x: 2, y: 2 } });
        await expect(page.locator('#field-0')).toHaveValue('retained draft');
        observations.push('Accidental mask clicks preserve long-form drafts');
        for (const size of [{ width: 320, height: 568 }, { width: 844, height: 390 }]) {
            await page.setViewportSize(size);
            const save = dialog.getByRole('button', { name: '保存', exact: true });
            const bounds = await save.boundingBox();
            assert.ok(bounds && bounds.y >= 0 && bounds.y + bounds.height <= size.height, 'Dialog footer stays visible at ' + size.width + 'x' + size.height);
            assert.ok(await page.locator('.semi-modal-body').evaluate(element => element.scrollHeight > element.clientHeight), 'Long content scrolls independently');
            assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'No page-wide horizontal overflow');
            await page.screenshot({ path: path.join(evidence, 'design-dialog-' + size.width + '.png'), fullPage: true, animations: 'disabled' });
        }
        observations.push('Long dialogs keep actions visible with independently scrollable content at 320px mobile and 844x390 landscape');
        await page.locator('.semi-modal-body').evaluate(element => { element.scrollTop = element.scrollHeight; });
        await page.evaluate(() => window.configureDesignSystem({ error: '请核对配置字段后重试' }));
        await expect(page.getByText('请核对配置字段后重试', { exact: true })).toBeInViewport();
        await expect.poll(() => page.locator('.semi-modal-body').evaluate(element => element.scrollTop)).toBe(0);
        observations.push('A failed save reveals its error at the top of a previously scrolled long form');
        await page.keyboard.press('Escape');
        await expect(dialog).toHaveCount(0);
        await expect(open).toBeFocused();
        observations.push('Escape explicitly dismisses an idle form and restores focus to its trigger');
        await open.click();
        await dialog.getByRole('button', { name: '保存', exact: true }).click();
        await expect(dialog.getByRole('button', { name: '取消', exact: true })).toBeDisabled();
        await page.keyboard.press('Escape');
        await expect(dialog).toBeVisible();
        observations.push('A pending save disables cancellation and cannot be dismissed with Escape');
        await page.evaluate(() => window.configureDesignSystem({ busy: false }));
        await dialog.getByRole('button', { name: '取消', exact: true }).click();
        await page.setViewportSize({ width: 1280, height: 900 });
        await page.evaluate(() => window.configureDesignSystem({ overview: true }));
        await expect(page.getByText('host-revision-1', { exact: true })).toBeVisible();
        await expect(page.getByRole('heading', { name: '节点数据暂不可用', exact: true })).toBeVisible();
        await expect(page.getByRole('heading', { name: '尚未配置节点', exact: true })).toHaveCount(0);
        observations.push('An unavailable node list is not misreported as an empty, unconfigured cluster');
        await page.locator('.overview-hero').getByRole('button', { name: '刷新数据', exact: true }).click();
        await expect(page.getByText('host-revision-2', { exact: true })).toBeVisible();
        assert.equal(hostReads, 2);
        observations.push('Overview refresh fetches and renders the selected host again');
        await page.evaluate(() => window.configureDesignSystem({ shell: true }));
        const nav = page.getByRole('navigation', { name: '主导航', exact: true });
        for (let index = 0; index < 3; index++) {
            await page.setViewportSize({ width: 1440, height: 900 });
            await nav.evaluate(element => { element.scrollLeft = 0; });
            await page.setViewportSize({ width: 320, height: 568 });
            await expect.poll(() => nav.locator('[aria-current="page"]').evaluate(element => {
                const item = element.getBoundingClientRect();
                const strip = element.closest('nav').getBoundingClientRect();
                return { visible: item.left >= strip.left - 1 && item.right <= strip.right + 1, left: item.left, right: item.right, stripLeft: strip.left, stripRight: strip.right };
            }).then(result => result.visible)).toBe(true);
        }
        observations.push('Repeated desktop-to-mobile resizes reveal the selected navigation item without changing pages');
        assert.deepEqual(errors, []);
        const report = { verdict: 'PASS', fixture: true, observations, errors };
        await writeFile(path.join(evidence, 'design-system-report.json'), JSON.stringify(report, null, 2));
        return observations;
    } catch (error) {
        await writeFile(path.join(evidence, 'design-system-report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors }, null, 2));
        throw error;
    } finally {
        await context?.close();
        await server.close();
    }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const browser = await chromium.launch();
    try { console.log(JSON.stringify({ verdict: 'PASS', observations: await verifyDesignSystem(browser, path.join(root, 'test-results/browser')) }, null, 2)); }
    finally { await browser.close(); }
}
