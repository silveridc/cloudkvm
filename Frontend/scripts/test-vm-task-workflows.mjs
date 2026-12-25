/* global document, innerWidth, window */
import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium, expect } from '@playwright/test';
import react from '@vitejs/plugin-react';
import { createServer } from 'vite';

const root = fileURLToPath(new URL('../', import.meta.url));

// The virtual entry mounts the real components with a controllable API double.
// Deferred replies deliberately ignore AbortSignal to expose stale-response bugs.
const harness = String.raw`
import '@douyinfe/semi-ui/lib/es/react19-adapter';
import React from 'react';
import { createRoot } from 'react-dom/client';
import VirtualMachinesPage from './src/pages/VirtualMachinesPage.tsx';
import OperationsPage, {OperationHistory} from './src/pages/OperationsPage.tsx';
import OperationCancel from './src/pages/OperationCancel.tsx';
import {ApiError} from './src/api.ts';
import './src/styles.css';
const root = createRoot(document.getElementById('root'));
const actor={id:'actor',userName:'admin',displayName:'Admin',role:'administrator',permissions:['vm.read','vm.power','vm.delete','operation.read'],allNodes:true,nodes:[]};
const vm=(i,nodeId='node-id')=>({name:'vm-'+String(i).padStart(2,'0'),uuid:'uuid-'+i,nodeId,metadata:{displayName:'Machine '+i,notes:'',revision:0},state:'running',memoryMiB:1024,virtualCpuCount:2,persistent:true});
const op={id:'op-1',node:'node-a',type:'vm.power',status:'queued',actor,target:'node-a/vm-01',createdAt:'2026-12-22T10:00:00Z'};
const f=window.fixture={actor,vm,op,requests:[],writes:[],vms:Array.from({length:22},(_,i)=>vm(i+1)),cancelMode:'ok',pages:0,polls:0,accepted:[]};
const api={
 vms:async(node,signal)=>{f.requests.push({kind:'vms',node});return structuredClone(f.vms);},
 me:async()=>({actor:f.actor}),
 operationsPage:async(node,filters,cursor,signal)=>{f.pages++;f.requests.push({kind:'page',node,filters,cursor});if(f.deferPage&&cursor){const snapshot={items:[{...op,id:'older',target:'older'}],hasMore:true,nextCursor:'p3',scanLimitReached:false};await new Promise(r=>f.releasePage=r);return snapshot;}if(f.expired&&cursor)throw new ApiError('游标丢失',409);return {items:[{...f.op,id:cursor?'older':'op-1'}],hasMore:true,nextCursor:cursor?'p3':'p2',scanLimitReached:false};},
 operation:async(node,id,wait,signal)=>{f.polls++;const snapshot=structuredClone(f.op);if(f.deferPoll&&f.polls>1){await new Promise(r=>f.releasePoll=r);}return snapshot;},
 request:async(path,method,body,signal,key)=>{f.writes.push({path,method,body,key});if(path.endsWith('/cancel')){if(f.cancelMode==='conflict'){f.op.status='running';throw new ApiError('not queued',409);}if(f.cancelMode==='fail')throw new ApiError('fixture cancellation failed',503);f.op={...f.op,status:'cancelled',completedAt:'2026-12-22T10:01:00Z'};return {data:structuredClone(f.op)};}if(path.endsWith('/power/batch'))return {data:{...op,type:'vm.power.batch'},location:'/operation'};throw Error('Unexpected write '+path);}
};
let generation=0;
window.showVM=(props={})=>root.render(React.createElement(VirtualMachinesPage,{key:'vm-'+generation,api,node:'node-a',nodeId:'node-id',actor:f.actor,canManage:true,canAdopt:false,onSelect:()=>{},onAccepted:r=>f.accepted.push(r),...props}));
window.showHistory=(filters={})=>root.render(React.createElement(OperationHistory,{api,node:'node-a',filters,onSelect:()=>{}}));
window.showOps=(props={})=>root.render(React.createElement(OperationsPage,{key:'ops-'+generation,api,node:'node-a',operationId:'op-1',onSelect:()=>{},...props}));
window.showCancel=(node='node-a')=>root.render(React.createElement(OperationCancel,{key:'cancel-'+generation,api,node,operation:f.op,onChanged:()=>{}}));
window.reset=()=>{generation++;delete f.releasePage;delete f.releasePoll;f.accepted=[];f.actor=actor;f.requests=[];f.writes=[];f.cancelMode='ok';f.op={...op};f.deferPage=false;f.expired=false;f.deferPoll=false;f.polls=0;f.pages=0;f.vms=Array.from({length:22},(_,i)=>vm(i+1));};
window.ready=true;
`;

