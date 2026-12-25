/* global document, getComputedStyle, innerWidth, window */

import assert from 'node:assert/strict';
import { access, mkdir, readFile, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { chromium, expect } from '@playwright/test';
import { preview } from 'vite';
import { verifyRememberedLogin } from './verify-login.mjs';
import { verifyMaintenance } from './verify-maintenance.mjs';
import { verifyResourceLifecycle } from './verify-resource.mjs';
import { verifyWorkspaceUx } from './verify-workspace.mjs';
import { verifyMaintenanceForms } from './test-maintenance-forms.mjs';
import { verifyVmDetails as verifyVmDetailsRegressions } from './verify-vm-details.mjs';
import { verifyVmTaskWorkflows } from './test-vm-task-workflows.mjs';
import { verifyDesignSystem } from './test-design-system.mjs';
import { verifyManagementUx } from './verify-management-ux.mjs';
import { verifyVmCreateUx } from './verify-vm-create-ux.mjs';

const root = fileURLToPath(new URL('../', import.meta.url));
const evidence = path.join(root, 'test-results', 'browser');
await access(path.join(root, 'dist', 'index.html'));
await mkdir(evidence, { recursive: true });
const server = await preview({ root, preview: { host: '127.0.0.1', port: 0, strictPort: false, proxy: {} }, logLevel: 'error' });
const origin = new URL(server.resolvedUrls.local[0]).origin;
const observations = [];
const requests = [];
const errors = [];
const unexpected = [];
let browser;
let page;
let expired = false;
let configWrites = 0;
let bridgeAttempts = 0;
let inventoryUnavailable = false;
let regionConflict = true;
let poolFixture;
let addressFixtures = [];
let sparseOperations = false;
let expiredOperations = false;
let adoptionEnabled = false;
let adoptionPreviewReads = 0;
let adoptionAttempts = 0;
let adopted = false;
let adoptionFingerprint = 'fixture-configuration-v1';
let storageFingerprint = 'fixture-storage-v1';
let storageBlocked = false;
let storageManifestMissing = false;
let fullAdoptionAttempts = 0;
let nextId = 10;
let registrationAttempts = 0;
let createAttempts = 0;
const stamp = '2026-11-15T12:30:00Z';
const readPermissions = ['nodes.read', 'vm.read', 'operation.read', 'network.read', 'inventory.read', 'images.read', 'ipam.read'];
const writePermissions = ['vm.create', 'vm.power', 'vm.delete', 'vm.configure', 'vm.resize', 'vm.metadata.write', 'vm.console', 'network.bridge.create', 'network.bridge.delete', 'network.nat.create', 'network.nat.delete', 'images.use', 'images.upload', 'ipam.allocate', 'ipam.release'];
const resourceScopes = { roleRevision: 0, allIpPools: true, ipPoolIds: [], allImageVersions: true, imageVersionIds: [] };
const admin = { ...resourceScopes, id: '1'.repeat(32), userName: 'admin', displayName: '值班管理员', role: 'administrator', allNodes: true, nodes: [], permissions: [...readPermissions, ...writePermissions, 'vm.adopt', 'resources.write', 'access.manage', 'audit.read', 'images.manage', 'ipam.manage'] };
const reader = { ...resourceScopes, id: '2'.repeat(32), userName: 'reader', displayName: '只读巡检员', role: 'reader', allNodes: false, nodes: ['NODE-A'], permissions: readPermissions };
const operator = { ...reader, id: '3'.repeat(32), userName: 'operator', displayName: '节点操作员', role: 'operator', permissions: [...readPermissions, ...writePermissions] };
const roles = ['administrator', 'operator', 'reader'].map((name, index) => ({ id: name, name, displayName: name, description: '', builtIn: true, revision: 0, permissions: [admin, operator, reader][index].permissions }));
const powerOnly = { ...reader, id: 'b'.repeat(32), userName: 'power', displayName: 'Power only', role: `custom:${'b'.repeat(32)}`, permissions: ['vm.power'] };
const consoleOnly = { ...powerOnly, userName: 'console', permissions: ['vm.console'] };
const auditOnly = { ...powerOnly, userName: 'audit', allNodes: true, permissions: ['audit.read'] };
const vmOnlyReader = { ...reader, userName: 'vmreader', permissions: ['nodes.read', 'vm.read'] };
const actors = { 'fixture-session': admin, 'reader-session': reader, 'operator-session': operator, 'power-session': powerOnly, 'console-session': consoleOnly, 'audit-session': auditOnly, 'vmreader-session': vmOnlyReader };
const metadata = { revision: 1, createdAt: stamp, updatedAt: stamp };
const regions = [{ ...metadata, id: '4'.repeat(32), name: '华东区域', description: '生产基础设施' }];
const nodeGroups = [{ ...metadata, id: '5'.repeat(32), regionId: regions[0].id, name: '计算节点组', description: '通用计算' }];
const managedNodes = ['node-a', 'node-b'].map((name, index) => ({
    ...metadata, id: String(index + 6).repeat(32), name, displayName: index ? '备用节点' : '主计算节点', address: `https://${name}.example.com:7226`,
    regionId: regions[0].id, groupId: nodeGroups[0].id, enabled: true, maintenance: false, allowSelfSignedCertificate: false, rpcTokenConfigured: true, lastCheck: null,
}));
const images = [{ ...metadata, id: '8'.repeat(32), name: 'Ubuntu 24.04', file: 'ubuntu-24.04.qcow2', osFamily: 'Ubuntu', architecture: 'x86_64', description: '基础系统', enabled: true }];
const users = [{ ...admin, ...metadata, enabled: true }, { ...reader, ...metadata, enabled: true }];
const nodeInventory = {
    hostName: 'fixture-host', agentVersion: '1.0.0', observedAt: stamp, imageDirectoryAvailable: true, storageDirectoryAvailable: true,
    storageTotalBytes: 1099511627776, storageAvailableBytes: 549755813888, maximumMemoryMiB: 32768, maximumVirtualCpuCount: 16, maximumVirtualMachines: 50,
    firmwareAvailable: true, imagesTruncated: false, allowedBridges: ['br-prod'], tools: [{ name: 'virsh', available: true }, { name: 'qemu-img', available: true }, { name: 'ovs-vsctl', available: false }],
    images: [{ file: 'ubuntu-24.04.qcow2', fileSizeBytes: 1073741824, virtualSizeBytes: 10737418240, lastModifiedAt: stamp, qcow2HeaderValid: true }, { file: 'broken.qcow2', fileSizeBytes: 256, lastModifiedAt: stamp, qcow2HeaderValid: false }],
};
const audit = Array.from({ length: 101 }, (_, index) => ({
    id: 101 - index, time: stamp, actorId: admin.id, actorName: admin.userName, action: 'access.user.update', target: reader.id, outcome: 'succeeded', node: 'node-a', correlationId: 'fixture-correlation',
    changes: { before: { enabled: false }, after: { enabled: true }, note: '<img src=x onerror="window.auditInjected=true">' },
}));
const newRecordId = () => String(nextId++).padStart(32, '0');
const configuration = {
    name: 'web-01', state: 'running', running: true,
    persistentVirtualCpuCount: 4, persistentMemoryMiB: 4096,
    liveVirtualCpuCount: 4, liveMemoryMiB: 4096,
    systemDisk: { file: 'disk.qcow2', sizeGiB: 40 },
};
const vm = { primaryIp: '10.8.1.23', nodeId: managedNodes[0].id, metadata: { displayName: '生产 Web', notes: '值班备注', revision: 0 }, name: 'web-01', uuid: '11111111-1111-4111-8111-111111111111', state: 'running', id: 7, memoryMiB: 4096, virtualCpuCount: 4, persistent: true };
const externalVm = { ...vm, primaryIp: null, name: 'legacy-01', uuid: '22222222-2222-4222-8222-222222222222', id: 8, configOnly: true, fullAdopted: false };
const network = {
    uuid: vm.uuid, source: 'ipam', bridge: 'br-prod', mac: '52:54:00:12:34:aa', address: vm.primaryIp + '/24',
    gateway: '10.8.1.1', dnsServers: ['10.8.1.2'], guestAgent: 'online', observedAt: stamp,
    interfaces: [{ name: 'eth0', mac: '52:54:00:12:34:AA', addresses: [vm.primaryIp + '/24', 'fe80::3/64'] }],
};
function historyPoints(hours) {
    if (hours === 168) return [];
    return Array.from({ length: 100 }, (_, i) => ({
        at: new Date(Date.parse(stamp) - (99 - i) * hours * 36000).toISOString(),
        cpuUsageRatio: hours === 24 || i === 45 ? null : i / 100, memoryUsedBytes: 2 ** 30,
        rxBytesPerSecond: i * 90, txBytesPerSecond: i * 12, readBytesPerSecond: i, writeBytesPerSecond: i / 4,
        readIops: hours === 24 ? null : 0, writeIops: null,
    }));
}
const adoptionCandidate = { name: externalVm.name, uuid: externalVm.uuid, state: externalVm.state, persistent: true, eligible: true, reason: '', configOnly: false };
const ineligibleCandidate = { ...adoptionCandidate, name: 'temporary-01', uuid: '33333333-3333-4333-8333-333333333333', persistent: false, eligible: false, reason: '临时域不可接管' };
const storage = [{ target: 'vda', file: 'disk.qcow2', kind: 'system', managed: true, canResize: true, reason: '当前清单记录的系统盘可管理与扩容' }, { target: 'hdb', file: 'base.qcow2', kind: 'baseImage', managed: false, canResize: false, reason: '基础镜像保留' }];
const adoptedConfiguration = { ...configuration, name: externalVm.name, configOnly: true, fullAdopted: false, systemDisk: null };
const imageDirectory = '/srv/fixture/images';
const registration = {
    ...metadata, uploadId: 'c'.repeat(32), attemptId: 'd'.repeat(32), versionId: 'e'.repeat(32),
    nodeId: managedNodes[0].id, node: 'node-a', agentId: '77777777-7777-4777-8777-777777777777', actorId: admin.id,
    sha256: 'b'.repeat(64), sizeBytes: 5242880, virtualSizeBytes: 10737418240, status: 'validated',
};
const replica = { ...registration, uploadId: 'f'.repeat(32), attemptId: 'a'.repeat(32), versionId: images[0].id, sha256: 'a'.repeat(64), sizeBytes: 1048576, status: 'unknown' };
const creation = {
    ...metadata, id: '1a'.repeat(16), creationId: '2b'.repeat(16), nodeName: 'node-a', agentId: registration.agentId,
    name: 'pending-vm', plannedUuid: '44444444-4444-4444-8444-444444444444', imageVersionId: images[0].id,
    state: 'quarantined', operationId: '3c'.repeat(32),
};
const bookmark = {
    id: 'op-bookmark', node: 'node-b', type: 'vm.power', status: 'failed',
    createdAt: stamp, startedAt: '2026-11-15T12:30:00.125Z', completedAt: '2026-11-15T12:30:01.359Z',
    target: 'node-b/web-01', actor: { id: 'fixture-private-actor', displayName: 'fixture-private-name' },
    request: { label: 'fixture-private-request' }, result: { label: 'fixture-private-result' },
    steps: [
        { stage: 'queue', status: 'succeeded', startedAt: stamp, completedAt: '2026-11-15T12:30:00.125Z', durationMs: 125 },
        { stage: 'execute', status: 'failed', startedAt: '2026-11-15T12:30:00.125Z', completedAt: '2026-11-15T12:30:01.359Z', durationMs: 1234, error: 'fixture-private-error' },
    ],
    grpcStatusCode: 'FailedPrecondition', error: 'Fixture: power request rejected',
};
const accepted = { id: 'op-bridge', node: 'node-a', type: 'network.bridge.create', status: 'queued', createdAt: '2026-11-15T12:31:00Z' };
const encode = data => JSON.stringify({ code: 200100, message: '成功', data: data ?? {}, time: 0 });
function check(condition, description) {
    assert.ok(condition, description);
    observations.push(description);
}
async function screenshot(name) {
    await page.screenshot({ path: path.join(evidence, `${name}.png`), fullPage: true, animations: 'disabled' });
}
async function closeSheet() {
    await page.locator('.semi-sidesheet-close').click();
    await page.locator('.semi-sidesheet-mask').waitFor({ state: 'hidden' });
}
async function selectOption(id, label) {
    await page.locator(`#${id}`).click();
    await page.getByRole('option').filter({ hasText: label }).click();
}
async function navigate(label) {
    await page.getByRole('navigation', { name: '主导航' }).getByRole('button', { name: label, exact: true }).click();
}
async function loginAs(userName, remember = false) {
    await page.getByLabel('用户名', { exact: true }).fill(userName);
    await page.getByLabel('密码', { exact: true }).fill('fixture-passphrase');
    if (remember) await page.getByText('在当前标签页保留会话', { exact: true }).click();
    await page.locator('.login-card button[type="submit"]').click();
    await page.getByRole('navigation', { name: '主导航' }).waitFor();
}
async function saveConfiguration() {
    await page.getByRole('button', { name: '保存配置', exact: true }).click();
    await page.getByRole('button', { name: '确认保存', exact: true }).click();
    await expect(page.getByRole('button', { name: '确认保存', exact: true })).toHaveCount(0);
}

const button = name => page.getByRole('button', { name, exact: true });
async function backToVmList() {
    await button('返回虚拟机列表').click();
    await expect(page.getByLabel('搜索虚拟机')).toBeVisible();
}

const vmTab = name => page.locator('.vm-detail-tabs').getByRole('tab', { name, exact: true });
async function selectVmTab(name) {
    await vmTab(name).click();
    await expect(vmTab(name)).toHaveAttribute('aria-selected', 'true');
    await expect(page.getByRole('tabpanel', { name, exact: true })).toBeVisible();
}

// Stub only this page's Clipboard API; never read or write the operator's real clipboard.
async function verifyCopyValue(trigger, value, label, { fallback = false, rowNavigation = false } = {}) {
    const originalUrl = page.url();
    const mutationsBefore = requests.filter(item => item.method !== 'GET').length;
    await page.evaluate(() => {
        const descriptor = Object.getOwnPropertyDescriptor(window.navigator, 'clipboard');
        const state = { writes: [], mode: 'success', bubbled: [], resolve: null };
        const clipboard = { writeText: async value => {
            state.writes.push(value);
            if (state.mode === 'reject') throw new window.DOMException('Fixture clipboard refusal', 'NotAllowedError');
            if (state.mode === 'pending') await new Promise(resolve => { state.resolve = resolve; });
        } };
        Object.defineProperty(window.navigator, 'clipboard', { configurable: true, value: clipboard });
        const observeRowNavigation = event => {
            if (event.target.closest?.('.copy-value') && event.target.closest('tr') &&
                (!event.type.startsWith('key') || event.key === 'Enter' || event.key === ' ')) {
                state.bubbled.push(event.type + ':' + (event.key || ''));
            }
        };
        const events = ['pointerdown', 'mousedown', 'mouseup', 'click', 'dblclick', 'keydown', 'keyup'];
        for (const event of events) document.addEventListener(event, observeRowNavigation);
        window.__kvmCopyFixture = { state, restore: () => {
            state.resolve?.();
            for (const event of events) document.removeEventListener(event, observeRowNavigation);
            if (descriptor) Object.defineProperty(window.navigator, 'clipboard', descriptor);
            else delete window.navigator.clipboard;
            delete window.__kvmCopyFixture;
        } };
    });
    const writes = () => page.evaluate(() => window.__kvmCopyFixture.state.writes);
    try {
        await trigger.click();
        await expect.poll(writes).toEqual([value]);
        await expect(page.getByText(`${label}已复制`, { exact: true }).last()).toBeVisible();
        if (rowNavigation) {
            // The display's navigation button and its copy button must be separate tab stops.
            await trigger.locator('..').locator('button.resource-link').focus();
            await page.keyboard.press('Tab');
            await expect(trigger).toBeFocused();
        } else await trigger.focus();
        await page.keyboard.press('Enter');
        await expect.poll(writes).toEqual([value, value]);
        await page.keyboard.press('Space');
        await expect.poll(writes).toEqual([value, value, value]);
        await trigger.dispatchEvent('dblclick');
        check(true, `${label}: click, Enter and Space copy the complete raw value rather than the display text`);

        if (fallback) {
            await page.evaluate(() => { window.__kvmCopyFixture.state.mode = 'pending'; });
            await trigger.focus();
            await page.keyboard.press('Enter');
            await expect(trigger).toHaveAttribute('aria-busy', 'true');
            await expect(trigger).toHaveAttribute('aria-disabled', 'true');
            await expect(trigger).toBeFocused();
            await page.keyboard.press('Space');
            await trigger.dispatchEvent('click');
            assert.equal((await writes()).length, 4);
            await page.evaluate(() => { window.__kvmCopyFixture.state.resolve(); });
            await expect(trigger).toHaveAttribute('aria-busy', 'false');
            await expect(trigger).toBeFocused();
            check(true, 'An in-flight clipboard request keeps keyboard focus and suppresses repeated copy activations');

            await page.evaluate(() => { window.__kvmCopyFixture.state.mode = 'reject'; });
            await page.keyboard.press('Space');
            const dialog = page.getByRole('dialog', { name: `手动复制${label}`, exact: true });
            const manual = dialog.getByRole('textbox', { name: `${label}完整值`, exact: true });
            await expect(dialog).toBeVisible();
            await expect(dialog).toContainText('复制失败。');
            await expect(manual).toHaveValue(value);
            await expect(manual).toHaveAttribute('readonly', '');
            await expect(manual).toBeFocused();
            check(await manual.evaluate(element => element.selectionStart === 0 && element.selectionEnd === element.value.length &&
                document.getElementById(element.getAttribute('aria-describedby'))?.textContent.includes('Ctrl+C')),
            'Clipboard refusal opens a labelled, read-only, fully selected manual value with accessible copying instructions');
            for (let i = 0; i < 5; i++) {
                await page.keyboard.press('Tab');
                check(await dialog.evaluate(element => element.contains(document.activeElement)), 'Manual-copy keyboard focus stays inside its dialog');
            }
            await page.keyboard.press('Escape');
            await expect(dialog).toHaveCount(0);
            await expect(trigger).toBeFocused();
            await page.keyboard.press('Enter');
            await expect(manual).toBeFocused();
            await dialog.locator('.semi-modal-footer').getByRole('button', { name: '关闭', exact: true }).click();
            await expect(dialog).toHaveCount(0);
            await expect(trigger).toBeFocused();

            const beforeUnavailable = (await writes()).length;
            await page.evaluate(() => { Object.defineProperty(window.navigator, 'clipboard', { configurable: true, value: undefined }); });
            await page.keyboard.press('Enter');
            await expect(dialog).toContainText('当前浏览器未开放剪贴板');
            await expect(manual).toHaveValue(value);
            await expect(manual).toBeFocused();
            assert.equal((await writes()).length, beforeUnavailable);
            await page.setViewportSize({ width: 390, height: 844 });
            check(await dialog.evaluate(element => { const box = element.getBoundingClientRect(); return box.left >= 0 && box.right <= innerWidth + 1 && element.scrollWidth <= element.clientWidth + 1; }), 'Manual copying also works without Clipboard API and fits a 390px viewport');
            await page.keyboard.press('Escape');
            await expect(dialog).toHaveCount(0);
            await expect(trigger).toBeFocused();
            await page.setViewportSize({ width: 1440, height: 1000 });
            check(true, 'Escape and explicit Close both return focus to the original copy button');
        }
        check(page.url() === originalUrl && requests.filter(item => item.method !== 'GET').length === mutationsBefore, `${label}: copying never navigates or submits a business mutation`);
        check((await page.evaluate(() => window.__kvmCopyFixture.state.bubbled)).length === 0, `${label}: copy pointer, click, double-click and activation keys do not bubble to row navigation`);
    } finally {
        await page.evaluate(() => window.__kvmCopyFixture?.restore());
    }
}

async function verifyImageRegistration() {
    const posts = () => requests.filter(item => item.method === 'POST' && item.path === '/api/v1/admin/images/pathregistrations');
    const input = page.locator('#image-path');
    const sheet = page.locator('.semi-sidesheet-inner');
    const ready = sheet.getByText('Ready（已发布）', { exact: true });
    await button('登记镜像').click();
    await expect(page.locator('.image-directory code')).toHaveText(imageDirectory);
    await expect(page.locator('input[type=file]')).toHaveCount(0);
    for (const [value, message] of [
        ['/other/os.qcow2', '路径超出镜像根目录'],
        [imageDirectory + '-other/os.qcow2', '路径超出镜像根目录'],
        [imageDirectory + '/../os.qcow2', '直属文件'],
        ['../os.qcow2', '直属文件'], ['sub/os.qcow2', '直属文件'], ['sub\\os.qcow2', '直属文件'],
        ['os.img', '以 .qcow2 结尾'],
        ['os..v1.qcow2', '不能含连续的点'], ['-os.qcow2', '须以英文字母或数字开头'],
        ['a'.repeat(58) + '.qcow2', '文件名最长 63 个字符'],
    ]) {
        await input.fill(value);
        await expect(page.locator('.image-path-error[role=alert]')).toContainText(message);
        await button('登记新版本').click();
        await expect(input).toHaveValue(value);
    }
    await input.fill('a'.repeat(57) + '.qcow2');
    await expect(page.locator('.image-path-error')).toHaveCount(0);
    check(posts().length === 0, 'Image registration has no file input and checks root boundaries, direct children, extension and the 63-character filename limit locally');
    const imagePath = imageDirectory + '/debian-12.qcow2';
    await input.fill(imagePath);
    await expect(page.locator('#image-name')).toHaveValue('debian-12');
    await expect(page.locator('#image-os')).toHaveValue('debian');
    await button('登记新版本').click();
    await page.locator('.semi-modal').getByText(/无法连接管理服务/).waitFor();
    await expect(input).toHaveValue(imagePath);
    await button('登记新版本').click();
    await expect(sheet.getByText('验证通过，等待发布', { exact: true })).toBeVisible();
    await expect(ready).toHaveCount(0);
    const attempts = posts();
    assert.equal(attempts.length, 2);
    assert.deepEqual(attempts[0].body, { node: 'node-a', path: imagePath, name: 'debian-12', osFamily: 'debian', architecture: 'x86_64' });
    assert.deepEqual(attempts[1], attempts[0]);
    check(attempts[0].key, 'Path registration retries with unchanged metadata and idempotency key and waits for publication');
    await screenshot('image-registration-validated');
    registration.status = 'ready';
    registration.revision++;
    await sheet.getByRole('button', { name: '刷新数据', exact: true }).click();
    await expect(ready).toBeVisible();
    await closeSheet();
    await expect(page.locator('#image-registration-id')).toHaveValue(registration.uploadId);
    await button('查询登记').click();
    await expect(ready).toBeVisible();
    await screenshot('image-registration-ready');
    await closeSheet();
    await button('登记镜像').click();
    await input.fill(images[0].file);
    await page.getByText('添加副本', { exact: true }).click();
    await expect(page.locator('input[type=file], #image-name')).toHaveCount(0);
    await selectOption('image-version', images[0].name);
    await button('登记副本').click();
    await expect(sheet.getByText('未知，保留占用等待对账', { exact: true })).toBeVisible();
    const replicaPost = posts().at(-1);
    assert.deepEqual(replicaPost.body, { node: 'node-a', path: images[0].file, versionId: images[0].id, versionRevision: images[0].revision });
    check(posts().length === 3 && replicaPost.key && replicaPost.key !== attempts[0].key, 'Ready receipts reopen by ID and a new replica pins its selected version revision with a fresh key');
    await closeSheet();
}

async function verifyVmDetails(requestStart) {
    await expect(page.locator('.vm-details h1')).toContainText('虚拟机详情');
    await expect(page.getByRole('region', { name: '虚拟机摘要' })).toContainText(vm.primaryIp);
    check(true, 'The VM summary retains the identity-bound list IP when the host detail response has no IPAM enrichment');
    await expect(page.locator('.vm-list, .semi-sidesheet-inner')).toHaveCount(0);
    const tabList = page.locator('.vm-detail-tabs').getByRole('tablist');
    const overview = vmTab('概览与配置');
    const networkTab = vmTab('网络对照');
    const historyTab = vmTab('历史监控');
    const operationsTab = vmTab('关联操作');
    const networkReads = () => requests.slice(requestStart).filter(item => item.path.endsWith('/vms/web-01/network'));
    const historyReads = () => requests.slice(requestStart).filter(item => item.path.endsWith('/vms/web-01/metrics/history'));
    const operationReads = () => requests.slice(requestStart).filter(item => item.path.endsWith('/operations/page') && new URLSearchParams(item.query).get('target') === 'node-a/web-01');
    const maintenanceReads = () => requests.slice(requestStart).filter(item => ['/vms/web-01/policy', '/vms/web-01/limits'].some(suffix => item.path.endsWith(suffix)));
    await expect(tabList.getByRole('tab')).toHaveText(['概览与配置', '网络对照', '历史监控', '运维策略与限速', '生命周期', '快照与备份', '磁盘与光驱', '迁移与安全', '关联操作']);
    await expect(overview).toHaveAttribute('aria-selected', 'true');
    await expect(overview).toHaveAttribute('tabindex', '0');
    await expect(page.locator('#edit-vm-cpu')).toBeVisible();
    const originalCpu = await page.locator('#edit-vm-cpu').inputValue();
    const draftCpu = String(Number(originalCpu) + 1);
    await page.locator('#edit-vm-cpu').fill(draftCpu);
    await button('编辑展示信息').click();
    await page.locator('#vm-notes').fill('跨标签保留的未提交草稿');
    const draftMutations = requests.filter(item => item.method !== 'GET').length;
    await expect(page.locator('#网络对照, #历史监控, .vm-operations, [aria-label="VM 运维策略"], [aria-label="VM 资源限速"]')).toHaveCount(0);
    await overview.focus();
    await page.keyboard.press('ArrowRight');
    await expect(networkTab).toBeFocused();
    await expect(overview).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('End');
    await expect(operationsTab).toBeFocused();
    await page.keyboard.press('Home');
    await expect(overview).toBeFocused();
    await page.keyboard.press('ArrowLeft');
    await expect(operationsTab).toBeFocused();
    await page.keyboard.press('ArrowRight');
    await expect(overview).toBeFocused();
    check(networkReads().length === 0 && historyReads().length === 0 && operationReads().length === 0, 'The default VM tab and arrow/Home/End focus navigation mount no unvisited network, history or operation content and issue no corresponding RPCs');
    check(maintenanceReads().length === 0, 'The default tab and focus navigation do not preload unvisited policy or resource limits');
    await button('电源').click();
    await expect(page.locator('#power-action')).toBeVisible();
    await button('取消').click();
    await overview.focus();
    await page.keyboard.press('ArrowRight');
    await page.keyboard.press('Enter');
    await expect(networkTab).toHaveAttribute('aria-selected', 'true');
    await expect(page.getByRole('tabpanel', { name: '网络对照', exact: true })).toBeVisible();
    const comparison = page.getByRole('region', { name: '网络对照' });
    await expect(comparison).toContainText('MAC、IP 与前缀匹配');
    for (const value of ['IPAM 地址池', network.bridge, network.gateway, network.dnsServers[0], 'eth0', network.address]) {
        await expect(comparison).toContainText(value);
    }
    check(networkReads().length > 0 && historyReads().length === 0 && operationReads().length === 0, 'Enter activates only the focused network tab; history and related operations stay lazy');
    await verifyCopyValue(comparison.getByRole('button', { name: '复制上报地址', exact: true }), network.interfaces[0].addresses.join('\n'), '上报地址');
    await verifyCopyValue(comparison.getByRole('button', { name: '复制MAC 地址', exact: true }), network.mac, 'MAC 地址');
    network.interfaces[0].addresses = [vm.primaryIp + '/16'];
    await button('刷新网络对照').click();
    await expect(comparison).toContainText('IP 匹配，前缀不同');
    network.interfaces[0].addresses = [network.address];
    await button('刷新网络对照').click();
    await expect(comparison).toContainText('MAC、IP 与前缀匹配');
    check(requests.some(item => item.path.endsWith('/vms/web-01/network') && item.query === '?uuid=' + vm.uuid), 'Standalone VM network comparison distinguishes matching and mismatched prefixes for a UUID-bound guest interface');
    await selectVmTab('关联操作');
    await page.locator('.vm-operations').getByRole('button', { name: '查看', exact: true }).click();
    await expect(page.getByRole('link', { name: '打开选中操作详情' })).toHaveAttribute('href', '#/operations/op-create?node=node-a');
    check(requests.some(item => item.path.endsWith('/operations/page') && new URLSearchParams(item.query).get('target') === 'node-a/web-01'), 'Related VM operations use the exact technical target and link to the node-scoped log');
    check(historyReads().length === 0, 'Visiting related operations does not prefetch unvisited VM history');

    await operationsTab.focus();
    await page.keyboard.press('ArrowLeft');
    await expect(vmTab('迁移与安全')).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('ArrowLeft');
    await expect(vmTab('磁盘与光驱')).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('ArrowLeft');
    await expect(vmTab('快照与备份')).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('ArrowLeft');
    await expect(vmTab('生命周期')).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('ArrowLeft');
    await expect(vmTab('运维策略与限速')).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    check(maintenanceReads().length === 0, 'Focusing the maintenance tab from related operations keeps it lazy');
    await page.keyboard.press('ArrowLeft');
    await expect(historyTab).toBeFocused();
    await expect(operationsTab).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('Space');
    await expect(historyTab).toHaveAttribute('aria-selected', 'true');
    await expect(page.getByRole('tabpanel', { name: '历史监控', exact: true })).toBeVisible();
    const charts = page.locator('.vm-plot .metric-chart svg');
    const first = page.locator('.vm-plot').first();
    const chart = first.locator('.metric-chart');
    const range = first.locator('.chart-range');
    await expect(button('1h')).toHaveAttribute('aria-pressed', 'true');
    await expect(charts).toHaveCount(5);
    await expect(page.locator('.vm-plot h3')).toHaveText(['CPU 使用率', '内存用量', '网络吞吐', '磁盘吞吐', '磁盘 IOPS']);
    await expect(page.locator('.vm-plot').last()).toContainText('读 IOPS 0 · 写 IOPS —');
    await expect(range).toHaveText('显示范围 0–100%');
    await chart.scrollIntoViewIfNeeded();
    const bounds = await chart.boundingBox();
    await page.mouse.move(bounds.x + bounds.width * .53, bounds.y + 90);
    await page.mouse.wheel(0, -480);
    await expect(range).not.toHaveText('显示范围 0–100%');
    const zoom = await range.innerText();
    await selectVmTab('概览与配置');
    await expect(page.locator('#edit-vm-cpu')).toHaveValue(draftCpu);
    await expect(page.locator('#vm-notes')).toHaveValue('跨标签保留的未提交草稿');
    await expect(page.locator('#edit-vm-cpu')).toBeVisible();
    check(requests.filter(item => item.method !== 'GET').length === draftMutations, 'Switching detail tabs preserves unsaved configuration and metadata drafts without submitting mutations');
    await selectVmTab('历史监控');
    await expect(range).toHaveText(zoom);
    check(true, 'Space activates history and revisiting the retained history pane preserves ECharts zoom');
    await chart.scrollIntoViewIfNeeded();
    const retainedBounds = await chart.boundingBox();
    await page.mouse.move(retainedBounds.x + retainedBounds.width * .53, retainedBounds.y + 90);
    await page.mouse.down();
    await page.mouse.move(retainedBounds.x + retainedBounds.width * .69, retainedBounds.y + 90, { steps: 8 });
    await page.mouse.up();
    await expect(range).not.toHaveText(zoom);
    await chart.dblclick({ position: { x: 160, y: 60 } });
    await expect(range).toHaveText('显示范围 0–100%');
    await screenshot('vm-details-history');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect.poll(async () => (await charts.first().boundingBox()).width).toBeLessThan(390);
    check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Five VM history plots support zoom, pan, reset and mobile layout without page-wide overflow');
    await button('24h').click();
    await expect(page.getByText('该时段暂无有效采样', { exact: true })).toHaveCount(2);
    await expect(charts).toHaveCount(3);
    await button('7d').click();
    await expect(page.getByText('暂无历史监控数据', { exact: true })).toBeVisible();
    await expect(charts).toHaveCount(0);
    const history = requests.filter(item => item.path.endsWith('/vms/web-01/metrics/history')).map(item => new URLSearchParams(item.query));
    check([1, 24, 168].every(hours => history.some(query => query.get('uuid') === vm.uuid && query.get('hours') === String(hours))), 'VM history binds UUID and 1h/24h/7d windows, keeps zero IOPS and reports null series and empty results separately');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await button('1h').click();
    await expect(charts).toHaveCount(5);
    await selectVmTab('概览与配置');
    await page.locator('#edit-vm-cpu').fill(originalCpu);
    await button('丢弃草稿并重载').click();
    await expect(button('编辑展示信息')).toBeVisible();
}

async function verifyOperationLog() {
    const timeline = page.locator('.operation-timeline');
    await expect(timeline.locator('.operation-stage')).toHaveText([/等待 Worker 接手.*125 ms/, /执行任务.*1.23 秒/]);
    await expect(timeline.locator('.operation-interval').last()).toContainText('2026-11-15T12:30:01.359Z');
    await expect(timeline.locator('.operation-failure')).toHaveText('执行条件不满足');
    await expect(timeline).not.toContainText('fixture-private');
    const downloading = page.waitForEvent('download');
    await button('导出脱敏文本').click();
    const download = await downloading;
    assert.equal(download.suggestedFilename(), 'operation-log.txt');
    const log = await readFile(await download.path(), 'utf8');
    for (const value of ['操作日志 · UTC · 脱敏快照', '操作编号  已隐藏', '执行条件不满足', '等待 Worker 接手', '执行任务', '125 ms', '1.23 秒', '2026-11-15T12:30:01.359Z']) {
        assert.ok(log.includes(value), 'Expected log field ' + value);
    }
    for (const value of [bookmark.id, bookmark.node, bookmark.target, bookmark.error, 'fixture-private']) {
        assert.ok(!log.includes(value), 'Export must omit private fixture fields');
    }
    observations.push('Downloaded UTC task log contains stages and durations and omits node, actor, target, payloads, raw messages and noncanonical IDs');
}

async function verifyPending() {
    await page.goto(origin + '/ui/#/operations?node=node-a');
    await button('创建待核对').click();
    const pending = page.getByRole('row').filter({ hasText: creation.name });
    await expect(pending).toContainText('已隔离');
    await button('下一页').click();
    await expect(page.getByRole('row').filter({ hasText: 'reserved-vm' })).toContainText('已预留');
    await expect(button('下一页')).toBeDisabled();
    await button('上一页').click();
    await pending.getByRole('button', { name: '任务日志' }).click();
    await expect(page.locator('.operation-failure')).toContainText('Worker 心跳丢失');
    await expect(page.locator('.operation-interval')).toContainText('结束时间未知');
    await button('查看创建业务证据').click();
    const details = page.locator('.operation-evidence');
    await expect(details).toContainText(creation.plannedUuid);
    await expect(details).toContainText(creation.creationId);
    check(page.url().endsWith('/operations/intent-' + creation.id + '?node=node-a'), 'Pending creation pages follow the server cursor and link an aborted task to durable evidence');
    await page.reload();
    await expect(details).toContainText('quarantined');
    await expect(button('请求安全终结与清理')).toHaveCount(0);
    await button('查看任务时间线').click();
    await expect(page.locator('.operation-failure')).toBeVisible();
    await closeSheet();
    await button('创建待核对').click();
    await button('查看证据').click();
    await screenshot('pending-creation');
    const start = requests.length;
    await button('核对创建回执').click();
    await expect(details).toContainText('本次对账返回状态 bound');
    await expect(details.locator('strong')).toHaveText('bound');
    const writes = requests.slice(start).filter(item => item.method !== 'GET');
    assert.deepEqual(writes.map(item => item.path), ['/api/v1/admin/clusters/node-a/provisioning/' + creation.id + '/reconcile']);
    await closeSheet();
    await page.goto(origin + '/ui/#/operations/op-expired?node=node-a');
    await expect(page.getByText(/任务日志已不可用/)).toBeVisible();
    await expect(details).toContainText(creation.creationId);
    check(await button('导出脱敏文本').count() === 0, 'Creation reconciliation only queries receipts and an expired log recovers the linked business record');
    await closeSheet();
    await button('镜像待核对').click();
    await expect(page.getByRole('row').filter({ hasText: replica.uploadId })).toContainText('结果未知');
    await expect(page.getByText('镜像版本 / 登记编号', { exact: true })).toBeVisible();
    await screenshot('pending-image');
    const reconcilePath = '/api/v1/admin/images/uploads/' + replica.uploadId + '/reconcile';
    const revision = ++replica.revision;
    await button('核对登记回执').click();
    await expect(page.getByText(/记录已变更，已重新读取列表/)).toBeVisible();
    check(!requests.some(item => item.path === reconcilePath), 'A stale pending image revision triggers a refresh without submitting reconciliation');
    await button('核对登记回执').click();
    await expect(page.getByText(/对账返回状态 就绪/)).toBeVisible();
    await expect(page.getByRole('heading', { name: '本页没有可见的待核对记录' })).toBeVisible();
    const posts = requests.filter(item => item.path === reconcilePath && item.method === 'POST');
    check(posts.length === 1 && posts[0].body.revision === revision, 'Confirmed pending receipt reconciles exactly once at the latest revision and leaves the pending list');
}

try {
    browser = await chromium.launch();
    observations.push(...await verifyResourceLifecycle(browser));
    observations.push(...await verifyDesignSystem(browser, evidence));
    observations.push(...await verifyManagementUx(browser, evidence));
    observations.push(...(await verifyVmCreateUx(browser, evidence)).observations);
    observations.push(...await verifyMaintenanceForms(browser, evidence));
    observations.push(...await verifyVmDetailsRegressions(browser, origin, evidence));
    observations.push(...await verifyVmTaskWorkflows(browser, evidence));
    observations.push(...await verifyRememberedLogin(browser, origin, evidence));
    observations.push(...await verifyMaintenance(browser, origin, evidence));
    const context = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 1440, height: 1000 } });
    // Block every non-UI/non-fixture destination, including popup pages. No live host operations.
    await context.route('**/*', async route => {
        const request = route.request();
        const url = new URL(request.url());
        if (url.origin !== origin) {
            unexpected.push(`${request.method()} ${url.origin}${url.pathname}`);
            return route.abort();
        }
        if (url.pathname === '/noVNC/vnc_lite.html') {
            return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>Fixture console</title><p>noVNC destination fixture; no VNC connection.</p>' });
        }
        if (url.pathname.startsWith('/ui/') && request.method() === 'GET') return route.continue();
        if (!url.pathname.startsWith('/api/v1/admin/')) {
            unexpected.push(`${request.method()} ${url.pathname}`);
            return route.abort();
        }
        if (request.headers()['content-type']?.includes('application/octet-stream') || url.pathname.endsWith('/content')) {
            unexpected.push('Unexpected raw upload ' + url.pathname);
            return route.abort();
        }
        const body = request.postDataJSON();
        const headers = request.headers();
        if ('x-kvmcontrol-token' in headers) unexpected.push('Unexpected x-kvmcontrol-token header on ' + url.pathname);
        const authorization = headers['authorization'] || '';
        const token = authorization.startsWith('Bearer ') ? authorization.slice(7) : '';
        const actor = actors[token];
        requests.push({ method: request.method(), path: url.pathname, query: url.search, body, key: headers['idempotency-key'], actor: actor?.role });
        const fail = (message, status = 409, data = {}) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify({ code: 411001, message, data: data ?? {}, time: 0 }) });
        if (url.pathname === '/api/v1/admin/auth/login') {
            const loginToken = { admin: 'fixture-session', reader: 'reader-session', operator: 'operator-session', power: 'power-session', console: 'console-session', audit: 'audit-session', vmreader: 'vmreader-session' }[body.userName] || '';
            if (!loginToken || body.password !== 'fixture-passphrase') return fail('Incorrect username or password.', 401);
            return route.fulfill({ contentType: 'application/json', body: encode({ token: loginToken, actor: actors[loginToken], expiresAt: '2026-11-18T00:00:00Z' }) });
        }
        if (expired || !actor) return fail('Your sign-in session is invalid or expired. Please sign in again.', 401);
        if (url.pathname === '/api/v1/admin/auth/me') return route.fulfill({ contentType: 'application/json', body: encode({ actor, expiresAt: '2026-11-18T00:00:00Z' }) });
        if (url.pathname === '/api/v1/admin/auth/logout') return route.fulfill({ contentType: 'application/json', body: encode(null) });
        const scoped = actor.role !== 'administrator' && !actor.allNodes;
        const permitted = node => !scoped || actor.nodes.some(name => name.toLowerCase() === node.toLowerCase());
        const nodeMatch = url.pathname.match(/^\/api\/v1\/admin\/clusters\/([^/]+)/);
        if (nodeMatch && !permitted(decodeURIComponent(nodeMatch[1]))) return fail('无节点访问权限', 403);
        if (actor.role === 'reader' && request.method() !== 'GET' && !url.pathname.endsWith('/check')) return fail('无变更权限', 403);
        let data;
        let status = 200;
        const adoptionRequest = url.pathname.endsWith('/adoptions/candidates') || url.pathname.endsWith('/adoption');
        if (url.pathname === '/api/v1/admin/access/roles') {
            if (request.method() === 'POST') { data = { ...body, id: newRecordId(), revision: 1, builtIn: false }; roles.push(data); }
            else data = roles;
        } else if (url.pathname === '/api/v1/admin/access/permissions') data = { actor, roles, permissions: actor.permissions, catalog: admin.permissions.map(name => ({ name, displayName: name, description: 'Fixture permission', scope: name === 'audit.read' ? 'global' : 'node' })) };
        else if (url.pathname === '/api/v1/admin/images/directory' && request.method() === 'GET') {
            if (!managedNodes.some(item => item.name === url.searchParams.get('node'))) return fail('未选择登记节点');
            data = { directory: imageDirectory };
        } else if (url.pathname === '/api/v1/admin/images/pathregistrations' && request.method() === 'POST') {
            if (++registrationAttempts === 1) return route.abort('failed');
            data = body.versionId ? replica : registration;
        } else if (url.pathname === '/api/v1/admin/images/uploads/' + registration.uploadId && request.method() === 'GET') {
            data = registration;
        } else if (url.pathname === '/api/v1/admin/images/uploads/' + replica.uploadId && request.method() === 'GET') {
            data = replica;
        } else if (url.pathname === '/api/v1/admin/images/uploads/' + replica.uploadId + '/reconcile' && request.method() === 'POST') {
            if (body.revision !== replica.revision) return fail('登记版本冲突');
            replica.status = 'ready';
            replica.revision++;
            data = replica;
        } else if (url.pathname.startsWith('/api/v1/admin/images/versions') && ['GET', 'PUT'].includes(request.method())) {
            const version = { versionId: images[0].id, name: images[0].name, osFamily: 'Ubuntu', architecture: 'x86_64', sha256: 'a'.repeat(64), sizeBytes: 1048576, virtualSizeBytes: 10737418240, fileName: 'img_fixture.qcow2', status: 'ready', enabled: true, revision: 1, createdAt: stamp, updatedAt: stamp };
            data = url.pathname.endsWith('/replicas') ? [{ ...version, node: 'node-a', nodeId: managedNodes[0].id, agentId: '77777777-7777-4777-8777-777777777777', validationVersion: '1', observedAt: stamp }] : request.method() === 'PUT' ? { ...version, ...body } : [version];
        } else if (url.pathname.startsWith('/api/v1/admin/ipam/pools')) {
            if (request.method() === 'POST' && url.pathname === '/api/v1/admin/ipam/pools') { poolFixture = { ...body, ...metadata, id: '9'.repeat(32), registeredAddresses: 0, availableAddresses: 0, occupiedAddresses: 0, nodeBindings: body.nodeBindings.map(item => ({ ...item, nodeName: 'node-a' })) }; data = poolFixture; }
            else if (url.pathname.endsWith('/addresses') && request.method() === 'POST') { assert.equal(body.revision, poolFixture.revision); addressFixtures.push(...body.addresses.map((address, index) => ({ id: `address-${index}`, poolId: poolFixture.id, address, state: 'available', bindingId: null, revision: 1 }))); poolFixture.revision++; poolFixture.registeredAddresses = addressFixtures.length; poolFixture.availableAddresses = addressFixtures.length; data = addressFixtures; }
            else if (url.pathname.endsWith('/addresses')) data = { items: addressFixtures, nextCursor: null };
            else if (url.pathname.endsWith('/bindings')) data = { items: [], nextCursor: null };
            else if (url.pathname === '/api/v1/admin/ipam/pools') data = { items: poolFixture ? [poolFixture] : [], nextCursor: null };
            else data = poolFixture;
        }
        else if (url.pathname.endsWith('/metadata')) {
            if (body.nodeId !== vm.nodeId || body.uuid !== vm.uuid || body.revision !== vm.metadata.revision) return fail('备注版本冲突');
            vm.metadata = { displayName: body.displayName, notes: body.notes, revision: vm.metadata.revision + 1 }; data = vm.metadata;
        } else if (url.pathname === '/api/v1/admin/clusters/node-a/operations/pending' && request.method() === 'GET') {
            const kind = url.searchParams.get('kind');
            const after = url.searchParams.get('after');
            if (url.searchParams.get('limit') !== '50') return fail('分页参数错误');
            if (kind === 'creation') {
                if (after && after !== creation.id) return fail('创建游标错误');
                const item = after
                    ? { id: '4d'.repeat(16), target: 'reserved-vm', state: 'reserved', revision: 1, updatedAt: stamp }
                    : { id: creation.id, target: creation.name, state: creation.state, revision: creation.revision, updatedAt: stamp, operationId: creation.operationId };
                data = { items: creation.state === 'bound' ? [] : [item], nextCursor: after || creation.state === 'bound' ? null : creation.id };
            } else if (kind === 'upload') {
                const item = { id: replica.uploadId, target: replica.versionId, state: replica.status, revision: replica.revision, updatedAt: stamp };
                data = { items: replica.status === 'ready' ? [] : [item], nextCursor: null };
            } else return fail('待核对类型错误');
        } else if (url.pathname === '/api/v1/admin/clusters/node-a/provisioning/' + creation.id && request.method() === 'GET') {
            data = creation;
        } else if (url.pathname === '/api/v1/admin/clusters/node-a/provisioning/' + creation.id + '/reconcile' && request.method() === 'POST') {
            creation.state = 'bound';
            creation.revision++;
            data = creation;
        } else if (url.pathname === '/api/v1/admin/clusters/node-a/operations/' + creation.operationId && request.method() === 'GET') {
            data = { ...accepted, id: creation.operationId, type: 'vm.create', status: 'aborted', provisioningIntentId: creation.id,
                steps: [{ stage: 'execute', status: 'aborted', startedAt: stamp }] };
        } else if (url.pathname === '/api/v1/admin/clusters/node-a/operations/op-expired' && request.method() === 'GET') {
            return fail('任务已过期', 404, { provisioningIntentId: creation.id });
        } else if (url.pathname.endsWith('/operations/page')) {
            const cursor = url.searchParams.get('cursor');
            if (expiredOperations && cursor) return fail('任务游标已过期', 409);
            if (sparseOperations) data = { items: [], hasMore: !cursor, nextCursor: !cursor ? 'sparse-next' : null, scanLimitReached: true };
            else {
                const target = url.searchParams.get('target');
                const nodeA = url.pathname.includes('/node-a/');
                const current = target ? { ...accepted, target, id: 'op-create', type: 'vm.create', status: 'succeeded' } : accepted;
                const items = nodeA ? [current] : cursor === 'page-3' ? [{ ...bookmark, id: 'oldest' }]
                    : Array.from({ length: 50 }, (_, i) => ({ ...bookmark, id: (cursor ? 'second-' : 'first-') + i }));
                const nextCursor = nodeA || cursor === 'page-3' ? null : cursor ? 'page-3' : 'page-2';
                data = { items, hasMore: !!nextCursor, nextCursor, scanLimitReached: false };
            }
        } else if (adoptionRequest && actor.role !== 'administrator') return fail('接管需要管理员权限', 403);
        else if (url.pathname.endsWith('/adoptions/candidates')) {
            data = { enabled: adoptionEnabled, candidates: adoptionEnabled && !adopted ? [adoptionCandidate, ineligibleCandidate] : [] };
        } else if (url.pathname.endsWith('/vms/legacy-01/adoption')) {
            if (!adoptionEnabled) return fail('节点接管策略未启用');
            if (request.method() === 'GET') {
                adoptionPreviewReads++;
                if (adoptionPreviewReads === 1) return fail('接管预检失败，请手动刷新预览。');
                data = {
                    candidate: { ...adoptionCandidate, configOnly: adopted },
                    configurationFingerprint: adoptionFingerprint,
                    persistentVirtualCpuCount: 4,
                    persistentMemoryMiB: 4096,
                    ...(storageManifestMissing ? {} : {
                        fullEligible: !storageBlocked,
                        fullReason: storageBlocked ? '检测到共享磁盘，拒绝完全接管。' : '',
                        storageFingerprint,
                        storage: storageBlocked ? [{ ...storage[0], managed: false, canResize: false, reason: '磁盘被其他虚拟机共享，必须保留。' }, storage[1]] : storage,
                    }),
                };
            } else {
                adoptionAttempts++;
                assert.equal(body.uuid, adoptionCandidate.uuid);
                assert.equal(body.configurationFingerprint, adoptionFingerprint);
                assert.ok(request.headers()['idempotency-key']);
                if (adoptionAttempts === 1) { adoptionFingerprint = 'fixture-configuration-v2'; return fail('配置已改变，请刷新预览后重试。'); }
                if (adoptionAttempts === 2) return route.abort('failed');
                if (body.full) {
                    assert.equal(body.storageFingerprint, storageFingerprint);
                    assert.equal(Object.keys(body).sort().join(','), 'configurationFingerprint,full,storageFingerprint,uuid');
                    assert.equal(storageBlocked || storageManifestMissing, false);
                    fullAdoptionAttempts++;
                    if (fullAdoptionAttempts === 1) { storageFingerprint = 'fixture-storage-v2'; return fail('存储清单已变化，请刷新完全接管预览。', 412); }
                    if (fullAdoptionAttempts === 2) return route.abort('failed');
                    externalVm.configOnly = false;
                    externalVm.fullAdopted = true;
                    adoptedConfiguration.configOnly = false;
                    adoptedConfiguration.fullAdopted = true;
                    adoptedConfiguration.systemDisk = { file: 'disk.qcow2', target: 'vda', sizeGiB: 40, canResize: true, resizeReason: '', adopted: true };
                } else {
                    assert.equal(body.full, false);
                    assert.equal(Object.hasOwn(body, 'storageFingerprint'), false);
                    externalVm.configOnly = true;
                    externalVm.fullAdopted = false;
                    adoptedConfiguration.configOnly = true;
                    adoptedConfiguration.fullAdopted = false;
                    adoptedConfiguration.systemDisk = null;
                }
                adopted = true;
                return route.fulfill({ status: 202, headers: { Location: '/api/v1/admin/clusters/node-a/operations/op-adopt' }, contentType: 'application/json', body: encode({ ...accepted, id: 'op-adopt', type: 'vm.adopt' }) });
            }
        } else if (url.pathname.endsWith('/vms/legacy-01/config')) {
            if (request.method() === 'PUT') {
                if (body.virtualCpuCount !== undefined) adoptedConfiguration.persistentVirtualCpuCount = body.virtualCpuCount;
                if (body.memoryMiB !== undefined) adoptedConfiguration.persistentMemoryMiB = body.memoryMiB;
                data = { ...adoptedConfiguration, persistentApplied: true, liveApplied: false, liveMessage: adoptedConfiguration.fullAdopted ? '完全接管的持久资源已更新' : '仅配置接管的持久资源已更新' };
            } else data = adoptedConfiguration;
        } else if (url.pathname.endsWith('/vms/legacy-01/disk')) {
            assert.equal(adoptedConfiguration.systemDisk?.canResize, true);
            assert.equal(adoptedConfiguration.systemDisk?.adopted, true);
            adoptedConfiguration.systemDisk.sizeGiB = body.sizeGiB;
            data = adoptedConfiguration.systemDisk;
        } else if (url.pathname.endsWith('/vms/legacy-01/power')) {
            return route.fulfill({ status: 202, headers: { Location: '/api/v1/admin/clusters/node-a/operations/op-adopt-power' }, contentType: 'application/json', body: encode({ ...accepted, id: 'op-adopt-power', type: 'vm.power' }) });
        } else if (url.pathname.endsWith('/vms/legacy-01') && request.method() === 'DELETE') {
            assert.equal(url.searchParams.get('deleteStorage'), 'false');
            status = 202;
            data = { ...accepted, id: 'op-delete-legacy', type: 'vm.delete' };
        } else if (url.pathname.endsWith('/vms/legacy-01')) data = externalVm;
        else if (url.pathname === '/api/v1/admin/audits') {
            if (!actor.permissions.includes('audit.read')) return fail('无访问权限', 403);
            const before = Number(url.searchParams.get('before') || Infinity);
            data = audit.filter(event => event.id < before).slice(0, 50);
        } else if (url.pathname.startsWith('/api/v1/admin/resources/') || url.pathname.startsWith('/api/v1/admin/access/users')) {
            const match = url.pathname.match(/^\/api\/v1\/admin\/(?:resources\/(regions|nodegroups|nodes|images)|access\/(users))(?:\/([^/]+))?(?:\/(check))?$/);
            if (!match) { unexpected.push(`${request.method()} ${url.pathname}`); return route.abort(); }
            const kind = match[1] || match[2];
            const collection = { regions, 'nodegroups': nodeGroups, nodes: managedNodes, images, users }[kind];
            const record = collection.find(item => item.id === match[3]);
            if (match[4] === 'check') {
                if (!record || !permitted(record.name)) return fail('无节点访问权限', 403);
                data = { checkedAt: stamp, reachable: true, status: 'ready', message: '代理连接正常。', latencyMs: 8, hostName: 'fixture-host', agentVersion: '1.0.0', inventorySupported: true };
                record.lastCheck = data;
            } else if (request.method() === 'GET') {
                if (kind === 'users' && actor.role !== 'administrator') return fail('无访问权限', 403);
                data = kind === 'nodes' ? collection.filter(item => permitted(item.name)) : collection;
            } else {
                if (actor.role !== 'administrator') return fail('无变更权限', 403);
                if (request.method() === 'POST') {
                    const safe = { ...body };
                    delete safe.rpcToken; delete safe.password;
                    data = { ...safe, ...metadata, id: newRecordId(), ...(kind === 'nodes' ? { rpcTokenConfigured: true, lastCheck: null } : {}) };
                    collection.push(data);
                    status = 200;
                } else if (!record) return fail('记录不存在', 404);
                else if (request.method() === 'PUT') {
                    if (kind === 'regions' && record.id === regions[0].id && regionConflict) { regionConflict = false; record.revision++; return fail('资源版本冲突，请刷新。'); }
                    if (body.revision !== record.revision) return fail('资源版本冲突，请刷新。');
                    const safe = { ...body };
                    delete safe.rpcToken; delete safe.password;
                    Object.assign(record, safe, { revision: record.revision + 1 });
                    data = record;
                } else if (request.method() === 'DELETE') {
                    if (Number(url.searchParams.get('revision')) !== record.revision) return fail('资源版本冲突，请刷新。');
                    collection.splice(collection.indexOf(record), 1);
                    data = { deleted: true };
                }
            }
        } else if (url.pathname === '/api/v1/admin/clusters') {
            data = ['node-a', 'node-b'].filter(permitted).map(node => ({ node, online: node === 'node-a', lastSeen: stamp, host: node === 'node-a' ? { cpuUsageRatio: .27, memoryTotalBytes: 34359738368, memoryAvailableBytes: 21474836480, diskTotalBytes: 1099511627776, diskAvailableBytes: 549755813888 } : undefined, virtualMachines: { managedCount: node === 'node-a' ? 5 : null, activeCount: node === 'node-a' ? 2 : null, allocatedMemoryMiB: node === 'node-a' ? 4096 : undefined } }));
        } else if (url.pathname.endsWith('/inventory')) {
            if (inventoryUnavailable || url.pathname.includes('/node-b/')) return fail('节点代理不支持资源清单，请升级代理后重试。', 502);
            data = nodeInventory;
        } else if (request.method() === 'GET' && /^\/api\/v1\/admin\/clusters\/node-a\/vms\/(web-01|legacy-01)\/(network|metrics\/history)$/.test(url.pathname)) {
            const machine = url.pathname.includes('/legacy-01/') ? externalVm : vm;
            if (url.searchParams.get('uuid') !== machine.uuid) return fail('虚拟机 UUID 不匹配');
            if (url.pathname.endsWith('/network')) {
                data = machine === vm && actor !== reader ? network : {
                    uuid: machine.uuid, mac: null, bridge: null, source: 'unknown', address: null, gateway: null,
                    dnsServers: null, guestAgent: 'notConfigured', interfaces: null, observedAt: stamp,
                };
            } else {
                const hours = Number(url.searchParams.get('hours'));
                if (![1, 24, 168].includes(hours)) return fail('监控范围错误');
                data = { points: machine === vm ? historyPoints(hours) : [] };
            }
        } else if (url.pathname.endsWith('/config')) {
            if (request.method() === 'PUT') {
                if (body.virtualCpuCount !== undefined) configuration.persistentVirtualCpuCount = body.virtualCpuCount;
                if (body.memoryMiB !== undefined) configuration.persistentMemoryMiB = body.memoryMiB;
                configWrites++;
                if (configWrites > 1 && body.applyLive) {
                    configuration.liveVirtualCpuCount = configuration.persistentVirtualCpuCount;
                    configuration.liveMemoryMiB = configuration.persistentMemoryMiB;
                }
                data = { ...configuration, persistentApplied: true, liveApplied: configWrites > 1 && body.applyLive, liveMessage: configWrites === 1 ? 'Fixture: hot update temporarily unavailable' : '运行配置已应用' };
            } else data = configuration;
        } else if (url.pathname.endsWith('/disk')) {
            configuration.systemDisk.sizeGiB = body.sizeGiB;
            data = configuration.systemDisk;
        } else if (url.pathname.endsWith('/consoles')) {
            status = 200;
            data = { url: '/noVNC/vnc_lite.html?scale=true#password=fixture-password', expiresAt: new Date(Date.now() + 300000).toISOString() };
        } else if (url.pathname.endsWith('/vms')) {
            if (request.method() === 'POST') {
                if (++createAttempts === 1) return route.abort('failed');
                status = 202;
                data = { ...accepted, id: 'op-create', type: 'vm.create' };
            } else data = adopted ? [vm, externalVm] : [vm];
        }
        else if (url.pathname.endsWith('/vms/web-01')) data = { ...vm, primaryIp: null };
        else if (url.pathname.endsWith('/networks/bridges')) {
            if (request.method() === 'GET') data = [];
            else {
                bridgeAttempts++;
                if (bridgeAttempts === 1) return route.abort('failed');
                status = 202;
                data = accepted;
            }
        } else if (url.pathname.endsWith('/networks/natrules')) data = [];
        else if (url.pathname.endsWith('/operations/op-bridge')) {
            data = { ...accepted, status: 'succeeded', completedAt: '2026-11-15T12:31:01Z', result: { name: 'br-new', type: 'linux', ports: [], up: true } };
        } else if (url.pathname.endsWith('/operations/op-adopt') || url.pathname.endsWith('/operations/op-adopt-power') || url.pathname.endsWith('/operations/op-delete-legacy')) {
            data = { ...accepted, id: url.pathname.endsWith('op-adopt') ? 'op-adopt' : url.pathname.endsWith('op-adopt-power') ? 'op-adopt-power' : 'op-delete-legacy', type: url.pathname.endsWith('op-adopt') ? 'vm.adopt' : url.pathname.endsWith('op-adopt-power') ? 'vm.power' : 'vm.delete', status: 'succeeded', completedAt: stamp, result: externalVm };
        } else if (url.pathname.endsWith('/operations/op-create')) data = { ...accepted, id: 'op-create', type: 'vm.create', status: 'succeeded', result: vm };
        else if (url.pathname.endsWith('/operations/op-bookmark')) data = bookmark;
        else if (url.pathname.endsWith('/operations')) {
            if (url.pathname.includes('/node-a/')) data = [accepted];
            else {
                const cursor = url.searchParams.get('before');
                if (!cursor) data = Array.from({ length: 50 }, (_, i) => ({ ...bookmark, id: `first-${i}` }));
                else if (cursor === bookmark.createdAt) data = Array.from({ length: 50 }, (_, i) => ({ ...bookmark, id: `second-${i}`, createdAt: '2026-11-15T12:30:00.1231000Z' }));
                else data = [{ ...bookmark, id: 'oldest', createdAt: '2026-11-15T12:29:00Z' }];
            }
        } else if (/\/clusters\/node-[ab]$/i.test(url.pathname)) {
            data = { node: 'node-a', hostName: 'fixture-host', libvirtUri: 'qemu:///system', hypervisorType: 'QEMU', hypervisorVersion: 'Compiled against library: libvirt 11.10.0\nUsing library: libvirt 11.10.0\nUsing API: QEMU 11.10.0\nRunning hypervisor: QEMU 10.1.0', metrics: { virtualMachineDirectory: '/vms' } };
        } else {
            unexpected.push(`${request.method()} ${url.pathname}`);
            return route.abort();
        }
        await route.fulfill({ status, contentType: 'application/json', body: encode(data) });
    });
    page = await context.newPage();
    page.setDefaultTimeout(10000);
    page.on('pageerror', error => errors.push(error.message));
    await page.goto(`${origin}/ui/#/overview?node=node-a`, { waitUntil: 'networkidle' });
    const buttonBackground = await page.locator('.login-card button[type="submit"]').evaluate(button => getComputedStyle(button).backgroundColor);
    check(buttonBackground !== 'rgba(0, 0, 0, 0)', 'Semi theme variables style the primary login button');
    await screenshot('login');
    await page.getByLabel('用户名', { exact: true }).fill('admin');
    await page.getByLabel('密码', { exact: true }).fill('wrong-password');
    await page.locator('.login-card button[type="submit"]').click();
    await page.getByText('用户名或密码错误', { exact: true }).waitFor();
    observations.push('Wrong account credentials translate the English backend error into Chinese');
    await page.getByLabel('密码', { exact: true }).fill('fixture-passphrase');
    await page.getByText('在当前标签页保留会话', { exact: true }).click();
    await page.locator('.login-card button[type="submit"]').click();
    await page.getByRole('heading', { name: '基础设施概览', exact: true }).waitFor();
    await page.getByText('fixture-host', { exact: true }).waitFor();
    observations.push(...await verifyWorkspaceUx(page, evidence));
    check(await page.getByText('不可用', { exact: true }).count() >= 2, 'Missing node metrics remain unavailable');
    const vmStats = page.locator('.stat-tile').filter({ hasText: '受管虚拟机' });
    await expect(vmStats.locator('.stat-value')).toHaveText('5台');
    await expect(vmStats.locator('.stat-footnote')).toHaveText('活动 2 台 · 1 个节点已上报总数');
    await expect(page.getByRole('row').filter({ hasText: 'node-a' })).toContainText('2 / 5');
    await expect(page.getByRole('row').filter({ hasText: 'node-b' })).toContainText('— / —');
    observations.push('Overview separates active and managed VM counts and excludes missing samples from the totals');
    await page.getByRole('button', { name: '收起导航', exact: true }).click();
    check(await page.locator('.sidebar').evaluate(element => element.getBoundingClientRect().width < 80), 'Collapsed navigation makes more room for content');
    await navigate('基础设施概览');
    await page.getByRole('button', { name: '展开导航', exact: true }).click();
    await page.getByText('fixture-host', { exact: true }).waitFor();
    await screenshot('overview');
    const resourceChart = page.getByRole('img', { name: '节点 CPU、内存和存储使用率对比', exact: true });
    await expect(resourceChart.locator('svg')).toBeVisible();
    await page.getByText('查看图表数据', { exact: true }).click();
    await resourceChart.scrollIntoViewIfNeeded();
    const chartBounds = await resourceChart.boundingBox();
    await page.mouse.move(chartBounds.x + chartBounds.width * .55, chartBounds.y + 100);
    await page.mouse.wheel(0, -480);
    await expect(page.locator('.chart-range')).not.toHaveText('显示范围 0–100%');
    const zoomedRange = await page.locator('.chart-range').innerText();
    await page.mouse.move(chartBounds.x + chartBounds.width * .55, chartBounds.y + 100);
    await page.mouse.down();
    await page.mouse.move(chartBounds.x + chartBounds.width * .72, chartBounds.y + 100, { steps: 8 });
    await page.mouse.up();
    await expect(page.locator('.chart-range')).not.toHaveText(zoomedRange);
    const zoomRange = await page.locator('.chart-range').innerText();
    await page.getByRole('button', { name: '刷新数据', exact: true }).first().click();
    await page.getByText('fixture-host', { exact: true }).waitFor();
    await expect(page.locator('.chart-range')).toHaveText(zoomRange);
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    await expect(page.locator('.chart-range')).toHaveText(zoomRange);
    await page.getByRole('button', { name: '切换主题', exact: true }).click();
    await page.getByRole('button', { name: '重置节点 CPU、内存和存储使用率对比缩放', exact: true }).click();
    await expect(page.locator('.chart-range')).toHaveText('显示范围 0–100%');
    check(true, 'ECharts wheel zoom and drag pan work, survive refresh and theme changes, and reset through the visible button');
    check(await page.locator('.chart-values').innerText().then(text => text.includes('离线') && text.includes('不可用')), 'Charts preserve offline and missing measurements as unavailable');
    await page.getByText('查看图表数据', { exact: true }).click();
    check(requests.some(request => request.path === '/api/v1/admin/auth/me'), 'Account session is verified through auth/me before resource requests');
    check(await page.evaluate(() => !JSON.stringify(localStorage).includes('fixture-passphrase') && !JSON.stringify(sessionStorage).includes('fixture-passphrase')), 'Account password is absent from browser storage');
    await navigate('区域');
    await page.getByRole('heading', { name: '区域管理', exact: true }).waitFor();
    await page.getByRole('button', { name: /编辑$/ }).first().click();
    await page.getByLabel('区域名称', { exact: true }).fill('华东主区域');
    await page.getByRole('button', { name: '保存', exact: true }).click();
    await page.getByText(/资源版本冲突，请刷新。/).waitFor();
    const regionWrites = requests.filter(request => request.method === 'PUT' && request.path.includes('/resources/regions/'));
    check(regionWrites.at(-1).body.revision === 1, 'Resource update includes the loaded revision and preserves an HTTP 409 conflict');
    await screenshot('resource-conflict');
    await page.getByRole('button', { name: '刷新列表并关闭', exact: true }).click();
    await page.getByRole('button', { name: /编辑$/ }).first().click();
    await page.getByLabel('区域名称', { exact: true }).fill('华东主区域');
    await page.getByRole('button', { name: '保存', exact: true }).click();
    await page.getByText('华东主区域', { exact: true }).waitFor();
    check(requests.filter(request => request.method === 'PUT' && request.path.includes('/resources/regions/')).at(-1).body.revision === 2, 'Reopening a conflicted resource uses its latest revision');
    await page.getByRole('button', { name: /添加区域$/ }).click();
    await page.getByLabel('区域名称', { exact: true }).fill('临时区域');
    await page.getByRole('button', { name: '保存', exact: true }).click();
    await page.getByRole('button', { name: '删除区域 临时区域', exact: true }).click();
    await page.getByRole('button', { name: '确认删除', exact: true }).click();
    await page.getByRole('button', { name: '删除区域 临时区域', exact: true }).waitFor({ state: 'hidden' });
    check(requests.some(request => request.method === 'DELETE' && request.path.includes('/resources/regions/') && request.query === '?revision=1'), 'Resource delete sends the revision and accepts deleted:true');
    await navigate('节点组');
    await page.getByRole('button', { name: /添加节点组$/ }).click();
    await page.getByLabel('节点组名称', { exact: true }).fill('临时节点组');
    await selectOption('directory-region', '华东主区域');
    await page.getByRole('button', { name: '保存', exact: true }).click();
    await page.getByText('临时节点组', { exact: true }).waitFor();
    check(requests.findLast(request => request.method === 'POST' && request.path.endsWith('/nodegroups')).body.regionId === regions[0].id, 'Node group creation sends the selected region immediately');
    await page.getByRole('button', { name: '删除节点组 临时节点组', exact: true }).click();
    await page.getByRole('button', { name: '确认删除', exact: true }).click();
    await page.getByRole('button', { name: '删除节点组 临时节点组', exact: true }).waitFor({ state: 'hidden' });
    await navigate('节点');
    await verifyCopyValue(page.getByRole('row').filter({ hasText: '主计算节点' }).getByRole('button', { name: '复制节点技术名', exact: true }), 'node-a', '节点技术名', { rowNavigation: true });
    await page.getByRole('row').filter({ hasText: '主计算节点' }).getByRole('button', { name: /编辑$/ }).click();
    check(await page.locator('#managed-node-token').inputValue() === '', 'Editing a node never reveals its configured RPC token');
    await page.getByLabel('显示名称', { exact: true }).fill('主计算节点已更新');
    await page.getByRole('button', { name: '保存节点', exact: true }).click();
    await page.locator('button.resource-link').filter({ hasText: '主计算节点已更新' }).waitFor();
    const nodeUpdate = requests.findLast(request => request.method === 'PUT' && request.path.includes('/resources/nodes/'));
    check(nodeUpdate.body.revision === 1 && !('rpcToken' in nodeUpdate.body) && !('name' in nodeUpdate.body), 'Node edit preserves its immutable name and omits a blank token');
    await page.getByRole('button', { name: '检查节点 node-a 连接', exact: true }).click();
    await page.getByRole('heading', { name: '连接检查 · node-a', exact: true }).waitFor();
    check(requests.findLast(request => request.path.endsWith('/check')).body === null, 'Node connectivity check is bodyless and addressed by resource ID');
    await screenshot('nodes');
    await navigate('镜像');
    await page.getByRole('heading', { name: '镜像版本与节点副本', exact: true }).waitFor();
    await verifyCopyValue(button('复制镜像 SHA-256'), 'a'.repeat(64), '镜像 SHA-256');
    await page.getByRole('button', { name: '节点副本', exact: true }).click();
    await page.getByText('77777777-7777-4777-8777-777777777777', { exact: true }).waitFor();
    check(await page.getByText('Ready（已发布）', { exact: true }).count() >= 1, 'Image page separates immutable versions and verified Ready node replicas');
    await screenshot('images');
    await closeSheet();
    await verifyImageRegistration();
    await navigate('IP 地址台账');
    await page.getByRole('button', { name: '创建地址池', exact: true }).click();
    await page.locator('#pool-name').fill('Fixture IPv4 pool');
    await page.locator('#pool-cidr').fill('192.0.2.0/24');
    await page.locator('#pool-gateway').fill('192.0.2.1');
    await page.locator('#pool-bindings').fill(`${managedNodes[0].id},br-prod`);
    await page.getByRole('button', { name: '保存地址池', exact: true }).click();
    await page.getByRole('button', { name: '地址与绑定', exact: true }).click();
    await page.locator('#register-addresses').fill('192.0.2.10\n192.0.2.11');
    await page.getByRole('button', { name: '登记地址', exact: true }).click();
    await page.getByText('192.0.2.10', { exact: true }).waitFor();
    check(requests.findLast(request => request.method === 'POST' && request.path.endsWith('/addresses')).body.addresses.length === 2 && !requests.some(request => /force-free|\/release$/.test(request.path)), 'IPAM registers bounded explicit addresses with pool revision and exposes no force-free state mutation');
    await screenshot('ipam-addresses');
    await page.setViewportSize({ width: 390, height: 844 });
    check(await page.locator('.semi-sidesheet-inner').evaluate(element => { const box = element.getBoundingClientRect(); return box.left >= 0 && box.right <= innerWidth + 1; }), 'IPAM address and binding sheet fits 390px width');
    await screenshot('ipam-mobile');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await closeSheet();
    await navigate('用户与权限');
    await page.getByRole('button', { name: '创建自定义角色', exact: true }).click();
    await page.locator('#role-name').fill('power-only');
    await page.locator('#role-display').fill('仅电源操作');
    await page.getByText('vm.power', { exact: true }).first().click();
    await page.getByRole('button', { name: '保存角色', exact: true }).click();
    await page.getByText('仅电源操作', { exact: false }).first().waitFor();
    check(requests.findLast(request => request.method === 'POST' && request.path === '/api/v1/admin/access/roles').body.permissions.join(',') === 'vm.power', 'Custom-role editor sends only explicitly selected permissions without prerequisite grants');
    await page.getByRole('button', { name: /添加用户$/ }).click();
    await page.getByLabel('用户名', { exact: true }).fill('audit-reader');
    await page.getByLabel('显示名称', { exact: true }).fill('审计巡检员');
    await page.getByLabel('登录密码', { exact: true }).fill('temporary-passphrase');
    await page.getByLabel('允许访问的节点', { exact: true }).fill('node-a\nnode-b');
    await page.getByRole('button', { name: '保存用户', exact: true }).click();
    await page.getByRole('row').filter({ hasText: '审计巡检员' }).waitFor();
    check(!await page.evaluate(() => JSON.stringify(sessionStorage).includes('temporary-passphrase') || JSON.stringify(localStorage).includes('temporary-passphrase')), 'New administrator passwords never persist in web storage');
    await page.getByRole('button', { name: '删除用户 audit-reader', exact: true }).click();
    await page.getByRole('button', { name: '确认删除', exact: true }).click();
    await page.getByRole('button', { name: '删除用户 audit-reader', exact: true }).waitFor({ state: 'hidden' });
    await screenshot('access');
    check(await page.getByRole('button', { name: '删除用户 admin', exact: true }).count() === 0, 'Current administrator has no self-delete action');
    await navigate('审计日志');
    await page.getByRole('button', { name: '查看审计记录 101', exact: true }).click();
    await page.getByRole('heading', { name: '安全变更摘要', exact: true }).waitFor();
    check(!(await page.locator('.semi-sidesheet-body').innerText()).includes('<img') && !await page.evaluate(() => window.auditInjected) && await page.getByText(/部分未展示/).count() === 1, 'Audit summaries allowlist known typed paths and omit unknown markup without raw JSON fallback');
    await screenshot('audit');
    await closeSheet();
    await page.getByRole('button', { name: '更早记录', exact: true }).click();
    await page.getByRole('button', { name: '查看审计记录 51', exact: true }).waitFor();
    await page.getByRole('button', { name: '刷新数据', exact: true }).click();
    await page.getByRole('button', { name: '查看审计记录 51', exact: true }).waitFor();
    check(await page.getByRole('button', { name: '查看审计记录 101', exact: true }).count() === 0 && requests.filter(request => request.path === '/api/v1/admin/audits').at(-1).query.includes('before=52'), 'Audit refresh stays on the current numeric cursor page without merging latest records');
    await page.getByRole('button', { name: '上一页', exact: true }).click();
    await page.getByRole('button', { name: '查看审计记录 101', exact: true }).waitFor();
    await navigate('虚拟机');
    await page.locator('button.resource-link').filter({ hasText: 'web-01' }).waitFor();
    const isAdoptionRequest = request => request.path.endsWith('/adoptions/candidates') || request.path.endsWith('/adoption');
    check(!requests.some(isAdoptionRequest) && await page.locator('button.resource-link').filter({ hasText: 'legacy-01' }).count() === 0, 'Opening the managed VM page neither discovers external domains nor lists an unadopted VM');
    await page.getByRole('button', { name: '接管现有虚拟机', exact: true }).click();
    await page.getByText(/Provisioning__AllowExistingVirtualMachineAdoption=true/).waitFor();
    check(requests.filter(isAdoptionRequest).length === 1 && await page.getByRole('button', { name: /预览接管/ }).count() === 0 && await page.getByRole('button', { name: '确认接管', exact: true }).count() === 0, 'Default-disabled agent adoption policy explains explicit opt-in and offers no adoption action');
    await screenshot('adoption-disabled');
    await page.getByRole('button', { name: '取消', exact: true }).click();
    adoptionEnabled = true;
    await page.getByRole('button', { name: '接管现有虚拟机', exact: true }).click();
    await page.getByRole('button', { name: '预览接管 legacy-01', exact: true }).waitFor();
    check(await page.getByRole('button', { name: '预览接管 temporary-01', exact: true }).isDisabled(), 'Ineligible candidates expose their reason and cannot be previewed for adoption');
    check(!requests.some(request => request.path.endsWith('/adoption')), 'Opening candidates does not automatically load or submit an adoption preview');
    await page.getByRole('button', { name: '预览接管 legacy-01', exact: true }).click();
    await page.getByText('接管预检失败，请手动刷新预览。', { exact: true }).waitFor();
    check(adoptionPreviewReads === 1, 'A preview precondition HTTP 409 stays visible without automatic retries');
    const adoptionPreview = page.getByRole('region', { name: '接管预览', exact: true });
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await expect(page.locator('#adopt-vm-confirm')).toBeEnabled();
    const adoptionModes = adoptionPreview.getByRole('radiogroup', { name: '接管范围', exact: true });
    const adoptionConfirm = adoptionPreview.getByRole('button', { name: '确认接管', exact: true });
    const fullConsent = adoptionPreview.getByRole('checkbox', { name: '完全接管，允许管理与删除已确认资源', exact: true });
    const configurationConsent = adoptionPreview.getByRole('checkbox', { name: '仅接管配置，不接管磁盘', exact: true });
    await expect(adoptionModes.getByRole('radio', { name: '完全接管', exact: true })).toBeChecked();
    await expect(adoptionPreview.getByText('disk.qcow2', { exact: true })).toBeVisible();
    const manifest = adoptionPreview.locator('.adoption-storage');
    check((await manifest.innerText()).includes('vda') && (await manifest.innerText()).includes('base.qcow2') && (await manifest.innerText()).includes('保留') && !(await manifest.innerText()).includes('/vms/'), 'Full preview lists storage target basenames, ownership and retained-resource reasons');
    await adoptionConfirm.click();
    await page.getByText('输入的名称不匹配，请输入完整虚拟机名称。', { exact: true }).waitFor();
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionConfirm.click();
    await page.getByText('请明确确认完全接管及其管理、删除范围。', { exact: true }).waitFor();
    check(!requests.some(request => request.method === 'POST' && request.path.endsWith('/adoption')), 'Full adoption requires a typed name and its own explicit consent without automatic POST');
    await adoptionPreview.getByText('完全接管，允许管理与删除已确认资源', { exact: true }).click();
    await screenshot('adoption-full-preview');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(adoptionModes).toBeVisible();
    check(await page.locator('.semi-modal-content').evaluate(element => { const box = element.getBoundingClientRect(); return box.left >= 0 && box.right <= innerWidth + 1; }) && await page.locator('.semi-modal-body').evaluate(element => element.scrollWidth <= element.clientWidth + 1), 'Full adoption preview fits a 390px viewport without horizontal overflow');
    await screenshot('adoption-full-mobile');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await adoptionModes.getByText('仅配置接管', { exact: true }).click();
    await expect(page.locator('#adopt-vm-confirm')).toHaveValue('');
    await expect(configurationConsent).not.toBeChecked();
    await adoptionPreview.getByText('仅接管配置，不接管磁盘', { exact: true }).click();
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionModes.getByText('完全接管', { exact: true }).click();
    await expect(fullConsent).not.toBeChecked();
    await expect(page.locator('#adopt-vm-confirm')).toHaveValue('');
    await adoptionModes.getByText('仅配置接管', { exact: true }).click();
    await expect(configurationConsent).not.toBeChecked();
    check(true, 'Switching either direction clears the typed name and both independent consent states');
    storageBlocked = true;
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await page.getByText('检测到共享磁盘，拒绝完全接管。', { exact: true }).waitFor();
    await expect(fullConsent).toBeDisabled();
    await expect(adoptionConfirm).toBeDisabled();
    await expect(adoptionPreview.getByText('磁盘被其他虚拟机共享，必须保留。', { exact: true })).toBeVisible();
    check(adoptionPreviewReads === 3, 'Shared disk refusal disables full submission and displays the storage entry reason without a retry');
    await screenshot('adoption-storage-blocked');
    await adoptionModes.getByText('仅配置接管', { exact: true }).click();
    await expect(page.locator('#adopt-vm-confirm')).toBeEnabled();
    await expect(adoptionConfirm).toBeEnabled();
    check(true, 'A full-storage refusal still permits configuration-only adoption for an unadopted candidate');
    storageBlocked = false;
    storageManifestMissing = true;
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await page.getByText('节点未返回可用的完全接管存储清单；目前不能完全接管。可切换为仅配置接管。', { exact: true }).waitFor();
    await expect(adoptionConfirm).toBeDisabled();
    await expect(fullConsent).toBeDisabled();
    check(true, 'Legacy preview without any full fields fails closed for full adoption');
    await adoptionModes.getByText('仅配置接管', { exact: true }).click();
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionConfirm.click();
    await page.getByText('请明确确认仅接管配置，不接管磁盘。', { exact: true }).waitFor();
    check(!requests.some(request => request.method === 'POST' && request.path.endsWith('/adoption')), 'A legacy preview still permits config-only adoption but requires separate consent');
    await adoptionPreview.getByText('仅接管配置，不接管磁盘', { exact: true }).click();
    await screenshot('adoption-preview');
    await adoptionConfirm.click();
    await page.getByText('配置已改变，请刷新预览后重试。', { exact: true }).waitFor();
    await expect(adoptionConfirm).toBeDisabled();
    await expect(adoptionModes.getByRole('radio', { name: '完全接管', exact: true })).toBeDisabled();
    check(adoptionPreviewReads === 4, 'POST HTTP 409 locks mode changes and submission until a manual fresh preview');
    await screenshot('adoption-conflict');
    storageManifestMissing = false;
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await expect(page.locator('#adopt-vm-confirm')).toBeEnabled();
    await expect(page.locator('#adopt-vm-confirm')).toHaveValue('');
    await expect(fullConsent).not.toBeChecked();
    await expect(adoptionModes.getByRole('radio', { name: '完全接管', exact: true })).toBeChecked();
    check(true, 'Refreshing invalidated preview resets mode, typed confirmation and full consent');
    await adoptionModes.getByText('仅配置接管', { exact: true }).click();
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionPreview.getByText('仅接管配置，不接管磁盘', { exact: true }).click();
    await adoptionConfirm.click();
    await page.getByText(/无法连接管理服务/).waitFor();
    const adoptionResponse = page.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith('/vms/legacy-01/adoption'));
    await adoptionConfirm.click();
    const adoptionAccepted = await adoptionResponse;
    await page.getByText('执行结果', { exact: true }).waitFor();
    const adoptionPosts = requests.filter(request => request.method === 'POST' && request.path.endsWith('/adoption'));
    check(adoptionAccepted.status() === 202 && await adoptionAccepted.headerValue('location') === '/api/v1/admin/clusters/node-a/operations/op-adopt' && page.url().includes('/operations/op-adopt?node=node-a'), 'Adoption accepts standard 202 and Location then opens node-scoped execution details');
    check(adoptionPosts.length === 3 && adoptionPosts.every(post => post.body.full === false && !Object.hasOwn(post.body, 'storageFingerprint')) && adoptionPosts[0].body.uuid === adoptionCandidate.uuid && adoptionPosts[0].body.configurationFingerprint === 'fixture-configuration-v1' && adoptionPosts[1].body.configurationFingerprint === 'fixture-configuration-v2' && adoptionPosts[1].key && adoptionPosts[1].key === adoptionPosts[2].key && adoptionPosts[0].key !== adoptionPosts[1].key, 'Config-only POST explicitly sends full:false and fresh configuration fingerprint; transport retry preserves its intent key');


    await closeSheet();
    await navigate('虚拟机');
    const adoptedRow = page.getByRole('row').filter({ hasText: 'legacy-01' });
    await adoptedRow.getByText('仅配置接管', { exact: true }).waitFor();
    check(await adoptedRow.getByRole('button', { name: /VNC|删除/ }).count() === 0 && await adoptedRow.getByRole('button', { name: /电源$/ }).count() === 1 && await adoptedRow.getByRole('button', { name: '升级为完全接管', exact: true }).count() === 1, 'Configuration-only VM has power and administrator upgrade only; delete and VNC stay unavailable');
    await page.locator('button.resource-link').filter({ hasText: 'legacy-01' }).click();
    await page.locator('#edit-vm-cpu').waitFor();
    check(await page.getByText(/不取得存储管理权限/).count() === 1 && await page.getByRole('heading', { name: /系统磁盘|远程控制台/ }).count() === 0 && await page.getByRole('button', { name: /扩容系统盘|打开 VNC 控制台/ }).count() === 0, 'Configuration-only details keep disk and console hidden');
    await page.locator('#edit-vm-memory').fill('6144');
    await saveConfiguration();
    await page.getByText('仅配置接管的持久资源已更新', { exact: true }).waitFor();
    check(requests.findLast(request => request.method === 'PUT' && request.path.endsWith('/vms/legacy-01/config')).body.memoryMiB === 6144, 'Configuration-only CPU and memory settings remain editable');
    await screenshot('adoption-config-only');
    delete adoptedConfiguration.systemDisk;
    adoptedConfiguration.persistentMemoryMiB = 7168;
    await page.getByRole('button', { name: '刷新数据' }).last().click();
    await page.waitForFunction(() => document.querySelector('#edit-vm-memory')?.value === '7168');
    check(await page.getByRole('heading', { name: '系统磁盘', exact: true }).count() === 0, 'Omitted optional systemDisk renders safely');
    await backToVmList();
    await adoptedRow.getByRole('button', { name: /电源$/ }).click();
    await page.getByRole('button', { name: '正常关机', exact: true }).click();
    await page.getByText('执行结果', { exact: true }).waitFor();
    check(requests.some(request => request.method === 'POST' && request.path.endsWith('/vms/legacy-01/power') && request.key), 'Configuration-only VM retains its idempotent power flow');
    await closeSheet();
    await navigate('虚拟机');
    check(!requests.some(request => request.path.includes('/vms/legacy-01/') && /disk|consoles/.test(request.path)) && !requests.some(request => request.method === 'DELETE' && request.path.endsWith('/vms/legacy-01')), 'Configuration-only adoption never calls disk, console or deletion endpoints');
    const currentAdoptedRow = page.getByRole('row').filter({ hasText: 'legacy-01' });
    const discoveryCount = requests.filter(request => request.path.endsWith('/adoptions/candidates')).length;
    adoptionEnabled = false;
    await currentAdoptedRow.getByRole('button', { name: '升级为完全接管', exact: true }).click();
    await page.getByText('节点接管策略未启用', { exact: true }).waitFor();
    check(await adoptionConfirm.count() === 0 && requests.filter(request => request.path.endsWith('/adoptions/candidates')).length === discoveryCount, 'Upgrade loads only its per-VM preview and obeys the node adoption policy');
    adoptionEnabled = true;
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await expect(fullConsent).toBeEnabled();
    await expect(adoptionModes.getByRole('radio', { name: '仅配置接管', exact: true })).toBeDisabled();
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionConfirm.click();
    await page.getByText('请明确确认完全接管及其管理、删除范围。', { exact: true }).waitFor();
    check(!requests.some(request => request.method === 'POST' && request.path.endsWith('/adoption') && request.body.full), 'Configuration-only upgrades require a new full-adoption consent and cannot resubmit config-only mode');
    await adoptionPreview.getByText('完全接管，允许管理与删除已确认资源', { exact: true }).click();
    await screenshot('adoption-upgrade');
    await adoptionConfirm.click();
    await page.getByText('存储清单已变化，请刷新完全接管预览。', { exact: true }).waitFor();
    await expect(adoptionConfirm).toBeDisabled();
    await expect(adoptionModes.getByRole('radio', { name: '完全接管', exact: true })).toBeDisabled();
    check(fullAdoptionAttempts === 1, 'Full POST precondition HTTP 412 freezes mode and submission without automatic retries');
    await adoptionPreview.getByRole('button', { name: '刷新数据', exact: true }).click();
    await expect(fullConsent).toBeEnabled();
    await expect(fullConsent).not.toBeChecked();
    await expect(page.locator('#adopt-vm-confirm')).toHaveValue('');
    await page.locator('#adopt-vm-confirm').fill('legacy-01');
    await adoptionPreview.getByText('完全接管，允许管理与删除已确认资源', { exact: true }).click();
    await adoptionConfirm.click();
    await page.getByText(/无法连接管理服务/).waitFor();
    await adoptionConfirm.click();
    await page.getByText('执行结果', { exact: true }).waitFor();
    const fullPosts = requests.filter(request => request.method === 'POST' && request.path.endsWith('/adoption') && request.body.full);
    check(fullPosts.length === 3 && fullPosts.every(request => Object.keys(request.body).sort().join(',') === 'configurationFingerprint,full,storageFingerprint,uuid' && request.body.uuid === adoptionCandidate.uuid && request.body.configurationFingerprint === 'fixture-configuration-v2') && fullPosts[0].body.storageFingerprint === 'fixture-storage-v1' && fullPosts[1].body.storageFingerprint === 'fixture-storage-v2' && fullPosts[0].key !== fullPosts[1].key && fullPosts[1].key === fullPosts[2].key && fullPosts[0].key !== adoptionPosts.at(-1).key, 'Full POST binds mode and both preview fingerprints; refresh creates a new intent while a transport retry reuses its key');
    await closeSheet();
    await navigate('虚拟机');
    const fullyAdoptedRow = page.getByRole('row').filter({ hasText: 'legacy-01' });
    await expect(fullyAdoptedRow.getByRole('button', { name: '复制主 IP', exact: true })).toHaveCount(0);
    check(true, 'An unavailable primary IP renders its placeholder without an empty-value copy action');
    await fullyAdoptedRow.getByText('完全接管', { exact: true }).waitFor();
    check(await fullyAdoptedRow.getByRole('button', { name: '删除 legacy-01', exact: true }).count() === 1 && await fullyAdoptedRow.getByRole('button', { name: /VNC/ }).count() === 1 && await fullyAdoptedRow.getByRole('button', { name: /电源$/ }).count() === 1 && await fullyAdoptedRow.getByRole('button', { name: '升级为完全接管', exact: true }).count() === 0, 'Full-adopted VM displays its badge and restores delete, VNC and power actions');
    await page.locator('button.resource-link').filter({ hasText: 'legacy-01' }).click();
    await page.getByText('完全接管：可管理 CPU、内存、电源、VNC 及接管清单内的存储。共享、只读和基础镜像仍受保护。', { exact: true }).waitFor();
    await expect(page.getByRole('button', { name: '扩容系统盘', exact: true })).toBeVisible();
    await page.locator('#edit-vm-memory').fill('8192');
    await saveConfiguration();
    await page.getByText('完全接管的持久资源已更新', { exact: true }).waitFor();
    await expect(page.getByRole('heading', { name: '系统磁盘', exact: true })).toHaveCount(1);
    await expect(page.getByRole('button', { name: '保存配置', exact: true })).toBeVisible();
    await expect(page.getByRole('button', { name: '打开 VNC 控制台', exact: true })).toBeVisible();
    check(true, 'Full adoption keeps editable configuration, disk and console capabilities');
    await page.getByRole('button', { name: '扩容系统盘', exact: true }).click();
    await page.locator('#disk-target').fill('48');
    await page.getByRole('button', { name: '确认扩容', exact: true }).click();
    await page.getByText('系统盘已扩容至 48 GiB。', { exact: true }).waitFor();
    check(requests.findLast(request => request.path.endsWith('/vms/legacy-01/disk')).body.sizeGiB === 48, 'A recorded eligible adopted disk can grow using an absolute capacity');
    adoptedConfiguration.systemDisk.canResize = false;
    adoptedConfiguration.systemDisk.resizeReason = '接管磁盘当前被共享，禁止扩容。';
    await page.getByRole('button', { name: '刷新数据', exact: true }).last().click();
    await page.getByText('接管磁盘当前被共享，禁止扩容。', { exact: true }).waitFor();
    check(await page.getByRole('button', { name: '扩容系统盘', exact: true }).count() === 0 && await page.getByRole('button', { name: '保存配置', exact: true }).count() === 1 && await page.getByRole('button', { name: '打开 VNC 控制台', exact: true }).count() === 1, 'canResize:false exposes its reason and removes disk growth while configuration and VNC stay available');
    await screenshot('adoption-full-disk-blocked');
    delete adoptedConfiguration.systemDisk.canResize;
    adoptedConfiguration.systemDisk.resizeReason = '接管磁盘未提供扩容能力。';
    await page.getByRole('button', { name: '刷新数据', exact: true }).last().click();
    await page.getByText('接管磁盘未提供扩容能力。', { exact: true }).waitFor();
    check(await page.getByRole('button', { name: '扩容系统盘', exact: true }).count() === 0, 'An adopted disk without an explicit resize capability fails closed');
    adoptedConfiguration.systemDisk.canResize = true;
    adoptedConfiguration.systemDisk.adopted = false;
    adoptedConfiguration.systemDisk.resizeReason = '磁盘不在已接管记录中，禁止扩容。';
    await page.getByRole('button', { name: '刷新数据', exact: true }).last().click();
    await page.getByText('磁盘不在已接管记录中，禁止扩容。', { exact: true }).waitFor();
    check(await page.getByRole('button', { name: '扩容系统盘', exact: true }).count() === 0, 'Full adoption cannot resize an unrecorded disk even if canResize is true');
    adoptedConfiguration.systemDisk.adopted = true;
    adoptedConfiguration.systemDisk.resizeReason = '';
    await page.getByRole('button', { name: '刷新数据', exact: true }).last().click();
    await expect(page.getByRole('button', { name: '扩容系统盘', exact: true })).toBeVisible();
    await screenshot('adoption-full-details');
    const fullPopupEvent = context.waitForEvent('page');
    await page.getByRole('button', { name: '打开 VNC 控制台', exact: true }).click();
    const fullPopup = await fullPopupEvent;
    await fullPopup.waitForLoadState('domcontentloaded');
    check(await fullPopup.evaluate(() => window.opener === null && sessionStorage.getItem('kvmcontrol.tab-token') === null) && requests.findLast(request => request.path.endsWith('/consoles')).path.endsWith('/vms/legacy-01/consoles'), 'Full adoption restores VNC through the existing isolated popup flow');
    await fullPopup.close();
    await backToVmList();
    const recycleLabel = '移入回收站（推荐，保留磁盘与 IP 绑定以便恢复）';
    await fullyAdoptedRow.getByRole('button', { name: '删除 legacy-01', exact: true }).click();
    await expect(page.getByRole('checkbox', { name: recycleLabel, exact: true })).toBeChecked();
    await page.getByText(recycleLabel, { exact: true }).click();
    await expect(page.getByRole('checkbox', { name: '删除接管清单中精确记录的文件（永久删除）', exact: true })).not.toBeChecked();
    await page.getByText(/仅删除接管清单中的文件；共享\/只读\/基础镜像保留/).waitFor();
    await page.getByText(/仅删除精确记录的文件，不递归删除目录/).waitFor();
    check(true, 'Full-adopted deletion defaults to recycle bin, and switching to permanent delete preserves storage and warns precisely about files, retained shared images and no recursive directory deletion');
    await screenshot('adoption-full-delete');
    await page.getByRole('button', { name: '取消', exact: true }).click();
    check(!requests.some(request => request.method === 'DELETE' && request.path.endsWith('/vms/legacy-01')), 'Canceling full-adopted deletion submits no request');
    await fullyAdoptedRow.getByRole('button', { name: '删除 legacy-01', exact: true }).click();
    await page.getByText(recycleLabel, { exact: true }).click();
    await page.locator('#delete-vm-confirm').fill('legacy-01');
    await page.getByRole('button', { name: '确认永久删除', exact: true }).click();
    await page.getByText('执行结果', { exact: true }).waitFor();
    const fullDelete = requests.findLast(request => request.method === 'DELETE' && request.path.endsWith('/vms/legacy-01'));
    check(fullDelete.query === `?force=false&deleteStorage=false&expectedUuid=${externalVm.uuid}` && fullDelete.key, 'Full VM deletion binds the selected expectedUUID, preserves storage and retains idempotent async handling');
    await closeSheet();
    await navigate('虚拟机');
    const fullyManagedRow = page.getByRole('row').filter({ hasText: 'web-01' });
    await fullyManagedRow.getByRole('button', { name: '删除 web-01', exact: true }).waitFor();
    check(await fullyManagedRow.getByRole('button', { name: /VNC/ }).count() === 1, 'Existing managed VMs without adoption fields retain delete and VNC');
    await fullyManagedRow.getByRole('button', { name: '删除 web-01', exact: true }).click();
    await expect(page.getByRole('checkbox', { name: recycleLabel, exact: true })).toBeChecked();
    await page.getByText(recycleLabel, { exact: true }).click();
    await expect(page.getByRole('checkbox', { name: '同时删除受管存储（永久删除磁盘数据）', exact: true })).toBeChecked();
    await page.getByRole('button', { name: '取消', exact: true }).click();
    check(true, 'Legacy provisioned VM deletion keeps its existing default to delete managed storage');
    await page.getByRole('button', { name: /创建虚拟机$/ }).click();
    await page.getByLabel('虚拟机名称', { exact: true }).fill('new-vm');
    await page.locator('#vm-image').click();
    check(await page.getByRole('option').filter({ hasText: 'broken.qcow2' }).count() === 0, 'VM creation excludes invalid node images from its choices');
    await page.getByRole('option').filter({ hasText: 'Ubuntu 24.04' }).click();
    await selectOption('vm-bridge', 'br-prod');
    const macField = page.locator('#vm-mac');
    const localUnicast = /^[a-f0-9][26ae](:[a-f0-9]{2}){5}$/i;
    const firstMac = await macField.inputValue();
    assert.match(firstMac, localUnicast);
    await selectOption('vm-ip', 'DHCP（非 IPAM 分配）');
    await page.getByLabel('SSH 公钥', { exact: true }).fill('ssh-ed25519 AAAAfixture');
    const submitVm = page.getByRole('button', { name: /创建虚拟机$/ }).last();
    const createPosts = () => requests.filter(item => item.method === 'POST' && item.path.endsWith('/vms'));
    for (const invalid of ['03:54:00:12:34:56', '00:54:00:12:34:56']) {
        await macField.fill(invalid);
        await submitVm.click();
        await expect(page.getByText(/请输入本地单播 MAC 地址/)).toBeVisible();
    }
    await button('重新生成 MAC 地址').click();
    const nextMac = await macField.inputValue();
    assert.match(nextMac, localUnicast);
    assert.notEqual(nextMac, firstMac);
    check(createPosts().length === 0, 'MAC generation and regeneration produce editable local unicast addresses and reject multicast and global addresses locally');
    await submitVm.click();
    await page.locator('.semi-modal').getByText(/无法连接管理服务/).waitFor();
    await expect(macField).toHaveValue(nextMac);
    await submitVm.click();
    await page.getByText('执行结果', { exact: true }).waitFor();
    const [createRequest, retryRequest] = createPosts();
    assert.deepEqual(retryRequest, createRequest);
    check(createPosts().length === 2 && createRequest.body.macAddress === nextMac && createRequest.key, 'A failed create keeps the chosen MAC, payload and idempotency key on retry');
    check(createRequest.body.imageVersionId === images[0].id && createRequest.body.cloudInit.ipv4Address === 'dhcp' && !('baseImage' in createRequest.body) && createRequest.body.bridgeName === 'br-prod' && createRequest.key, 'VM creation uses a verified immutable version, DHCP, approved bridge and idempotency key');
    await closeSheet();
    await navigate('虚拟机');
    inventoryUnavailable = true;
    await page.getByRole('button', { name: /创建虚拟机$/ }).click();
    await page.getByText('节点代理不支持资源清单，请升级代理后重试。', { exact: true }).waitFor();
    await expect(page.locator('#vm-image')).not.toHaveClass(/semi-select-disabled/);
    check(await page.locator('#vm-bridge').getAttribute('aria-disabled') === 'true' || await page.locator('#vm-bridge').evaluate(element => element.classList.contains('semi-select-disabled')), 'Unsupported inventory disables approved-bridge selection while the independently verified image catalog remains available');
    const unavailableCreatePosts = createPosts().length;
    await page.getByRole('dialog', { name: '创建虚拟机', exact: true }).getByRole('button', { name: '创建虚拟机', exact: true }).click();
    await expect(page.getByText('节点资源清单尚不可用，请刷新确认后再创建。', { exact: true })).toBeVisible();
    check(createPosts().length === unavailableCreatePosts, 'An unavailable inventory still blocks VM creation without sending a mutation');
    await page.getByRole('button', { name: '取消', exact: true }).click();
    inventoryUnavailable = false;
    await page.getByLabel('搜索虚拟机').fill(vm.primaryIp);
    await expect(fullyManagedRow).toContainText(vm.primaryIp);
    await expect(page.locator('button.resource-link')).toHaveCount(1);
    await verifyCopyValue(fullyManagedRow.getByRole('button', { name: '复制虚拟机 UUID', exact: true }), vm.uuid, '虚拟机 UUID', { fallback: true, rowNavigation: true });
    await verifyCopyValue(fullyManagedRow.getByRole('button', { name: '复制主 IP', exact: true }), vm.primaryIp, '主 IP');
    const detailsRequestStart = requests.length;
    await page.locator('button.resource-link').filter({ hasText: 'web-01' }).click();
    await expect(page.getByRole('button', { name: '编辑展示信息', exact: true })).toBeVisible();
    check(page.url().includes(`/virtual-machines/${vm.uuid}?node=node-a&nodeId=${managedNodes[0].id}`), 'VM details use immutable UUID and node-directory deep links');
    await verifyVmDetails(detailsRequestStart);
    await page.getByRole('button', { name: '编辑展示信息', exact: true }).click();
    await page.locator('#vm-display-name').fill('展示别名');
    await page.locator('#vm-notes').fill('多行备注\n不修改宿主');
    await page.getByRole('button', { name: '保存展示信息', exact: true }).click();
    await page.getByRole('button', { name: '编辑展示信息', exact: true }).waitFor();
    check(requests.findLast(request => request.path.endsWith('/metadata')).body.nodeId === managedNodes[0].id && requests.findLast(request => request.path.endsWith('/metadata')).body.uuid === vm.uuid, 'Metadata mutation binds node ID, UUID and revision separately from technical name');
    await page.getByRole('button', { name: '编辑展示信息', exact: true }).click();
    await page.locator('#vm-notes').fill('保留冲突草稿');
    vm.metadata.revision++;
    await page.getByRole('button', { name: '保存展示信息', exact: true }).click();
    await page.getByText(/版本冲突，草稿已保留/).waitFor();
    await expect(page.locator('#vm-notes')).toHaveValue('保留冲突草稿');
    check(true, 'Metadata conflict preserves the unsaved draft instead of silently overwriting or retrying');
    await page.getByRole('button', { name: '丢弃草稿并重载', exact: true }).click();
    await page.getByRole('button', { name: '保存配置', exact: true }).click();
    await page.getByText('请修改资源配置，或选择将尚未同步的持久配置应用到运行实例。').waitFor();
    check(configWrites === 0, 'Unchanged configuration is rejected without sending a mutation');
    await page.locator('#edit-vm-cpu').fill('6');
    await page.getByText('同时尝试应用到运行实例', { exact: true }).click();
    await saveConfiguration();
    await page.locator('.semi-banner-warning').filter({ hasText: '运行配置：未应用' }).waitFor();
    await page.waitForFunction(() => document.querySelector('#edit-vm-cpu')?.value === '6');
    await screenshot('live-warning');
    await saveConfiguration();
    await page.getByText('运行配置已应用', { exact: true }).waitFor();
    check(configWrites === 2, 'Partial success can retry the same persisted CPU value live');
    configuration.persistentVirtualCpuCount = 8;
    await page.getByRole('button', { name: '刷新数据' }).last().click();
    await page.waitForFunction(() => document.querySelector('#edit-vm-cpu')?.value === '8');
    await page.getByText('同时尝试应用到运行实例', { exact: true }).click();
    await page.locator('#edit-vm-memory').fill('8192');
    await saveConfiguration();
    await page.waitForFunction(() => document.querySelector('#edit-vm-memory')?.value === '8192');
    const lastWrite = requests.filter(request => request.method === 'PUT').at(-1);
    check(lastWrite.body.memoryMiB === 8192 && lastWrite.body.virtualCpuCount === undefined, 'Editing only memory does not roll back fresh CPU configuration');
    await page.getByRole('button', { name: '扩容系统盘', exact: true }).click();
    await page.locator('#disk-target').fill('60');
    await page.getByRole('button', { name: '确认扩容' }).click();
    await page.getByText('系统盘已扩容至 60 GiB。', { exact: true }).waitFor();
    check(requests.some(request => request.path.endsWith('/disk') && request.body.sizeGiB === 60), 'Disk growth sends the absolute target capacity');
    await backToVmList();
    await expect(page.getByLabel('搜索虚拟机')).toHaveValue(vm.primaryIp);
    const popupEvent = context.waitForEvent('page');
    await page.getByRole('button', { name: /VNC/ }).first().click();
    const popup = await popupEvent;
    await popup.waitForLoadState('domcontentloaded');
    check(await popup.evaluate(() => window.opener === null && sessionStorage.getItem('kvmcontrol.tab-token') === null), 'VNC popup has neither an opener nor a copied management token');
    check(requests.find(request => request.path.endsWith('/consoles')).body === null, 'Console creation has no body');
    await popup.close();
    await page.locator('.nav-item').filter({ hasText: '网络' }).click();
    await page.getByRole('button', { name: '创建网桥', exact: true }).click();
    await page.getByLabel('网桥名称').fill('br-new');
    await page.locator('#bridge-type').click();
    await page.getByRole('option').filter({ hasText: 'Linux 网桥' }).click();
    await page.getByRole('button', { name: '提交创建' }).click();
    await page.getByText(/无法连接管理服务/).waitFor();
    await page.getByRole('button', { name: '提交创建' }).click();
    await page.getByText('执行结果', { exact: true }).waitFor();
    const bridgeRequests = requests.filter(request => request.method === 'POST' && request.path.endsWith('/networks/bridges'));
    check(bridgeRequests.length === 2 && bridgeRequests[0].key && bridgeRequests[0].key === bridgeRequests[1].key, 'A network retry preserves the idempotency key and opens operation details');
    await expect(page.locator('.operation-timeline')).toContainText('此记录没有可用的分步时间');
    await screenshot('operation-success');
    await page.goto(`${origin}/ui/#/operations/op-bookmark?node=node-b`);
    await page.getByText('Fixture: power request rejected', { exact: true }).waitFor();
    await page.reload();
    await page.getByText('Fixture: power request rejected', { exact: true }).waitFor();
    const bookmarkReads = requests.filter(request => request.path.endsWith('/operations/op-bookmark'));
    check(bookmarkReads.length >= 2 && bookmarkReads.every(request => request.path.includes('/node-b/')), 'Operation bookmark reload retains its node and shows failed execution');
    await verifyOperationLog();
    const bounds = await page.locator('.semi-sidesheet-inner').evaluate(element => { const box = element.getBoundingClientRect(); return { left: box.left, right: box.right, width: box.width, viewport: innerWidth }; });
    check(bounds.left >= 0 && bounds.right <= bounds.viewport + 1 && bounds.width > 500, 'Operation details fit the desktop viewport');
    await screenshot('operation-failed');
    await closeSheet();
    await button('更早记录').click();
    await expect(button('上一页')).toBeEnabled();
    await button('更早记录').click();
    await expect(page.getByText('历史记录 · 当前页 1 条', { exact: true })).toBeVisible();
    check(requests.some(item => item.path.endsWith('/operations/page') && item.query.includes('cursor=page-3')), 'Opaque server cursors allow further pagination');
    sparseOperations = true;
    await page.getByRole('button', { name: '返回最新', exact: true }).click();
    await page.getByRole('heading', { name: '本页没有匹配记录', exact: true }).waitFor();
    await expect(page.getByRole('button', { name: '更早记录', exact: true })).toBeEnabled();
    expiredOperations = true;
    await page.getByRole('button', { name: '更早记录', exact: true }).click();
    await page.getByText(/游标已过期；不会悄悄重启分页/).waitFor();
    check(true, 'Empty hasMore page remains pageable and HTTP409 cursor loss requires explicit recovery');
    sparseOperations = false; expiredOperations = false;
    await page.getByRole('button', { name: '返回最新记录', exact: true }).click();
    await page.getByLabel('精确目标', { exact: true }).fill('node-b/web-01');
    await page.getByRole('button', { name: '应用筛选', exact: true }).click();
    await page.getByRole('button', { name: '刷新数据', exact: true }).waitFor();
    check(requests.findLast(request => request.path.endsWith('/operations/page')).query.includes('target=node-b%2Fweb-01') && !requests.findLast(request => request.path.endsWith('/operations/page')).query.includes('cursor='), 'Changing task filters resets opaque cursor and sends exact server target');
    await screenshot('task-filters');
    await verifyPending();
    await page.goto(`${origin}/ui/#/overview?node=node-a`);
    await page.getByText('fixture-host', { exact: true }).waitFor();
    await page.setViewportSize({ width: 390, height: 844 });
    check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), '390px overview has no page-wide horizontal overflow');
    check(await page.locator('.sidebar').evaluate(element => element.getBoundingClientRect().height < 400), '390px grouped navigation wraps into compact rows');
    await screenshot('mobile-light');
    await page.getByRole('button', { name: '切换主题' }).click();
    check(await page.locator('body').getAttribute('theme-mode') === 'dark', 'Dark mode applies the separate Semi and application theme tokens');
    await screenshot('mobile-dark');
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.getByRole('button', { name: /退出$/ }).click();
    await page.getByLabel('用户名', { exact: true }).waitFor();
    check(await page.getByRole('button', { name: '管理令牌', exact: true }).count() === 0, 'Legacy token login mode is removed from the login screen');
    check(requests.some(request => request.path === '/api/v1/admin/auth/logout'), 'Logout revokes the server session and accepts an empty success envelope');
    await loginAs('reader', true);
    const readerRequestsStart = requests.length;
    check(await page.getByRole('navigation', { name: '主导航' }).getByRole('button', { name: '用户与权限', exact: true }).count() === 0 && await page.getByRole('navigation', { name: '主导航' }).getByRole('button', { name: '区域', exact: true }).count() === 0, 'Scoped readers do not see administrator navigation');
    await navigate('节点');
    await page.getByRole('heading', { name: '节点管理', exact: true }).waitFor();
    check(await page.getByText('node-b', { exact: true }).count() === 0 && await page.getByRole('button', { name: /添加节点$/ }).count() === 0, 'Reader node directory contains only its allowed node and hides CRUD actions');
    check(await page.getByRole('button', { name: '检查节点 node-a 连接', exact: true }).count() === 0, 'Reader node directory omits mutation-style connectivity checks');
    await navigate('虚拟机');
    await page.getByRole('row').filter({ hasText: 'web-01' }).getByRole('button', { name: /详情$/ }).click();
    await expect(page.locator('.vm-details h1')).toContainText('虚拟机详情');
    await page.reload();
    await expect(page.locator('.vm-details')).toContainText(vm.uuid);
    await page.getByRole('heading', { name: '系统磁盘', exact: true }).waitFor();
    await expect(vmTab('关联操作')).toBeVisible();
    await selectVmTab('网络对照');
    await expect(page.getByText('暂无客户机网卡数据，无法确认实际地址。')).toBeVisible();
    await expect(page.getByRole('region', { name: '网络对照' }).getByRole('button', { name: /^复制/ })).toHaveCount(0);
    observations.push('A reader can reload the VM bookmark and see a clear unavailable state for withheld interface data');
    await selectVmTab('概览与配置');
    check(await page.getByRole('button', { name: '保存配置', exact: true }).count() === 0 && await page.getByRole('button', { name: '打开 VNC 控制台', exact: true }).count() === 0 && await page.getByRole('button', { name: '扩容系统盘', exact: true }).count() === 0, 'Reader VM details omit configuration, disk and console mutations');
    await backToVmList();
    check(await page.getByRole('button', { name: /创建虚拟机$/ }).count() === 0 && await page.getByRole('button', { name: /电源$/ }).count() === 0, 'Reader VM list omits create, power and delete actions');
    check(await page.getByRole('button', { name: '接管现有虚拟机', exact: true }).count() === 0 && !requests.slice(readerRequestsStart).some(isAdoptionRequest), 'Reader has no adoption entry and makes no candidate, preview or adoption requests');
    await navigate('网络');
    await page.getByRole('heading', { name: '网络管理', exact: true }).waitFor();
    await screenshot('reader');
    check(await page.getByRole('button', { name: '创建网桥', exact: true }).count() === 0 && await page.getByRole('button', { name: '创建转发规则', exact: true }).count() === 0, 'Reader network page has no mutation actions');
    await page.goto(`${origin}/ui/#/virtual-machines?node=node-b`);
    await page.getByRole('heading', { name: '无节点访问权限', exact: true }).waitFor();
    await page.goto(`${origin}/ui/#/audit`);
    await page.getByRole('heading', { name: '无访问权限', exact: true }).waitFor();
    check(!requests.slice(readerRequestsStart).some(request => request.path.includes('/clusters/node-b') || request.path === '/api/v1/admin/audits' || request.method !== 'GET' && !request.path.endsWith('/check')), 'Unauthorized bookmarks issue no node or administrator requests and reader submits no host mutations');
    await page.getByRole('button', { name: /退出$/ }).click();
    await page.getByLabel('用户名', { exact: true }).waitFor();
    await loginAs('vmreader');
    const vmReaderStart = requests.length;
    await page.goto(`${origin}/ui/#/virtual-machines/${vm.uuid}?node=node-a&nodeId=${managedNodes[0].id}`);
    await expect(page.locator('.vm-details h1')).toContainText('虚拟机详情');
    await expect(page.getByRole('heading', { name: '系统磁盘', exact: true })).toBeVisible();
    await expect(page.locator('.vm-detail-tabs').getByRole('tab')).toHaveText(['概览与配置', '网络对照', '历史监控', '运维策略与限速', '生命周期', '快照与备份', '磁盘与光驱', '迁移与安全']);
    await expect(vmTab('关联操作')).toHaveCount(0);
    await expect(page.locator('.vm-operations')).toHaveCount(0);
    await selectVmTab('网络对照');
    await expect(page.getByRole('region', { name: '网络对照' })).toContainText(network.address);
    await selectVmTab('历史监控');
    await expect(page.locator('.vm-plot')).toHaveCount(5);
    check(!requests.slice(vmReaderStart).some(item => item.path.includes('/operations')), 'vm.read without operation.read keeps network/history tabs usable but exposes no related-operation tab, pane or operation requests');
    await page.getByRole('button', { name: /退出$/ }).click();
    await page.getByLabel('用户名', { exact: true }).waitFor();
    await loginAs('operator');
    await page.goto(`${origin}/ui/#/virtual-machines?node=node-a`);
    await page.getByRole('button', { name: /创建虚拟机$/ }).waitFor();
    check(await page.getByRole('navigation', { name: '主导航' }).getByRole('button', { name: '用户与权限', exact: true }).count() === 0, 'Scoped operators have host actions but no access-management navigation');
    check(await page.getByRole('button', { name: '接管现有虚拟机', exact: true }).count() === 0 && !requests.some(request => request.actor === 'operator' && isAdoptionRequest(request)), 'Operator can manage allowed hosts but cannot discover, preview or submit adoption');
    await screenshot('operator');
    await navigate('镜像');
    await expect(button('查询登记')).toBeVisible();
    check(await button('登记镜像').count() === 0 && !requests.some(item => item.actor === 'operator' && item.path.endsWith('/images/directory')), 'An operator with images.upload can look up receipts but cannot register paths or read the host directory');
    await page.getByRole('button', { name: /退出$/ }).click();
    await page.getByLabel('用户名', { exact: true }).waitFor();
    await loginAs('audit');
    const auditStart = requests.length;
    await page.goto(`${origin}/ui/#/audit`);
    await page.getByRole('heading', { name: '审计日志', exact: true }).waitFor();
    await page.getByRole('button', { name: '查看审计记录 101', exact: true }).waitFor();
    check(!requests.slice(auditStart).some(request => request.path === '/api/v1/admin/clusters' || request.path.includes('/resources/nodes') || request.path.includes('/clusters/')), 'Audit-only custom role loads no eager node, metric, directory or host data');
    await screenshot('audit-only');
    await page.getByRole('button', { name: /退出$/ }).click();
    await loginAs('power');
    const powerStart = requests.length;
    await page.goto(`${origin}/ui/#/virtual-machines?node=node-a`);
    await page.locator('#direct-vm-name').waitFor();
    await page.locator('#direct-vm-name').fill('web-01');
    check(await page.getByRole('button', { name: '确认技术名并提交电源', exact: true }).count() === 1 && !requests.slice(powerStart).some(request => request.path.endsWith('/vms') || request.path.endsWith('/config') || request.path === '/api/v1/admin/clusters'), 'Power-only role exposes explicit-name power without silently granting vm.read or nodes.read');
    await screenshot('power-only');
    await page.getByRole('button', { name: /退出$/ }).click();
    await loginAs('console');
    const consoleStart = requests.length;
    await page.goto(`${origin}/ui/#/virtual-machines?node=node-a`);
    await page.locator('#direct-vm-name').waitFor();
    check(await page.getByRole('button', { name: '打开指定技术名的 VNC', exact: true }).count() === 1 && await page.getByRole('button', { name: '确认技术名并提交电源', exact: true }).count() === 0 && !requests.slice(consoleStart).some(request => request.path.endsWith('/vms') || request.path.endsWith('/config') || request.path === '/api/v1/admin/clusters'), 'Console-only role stays independent of power/config/list capabilities and makes no unauthorized reads');
    await screenshot('console-only');
    await page.getByRole('button', { name: /退出$/ }).click();
    await loginAs('admin', true);
    await page.goto(`${origin}/ui/#/overview?node=node-a`);
    await page.getByRole('heading', { name: '基础设施概览', exact: true }).waitFor();
    check(await page.evaluate(() => document.documentElement.lang) === 'zh-CN', 'Default document language is zh-CN');
    await page.getByRole('button', { name: '切换语言', exact: true }).click();
    await page.getByRole('heading', { name: 'Infrastructure Overview', exact: true }).waitFor();
    check(await page.evaluate(() => document.documentElement.lang) === 'en-US', 'Language toggle updates document.documentElement.lang to en-US');
    check(await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('button', { name: 'Virtual Machines', exact: true }).count() === 1, 'Sidebar navigation translates to English');
    const enReqPromise = page.waitForRequest(req => req.url().includes('/api/v1/admin/clusters'));
    await page.getByRole('button', { name: 'Refresh data' }).first().click();
    const enReq = await enReqPromise;
    check(enReq.headers()['accept-language'] === 'en-US', 'API requests send Accept-Language: en-US when switched to English');
    check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'English overview has no page-wide horizontal overflow');
    await screenshot('overview-en');
    await page.getByRole('button', { name: 'Switch language', exact: true }).click();
    await page.getByRole('heading', { name: '基础设施概览', exact: true }).waitFor();
    check(await page.evaluate(() => document.documentElement.lang) === 'zh-CN', 'Language toggle switches cleanly back to zh-CN');
    expired = true;
    await page.getByRole('button', { name: '刷新数据' }).first().click();
    await page.locator('.login-card button[type="submit"]').waitFor();
    check(await page.evaluate(() => sessionStorage.getItem('kvmcontrol.tab-token') === null), 'HTTP 401 clears the tab token and returns to login');
    check(errors.length === 0, 'No uncaught browser runtime errors');
    check(unexpected.length === 0, 'No requests escaped the local UI and API fixtures');
    check(!requests.some(request => request.path.startsWith('/admin/v1') || /\/(vm|node-groups|nat-rules|vm-adoption|register-path|agent-binding|audit|disk\/resize|console)(\/|$)/.test(request.path)), 'No requests target the legacy /admin/v1 or pre-RESTful route paths');
    const report = { verdict: 'PASS', observations, requests: requests.length, fixtureApi: true, evidence };
    await writeFile(path.join(evidence, 'report.json'), JSON.stringify(report, null, 2));
    console.log(JSON.stringify(report, null, 2));
} catch (error) {
    if (page && !page.isClosed()) {
        await screenshot('failure').catch(() => {});
        console.error((await page.locator('body').innerText()).slice(-3000));
    }
    await writeFile(path.join(evidence, 'report.json'), JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, unexpected }, null, 2));
    throw error;
} finally {
    try { await browser?.close(); } finally { await server.close(); }
}
