/* global document, window */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import { preview } from 'vite';

const prefix = '/api/v1/admin';
const nodeId = '6'.repeat(32);
const agentId = '77777777-7777-4777-8777-777777777777';
const stamp = '2026-12-22T12:00:00Z';
const permissions = ['nodes.read', 'inventory.read', 'vm.read', 'vm.configure', 'vm.power', 'operation.read'];
const admin = { id: '1'.repeat(32), userName: 'maintenance-admin', displayName: '运维管理员', role: 'administrator', roleRevision: 0, permissions, allNodes: true, nodes: [], allIpPools: true, ipPoolIds: [], allImageVersions: true, imageVersionIds: [] };
const baseVm = { nodeId, metadata: { displayName: 'Web', notes: '', revision: 0 }, name: 'web-01', uuid: '11111111-1111-4111-8111-111111111111', state: 'running', memoryMiB: 4096, virtualCpuCount: 2, persistent: true, id: 1 };
const secondVm = { ...baseVm, name: 'db-02', uuid: '22222222-2222-4222-8222-222222222222', metadata: { ...baseVm.metadata, displayName: 'Database' } };
const thirdVm = { ...baseVm, name: 'unselected-03', uuid: '33333333-3333-4333-8333-333333333333' };
const defaultPolicy = { name: baseVm.name, uuid: baseVm.uuid, revision: 'a'.repeat(64), deleteProtection: false, autoStart: false, startupOrder: 20, startupDelaySeconds: 5, shutdownTimeoutSeconds: 60 };
const defaultLimits = { name: baseVm.name, uuid: baseVm.uuid, nodeId, agentId, revision: 'b'.repeat(64), configOnly: false, interfaces: [{ interfaceMac: '52:54:00:12:34:56', inboundMbps: 8.003584, outboundMbps: 0, inboundKiBPerSecond: 977, outboundKiBPerSecond: 0 }], disks: [{ diskTarget: 'vda', totalBytesPerSecond: 0, readBytesPerSecond: 0, writeBytesPerSecond: 0, totalIops: 0, readIops: 0, writeIops: 0 }] };
const envelope = data => ({ code: 200100, message: '成功', data: data ?? {}, time: 0 });