// Starts an isolated source fixture without building, deploying or using the preview server.
// The caller owns the browser; this function owns and closes its server and context.
export async function verifyVmTaskWorkflows(browser, evidence = path.join(root, 'test-results/browser')) {
    await mkdir(evidence, { recursive: true });
    const observations = [];
    const errors = [];
    const unexpected = [];
    let server;
    let context;
    let page;
    const reportPath = path.join(evidence, 'vm-task-workflows-report.json');
    const virtualModule = path.join(root, '__vm_task_workflows.tsx').split(path.sep).join('/');
    const check = description => observations.push(description);
    const button = name => page.getByRole('button', { name, exact: true });
    const toggle = async name => {
        const checkbox = page.getByRole('checkbox', { name, exact: true });
        await checkbox.focus();
        await checkbox.press('Space');
    };
    try {
        server = await createServer({
            configFile: false, root, base: '/ui/', logLevel: 'error',
            cacheDir: path.join(root, 'test-results', 'vm-task-vite-cache-' + process.pid),
            plugins: [react(), {
                name: 'isolated-vm-task-workflows',
                resolveId(id) { if (id.endsWith('/__vm_task_workflows.tsx')) return virtualModule; },
                load(id) { if (id === virtualModule) return harness; },
                configureServer(dev) {
                    dev.middlewares.use(async (request, response, next) => {
                        if (request.url?.split('?')[0] !== '/ui/__vm_task_workflows.html') return next();
                        try {
                            response.setHeader('Content-Type', 'text/html');
                            response.end(await dev.transformIndexHtml(request.url, '<!doctype html><html lang="zh-CN"><head><meta name="viewport" content="width=device-width, initial-scale=1"><link rel="icon" href="data:,"></head><body><div id="root"></div><script type="module" src="/ui/__vm_task_workflows.tsx"></script></body></html>'));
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
            const url = new URL(route.request().url());
            if (url.origin === origin && url.pathname.startsWith('/ui/')) return route.continue();
            unexpected.push(route.request().url());
            return route.abort();
        });
        page = await context.newPage();
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(origin+'/ui/__vm_task_workflows.html');await page.waitForFunction(()=>window.ready, undefined, { timeout: 15000 });
        await page.evaluate(()=>window.showVM());await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();
        await page.locator('.semi-page-item').filter({hasText:/^2$/}).click();await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-11',exact:true})).toBeVisible();
        await button('刷新数据').click();await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-11',exact:true})).toBeEnabled();check('VM refresh preserves controlled page 2');
        await page.getByLabel('搜索虚拟机',{exact:true}).fill('vm-01');await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();check('VM filtering resets page to 1');
        await toggle('选择虚拟机 vm-01');await page.getByLabel('搜索虚拟机',{exact:true}).fill('vm-02');await expect(page.getByText(/1 台被当前筛选隐藏/)).toBeVisible();
        await page.evaluate(()=>window.fixture.vms=window.fixture.vms.map(v=>v.name==='vm-01'?{...v,uuid:'replacement'}:v));await button('刷新数据').click();await expect(page.getByText(/1 台已失效/)).toBeVisible();await expect(button('批量电源操作')).toBeDisabled();
        await button('移除失效选择').click();await expect(page.getByText('已选择 0 / 50 台',{exact:true})).toBeVisible();check('Hidden selection remains explicit; replaced UUID blocks submission and stale selection can be removed');
        await page.evaluate(()=>{window.reset();window.showVM();});await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();await toggle('选择虚拟机 vm-01');await button('批量电源操作').click();
        await page.evaluate(()=>window.fixture.vms=window.fixture.vms.map(v=>v.name==='vm-01'?{...v,uuid:'replacement'}:v));await button('提交所选虚拟机').click();await expect(page.getByText(/未提交操作/)).toBeVisible();assert.equal(await page.evaluate(()=>window.fixture.writes.length),0);check('Fresh batch preflight rejects same-name replacement before POST');await button('取消').click();
        await page.evaluate(()=>{window.reset();window.showVM();});await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();await toggle('选择虚拟机 vm-01');await toggle('选择虚拟机 vm-02');await page.getByLabel('搜索虚拟机',{exact:true}).fill('vm-01');await button('批量电源操作').click();await expect(page.getByLabel('批量电源确认名单')).toContainText('vm-02');await button('提交所选虚拟机').click();await page.waitForFunction(()=>window.fixture.accepted.length===1);const write=await page.evaluate(()=>window.fixture.writes[0]);assert.deepEqual(write.body.targets,[{name:'vm-01',uuid:'uuid-1'},{name:'vm-02',uuid:'uuid-2'}]);assert.ok(write.key);check('Successful batch preserves hidden exact UUID/name targets and idempotency key');
        await page.evaluate(()=>{window.reset();window.showVM();});await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();await toggle('选择虚拟机 vm-01');await page.evaluate(()=>{window.fixture.vms=window.fixture.vms.map(v=>({...v,nodeId:'new-node-id'}));window.showVM({nodeId:'new-node-id'});});await expect(page.getByText('已选择 0 / 50 台',{exact:true})).toBeVisible();check('Same-name node replacement resets selection and page scope');
        await page.evaluate(()=>{window.reset();window.fixture.deferPage=true;window.showHistory();});await expect(button('更早记录')).toBeEnabled();await button('更早记录').evaluate(el=>{el.click();el.click();});await page.waitForFunction(()=>typeof window.fixture.releasePage==='function');await expect(button('更早记录')).toBeDisabled();assert.equal(await page.evaluate(()=>window.fixture.requests.filter(r=>r.kind==='page'&&r.cursor).length),1);await page.evaluate(()=>{window.fixture.deferPage=false;window.fixture.releasePage();});await expect(button('更早记录')).toBeEnabled();check('Double next-page click sends one opaque cursor and blocks stale nextCursor');
        await page.evaluate(()=>window.showHistory({target:'node-a/vm-02'}));await expect(button('更早记录')).toBeEnabled();assert.equal(await page.evaluate(()=>window.fixture.requests.filter(r=>r.kind==='page').at(-1).cursor),undefined);check('Embedded history resets its cursor when target filters change');
        await page.evaluate(()=>window.fixture.expired=true);await button('更早记录').click();await expect(button('返回最新记录')).toBeEnabled();await expect(button('更早记录')).toBeDisabled();await page.evaluate(()=>window.fixture.expired=false);await button('返回最新记录').click();await expect(button('更早记录')).toBeEnabled();check('Expired cursors require explicit recovery and return to latest without stale page actions');
        await page.evaluate(()=>{window.reset();window.showOps({operationId:undefined});});await page.getByLabel('精确目标',{exact:true}).fill('  node-a/vm-01  ');await expect(page.getByText(/筛选已修改/)).toBeVisible();await page.getByLabel('精确目标',{exact:true}).press('Enter');await expect(page.getByText(/当前条件已应用/)).toBeVisible();await page.waitForFunction(()=>window.fixture.requests.filter(r=>r.kind==='page').at(-1)?.filters.target==='node-a/vm-01');check('Enter applies trimmed exact filters with visible pending/applied state');
        await page.getByRole('combobox',{name:'任务类型',exact:true}).click();await expect(page.getByRole('option').filter({hasText:'批量电源操作'})).toHaveCount(1);await page.keyboard.press('Escape');check('Batch power is available in task type filters');
        await page.setViewportSize({width:390,height:844});assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));check('Task filter form fits 390px viewport');await page.setViewportSize({width:1440,height:1000});
        await page.evaluate(()=>{window.reset();window.fixture.deferPoll=true;window.showOps();});await expect(button('取消排队任务')).toBeVisible();await page.waitForFunction(()=>typeof window.fixture.releasePoll==='function');const before=await page.evaluate(()=>window.fixture.pages);await button('取消排队任务').click();await button('确认取消排队任务').click();await expect(page.getByText('排队任务已取消，尚未开始执行。请以业务记录核对资源状态。',{exact:true})).toBeVisible();await page.evaluate(()=>window.fixture.releasePoll());await expect(button('取消排队任务')).toHaveCount(0);await page.waitForFunction(prev=>window.fixture.pages>prev,before);await page.waitForTimeout(2200);await expect(page.getByText('排队任务已取消，尚未开始执行。请以业务记录核对资源状态。',{exact:true})).toBeVisible();assert.equal(await page.evaluate(()=>window.fixture.polls),2);check('Cancellation aborts old polling, rejects late queued response, stops polling, and refreshes history immediately');
        await page.evaluate(()=>{window.reset();window.fixture.cancelMode='fail';window.showOps();});await expect(button('取消排队任务')).toBeVisible();await button('取消排队任务').click();await button('确认取消排队任务').click();await expect(page.locator('.semi-modal').getByText('fixture cancellation failed',{exact:true})).toBeVisible();check('Cancellation failures remain visible inside the active confirmation dialog');await button('取消').click();
        await page.evaluate(()=>{window.reset();window.fixture.cancelMode='conflict';window.showOps();});await expect(button('取消排队任务')).toBeVisible();await button('取消排队任务').click();await button('确认取消排队任务').click();await expect(page.getByText(/任务状态已变化，当前不能取消/)).toBeVisible();await expect(page.getByText('任务已开始执行，不能从此处取消或回滚。',{exact:true})).toBeVisible();await expect(button('取消排队任务')).toHaveCount(0);check('409 conflict refreshes actual state and prevents retrying a claimed task');
        await page.evaluate(()=>{window.reset();window.showCancel('node-b');});await page.waitForTimeout(100);await expect(button('取消排队任务')).toHaveCount(0);check('Cancellation rejects mismatched operation/node identities');


        await page.evaluate(()=>{window.reset();window.showVM({nodeId:''});});await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();await toggle('选择虚拟机 vm-01');await button('批量电源操作').click();await expect(page.getByRole('combobox',{name:'批量电源动作',exact:true})).toBeVisible();await button('提交所选虚拟机').click();await page.waitForFunction(()=>window.fixture.writes.length===1);check('Batch remains available without nodes.read: immutable node ID comes from selected VM rows');
        await page.evaluate(()=>{window.reset();window.fixture.vms=Array.from({length:51},(_,i)=>window.fixture.vm(i+1));window.showVM();});await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-01',exact:true})).toBeVisible();
        for(let p=1;p<=5;p++){if(p>1)await page.locator('.semi-page-item').filter({hasText:new RegExp('^'+p+'$')}).click();for(let i=(p-1)*10+1;i<=p*10;i++)await toggle('选择虚拟机 vm-'+String(i).padStart(2,'0'));}
        await page.locator('.semi-page-item').filter({hasText:/^6$/}).click();await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-51',exact:true})).toBeDisabled();await expect(button('批量电源操作')).toBeEnabled();await page.locator('.semi-page-item').filter({hasText:/^5$/}).click();await toggle('选择虚拟机 vm-41');await expect(page.getByText('已选择 49 / 50 台',{exact:true})).toBeVisible();await page.locator('.semi-page-item').filter({hasText:/^6$/}).click();await expect(page.getByRole('checkbox',{name:'选择虚拟机 vm-51',exact:true})).toBeEnabled();check('50-target cap blocks new selections while preserving deselection and cross-page selection');
        await page.evaluate(()=>{window.reset();window.showHistory({target:'old-target'});});await expect(button('更早记录')).toBeEnabled();await page.evaluate(()=>{delete window.fixture.releasePage;window.fixture.deferPage=true;});await button('更早记录').click();await page.waitForFunction(()=>typeof window.fixture.releasePage==='function');await page.evaluate(()=>{window.fixture.deferPage=false;window.showHistory({target:'new-target'});});await expect(button('更早记录')).toBeEnabled();await page.evaluate(()=>window.fixture.releasePage());await expect(page.getByRole('cell',{name:'older',exact:true})).toHaveCount(0);assert.equal(await page.evaluate(()=>window.fixture.requests.filter(r=>r.kind==='page').at(-1).filters.target),'new-target');check('Late history response cannot overwrite results after target filter change');
        await page.evaluate(()=>{window.reset();window.fixture.op={...window.fixture.op,status:'cancelled',steps:[{stage:'queue',status:'cancelled',startedAt:'2026-12-22T10:00:00Z',completedAt:'2026-12-22T10:01:00Z'}]};window.showOps();});await expect(page.locator('.semi-timeline-item-head')).toHaveCount(1);await expect(page.locator('.semi-timeline-item-head-ongoing')).toHaveCount(0);check('Cancelled timeline steps use a terminal marker instead of an ongoing marker');
        await page.evaluate(()=>{window.reset();window.fixture.actor={...window.fixture.actor,permissions:['vm.power']};window.showVM();});await expect(page.getByText(/当前身份没有 vm.read/)).toBeVisible();assert.equal(await page.evaluate(()=>window.fixture.requests.filter(r=>r.kind==='vms').length),0);await expect(button('批量电源操作')).toHaveCount(0);check('VM read permission remains required for list fetching and batch selection');

        assert.equal(observations.length, 21, 'All VM/task workflow scenarios completed');
        assert.deepEqual(errors, [], 'No uncaught browser errors');
        assert.deepEqual(unexpected, [], 'All requests remain inside the isolated fixture');
        await writeFile(reportPath, JSON.stringify({ verdict: 'PASS', observations, errors, unexpected, fixtureApi: true, sourceFixture: true }, null, 2));
        return observations;
    } catch (error) {
        if (page && !page.isClosed()) {
            await page.screenshot({ path: path.join(evidence, 'vm-task-workflows-failure.png'), fullPage: true }).catch(() => {});
            console.error((await page.locator('body').innerText().catch(() => '')).slice(-3000));
        }
        await writeFile(reportPath, JSON.stringify({ verdict: 'FAIL', error: error.message, observations, errors, unexpected, fixtureApi: true, sourceFixture: true }, null, 2));
        throw error;
    } finally {
        try { await context?.close(); } finally { await server?.close(); }
    }
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const browser = await chromium.launch();
    try {
        const observations = await verifyVmTaskWorkflows(browser);
        console.log(JSON.stringify({ verdict: 'PASS', observations }, null, 2));
    } finally { await browser.close(); }
}

