/* global document, window */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import { preview } from 'vite';

const prefix = '/api/v1/admin';
const nodeId = '6'.repeat(32);
const stamp = '2026-12-23T00:00:00Z';
const baseVm = { nodeId, name: 'web-01', uuid: '11111111-1111-4111-8111-111111111111', state: 'running', id: 1, memoryMiB: 4096, virtualCpuCount: 2, persistent: true, metadata: { displayName: '详情测试', notes: '初始备注', revision: 0 } };
const actor = { id: '1'.repeat(32), userName: 'details-fixture', displayName: '详情管理员', role: 'administrator', roleRevision: 0, allNodes: true, nodes: [], allImageVersions: true, imageVersionIds: [], allIpPools: true, ipPoolIds: [], permissions: ['nodes.read', 'vm.read', 'vm.configure', 'vm.resize', 'vm.metadata.write', 'operation.read'] };
const baseConfig = { name: baseVm.name, state: 'running', running: true, persistentVirtualCpuCount: 2, persistentMemoryMiB: 4096, liveVirtualCpuCount: 2, liveMemoryMiB: 4096, systemDisk: { target: 'vda', file: '/managed/web-01/disk.qcow2', sizeGiB: 40, canResize: true } };
const envelope = data => ({ code: 200100, message: '成功', data: data ?? {}, time: 0 });
function deferred() {
    let resolve;
    const promise = new Promise(done => { resolve = done; });
    return { promise, resolve };
}

