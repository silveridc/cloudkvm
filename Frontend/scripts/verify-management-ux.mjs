/* global window, document, requestAnimationFrame */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));
const timestamp = '2026-12-23T08:00:00Z';
const record = (id, name) => ({ id, name, revision: 3, description: '', createdAt: timestamp, updatedAt: timestamp });
const actor = { id: 'actor-a', userName: 'admin', displayName: '管理员', role: 'administrator', roleRevision: 1, permissions: ['access.manage', 'audit.read', 'inventory.read', 'resources.manage'], allNodes: true, nodes: [], allIpPools: true, ipPoolIds: [], allImageVersions: true, imageVersionIds: [] };
const regions = Array.from({ length: 12 }, (_, i) => record('region-' + i, i === 0 ? '华东机房' : i === 1 ? '华南机房' : '备用区域 ' + i));
const groups = [{ ...record('group-east', '华东生产组'), regionId: 'region-0' }, { ...record('group-south', '华南生产组'), regionId: 'region-1' }, { ...record('group-none', '待归属组'), regionId: null }];
const nodes = ['node-east', 'node-south'].map((name, i) => ({ ...record('node-' + i, name), displayName: i ? '华南宿主' : '华东宿主', address: 'https://' + name + '.example.test:7226', regionId: 'region-' + i, groupId: i ? 'group-south' : 'group-east', enabled: true, maintenance: false, allowSelfSignedCertificate: false, rpcTokenConfigured: true, agentId: 'agent-' + i }));
const users = Array.from({ length: 13 }, (_, i) => ({ ...record('user-' + i, ''), ...actor, id: 'user-' + i, userName: 'reader-' + i, displayName: '运维用户 ' + i, role: 'reader', allNodes: false, nodes: ['node-east'], allIpPools: false, ipPoolIds: ['pool-east'], allImageVersions: false, imageVersionIds: ['image-ubuntu'], enabled: true }));
const roles = ['administrator', 'operator', 'reader'].map((name, i) => ({ ...record('role-' + i, name), displayName: ['管理员', '操作员', '只读用户'][i], permissions: ['vm.read'], builtIn: true }));
const gate = () => { let release; const promise = new Promise(resolve => { release = resolve; }); return { promise, release }; };

const harness = [
    "import '@douyinfe/semi-ui/lib/es/react19-adapter';",
    "import { StrictMode, useState } from 'react';",
    "import { createRoot } from 'react-dom/client';",
    "import { ConfigProvider } from './src/semi';",
    "import zhCN from '@douyinfe/semi-ui/lib/es/locale/source/zh_CN';",
    "import { ApiClient } from './src/api';",
    "import ResourcesPage from './src/pages/ResourcesPage';",
    "import AccessPage from './src/pages/AccessPage';",
    "import './src/styles.css';",
    'function Fixture() {',
    "const [props, configure] = useState({ mode: 'resources', section: 'regions', actor: " + JSON.stringify(actor) + ', canManage: true });',
    "const [api, setApi] = useState(() => new ApiClient('fixture-a'));",
    'window.identityChanges = window.identityChanges || [];',
    'window.configureManagement = next => { if (next.token) setApi(new ApiClient(next.token)); configure(previous => ({ ...previous, ...next })); };',
    'return <ConfigProvider locale={zhCN}><main className="workspace" style={{ display: "block", padding: 24, minHeight: "100dvh", maxWidth: 1440, margin: "auto" }}>',
    '{props.mode === "resources" ? <ResourcesPage {...props} api={api} onOpenNode={() => {}} /> : <AccessPage {...props} api={api} onIdentityChange={() => window.identityChanges.push(props.actor.id)} />}',
    '</main></ConfigProvider>;',
    '}',
    "createRoot(document.getElementById('root')).render(<StrictMode><Fixture /></StrictMode>);",
].join('\n');

