/* global document, window */
import assert from 'node:assert/strict';
import path from 'node:path';
import { expect } from '@playwright/test';

export async function verifyWorkspaceUx(page, evidence) {
    const observations = [];
    const navigate = async hash => { await page.evaluate(hash => { window.location.hash = hash; }, hash); };
    const overview = () => page.getByRole('heading', { name: '基础设施概览', exact: true });
    await navigate('/overview?node=node-a');
    await expect(overview()).toBeVisible();
    await expect(page.getByText('fixture-host', { exact: true })).toBeVisible();
    const mainNavigation = page.getByRole('navigation', { name: '主导航', exact: true });
    for (const name of ['工作台', '计算与网络', '资源管理', '系统管理']) {
        await expect(mainNavigation.getByRole('region', { name, exact: true })).toBeVisible();
    }
    await expect(page.getByRole('navigation', { name: '当前位置', exact: true })).toContainText('工作台');
    await expect(mainNavigation.getByRole('button', { name: '基础设施概览', exact: true })).toHaveAttribute('aria-current', 'page');
    observations.push('Navigation separates workbench, compute/network, resources and system management; breadcrumbs and current-page state agree');
    let refreshedHosts = 0;
    const hostRefreshPattern = '**/api/v1/admin/clusters/node-a';
    const countHostRefresh = async route => { refreshedHosts++; await route.fallback(); };
    await page.route(hostRefreshPattern, countHostRefresh);
    try {
        await page.locator('.overview-hero').getByRole('button', { name: '刷新数据', exact: true }).click();
        await expect.poll(() => refreshedHosts).toBe(1);
        await expect(page.getByText('fixture-host', { exact: true })).toBeVisible();
        await expect(page.locator('.host-details').getByRole('button', { name: '刷新数据', exact: true })).toBeEnabled();
    } finally { await page.unroute(hostRefreshPattern, countHostRefresh); }
    observations.push('Explicit overview refresh reloads both the cluster snapshot and the selected host instead of leaving host information stale');
    await navigate('/audit?node=node-a');
    await expect(page.getByRole('heading', { name: '审计日志', exact: true })).toBeVisible();
    let releaseHost;
    const hostGate = new Promise(resolve => { releaseHost = resolve; });
    let finishHost;
    const hostHandled = new Promise(resolve => { finishHost = resolve; });
    const hostPattern = '**/api/v1/admin/clusters/node-a';
    const holdHost = async route => {
        await hostGate;
        try {
            await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 200100, message: '成功', time: 0, data: {
                node: 'node-a', hostName: 'fixture-host', libvirtUri: 'qemu:///system', hypervisorType: 'QEMU',
                hypervisorVersion: 'Compiled against library: libvirt 11.10.0\nUsing library: libvirt 11.10.0\nUsing API: QEMU 11.10.0\nRunning hypervisor: QEMU 10.1.0',
                metrics: { virtualMachineDirectory: '/vms' },
            } }) });
        } finally { finishHost(); }
    };
    await page.route(hostPattern, holdHost);
    try {
        await navigate('/overview?node=node-a');
        const tip = page.locator('.host-details .loading-panel').getByText('正在获取数据…', { exact: true });
        await expect(tip).toBeVisible();
        const bounds = await tip.boundingBox();
        assert.ok(bounds && bounds.width > 100 && bounds.height < 32, 'Loading tips must stay on one readable horizontal line');
        await page.screenshot({ path: path.join(evidence, 'ux-host-loading.png'), fullPage: true, animations: 'disabled' });
    } finally {
        releaseHost();
        await hostHandled;
        await page.unroute(hostPattern, holdHost);
    }
    await expect(page.getByText('fixture-host', { exact: true })).toBeVisible();
    observations.push('Delayed host responses retain a horizontally readable loading tip instead of squeezing its text into a vertical column');
    const version = page.locator('details.host-version');
    await expect(version).not.toHaveAttribute('open');
    await version.locator('summary').click();
    await expect(version.locator('p')).toContainText('Running hypervisor: QEMU 10.1.0');
    await version.locator('summary').click();
    observations.push('Long host version output is collapsed by default and remains fully available on demand');
    const sizes = [1440, 1024, 768, 390, 320];
    for (const width of sizes) {
        await page.setViewportSize({ width, height: 844 });
        await page.evaluate(() => window.scrollTo({ top: 0, behavior: 'instant' }));
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), width + 'px workspace must not have page-wide horizontal overflow');
        const header = await page.locator('.topbar').boundingBox();
        assert.ok(header && header.x >= 0 && header.x + header.width <= width + 1, width + 'px header fits the viewport');
        if (width <= 390) {
            assert.ok(await page.locator('.sidebar').evaluate(element => element.getBoundingClientRect().height < 72), 'Mobile navigation stays one compact scrollable row');
            await page.screenshot({ path: path.join(evidence, 'ux-overview-' + width + '-light.png'), fullPage: true, animations: 'disabled' });
            await page.evaluate(() => window.scrollTo({ top: 600, behavior: 'instant' }));
            await expect.poll(async () => Math.round((await page.locator('.topbar').boundingBox()).y)).toBe(0);
        }
    }
    observations.push('Overview and header fit 320/390/768/1024/1440px; mobile navigation is compact and the sticky header stays at the viewport top');
    await page.setViewportSize({ width: 390, height: 844 });
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    await page.evaluate(() => window.scrollTo({ top: 0, behavior: 'instant' }));
    await page.screenshot({ path: path.join(evidence, 'ux-overview-390-dark.png'), fullPage: true, animations: 'disabled' });
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.evaluate(() => window.scrollTo({ top: document.documentElement.scrollHeight, behavior: 'instant' }));
    await expect.poll(() => page.evaluate(() => window.scrollY)).toBeGreaterThan(100);
    await page.getByRole('navigation', { name: '主导航' }).getByRole('button', { name: '虚拟机', exact: true }).click();
    await expect(page.getByLabel('搜索虚拟机', { exact: true })).toBeVisible();
    await expect.poll(() => page.evaluate(() => window.scrollY)).toBe(0);
    observations.push('Navigating from a long scrolled page resets the new page to its title instead of leaving it halfway down');
    await navigate('/images?node=node-a');
    await page.getByRole('button', { name: '登记镜像', exact: true }).click();
    await expect(page.locator('#image-path')).toBeVisible();
    await page.locator('#image-path').fill('old-node-draft.qcow2');
    await page.locator('.semi-modal-wrap').click({ position: { x: 4, y: 4 } });
    await expect(page.locator('#image-path')).toHaveValue('old-node-draft.qcow2');
    observations.push('An accidental click outside a form dialog cannot silently discard its draft');
    await navigate('/images?node=node-b');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await page.getByRole('button', { name: '登记镜像', exact: true }).click();
    await expect(page.getByRole('dialog')).toContainText('登记镜像 · node-b');
    await expect(page.locator('#image-path')).toHaveValue('');
    await page.getByRole('dialog').getByRole('button', { name: '取消', exact: true }).click();
    observations.push('Changing nodes closes the old image registration dialog; reopening explicitly starts a clean draft for the new node');
    await navigate('/audit?node=node-a');
    await expect(page.getByRole('heading', { name: '审计日志', exact: true })).toBeVisible();
    await expect(page.locator('.node-switcher')).toHaveCount(0);
    await expect(page.getByRole('navigation', { name: '当前位置', exact: true })).toContainText('系统管理');
    observations.push('Global account and audit pages omit the misleading current-node selector');
    await page.setViewportSize({ width: 320, height: 844 });
    await navigate('/overview?node=node-a');
    await expect(overview()).toBeVisible();
    await navigate('/audit?node=node-a');
    await expect(page.getByRole('heading', { name: '审计日志', exact: true })).toBeVisible();
    const activeNavigation = mainNavigation.getByRole('button', { name: '审计日志', exact: true });
    await expect.poll(async () => activeNavigation.evaluate(element => {
        const item = element.getBoundingClientRect();
        const strip = element.closest('nav').getBoundingClientRect();
        return item.left >= strip.left - 1 && item.right <= strip.right + 1;
    })).toBe(true);
    assert.equal(await page.evaluate(() => window.scrollY), 0, 'Revealing the mobile active navigation must not scroll the page');
    await page.setViewportSize({ width: 1440, height: 900 });
    observations.push('At 320px a bookmarked page reveals its active navigation horizontally without moving the content vertically');
    await mainNavigation.evaluate(element => { element.scrollLeft = 0; });
    await page.setViewportSize({ width: 320, height: 844 });
    await expect.poll(async () => activeNavigation.evaluate(element => {
        const item = element.getBoundingClientRect();
        const strip = element.closest('nav').getBoundingClientRect();
        return item.left >= strip.left - 1 && item.right <= strip.right + 1;
    })).toBe(true);
    observations.push('Resizing an already-open desktop page to mobile reveals the selected navigation item without requiring a route change');
    await page.setViewportSize({ width: 1440, height: 900 });
    await navigate('/overview?node=node-a');
    await expect(page.getByText('fixture-host', { exact: true })).toBeVisible();
    await page.evaluate(() => window.scrollTo({ top: 0, behavior: 'instant' }));
    await page.screenshot({ path: path.join(evidence, 'ux-overview-desktop.png'), fullPage: true, animations: 'disabled' });
    await page.getByRole('button', { name: '收起导航', exact: true }).click();
    assert.ok((await page.locator('.sidebar').boundingBox()).width < 80, 'The grouped sidebar collapses to an icon rail');
    await expect(mainNavigation.getByRole('button', { name: '虚拟机', exact: true })).toHaveAccessibleName('虚拟机');
    await page.screenshot({ path: path.join(evidence, 'ux-overview-collapsed.png'), fullPage: true, animations: 'disabled' });
    await page.getByRole('button', { name: '展开导航', exact: true }).click();
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    await page.screenshot({ path: path.join(evidence, 'ux-overview-desktop-dark.png'), fullPage: true, animations: 'disabled' });
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    observations.push('Grouped navigation retains accessible labels when collapsed, and desktop light/dark shell screenshots are captured');
    return observations;
}
