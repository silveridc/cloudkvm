/* global document, window, innerWidth */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));

// Mounts the real page. Deferred API doubles ignore AbortSignal deliberately.
const harness = String.raw`
import '@douyinfe/semi-ui/lib/es/react19-adapter';
import React from 'react';
import { createRoot } from 'react-dom/client';
import VirtualMachinesPage from './src/pages/VirtualMachinesPage.tsx';
import './src/styles.css';
const root = createRoot(document.getElementById('root'));
const permissions = ['vm.read', 'vm.create', 'images.use', 'images.read', 'inventory.read', 'ipam.read', 'ipam.allocate'];
const actor = {id:'actor-a',userName:'creator',displayName:'Creator',role:'operator',permissions,allNodes:true,nodes:[]};
const vm = i => ({name:'vm-'+i,uuid:'uuid-'+i,nodeId:'node-a-id',metadata:{displayName:'Web '+i,notes:'',revision:1},state:i%2?'running':'shutoff',memoryMiB:2048,virtualCpuCount:2,persistent:true});
const inventory = {hostName:'host',images:[],allowedBridges:['br-a','br-b'],storageDirectoryAvailable:true,firmwareAvailable:true,maximumVirtualCpuCount:16,maximumMemoryMiB:32768};
const version = (id,name) => ({versionId:id.repeat(32),name,enabled:true,status:'ready',sha256:id.repeat(64)});
const pool = (id,bridge,nodeId='node-a-id',availableAddresses=9) => ({id,name:'Pool '+id,cidr:'10.0.0.0/24',enabled:true,availableAddresses,nodeBindings:[{nodeId,nodeName:nodeId==='node-a-id'?'node-a':'node-b',bridge}]});
const f = window.fixture = {pending:[]};
let props; let generation=0;
window.resetVmCreate = options => {
 generation++;
 Object.assign(f,{requests:[],writes:[],accepted:[],vmsError:false,inventoryError:false,catalogError:false,poolsError:false,createError:false,defer:'',versions:[version('a','Ubuntu'),version('b','Other node'),version('c','Replaced node')],pools:[pool('a','br-a'),pool('b','br-b'),pool('foreign','br-a','node-b-id'),pool('empty','br-a','node-a-id',0)],vms:Array.from({length:12},(_,i)=>vm(i+1)),...options});
 props={api,node:'node-a',nodeId:'node-a-id',actor:{...actor,permissions:options?.permissions||permissions},canManage:true,canAdopt:false,onSelect:()=>{},onAccepted:r=>f.accepted.push(r)};
 window.showVmCreate();
};
window.showVmCreate = next => {props={...props,...next};root.render(<main style={{padding:24,maxWidth:1440,margin:'auto'}}><VirtualMachinesPage key={generation} {...props}/></main>);};
const wait = async kind => {if(f.defer===kind) await new Promise(resolve=>f.pending.push({kind,resolve}));};
const api = {
 vms:async(node)=>{f.requests.push({kind:'vms',node});if(f.vmsError)throw Error('VM list fixture unavailable');const result=structuredClone(f.vms.map(vm=>({...vm,nodeId:node==='node-a'?'node-a-id':'node-b-id'})));await wait('vms');return result;},
 request:async(url,method,body,signal)=>{
  const parsed=new URL(url,'http://fixture');
  let kind,data;
  if(parsed.pathname.endsWith('/inventory')){kind='inventory';data=structuredClone(inventory);if(f.inventoryError)throw Error('inventory fixture unavailable');}
  else if(parsed.pathname.endsWith('/versions')){kind='catalog';data=structuredClone(f.versions);if(f.catalogError)throw Error('catalog fixture unavailable');}
  else if(parsed.pathname.endsWith('/replicas')){kind='replicas';const id=parsed.pathname.split('/versions/')[1].split('/')[0];data=[{node:id[0]==='b'?'node-b':'node-a',nodeId:id[0]==='c'?'replaced-node-id':id[0]==='b'?'node-b-id':'node-a-id',status:'ready'}];}
  else if(parsed.pathname.endsWith('/pools')){kind='pools';data={items:structuredClone(f.pools),nextCursor:null};if(f.poolsError)throw Error('pools fixture unavailable');}
  else throw Error('Unexpected API '+url);
  f.requests.push({kind,url});await wait(kind);return {data};
 },
 createVm:async(node,request,key)=>{f.writes.push(structuredClone({node,request,key}));await wait('create');if(f.createError)throw Error('create fixture unavailable');return {id:'accepted-'+f.writes.length,node,type:'vm.create',status:'queued'};}
};
window.resetVmCreate();
window.ready=true;
`;