export async function verifyMaintenance(browser, origin, evidence) {
    const observations = [];
    const errors = [];
    const escaped = [];
    const contexts = [];
    let page;
    const check = (condition, description) => { assert.ok(condition, description); observations.push(description); };
    const record = description => observations.push(description);
    async function fixture(options = {}) {
        const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 }, serviceWorkers: 'block' });
        contexts.push(context);
        const state = { actor: structuredClone(admin), vms: structuredClone([baseVm, secondVm, thirdVm]), policy: structuredClone(defaultPolicy), limits: structuredClone(defaultLimits), maintenance: false, policyConflict: false, limitsConflict: false, badPolicy: false, badLimits: false, badDetail: false, policyMissing: false, diagnosticsError: false, delayedPolicy: false, cancelConflict: false, polls: 0, calls: [], operation: { id: 'op-maintenance', node: 'node-a', type: 'vm.power', status: 'queued', actor: admin, target: 'node-a/web-01', createdAt: stamp }, ...options };
        await context.addInitScript(() => window.sessionStorage.setItem('kvmcontrol.tab-token', 'maintenance-fixture-token'));
        await context.route('**/*', async route => {
            const request = route.request();
            const url = new URL(request.url());
            if (url.origin !== origin) { escaped.push(request.url()); return route.abort(); }
            if (url.pathname.startsWith('/ui/')) return route.continue();
            if (!url.pathname.startsWith(prefix + '/')) { escaped.push(request.url()); return route.abort(); }
            const method = request.method();
            const body = request.postData() ? request.postDataJSON() : undefined;
            state.calls.push({ path: url.pathname, query: Object.fromEntries(url.searchParams), method, body, key: request.headers()['idempotency-key'] });
            const ok = (data, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(envelope(data)) });
            const fail = (status, message) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ code: 400100, message, data: {}, time: 0 }) });
            const suffix = url.pathname.slice(prefix.length);
            if (suffix === '/auth/me') return ok({ actor: state.actor });
            if (suffix === '/clusters') return ok([{ node: 'node-a', online: true, lastSeen: stamp, virtualMachines: { count: 3 } }]);
            if (suffix === '/resources/nodes') return ok([{ id: nodeId, revision: 0, name: 'node-a', displayName: 'Fixture node', address: 'https://fixture.invalid', agentId, enabled: true, maintenance: state.maintenance, rpcTokenConfigured: true, createdAt: stamp, updatedAt: stamp }]);
            if (suffix === '/resources/regions' || suffix === '/resources/nodegroups') return ok([]);
            if (suffix.endsWith('/operations/page')) return ok({ items: [state.operation], hasMore: false, scanLimitReached: false });
            if (suffix.endsWith('/operations/op-maintenance/cancel')) {
                if (state.cancelConflict) { state.operation.status = 'running'; return fail(409, 'notQueued'); }
                state.operation.status = 'cancelled'; state.operation.completedAt = stamp;
                return ok(state.operation);
            }
            if (suffix.endsWith('/operations/op-maintenance')) { state.polls++; return ok(state.operation); }
            if (suffix.endsWith('/vms/power/batch')) {
                state.operation = { ...state.operation, type: 'vm.power.batch', status: 'queued', result: null };
                return ok(state.operation, 202);
            }
            if (suffix.endsWith('/vms')) return ok(state.vms);
            if (suffix.endsWith('/policy')) {
                if (method === 'GET') {
                    if (state.delayedPolicy) await new Promise(resolve => setTimeout(resolve, 500));
                    return ok(state.policyMissing ? { name: baseVm.name, uuid: baseVm.uuid } : { ...state.policy, ...(state.badPolicy ? { uuid: thirdVm.uuid } : {}) });
                }
                if (state.policyConflict) return fail(409, '策略版本冲突');
                assert.equal(body.expectedUuid, baseVm.uuid); assert.equal(body.revision, state.policy.revision);
                state.policy = { ...state.policy, ...body, revision: 'c'.repeat(64) };
                return ok(state.policy);
            }
            if (suffix.endsWith('/limits')) {
                assert.equal(url.searchParams.get('uuid'), baseVm.uuid);
                if (method === 'GET') return ok({ ...state.limits, ...(state.badLimits ? { nodeId: 'bad-node' } : {}) });
                if (state.limitsConflict) return fail(409, '限速版本冲突');
                assert.equal(body.expectedUuid, baseVm.uuid); assert.equal(body.revision, state.limits.revision);
                state.limits.revision = 'd'.repeat(64);
                return ok({ limits: state.limits, persistentApplied: true, liveApplied: false, liveMessage: '运行实例暂不可用，持久限速已保存。' });
            }
            if (suffix.endsWith('/config')) return ok({ name: baseVm.name, running: true, state: 'running', configOnly: state.vms[0].configOnly || false, persistentVirtualCpuCount: 2, persistentMemoryMiB: 4096, liveVirtualCpuCount: 2, liveMemoryMiB: 4096 });
            if (suffix.endsWith('/vms/web-01')) return ok({ ...state.vms[0], ...(state.badDetail ? { uuid: thirdVm.uuid } : {}) });
            if (suffix.endsWith('/diagnostics')) {
                if (state.diagnosticsError) return fail(503, '诊断暂不可用');
                return ok({ node: 'node-a', observedAt: stamp, minutes: Number(url.searchParams.get('minutes')), lines: Number(url.searchParams.get('lines')), systemdStatus: 'unavailable', journalStatus: 'available', truncated: true,
                    units: ['libvirtd.service', 'virtqemud.service', 'virtnetworkd.service', 'websockify.service'].map(unit => ({ unit, availability: 'unavailable', loadState: 'unknown', activeState: 'unknown', subState: 'unknown', message: 'PRIVATE-UNIT-MESSAGE' })),
                    journal: [{ timestamp: stamp, unit: 'libvirtd.service', priority: 3, category: 'error', message: 'PRIVATE-JOURNAL-MESSAGE' }, { timestamp: stamp, unit: 'websockify.service', category: 'unknown' }], message: 'PRIVATE-TOP-MESSAGE' });
            }
            escaped.push(method + ' ' + suffix); return fail(500, 'Unexpected fixture request');
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        const open = async hash => { await page.goto(origin + '/ui/#/' + hash); await expect(page.getByRole('navigation', { name: '主导航' })).toBeVisible(); };
        const details = async () => { await open('virtual-machines/' + baseVm.uuid + '?node=node-a&nodeId=' + nodeId); await expect(page.locator('.vm-details h1')).toBeVisible(); };
        const panel = async () => { await details(); await page.getByRole('tab', { name: '运维策略与限速', exact: true }).click(); };
        return { state, context, open, details, panel };
    }
    const writes = (state, suffix) => state.calls.filter(call => call.method !== 'GET' && call.path.endsWith(suffix));
    const reads = (state, suffix) => state.calls.filter(call => call.method === 'GET' && call.path.endsWith(suffix));
    const button = name => page.getByRole('button', { name, exact: true });
    const checkBox = async name => { const control = page.getByRole('checkbox', { name, exact: true }); await control.focus(); await control.press('Space'); await expect(control).toBeChecked(); };
    try {
        let f = await fixture();
        await f.details();
        check(reads(f.state, '/policy').length === 0 && reads(f.state, '/limits').length === 0, 'VM maintenance tab issues no policy or limits requests before activation');
        await page.getByRole('tab', { name: '运维策略与限速', exact: true }).click();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        await expect(page.getByLabel('VM 资源限速')).toContainText('8.003584');
        await checkBox('删除保护');
        await checkBox('宿主启动时自动启动');
        await page.locator('#policy-startupOrder').fill('999'); await page.locator('#policy-startupDelaySeconds').fill('300'); await page.locator('#policy-shutdownTimeoutSeconds').fill('600');
        await button('保存运维策略').click(); await expect(page.getByText('运维策略已保存。', { exact: true })).toBeVisible();
        const policyWrite = writes(f.state, '/policy')[0].body;
        check(policyWrite.expectedUuid === baseVm.uuid && policyWrite.revision === defaultPolicy.revision && policyWrite.autoStart && policyWrite.deleteProtection && policyWrite.startupOrder === 999 && policyWrite.startupDelaySeconds === 300 && policyWrite.shutdownTimeoutSeconds === 600, 'Policy save pins expectedUuid and revision and includes all reviewed policy settings');
        await page.locator('#limits-inboundMbps').fill('100');
        await page.locator('#limits-totalIops').fill('0'); await page.locator('#limits-readIops').fill('200');
        await checkBox('同时尝试应用运行限速');
        await button('保存资源限速').click();
        await expect(page.getByText('持久限速：已生效 · 运行限速：未应用', { exact: true })).toBeVisible();
        const limitWrite = writes(f.state, '/limits')[0].body;
        check(limitWrite.expectedUuid === baseVm.uuid && limitWrite.revision === defaultLimits.revision && limitWrite.interfaceMac === defaultLimits.interfaces[0].interfaceMac && limitWrite.diskTarget === 'vda' && limitWrite.inboundMbps === 100 && limitWrite.totalIops === 0 && limitWrite.readIops === 200 && limitWrite.applyLive && !('outboundMbps' in limitWrite) && !('writeIops' in limitWrite), 'Limits preserve omitted fields, explicitly clear zero, pin selectors and UUID/revision, and show persistent/live partial success independently');
        await page.setViewportSize({ width: 390, height: 844 });
        await page.getByRole('button', { name: '切换主题' }).click();
        await expect(page.locator('body')).toHaveAttribute('theme-mode', 'dark');
        check(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth + 1), 'Maintenance forms fit a 390px viewport in dark theme');
        await page.screenshot({ path: path.join(evidence, 'maintenance-mobile-dark.png'), fullPage: true });
        await f.context.close();

        f = await fixture({ limits: { ...structuredClone(defaultLimits), interfaces: [...structuredClone(defaultLimits.interfaces), { ...defaultLimits.interfaces[0], interfaceMac: '52:54:00:12:34:58' }], disks: [...structuredClone(defaultLimits.disks), { ...defaultLimits.disks[0], diskTarget: 'vdb' }] } }); await f.panel();
        await page.locator('#limits-mac').click(); await page.getByRole('option').filter({ hasText: '52:54:00:12:34:58' }).click();
        await expect(page.locator('#limits-mac')).toContainText('52:54:00:12:34:58');
        await page.locator('#limits-disk').click(); await page.getByRole('option').filter({ hasText: 'vdb' }).click(); await expect(page.locator('#limits-disk')).toContainText('vdb');
        await page.locator('#limits-outboundMbps').fill('0'); await page.locator('#limits-writeIops').fill('1000'); await button('保存资源限速').click();
        await expect(page.getByText('持久限速：已生效 · 运行限速：未应用', { exact: true })).toBeVisible();
        const selectedDevices = writes(f.state, '/limits')[0].body;
        check(selectedDevices.interfaceMac === '52:54:00:12:34:58' && selectedDevices.diskTarget === 'vdb' && selectedDevices.outboundMbps === 0 && selectedDevices.writeIops === 1000, 'Multiple-device limits bind the explicitly selected MAC and disk target, including zero clearing'); await f.context.close();

        f = await fixture({ policyConflict: true, limitsConflict: true }); await f.panel();
        await page.locator('#policy-startupOrder').fill('31'); await button('保存运维策略').click();
        await expect(page.getByText(/策略版本冲突，已保留草稿/)).toBeVisible(); await expect(button('保存运维策略')).toBeDisabled();
        await expect(page.locator('#policy-startupOrder')).toHaveValue('31');
        f.state.policyConflict = false; f.state.policy.revision = 'e'.repeat(64);
        await button('丢弃草稿并重读策略').click(); await expect(page.locator('#policy-startupOrder')).toHaveValue('20');
        await button('保存运维策略').click(); await expect(page.getByText('运维策略已保存。', { exact: true })).toBeVisible();
        check(writes(f.state, '/policy').at(-1).body.revision === 'e'.repeat(64), 'Policy conflict preserves the draft and blocks retry until explicit discard/reload supplies the current revision');
        await page.locator('#limits-writeBytesPerSecond').fill('1048576'); await button('保存资源限速').click();
        await expect(page.getByText(/限速版本冲突，已保留草稿/)).toBeVisible(); await expect(button('保存资源限速')).toBeDisabled();
        check(writes(f.state, '/limits').length === 1, 'Limits conflict blocks stale resubmission'); await f.context.close();

        for (const option of ['badPolicy', 'policyMissing', 'badLimits', 'badDetail']) {
            f = await fixture({ [option]: true }); await f.details();
            if (option === 'badDetail') { await expect(page.getByRole('tab', { name: '运维策略与限速', exact: true })).toBeDisabled(); }
            else { await page.getByRole('tab', { name: '运维策略与限速', exact: true }).click(); await expect(page.locator('.error-notice').first()).toBeVisible(); if (option === 'badLimits') await expect(button('保存资源限速')).toHaveCount(0); else await expect(button('保存运维策略')).toHaveCount(0); }
            check(writes(f.state, '/policy').length === 0 && writes(f.state, '/limits').length === 0, option + ' refuses incomplete or mismatched identity data without mutation'); await f.context.close();
        }
        f = await fixture({ limits: { ...structuredClone(defaultLimits), configOnly: true }, vms: [{ ...baseVm, configOnly: true }] }); await f.panel();
        await expect(page.getByText('仅配置接管虚拟机不开放限速写入。', { exact: true })).toBeVisible(); await expect(button('保存资源限速')).toHaveCount(0);
        await expect(page.locator('#limits-inboundMbps')).toHaveCount(0); record('configOnly VMs expose no writable bandwidth or disk limit inputs'); await f.context.close();
        f = await fixture({ maintenance: true }); await f.panel();
        await expect(button('保存运维策略')).toHaveCount(0); await expect(button('保存资源限速')).toHaveCount(0);
        record('Maintenance node allows viewing policy/limits while hiding mutation actions'); await f.context.close();
        f = await fixture({ actor: { ...admin, role: 'reader', permissions: ['nodes.read', 'vm.read', 'operation.read', 'inventory.read'] } }); await f.panel();
        await expect(button('保存运维策略')).toHaveCount(0); await expect(button('保存资源限速')).toHaveCount(0); record('Reader sees read-only maintenance information'); await f.context.close();

        f = await fixture(); await f.open('virtual-machines?node=node-a');
        await expect(button('批量电源操作')).toBeDisabled();
        await checkBox('选择虚拟机 web-01');
        await checkBox('选择虚拟机 db-02');
        await page.getByLabel('搜索虚拟机').fill('web-01'); await button('批量电源操作').click();
        await expect(page.getByLabel('批量电源确认名单')).toContainText('web-01'); await expect(page.getByLabel('批量电源确认名单')).toContainText('db-02');
        await expect(page.getByLabel('批量电源确认名单')).not.toContainText('unselected-03');
        await button('提交所选虚拟机').click(); await expect(page.getByRole('heading', { name: '批量电源操作', exact: true })).toBeVisible();
        const batch = writes(f.state, '/vms/power/batch')[0];
        check(batch.key && batch.body.action === 'start' && batch.body.targets.length === 2 && batch.body.targets.every(target => [baseVm.uuid, secondVm.uuid].includes(target.uuid)), 'Batch start submits only explicitly selected UUID/name pairs, retains hidden selected rows, and includes an idempotency key');
        await expect(page.getByText('排队中', { exact: true }).first()).toBeVisible(); await expect(page.getByText('请求已受理，请在操作记录中查看执行结果。', { exact: true })).toBeVisible();
        f.state.operation = { ...f.state.operation, status: 'succeeded', result: { results: [{ name: baseVm.name, uuid: baseVm.uuid, status: 'succeeded', message: 'Started' }, { name: secondVm.name, uuid: secondVm.uuid, status: 'failed', message: 'Identity changed' }] } };
        await expect(page.getByLabel('批量电源逐台结果')).toContainText('Identity changed');
        record('202 batch acceptance remains queued until polling returns a terminal operation and independently rendered per-VM failures'); await f.context.close();
        f = await fixture(); await f.open('virtual-machines?node=node-a'); await checkBox('选择虚拟机 db-02'); await button('批量电源操作').click();
        await page.locator('#batch-power-action').click(); await expect(page.getByRole('option')).toHaveCount(2); await page.getByRole('option').filter({ hasText: '按策略逆序正常关机' }).click(); await expect(page.locator('#batch-power-action')).toContainText('按策略逆序正常关机'); await button('提交所选虚拟机').click();
        await expect(page.getByRole('heading', { name: '批量电源操作', exact: true })).toBeVisible();
        check(writes(f.state, '/vms/power/batch')[0].body.action === 'shutdown' && writes(f.state, '/vms/power/batch')[0].body.targets.length === 1, 'Batch shutdown offers only graceful shutdown and sends exactly the confirmation list: ' + JSON.stringify(writes(f.state, '/vms/power/batch')[0].body)); await f.context.close();

        f = await fixture(); await f.open('operations/op-maintenance?node=node-a'); await button('取消排队任务').click(); await button('确认取消排队任务').click();
        await expect(page.getByText('排队任务已取消，尚未开始执行。请以业务记录核对资源状态。', { exact: true })).toBeVisible();
        await expect(button('取消排队任务')).toHaveCount(0); const polls = f.state.polls;
        await page.waitForTimeout(2200); check(f.state.polls === polls && writes(f.state, '/cancel').length === 1, 'Queued cancellation reaches Cancelled terminal state and stops operation polling'); await f.context.close();
        f = await fixture({ cancelConflict: true }); await f.open('operations/op-maintenance?node=node-a'); await button('取消排队任务').click(); await button('确认取消排队任务').click();
        await expect(page.getByText(/任务状态已变化，当前不能取消/)).toBeVisible(); await expect(button('取消排队任务')).toHaveCount(0);
        record('Cancellation racing with execution surfaces 409 and refreshes Running without claiming rollback'); await f.context.close();
        f = await fixture({ actor: { ...admin, id: '2'.repeat(32), role: 'operator' }, operation: { id: 'op-maintenance', node: 'node-a', type: 'vm.power', status: 'queued', actor: { ...admin, id: '2'.repeat(32), role: 'operator' }, createdAt: stamp } });
        await f.open('operations/op-maintenance?node=node-a'); await button('取消排队任务').click(); await button('确认取消排队任务').click();
        await expect(page.getByText('排队任务已取消，尚未开始执行。请以业务记录核对资源状态。', { exact: true })).toBeVisible(); record('Original operator with the action permission can cancel their own queued operation'); await f.context.close();
        const restricted = [
            { operation: { id: 'op-maintenance', node: 'node-a', type: 'vm.power', status: 'running', actor: admin, createdAt: stamp } },
            { operation: { id: 'op-maintenance', node: 'node-a', type: 'vm.provision', status: 'queued', actor: admin, createdAt: stamp } },
            { operation: { id: 'op-maintenance', node: 'node-a', type: 'images.upload', status: 'queued', actor: admin, createdAt: stamp } },
            { actor: { ...admin, id: '2'.repeat(32), role: 'operator' } },
            { actor: { ...admin, permissions: ['nodes.read', 'operation.read'] } },
        ];
        for (const options of restricted) { f = await fixture(options); await f.open('operations/op-maintenance?node=node-a'); await expect(page.getByRole('heading', { name: '执行时间线' })).toBeVisible(); await expect(button('取消排队任务')).toHaveCount(0); check(writes(f.state, '/cancel').length === 0, 'Cancellation remains hidden for ' + (options.operation?.type || options.actor?.role || 'restricted') + ' ' + (options.operation?.status || 'permissions/ownership')); await f.context.close(); }

        f = await fixture({ maintenance: true }); await f.open('nodes?node=node-a');
        check(reads(f.state, '/diagnostics').length === 0, 'Node directory never preloads host diagnostics');
        await button('宿主诊断').click(); await expect(page.getByLabel('宿主诊断')).toContainText('不可用');
        await expect(page.getByLabel('宿主诊断')).toContainText('结果已截断');
        check(!/PRIVATE-.*-MESSAGE/.test(await page.locator('body').innerText()), 'Host diagnostics render allowlisted structure and ignore injected raw message fields');
        check(reads(f.state, '/diagnostics')[0].query.minutes === '15' && reads(f.state, '/diagnostics')[0].query.lines === '100', 'Builtin administrator can read maintenance-node diagnostics with 15-minute/100-line defaults');
        await page.locator('#diagnostics-minutes').fill('60'); await page.locator('#diagnostics-lines').fill('200'); await button('读取宿主诊断').click();
        await expect(page.getByText('60 分钟 / 最多 200 条', { exact: true })).toBeVisible();
        f.state.diagnosticsError = true; await button('读取宿主诊断').click(); await expect(page.getByText('诊断暂不可用', { exact: true })).toBeVisible(); await expect(page.getByText('固定服务', { exact: true })).toHaveCount(0);
        record('Diagnostics honor maximum query bounds and clear stale displayed data on collection failure');
        await f.context.close();
        for (const actor of [{ ...admin, role: 'operator' }, { ...admin, role: 'custom:admin', permissions: [...permissions, 'access.manage'] }, { ...admin, permissions: permissions.filter(item => item !== 'inventory.read') }]) {
            f = await fixture({ actor }); await f.open('nodes?node=node-a'); await expect(page.getByRole('heading', { name: '节点管理' })).toBeVisible(); await expect(button('宿主诊断')).toHaveCount(0); check(reads(f.state, '/diagnostics').length === 0, 'Diagnostics require builtin administrator role plus inventory.read: ' + actor.role); await f.context.close();
        }
        f = await fixture({ delayedPolicy: true }); await f.panel(); await page.getByRole('button', { name: '返回虚拟机列表', exact: true }).click(); await expect(page.getByLabel('搜索虚拟机')).toBeVisible(); await page.waitForTimeout(650);
        check(writes(f.state, '/policy').length === 0 && writes(f.state, '/limits').length === 0, 'Leaving a loading maintenance tab aborts its resource reads and never submits mutations');
        await f.context.close();
        check(errors.length === 0, 'Maintenance browser scenarios have no uncaught runtime errors');
        check(escaped.length === 0, 'All maintenance browser requests remain inside isolated UI/API fixtures');
        await writeFile(path.join(evidence, 'maintenance-report.json'), JSON.stringify({ verdict: 'PASS', observations, errors, escaped, fixtureApi: true }, null, 2));
        return observations;
    } catch (error) {
        if (page && !page.isClosed()) { await page.screenshot({ path: path.join(evidence, 'maintenance-failure.png'), fullPage: true }); console.error((await page.locator('body').innerText()).slice(-3500)); }
        await writeFile(path.join(evidence, 'maintenance-report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, escaped, fixtureApi: true }, null, 2));
        throw error;
    } finally { await Promise.all(contexts.map(context => context.close())); }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const root = fileURLToPath(new URL('../', import.meta.url));
    const evidence = path.join(root, 'test-results/browser');
    await mkdir(evidence, { recursive: true });
    const server = await preview({ root, preview: { host: '127.0.0.1', port: 0, proxy: {} }, logLevel: 'error' });
    const browser = await chromium.launch();
    try { console.log(JSON.stringify({ verdict: 'PASS', observations: await verifyMaintenance(browser, new URL(server.resolvedUrls.local[0]).origin, evidence) }, null, 2)); }
    finally { await browser.close(); await server.close(); }
}