// Import into a parent runner, or run directly after its production build. Never builds or deploys.
export async function verifyVmDetails(browser, origin, evidence) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const unexpected = [];
    const contexts = [];
    let page;
    const check = (condition, description) => { assert.ok(condition, description); observations.push(description); };
    const writes = (state, suffix) => state.calls.filter(call => call.method === 'PUT' && call.path.endsWith(suffix));
    const button = name => page.getByRole('button', { name, exact: true });
    const configPanel = () => page.getByRole('region', { name: '持久与运行配置', exact: true });
    const refreshConfig = () => configPanel().getByRole('button', { name: '刷新数据', exact: true }).click();
    async function fixture() {
        const context = await browser.newContext({ ignoreHTTPSErrors: true, serviceWorkers: 'block', viewport: { width: 1440, height: 1000 } });
        contexts.push(context);
        const state = { vm: structuredClone(baseVm), config: structuredClone(baseConfig), calls: [], detailOverride: undefined, detailGate: undefined, configGate: undefined, metadataGate: undefined, failDetail: false };
        await context.addInitScript(() => window.sessionStorage.setItem('kvmcontrol.tab-token', 'details-fixture-token'));
        await context.route('**/*', async route => {
            const request = route.request();
            const url = new URL(request.url());
            if (url.origin !== origin) { unexpected.push(request.url()); return route.abort(); }
            if (url.pathname.startsWith('/ui/')) return route.continue();
            const method = request.method();
            const suffix = url.pathname.slice(prefix.length);
            const body = request.postData() ? request.postDataJSON() : undefined;
            state.calls.push({ method, path: suffix, body });
            const ok = data => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(envelope(data)) });
            const fail = (status, message) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ code: 400100, message, data: {}, time: 0 }) });
            if (suffix === '/auth/me') return ok({ actor });
            if (suffix === '/clusters') return ok([{ node: 'node-a', online: true, lastSeen: stamp, virtualMachines: { count: 1 } }]);
            if (suffix === '/resources/nodes') return ok([{ id: nodeId, revision: 0, name: 'node-a', displayName: '详情节点', address: 'https://fixture.invalid', enabled: true, maintenance: false, rpcTokenConfigured: true, createdAt: stamp, updatedAt: stamp }]);
            if (suffix === '/resources/regions' || suffix === '/resources/nodegroups') return ok([]);
            if (suffix === '/clusters/node-a/vms') return ok([state.vm]);
            if (suffix.endsWith('/operations/page')) return ok({ items: [], hasMore: false, scanLimitReached: false });
            if (suffix === '/clusters/node-a/vms/web-01') {
                const gate = state.detailGate; state.detailGate = undefined;
                const reply = structuredClone(state.detailOverride || state.vm);
                if (gate) await gate.promise;
                if (state.failDetail) return fail(503, '详情暂时不可用');
                return ok(reply);
            }
            if (suffix.endsWith('/metadata') && method === 'PUT') {
                if (body.nodeId !== state.vm.nodeId || body.uuid !== state.vm.uuid || body.revision !== state.vm.metadata.revision) return fail(409, '展示信息版本冲突');
                state.vm.metadata = { displayName: body.displayName, notes: body.notes, revision: state.vm.metadata.revision + 1 };
                if (state.metadataGate) await state.metadataGate.promise;
                return ok(state.vm.metadata);
            }
            if (suffix.endsWith('/config')) {
                if (method === 'GET') return ok(state.config);
                if (method === 'PUT') {
                    if (state.configGate) await state.configGate.promise;
                    if (body.virtualCpuCount !== undefined) state.config.persistentVirtualCpuCount = body.virtualCpuCount;
                    if (body.memoryMiB !== undefined) state.config.persistentMemoryMiB = body.memoryMiB;
                    return ok({ ...state.config, persistentApplied: true, liveApplied: false, liveMessage: '持久配置已保存，运行配置暂未应用。' });
                }
            }
            if (suffix.endsWith('/disk') && method === 'PUT') { state.config.systemDisk.sizeGiB = body.sizeGiB; return ok(state.config.systemDisk); }
            unexpected.push(method + ' ' + url.pathname);
            return fail(500, 'Unexpected details fixture request');
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/#/virtual-machines/' + baseVm.uuid + '?node=node-a&nodeId=' + nodeId);
        await expect(page.locator('#edit-vm-cpu')).toBeEnabled();
        await expect(button('编辑展示信息')).toBeEnabled();
        return { state, context };
    }
    try {
        let f = await fixture();
        check(!f.state.calls.some(call => ['policy', 'limits', 'network', 'history'].some(resource => call.path.endsWith('/' + resource))), 'Inactive detail tabs do not prefetch their resources');
        await page.locator('#edit-vm-cpu').fill('6');
        await button('编辑展示信息').click(); await page.locator('#vm-display-name').fill('未保存显示名');
        await page.getByRole('tab', { name: '关联操作', exact: true }).click();
        await expect(page.getByRole('heading', { name: '关联操作', exact: true })).toBeVisible();
        await page.getByRole('tab', { name: '概览与配置', exact: true }).click();
        await expect(page.locator('#edit-vm-cpu')).toHaveValue('6');
        await expect(page.locator('#vm-display-name')).toHaveValue('未保存显示名');
        check(writes(f.state, '/config').length + writes(f.state, '/metadata').length === 0, 'keepDOM preserves both drafts across tabs without submitting');
        f.state.config.persistentMemoryMiB = 8192; f.state.config.liveMemoryMiB = 8192;
        await refreshConfig();
        await expect(page.locator('#edit-vm-cpu')).toBeEnabled();
        await expect(page.locator('#edit-vm-cpu')).toHaveValue('6');
        await expect(page.locator('#edit-vm-memory')).toHaveValue('8192');
        await expect(page.getByText(/配置已刷新，输入草稿已保留/)).toBeVisible();
        check(true, 'Configuration refresh preserves edited CPU and updates untouched memory');
        const live = page.getByRole('checkbox', { name: '同时尝试应用到运行实例', exact: true });
        await live.focus(); await live.press('Space');
        await button('保存配置').click();
        f.state.configGate = deferred();
        await button('确认保存').evaluate(element => { element.click(); element.click(); });
        await expect.poll(() => writes(f.state, '/config').length).toBe(1);
        await expect(button('保存展示信息')).toBeDisabled();
        await expect(button('扩容系统盘')).toBeDisabled();
        check(!('memoryMiB' in writes(f.state, '/config')[0].body), 'Reviewed update omits untouched memory even after refresh');
        f.state.configGate.resolve();
        await expect(page.getByText('持久配置：已生效 · 运行配置：未应用', { exact: true })).toBeVisible();
        check(writes(f.state, '/config').length === 1, 'Rapid double confirm sends one update and excludes concurrent metadata and resize actions');
        f.state.config.running = false; f.state.config.state = 'shutoff';
        await refreshConfig(); await expect(page.locator('#edit-vm-cpu')).toBeEnabled();
        await expect(page.locator('.vm-config-editor .semi-banner-warning').filter({ hasText: '持久配置：已生效' })).toBeVisible();
        check(true, 'A later stopped VM does not relabel a previous persistent/live partial result as full success');
        f.state.vm.metadata = { displayName: '其他管理员保存', notes: '', revision: 1 };
        await page.getByRole('region', { name: '虚拟机摘要', exact: true }).getByRole('button', { name: '刷新数据', exact: true }).click();
        await expect(page.locator('#vm-display-name')).toHaveValue('未保存显示名');
        await expect(page.getByText(/版本冲突，草稿已保留/)).toBeVisible();
        await expect(button('保存展示信息')).toBeDisabled();
        check(true, 'Refreshed metadata revision preserves the draft and blocks stale save');
        const detailGate = deferred(); f.state.detailGate = detailGate;
        await button('丢弃草稿并重载').click();
        await expect(page.locator('#vm-display-name')).toBeDisabled();
        await expect(button('编辑展示信息')).toHaveCount(0);
        detailGate.resolve();
        await expect(button('编辑展示信息')).toBeEnabled();
        await button('编辑展示信息').click(); await expect(page.locator('#vm-display-name')).toHaveValue('其他管理员保存');
        await page.locator('#vm-display-name').fill('本次保存');
        f.state.metadataGate = deferred();
        await button('保存展示信息').evaluate(element => { element.click(); element.click(); });
        await expect.poll(() => writes(f.state, '/metadata').length).toBe(1);
        f.state.metadataGate.resolve(); await expect(button('编辑展示信息')).toBeEnabled();
        await button('编辑展示信息').click(); await expect(page.locator('#vm-display-name')).toHaveValue('本次保存');
        check(writes(f.state, '/metadata')[0].body.revision === 1, 'Discard waits for a fresh base; double save sends once and subsequent edits use the returned revision');
        await page.locator('#edit-vm-cpu').fill('9');
        f.state.config.persistentVirtualCpuCount = 8;
        await button('丢弃草稿并重读配置').click();
        await expect(page.locator('#edit-vm-cpu')).toHaveValue('8');
        await expect(page.locator('#edit-vm-cpu')).toBeEnabled();
        check(true, 'Explicit configuration discard clears the draft and reloads current values');
        await page.setViewportSize({ width: 390, height: 844 });
        for (const theme of ['light', 'dark']) {
            if (theme === 'dark') await button('切换主题').click();
            const first = page.getByRole('tab', { name: '概览与配置', exact: true });
            const last = page.getByRole('tab', { name: '关联操作', exact: true });
            await first.focus(); await first.press('End'); await expect(last).toBeFocused(); await last.press('Enter');
            await expect(last).toHaveAttribute('aria-selected', 'true');
            check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), '390px ' + theme + ' details have no document overflow');
            check(await last.evaluate(element => { const bar = element.closest('[role=tablist]'); const tabBounds = element.getBoundingClientRect(); const bounds = bar.getBoundingClientRect(); return bar.scrollLeft > 0 && tabBounds.left >= bounds.left - 1 && tabBounds.right <= bounds.right + 1; }), '390px ' + theme + ' keyboard navigation scrolls the last tab fully into view');
            await page.screenshot({ path: path.join(evidence, 'vm-details-390-' + theme + '.png'), fullPage: true });
            await last.press('Home'); await expect(first).toBeFocused(); await first.press('Space');
            await expect(page.locator('#vm-display-name')).toHaveValue('本次保存');
        }
        await f.context.close();

        for (const change of [{ uuid: '22222222-2222-4222-8222-222222222222' }, { nodeId: '7'.repeat(32) }]) {
            f = await fixture();
            await page.locator('#edit-vm-cpu').fill('6'); await button('保存配置').click();
            f.state.detailOverride = { ...f.state.vm, ...change };
            await button('确认保存').click();
            await expect(page.getByText(/虚拟机或节点身份已替换/).first()).toBeVisible();
            check(writes(f.state, '/config').length === 0, 'Submission revalidates ' + Object.keys(change)[0] + ' before PUT');
            f.state.detailOverride = undefined;
            await page.getByRole('region', { name: '虚拟机摘要', exact: true }).getByRole('button', { name: '刷新数据', exact: true }).click();
            await expect(button('保存配置')).toHaveCount(0);
            check(true, 'Observed identity replacement remains blocked until the detail page is reselected');
            await f.context.close();
        }

        f = await fixture();
        await page.locator('#edit-vm-cpu').fill('6'); await button('保存配置').click();
        const pendingIdentity = deferred(); f.state.detailGate = pendingIdentity;
        await button('确认保存').click();
        await expect.poll(() => f.state.detailGate).toBeUndefined();
        // Full hash navigation unmounts the old detail while its pre-submit identity GET is held.
        await page.evaluate(() => { window.location.hash = '/virtual-machines?node=node-a&nodeId=' + '6'.repeat(32); });
        await expect(page.getByLabel('搜索虚拟机')).toBeVisible();
        const delivered = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/vms/web-01'));
        pendingIdentity.resolve();
        await (await delivered).finished();
        await page.evaluate(() => new Promise(resolve => window.requestAnimationFrame(() => window.requestAnimationFrame(resolve))));
        check(writes(f.state, '/config').length === 0, 'Leaving during pre-submit identity validation prevents the subsequent mutation');
        await f.context.close();
        check(errors.length === 0, 'VM details scenarios have no uncaught browser errors');
        check(unexpected.length === 0, 'VM details scenarios stay within isolated UI/API fixtures');
        await writeFile(path.join(evidence, 'vm-details-report.json'), JSON.stringify({ verdict: 'PASS', observations, errors, unexpected, fixtureApi: true }, null, 2));
        return observations;
    } catch (error) {
        if (page && !page.isClosed()) await page.screenshot({ path: path.join(evidence, 'vm-details-failure.png'), fullPage: true });
        await writeFile(path.join(evidence, 'vm-details-report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, unexpected, fixtureApi: true }, null, 2));
        throw error;
    } finally { await Promise.all(contexts.map(context => context.close())); }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const root = fileURLToPath(new URL('../', import.meta.url));
    const server = await preview({ root, preview: { host: '127.0.0.1', port: 0, proxy: {} }, logLevel: 'error' });
    const browser = await chromium.launch();
    try { console.log(JSON.stringify({ verdict: 'PASS', observations: await verifyVmDetails(browser, new URL(server.resolvedUrls.local[0]).origin, path.join(root, 'test-results/browser')) }, null, 2)); }
    finally { await browser.close(); await server.close(); }
}