// Renders real pages in an isolated dev server. Never builds or deploys.
export async function verifyManagementUx(browser, evidence) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const escaped = [];
    const contexts = [];
    const pending = [];
    let page;
    const modulePath = path.join(root, '__management_ux.tsx').replaceAll('\\', '/');
    const server = await createServer({
        configFile: false, root, base: '/ui/', logLevel: 'error',
        cacheDir: path.join(root, 'test-results', 'management-vite-cache-' + process.pid),
        plugins: [react(), {
            name: 'isolated-management-ux',
            resolveId(id) { if (id.endsWith('/__management_ux.tsx')) return modulePath; },
            load(id) { if (id === modulePath) return harness; },
            configureServer(dev) {
                dev.middlewares.use(async (request, response, next) => {
                    if (request.url?.split('?')[0] !== '/ui/__management_ux.html') return next();
                    response.setHeader('Content-Type', 'text/html');
                    response.end(await dev.transformIndexHtml(request.url, '<!doctype html><html lang="zh-CN"><head><meta name="viewport" content="width=device-width, initial-scale=1"></head><body theme-mode="light"><div id="root"></div><script type="module" src="/ui/__management_ux.tsx"></script></body></html>'));
                });
            },
        }],
        server: { host: '127.0.0.1', port: 0, hmr: false, proxy: {}, watch: null },
    });
    await server.listen();
    const origin = new URL(server.resolvedUrls.local[0]).origin;
    const observe = description => observations.push(description);
    const check = (condition, description) => { assert.ok(condition, description); observe(description); };
    const button = name => page.getByRole('button', { name: new RegExp('(?:^| )' + name + '$') });
    const dialog = () => page.locator('[role="dialog"][aria-modal="true"]');
    const configure = next => page.evaluate(next => window.configureManagement(next), next);
    const settled = () => page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const hold = () => { const deferred = gate(); pending.push(deferred); return deferred; };
    async function select(selector, option) {
        await page.locator(selector).click();
        await page.locator('.semi-select-option').filter({ hasText: new RegExp('^' + option + '$') }).click();
    }
    async function fixture(options = {}) {
        const context = await browser.newContext({ viewport: { width: 1280, height: 900 }, serviceWorkers: 'block' });
        contexts.push(context);
        const state = { regions: structuredClone(regions), groups: structuredClone(groups), nodes: structuredClone(nodes), users: structuredClone(users), roles: structuredClone(roles), reads: {}, calls: [], completed: [], failures: {}, gates: {}, writeGate: undefined, writeConflict: false, ...options };
        await context.route('**/*', async route => {
            const request = route.request();
            const url = new URL(request.url());
            if (url.origin !== origin) { escaped.push(request.url()); return route.abort(); }
            if (!url.pathname.startsWith('/api/')) return route.continue();
            const method = request.method();
            const suffix = url.pathname.replace('/api/v1/admin/', '');
            const body = request.postData() ? request.postDataJSON() : undefined;
            state.calls.push({ method, suffix, body, token: request.headers().authorization });
            const respond = async (data, status = 200, message = 'ok') => {
                await route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ code: status === 200 ? 200100 : 400100, message, data: data ?? {}, time: 0 }) }).catch(() => {});
                state.completed.push({ method, suffix, data });
            };
            if (method === 'GET') {
                const defaults = { 'resources/regions': state.regions, 'resources/nodegroups': state.groups, 'resources/nodes': state.nodes, 'access/users': state.users, 'access/roles': state.roles, audits: [] };
                if (!(suffix in defaults)) { escaped.push(suffix); return respond(null, 500, 'Unexpected API'); }
                const snapshot = structuredClone(state.reads[suffix] || defaults[suffix]);
                const failure = state.failures[suffix];
                if (state.gates[suffix]) await state.gates[suffix].promise;
                return failure ? respond(null, 503, failure) : respond(snapshot);
            }
            if (state.writeGate) await state.writeGate.promise;
            if (state.writeConflict) return respond(null, 409, '此记录已被其他管理员修改');
            if (suffix.endsWith('/check')) return respond({ checkedAt: timestamp, reachable: true, status: 'ok', message: '延迟连接检查已完成', latencyMs: 12, hostName: 'owned-host', agentVersion: '1.0', inventorySupported: true });
            if (suffix.startsWith('resources/') || suffix.startsWith('access/users')) return respond({ ...record('saved', body?.name || ''), ...body });
            escaped.push(suffix); return respond(null, 500, 'Unexpected mutation');
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/__management_ux.html');
        await expect(button('添加区域')).toBeVisible();
        return { state, context };
    }
    async function userPage() {
        await configure({ mode: 'access', section: 'administrators' });
        await expect(page.getByRole('gridcell', { name: '运维用户 0', exact: false }).first()).toBeVisible();
    }
    async function editFirstUser() {
        await page.getByRole('row').filter({ hasText: 'reader-0' }).getByRole('button', { name: /编辑$/ }).click();
        await expect(page.locator('#admin-user-name')).toHaveValue('reader-0');
    }
    try {
        let f = await fixture();
        await expect(page.getByRole('gridcell', { name: '华东机房', exact: true })).toBeVisible();
        await page.getByLabel('Page 2', { exact: true }).click();
        await page.getByRole('textbox', { name: '搜索区域', exact: true }).fill('华东');
        await expect(page.getByRole('gridcell', { name: '华东机房', exact: true })).toBeVisible();
        await expect(page.getByRole('status')).toContainText('匹配 1 / 12');
        observe('Searching from page 2 resets pagination and reports matching and total resource counts');
        await page.getByRole('textbox', { name: '搜索区域', exact: true }).fill('不存在的区域');
        await expect(page.getByText('没有匹配的区域', { exact: true })).toBeVisible();
        await button('清除筛选').click();
        await expect(page.getByRole('gridcell', { name: '华东机房', exact: true })).toBeVisible();
        observe('Empty search results offer a working clear action');
        await page.getByRole('textbox', { name: '搜索区域', exact: true }).fill('   ');
        await expect(page.getByRole('status')).toContainText('共 12');
        await expect(button('清除筛选')).toHaveCount(0);
        observe('Whitespace-only search shares empty-query result counts and empty-state semantics');

        const refreshGate = hold(); f.state.gates['resources/regions'] = refreshGate;
        await button('刷新数据').click();
        await expect(page.getByRole('status')).toContainText('正在刷新');
        await expect(page.getByRole('gridcell', { name: '华东机房', exact: true })).toBeVisible();
        refreshGate.release(); delete f.state.gates['resources/regions'];
        await expect(page.getByRole('status')).toContainText('共 12');
        f.state.failures['resources/regions'] = '区域目录暂时不可用';
        await button('刷新数据').click();
        await expect(page.getByText('区域目录暂时不可用', { exact: true })).toBeVisible();
        await expect(page.getByRole('status')).toContainText('上次加载');
        observe('Refresh preserves the list while explicitly distinguishing in-flight and failed refreshes');
        await page.getByRole('textbox', { name: '搜索区域', exact: true }).fill('');
        await page.getByLabel('Page 2', { exact: true }).click();
        const failedRefresh = page.waitForResponse(response => response.url().endsWith('/resources/regions') && response.status() === 503);
        await button('刷新数据').click();
        await failedRefresh;
        await expect(page.getByRole('status')).toContainText('上次加载');
        await expect(page.getByLabel('Page 2', { exact: true })).toHaveAttribute('aria-current', 'page');
        await expect(page.getByRole('gridcell', { name: '备用区域 10', exact: true })).toBeVisible();
        observe('Failed source refresh preserves page 2 and its rows instead of resetting pagination or reporting an empty directory');
        delete f.state.failures['resources/regions'];

        await configure({ section: 'nodes' });
        await expect(button('添加节点')).toBeEnabled();
        await button('添加节点').click();
        await select('#managed-node-region', '华东机房');
        await page.locator('#managed-node-group').click();
        await expect(page.locator('.semi-select-option').filter({ hasText: /^华东生产组$/ })).toBeVisible();
        await expect(page.locator('.semi-select-option').filter({ hasText: /^华南生产组$/ })).toHaveCount(0);
        await page.locator('.semi-select-option').filter({ hasText: /^华东生产组$/ }).click();
        await select('#managed-node-region', '华南机房');
        await expect(page.locator('#managed-node-group')).toContainText('未分配节点组');
        await select('#managed-node-group', '华南生产组');
        await page.locator('#managed-node-name').fill('new-node');
        await page.locator('#managed-node-display-name').fill('新宿主');
        await page.locator('#managed-node-address').fill('https://new-node.example.test:7226');
        await page.locator('#managed-node-token').fill('fixture-rpc-secret');
        f.state.writeGate = hold();
        await button('保存节点').click();
        await expect(page.locator('#managed-node-address')).toBeDisabled();
        await expect(button('取消')).toBeDisabled();
        await page.keyboard.press('Escape');
        await expect(dialog()).toBeVisible();
        const nodeWrite = f.state.calls.find(call => call.method === 'POST' && call.suffix === 'resources/nodes');
        check(nodeWrite?.body.regionId === 'region-1' && nodeWrite.body.groupId === 'group-south', 'Region changes clear incompatible groups; choices and submitted IDs stay consistent');
        check(f.state.calls.filter(call => call.method === 'POST' && call.suffix === 'resources/nodes').length === 1, 'Node save locks fields, cancel and Escape during one in-flight mutation');
        f.state.writeGate.release(); f.state.writeGate = undefined;
        await expect(dialog()).toHaveCount(0);

        await page.getByLabel('按区域筛选节点', { exact: true }).click();
        await page.locator('.semi-select-option').filter({ hasText: /^华东机房$/ }).click();
        f.state.regions = f.state.regions.filter(region => region.id !== 'region-0');
        await button('刷新数据').click();
        await expect(page.getByText('原筛选区域已不存在，现显示全部区域。', { exact: true })).toBeVisible();
        await expect(page.getByRole('gridcell', { name: '华南宿主', exact: false })).toBeVisible();
        observe('Removing the selected region during refresh recovers the full node list instead of a false empty state');

        f.state.writeGate = hold();
        await button('检查节点 node-east 连接').click();
        await expect.poll(() => f.state.calls.filter(call => call.suffix.endsWith('/check')).length).toBe(1);
        await configure({ actor: { ...actor, id: 'actor-b' } });
        const checkResponse = page.waitForResponse(response => response.url().endsWith('/check'));
        f.state.writeGate.release(); f.state.writeGate = undefined;
        await checkResponse; await settled();
        await expect(button('检查节点 node-east 连接')).toBeEnabled();
        await expect(page.getByText('连接检查 · node-east', { exact: true })).toHaveCount(0);
        observe('A connection check completing after an actor switch cannot publish the old actor result');
        await f.context.close();

        f = await fixture({ failures: { 'resources/regions': '目录离线' } });
        await expect(page.getByText('区域加载失败', { exact: true })).toBeVisible();
        delete f.state.failures['resources/regions'];
        await button('刷新数据').click();
        await expect(page.getByRole('gridcell', { name: '华东机房', exact: true })).toBeVisible();
        observe('Initial load failure renders a useful state and refresh recovers the directory');
        f.state.failures['access/users'] = '账号目录离线';
        f.state.failures['access/roles'] = '角色目录离线';
        await configure({ mode: 'access', section: 'administrators' });
        await expect(page.getByText('用户加载失败', { exact: true })).toBeVisible();
        await expect(page.getByText('角色加载失败', { exact: true })).toBeVisible();
        await expect(page.getByText('暂无管理用户', { exact: true })).toHaveCount(0);
        await expect(page.getByText('暂无角色', { exact: true })).toHaveCount(0);
        observe('Initial account and role read failures are not presented as empty datasets');
        await f.context.close();

        f = await fixture(); await userPage();
        await page.getByLabel('Page 2', { exact: true }).click();
        await page.getByRole('textbox', { name: '搜索管理用户', exact: true }).fill('reader-0');
        await expect(page.getByRole('status')).toContainText('匹配 1 / 13');
        await editFirstUser();
        await expect(button('保存用户')).toBeEnabled();
        await page.screenshot({ path: path.join(evidence, 'management-account-desktop.png'), fullPage: false, animations: 'disabled' });
        observe('Account search resets pagination; its editor separates identity, role and resource scopes');
        await page.locator('#admin-display-name').fill('更新显示名称');
        f.state.writeGate = hold();
        await button('保存用户').click();
        await expect(page.locator('#admin-display-name')).toBeDisabled();
        await expect(page.locator('#admin-node-scope')).toBeDisabled();
        await expect(button('取消')).toBeDisabled();
        await page.keyboard.press('Escape'); await expect(dialog()).toBeVisible();
        const userWrite = f.state.calls.find(call => call.method === 'PUT' && call.suffix === 'access/users/user-0');
        check(userWrite?.body.role === 'reader' && userWrite.body.revision === 3 && userWrite.body.allNodes === false && userWrite.body.nodes[0] === 'node-east' && userWrite.body.ipPoolIds[0] === 'pool-east' && userWrite.body.imageVersionIds[0] === 'image-ubuntu' && !('password' in userWrite.body), 'Save preserves role, revision and three resource scopes and omits an unchanged password');
        await configure({ actor: { ...actor, id: 'actor-b' } });
        await button('添加用户').click();
        await page.locator('#admin-user-name').fill('new-session-draft');
        const savedResponse = page.waitForResponse(response => response.request().method() === 'PUT' && response.url().endsWith('/access/users/user-0'));
        f.state.writeGate.release(); f.state.writeGate = undefined;
        await savedResponse; await settled();
        await expect.poll(() => page.evaluate(() => window.identityChanges.length)).toBe(0);
        await expect(page.locator('#admin-user-name')).toHaveValue('new-session-draft');
        observe('Late account-save completion cannot close a new identity draft or invoke identity callbacks');
        await button('取消').click();

        await editFirstUser();
        f.state.writeConflict = true;
        await button('保存用户').click();
        await expect(page.getByText(/请刷新用户列表并重新打开/)).toBeVisible();
        await expect(button('保存用户')).toBeDisabled();
        await expect(page.locator('#admin-display-name')).toBeDisabled();
        await button('刷新列表并关闭').click();
        await expect(dialog()).toHaveCount(0);
        observe('Revision conflicts lock the stale account editor and provide refresh-and-close recovery');
        f.state.writeConflict = false;

        const roleGate = hold(); f.state.gates['access/roles'] = roleGate;
        await button('添加用户').click();
        await expect(button('保存用户')).toBeDisabled();
        await expect(page.getByText('正在加载可用角色…', { exact: true })).toBeVisible();
        roleGate.release(); delete f.state.gates['access/roles'];
        await expect(button('保存用户')).toBeEnabled();
        observe('The account editor waits for role choices before allowing a save');
        await configure({ token: 'fixture-b' });
        await expect(dialog()).toHaveCount(0);
        await expect.poll(() => f.state.calls.filter(call => call.suffix === 'access/users' && call.token === 'Bearer fixture-b').length).toBeGreaterThan(0);
        observe('Replacing the API client for the same actor drops drafts and reloads through the new session');

        await editFirstUser();
        await page.setViewportSize({ width: 390, height: 700 });
        await page.evaluate(() => document.body.setAttribute('theme-mode', 'dark'));
        const modal = await page.locator('.management-dialog .semi-modal-content').boundingBox();
        const footer = await page.locator('.management-dialog .semi-modal-footer').boundingBox();
        check(modal.x >= 0 && modal.x + modal.width <= 391 && modal.y >= 0 && footer.y + footer.height <= 701, 'Dark 390px account editor keeps its title and action footer inside the viewport');
        check(await page.locator('.management-dialog .semi-modal-body').evaluate(element => element.scrollHeight > element.clientHeight), 'Long account form scrolls internally while its action footer stays visible');
        await button('保存用户').focus();
        await page.screenshot({ path: path.join(evidence, 'management-account-mobile-dark.png'), fullPage: false, animations: 'disabled' });
        await page.locator('#admin-display-name').fill('');
        await page.locator('.management-dialog .semi-modal-body').evaluate(element => { element.scrollTop = element.scrollHeight; });
        await button('保存用户').click();
        await expect(page.getByText('显示名称应为 1–256 个非控制字符。', { exact: true })).toBeVisible();
        await expect.poll(() => page.locator('.management-dialog .semi-modal-body').evaluate(element => element.scrollTop)).toBe(0);
        observe('Submitting at the bottom of a long account editor scrolls the validation error into view');
        await button('取消').click();
        check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Account and role tables scroll internally without overflowing the mobile page');
        await configure({ mode: 'resources', section: 'nodes' });
        await expect(button('添加节点')).toBeEnabled();
        check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Node search, region filter and table fit the mobile viewport');
        await page.screenshot({ path: path.join(evidence, 'management-nodes-mobile-dark.png'), fullPage: false, animations: 'disabled' });
        await button('添加节点').click();
        await page.locator('.management-dialog .semi-modal-body').evaluate(element => { element.scrollTop = element.scrollHeight; });
        await button('保存节点').click();
        await expect(page.getByText('节点标识应为 1–63 个字母、数字、点、下划线或短横线，并以字母或数字开头。', { exact: true })).toBeVisible();
        await expect.poll(() => page.locator('.management-dialog .semi-modal-body').evaluate(element => element.scrollTop)).toBe(0);
        observe('ResourceDialog also reveals validation errors at the top after a bottom-of-form submission');
        await f.context.close();

        f = await fixture(); await userPage();
        f.state.gates['access/users'] = hold();
        f.state.reads['access/users'] = [{ ...users[0], displayName: '旧身份延迟数据' }];
        await page.getByRole('button', { name: '刷新数据', exact: true }).first().click();
        await expect.poll(() => f.state.calls.filter(call => call.method === 'GET' && call.suffix === 'access/users').length).toBeGreaterThan(1);
        const oldRead = f.state.gates['access/users']; delete f.state.gates['access/users'];
        f.state.reads['access/users'] = [{ ...users[0], displayName: '新身份用户清单' }];
        await configure({ actor: { ...actor, id: 'actor-c' } });
        await expect(page.getByRole('gridcell', { name: '新身份用户清单', exact: false })).toBeVisible();
        oldRead.release();
        await expect.poll(() => f.state.completed.some(call => call.suffix === 'access/users' && call.data?.[0]?.displayName === '旧身份延迟数据')).toBe(true);
        await settled();
        await expect(page.getByRole('gridcell', { name: '旧身份延迟数据', exact: false })).toHaveCount(0);
        observe('Old delayed user-list responses cannot replace the new identity list');
        await configure({ actor: { ...actor, id: 'reader', role: 'reader', permissions: [] } });
        await expect(page.getByText('无访问权限', { exact: true })).toBeVisible();
        await expect(button('添加用户')).toHaveCount(0);
        observe('Permission changes remove management controls immediately without changing role or scope rules');
        await f.context.close();

        check(errors.length === 0 && escaped.length === 0, 'Chromium scenarios have no uncaught page errors or network/API escapes');
        await writeFile(path.join(evidence, 'management-ux-report.json'), JSON.stringify({ verdict: 'PASS', sourceDevServer: true, observations, errors, escaped }, null, 2));
        return observations;
    } catch (error) {
        if (page && !page.isClosed()) await page.screenshot({ path: path.join(evidence, 'management-ux-failure.png'), fullPage: true });
        await writeFile(path.join(evidence, 'management-ux-report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, escaped }, null, 2));
        throw error;
    } finally {
        pending.forEach(deferred => deferred.release());
        await Promise.all(contexts.map(context => context.close()));
        await server.close();
    }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const browser = await chromium.launch();
    try { console.log(JSON.stringify({ verdict: 'PASS', observations: await verifyManagementUx(browser, path.join(root, 'test-results/browser')) }, null, 2)); }
    finally { await browser.close(); }
}