export async function verifyVmCreateUx(browser, evidence = path.join(root, 'test-results/browser')) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const unexpected = [];
    let server;
    let context;
    let page;
    const virtualModule = path.join(root, '__vm_create_ux.tsx').split(path.sep).join('/');
    const check = description => observations.push(description);
    const button = name => name === '创建虚拟机' ? page.locator('.heading-actions').getByRole('button').filter({ hasText: name }) : page.getByRole('button', { name, exact: true });
    const dialog = () => page.locator('[role="dialog"][aria-modal="true"]');
    const submit = () => dialog().getByRole('button', { name: '创建虚拟机', exact: true }).click();
    const configure = options => page.evaluate(options => Object.assign(window.fixture, options), options);
    const release = kind => page.evaluate(kind => {
        const pending = window.fixture.pending;
        window.fixture.pending = pending.filter(item => item.kind !== kind);
        for (const item of pending.filter(item => item.kind === kind)) item.resolve();
    }, kind);
    const state = () => page.evaluate(() => ({ requests: window.fixture.requests, writes: window.fixture.writes, accepted: window.fixture.accepted }));
    const choose = async (id, name) => {
        await page.locator(id).click();
        await page.getByRole('option').filter({ hasText: name }).click();
        await expect(page.getByRole('listbox')).toHaveCount(0);
    };
    const open = async (options = {}) => {
        await page.evaluate(options => window.resetVmCreate(options), options);
        await button('创建虚拟机').click();
        await expect(dialog()).toBeVisible();
    };
    const fill = async ({ images = true, inventory = true, name = 'web-new' } = {}) => {
        await page.locator('#vm-name').fill(name);
        if (images) { await expect(page.locator('#vm-image')).toBeEnabled(); await choose('#vm-image', /^Ubuntu/); }
        else await page.locator('#vm-direct-image').fill('a'.repeat(32));
        if (inventory) { await expect(page.locator('#vm-bridge')).toBeEnabled(); await choose('#vm-bridge', 'br-a'); }
        else await page.locator('#vm-direct-bridge').fill('br-a');
        await page.locator('#vm-ssh').fill('ssh-ed25519 AAAATEST fixture');
    };
    try {
        server = await createServer({
            configFile: false, root, base: '/ui/', logLevel: 'error',
            cacheDir: path.join(root, 'test-results', 'vm-create-vite-cache-' + process.pid),
            plugins: [react(), {
                name: 'isolated-vm-create-ux',
                resolveId(id) { if (id.endsWith('/__vm_create_ux.tsx')) return virtualModule; },
                load(id) { if (id === virtualModule) return harness; },
                configureServer(dev) {
                    dev.middlewares.use(async (request, response, next) => {
                        if (request.url?.split('?')[0] !== '/ui/__vm_create_ux.html') return next();
                        try {
                            response.setHeader('Content-Type', 'text/html');
                            response.end(await dev.transformIndexHtml(request.url, '<!doctype html><html lang="zh-CN"><head><meta name="viewport" content="width=device-width, initial-scale=1"><link rel="icon" href="data:,"></head><body><div id="root"></div><script type="module" src="/ui/__vm_create_ux.tsx"></script></body></html>'));
                        } catch (error) { next(error); }
                    });
                },
            }],
            server: { host: '127.0.0.1', port: 0, proxy: {}, hmr: false, watch: null },
        });
        await server.listen();
        const origin = new URL(server.resolvedUrls.local[0]).origin;
        context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, serviceWorkers: 'block' });
        await context.route('**/*', route => {
            if (new URL(route.request().url()).origin === origin) return route.continue();
            unexpected.push(route.request().url()); return route.abort();
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin + '/ui/__vm_create_ux.html');
        await page.waitForFunction(() => window.ready);

        await expect(page.getByText('vm-11 · uuid-11', { exact: true })).toHaveCount(0);
        await page.locator('.semi-page-item').filter({ hasText: /^2$/ }).click();
        await expect(page.getByText('vm-11 · uuid-11', { exact: true })).toBeVisible();
        await expect(page.getByText('vm-1 · uuid-1', { exact: true })).toHaveCount(0);
        check('Controlled pagination displays exactly the current ten-item slice and page two shows the remaining VMs');
        await page.getByRole('textbox', { name: '搜索虚拟机', exact: true }).fill('does-not-exist');
        await expect(page.getByText('没有匹配的虚拟机', { exact: true })).toBeVisible();
        await choose('#vm-state-filter', '已暂停');
        await button('清除全部筛选').click();
        await expect(page.getByRole('textbox', { name: '搜索虚拟机', exact: true })).toHaveValue('');
        await expect(page.getByText('vm-1 · uuid-1', { exact: true })).toBeVisible();
        check('Empty search/state results have a one-click reset restoring both filters and page one');
        await page.screenshot({ path: path.join(evidence, 'vm-create-list-desktop.png'), fullPage: true });
        await page.evaluate(() => window.resetVmCreate({ vmsError: true }));
        await expect(page.getByText('虚拟机列表加载失败', { exact: true })).toBeVisible();
        await expect(page.locator('.toolbar-count')).toHaveText('读取失败');
        await expect(page.getByText('正在读取…', { exact: true })).toHaveCount(0);
        check('A first VM-list read failure displays an actionable failure panel and failed status instead of an empty loading card');
        await configure({ vmsError: false }); await button('刷新数据').click();
        await expect(page.getByText('vm-1 · uuid-1', { exact: true })).toBeVisible();
        await expect(page.getByText('虚拟机列表加载失败', { exact: true })).toHaveCount(0);
        check('The page-header refresh recovers an initial VM-list failure');

        await open();
        await expect(page.locator('#vm-ip')).toContainText('DHCP');
        await page.locator('#vm-ip').click();
        await expect(page.getByRole('option').filter({ hasText: /^Pool a/ })).toHaveAttribute('aria-disabled', 'true');
        await page.locator('.semi-modal-header').click();
        check('Address pools require an explicit bridge before selection');
        await fill();
        await page.locator('#vm-image').click();
        await expect(page.getByRole('option').filter({ hasText: /^Other node|^Replaced node/ })).toHaveCount(0);
        await page.locator('.semi-modal-header').click();
        check('Image versions are filtered by current node name, node ID and Ready replica');
        await page.locator('#vm-ip').click();
        await expect(page.getByRole('option').filter({ hasText: /^Pool foreign/ })).toHaveAttribute('aria-disabled', 'true');
        await expect(page.getByRole('option').filter({ hasText: /^Pool empty/ })).toHaveAttribute('aria-disabled', 'true');
        await page.getByRole('option').filter({ hasText: /^Pool a/ }).click();
        check('Pools on another node with the same bridge, and empty pools, cannot be selected');
        await choose('#vm-bridge', 'br-b');
        await expect(page.getByText('所选地址池未关联当前节点和网桥，请重新选择地址池或 DHCP。', { exact: true })).toBeVisible();
        await submit();
        assert.equal((await state()).writes.length, 0);
        await expect(page.locator('#vm-ip')).toContainText('Pool a');
        check('Changing bridge preserves the original pool with an explicit blocking warning instead of silently switching to DHCP');
        await choose('#vm-ip', /^Pool b/);
        await submit();
        await expect(dialog()).toHaveCount(0);
        let snapshot = await state();
        assert.equal(snapshot.writes[0].request.ipPoolId, 'b');
        assert.equal(snapshot.writes[0].request.bridgeName, 'br-b');
        assert.equal(snapshot.writes[0].request.cloudInit.ipv4Address, '');
        assert.deepEqual(snapshot.writes[0].request.cloudInit.dnsServers, []);
        check('Compatible pool submission preserves the IPAM and Cloud-init request contract');

        const permissions = ['vm.read', 'vm.create', 'images.use', 'ipam.read', 'ipam.allocate'];
        for (const [images, inventory] of [[true, false], [false, true], [false, false]]) {
            await open({ permissions: [...permissions, ...(images ? ['images.read'] : []), ...(inventory ? ['inventory.read'] : [])] });
            await fill({ images, inventory });
            assert.equal((await state()).requests.some(item => item.kind === 'inventory'), inventory);
            assert.equal((await state()).requests.some(item => item.kind === 'catalog'), images);
            await expect(page.locator('#vm-image')).toHaveCount(images ? 1 : 0);
            await expect(page.locator('#vm-bridge')).toHaveCount(inventory ? 1 : 0);
            await choose('#vm-ip', /^Pool a/);
            await submit();
            await expect(dialog()).toHaveCount(0);
            snapshot = await state();
            assert.equal(snapshot.writes[0].request.imageVersionId, 'a'.repeat(32));
            assert.equal(snapshot.writes[0].request.bridgeName, 'br-a');
            assert.equal(snapshot.writes[0].request.ipPoolId, 'a');
            check('Create works with images.read=' + images + ', inventory.read=' + inventory + ' without forbidden reads or duplicate inputs; direct bridge also supports pool binding');
        }
        await open({ permissions: ['vm.create', 'images.use'] });
        await fill({ images: false, inventory: false });
        assert.deepEqual((await state()).requests, []);
        await submit(); await expect(dialog()).toHaveCount(0);
        assert.equal((await state()).writes[0].request.cloudInit.ipv4Address, 'dhcp');
        check('A create-only actor without VM, inventory, image or IPAM reads can submit an explicit authorized image/bridge with DHCP without issuing any resource reads');

        await open({ catalogError: true });
        await expect(page.getByText('catalog fixture unavailable', { exact: true })).toBeVisible();
        await expect(page.getByText('当前节点没有可选择的 Ready 镜像副本，请完成镜像分发后刷新镜像。', { exact: true })).toHaveCount(0);
        await configure({ catalogError: false });
        await button('刷新镜像').click();
        await fill();
        const beforeRefresh = await state();
        await configure({ defer: 'catalog' });
        await button('刷新镜像').click();
        await expect(page.locator('#vm-image')).toBeDisabled();
        await submit();
        await expect(page.getByText('镜像清单尚不可用，请刷新镜像后再创建。', { exact: true })).toBeVisible();
        assert.equal((await state()).writes.length, 0);
        await configure({ defer: '' }); await release('catalog');
        await expect(page.locator('#vm-image')).toBeEnabled();
        await expect(page.locator('#vm-name')).toHaveValue('web-new');
        assert.equal((await state()).requests.filter(item => item.kind === 'inventory').length, beforeRefresh.requests.filter(item => item.kind === 'inventory').length);
        check('Image errors are distinct from empty results; image-only retry works, preserves the draft and blocks stale-image submission during refresh');
        await configure({ catalogError: true });
        await button('刷新镜像').click();
        await expect(page.getByText('catalog fixture unavailable', { exact: true })).toBeVisible();
        await submit();
        assert.equal((await state()).writes.length, 0);
        check('Failed image refresh cannot submit a retained previous catalog selection');

        await open({ inventoryError: true });
        await expect(page.getByText('inventory fixture unavailable', { exact: true })).toBeVisible();
        await expect(page.locator('#vm-image')).toBeEnabled();
        await configure({ inventoryError: false });
        await button('刷新节点资源').click();
        await fill();
        check('Inventory failure leaves authorized images usable; the independent inventory retry restores bridge selection');
        await configure({ inventoryError: true });
        await button('刷新节点资源').click();
        await expect(page.getByText('inventory fixture unavailable', { exact: true })).toBeVisible();
        await submit();
        assert.equal((await state()).writes.length, 0);
        check('Failed inventory refresh blocks creation using a stale allowed-bridge snapshot');

        await open({ poolsError: true });
        await fill();
        await expect(page.getByText(/pools fixture unavailable/)).toBeVisible();
        await submit();
        await expect(dialog()).toHaveCount(0);
        assert.equal((await state()).writes[0].request.cloudInit.ipv4Address, 'dhcp');
        check('An optional address-pool read failure does not prevent an explicit DHCP create');
        await open(); await fill(); await choose('#vm-ip', /^Pool a/);
        await configure({ poolsError: true }); await button('刷新地址池').click();
        await expect(page.getByText(/pools fixture unavailable/)).toBeVisible();
        await submit(); assert.equal((await state()).writes.length, 0);
        check('A selected pool must be revalidated after a failed pool refresh; stale allocation data cannot submit');
        await choose('#vm-ip', 'DHCP（非 IPAM 分配）'); await submit();
        await expect(dialog()).toHaveCount(0);
        check('The user can explicitly choose DHCP after a selected-pool error');

        await open({ defer: 'create', createError: true }); await fill();
        await submit();
        await expect(page.locator('#vm-name')).toBeDisabled();
        for (const id of ['#vm-user', '#vm-ssh', '#vm-mac', '#vm-cpu', '#vm-memory', '#vm-dns', '#vm-domain', '#vm-ip', '#vm-image', '#vm-bridge']) await expect(page.locator(id)).toBeDisabled();
        await expect(page.getByRole('checkbox', { name: '创建完成后立即启动', exact: true })).toBeDisabled();
        await expect(button('刷新创建资源')).toBeDisabled();
        await expect(button('刷新镜像')).toBeDisabled();
        await expect(button('取消')).toBeDisabled();
        check('All create fields, selectors, launch toggle, refresh and cancel stay locked while the captured request is pending');
        await release('create');
        await expect(page.getByText('create fixture unavailable', { exact: true })).toBeVisible();
        await configure({ defer: '' }); await submit();
        await expect(page.locator('#vm-name')).toBeEnabled();
        snapshot = await state(); assert.equal(snapshot.writes.length, 2);
        assert.equal(snapshot.writes[0].key, snapshot.writes[1].key);
        assert.deepEqual(snapshot.writes[0].request, snapshot.writes[1].request);
        await page.locator('#vm-name').fill('web-edited'); await submit();
        snapshot = await state(); assert.notEqual(snapshot.writes[1].key, snapshot.writes[2].key);
        check('Unchanged failed requests reuse the idempotency key; editing the payload creates a new intent');

        await open({ defer: 'catalog' });
        await expect(page.locator('#vm-image')).toBeDisabled();
        await page.evaluate(() => { window.fixture.defer=''; window.showVmCreate({node:'node-b',nodeId:'node-b-id'}); });
        await expect(dialog()).toHaveCount(0);
        await button('创建虚拟机').click();
        await expect(page.locator('#vm-image')).toBeEnabled();
        await release('catalog');
        await page.locator('#vm-image').click();
        await expect(page.getByRole('option').filter({ hasText: /^Other node/ })).toBeVisible();
        await expect(page.getByRole('option').filter({ hasText: /^Ubuntu/ })).toHaveCount(0);
        await page.locator('.semi-modal-header').click();
        await expect(page.locator('#vm-name')).toHaveValue('');
        check('Delayed old-node catalog responses cannot populate the new node dialog or carry over the draft');
        await open({ defer: 'create' }); await fill(); await submit();
        await page.evaluate(() => window.showVmCreate({node:'node-b',nodeId:'node-b-id'}));
        await expect(dialog()).toHaveCount(0);
        await button('创建虚拟机').click();
        await page.locator('#vm-name').fill('new-node-draft');
        await release('create');
        assert.equal((await state()).accepted.length, 0);
        await expect(page.locator('#vm-name')).toHaveValue('new-node-draft');
        check('A completed create from an unmounted old node cannot navigate, close or replace the new node draft');

        await open(); await fill();
        await page.evaluate(() => window.showVmCreate({actor:{id:'actor-a',role:'operator',permissions:['vm.read','vm.create'],allNodes:true,nodes:[]}}));
        await expect(dialog()).toHaveCount(0);
        await expect(button('创建虚拟机')).toHaveCount(0);
        check('Losing images.use closes the open create form and removes the create entry point');
        await page.evaluate(() => window.resetVmCreate({permissions:['vm.read','images.use']}));
        await expect(button('创建虚拟机')).toHaveCount(0);
        check('images.use alone never grants vm.create');

        await open(); await fill();
        await page.locator('#vm-name').scrollIntoViewIfNeeded();
        await page.screenshot({ path: path.join(evidence, 'vm-create-desktop.png'), fullPage: true });
        await page.setViewportSize({ width: 390, height: 844 });
        await page.evaluate(() => document.body.setAttribute('theme-mode', 'dark'));
        await page.locator('#vm-name').scrollIntoViewIfNeeded();
        const bounds = await dialog().boundingBox();
        assert.ok(bounds.x >= 0 && bounds.x + bounds.width <= 391);
        assert.equal(await page.locator('.vm-create').evaluate(el => el.scrollWidth <= el.clientWidth), true);
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
        check('The grouped create dialog stays within a 390px dark-mode viewport without horizontal overflow');
        await page.screenshot({ path: path.join(evidence, 'vm-create-mobile-dark.png'), fullPage: true });
        await page.locator('#vm-ssh').scrollIntoViewIfNeeded();
        await page.screenshot({ path: path.join(evidence, 'vm-create-mobile-access-dark.png'), fullPage: true });
        await button('取消').click();
        await page.screenshot({ path: path.join(evidence, 'vm-create-list-mobile-dark.png'), fullPage: true });
        assert.deepEqual(errors, []); assert.deepEqual(unexpected, []);
        check('No browser runtime errors or external network requests occurred');
        await writeFile(path.join(evidence, 'vm-create-ux-report.json'), JSON.stringify({ status: 'passed', checks: observations.length, observations, errors, unexpected, mode: 'isolated Vite source fixture, no production build or backend' }, null, 2) + '\n');
        return { checks: observations.length, observations };
    } catch (error) {
        await page?.screenshot({ path: path.join(evidence, 'vm-create-ux-failure.png'), fullPage: true }).catch(() => {});
        await writeFile(path.join(evidence, 'vm-create-ux-report.json'), JSON.stringify({ status: 'failed', observations, error: String(error), errors, unexpected, fixture: await state().catch(() => undefined) }, null, 2) + '\n');
        throw error;
    } finally { await context?.close(); await server?.close(); }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const browser = await chromium.launch({ headless: true });
    try { console.log(JSON.stringify(await verifyVmCreateUx(browser))); } finally { await browser.close(); }
}
