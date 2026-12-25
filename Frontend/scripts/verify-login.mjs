/* global document, window */

import assert from 'node:assert/strict';
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { expect } from '@playwright/test';

const rememberedKey = 'kvmcontrol.remembered-user';
const tokenKey = 'kvmcontrol.tab-token';
const userName = 'remembered-reader';
const password = '  fixture-password-Exact!  ';
const token = 'fixture-remembered-login-token';
const rememberedLabel = '记住密码';
const sessionLabel = '在当前标签页保留会话';
const credential = { type: 'password', id: userName, password };

// Installed before application scripts; no native credential method is ever called.
function installCredentialFixture(options) {
    const local = window.localStorage;
    const session = window.sessionStorage;
    const prototype = window.Storage.prototype;
    const read = prototype.getItem;
    const write = prototype.setItem;
    const remove = prototype.removeItem;
    const fixture = {
        getMode: options.getMode ?? 'resolve',
        getResult: options.getResult ?? null,
        storeMode: options.storeMode ?? 'resolve',
        constructorMode: options.constructorMode ?? 'resolve',
        storageMode: options.storageMode ?? 'allowed',
        respectAbort: options.respectAbort ?? true,
        constructions: [], getCalls: [], storeCalls: [], storageWrites: [],
        preventSilentAccessCalls: 0, runtimeErrors: [], pendingGets: [], pendingStores: [],
    };
    Object.defineProperty(window, '__kvmRememberedLoginFixture', { value: fixture });
    window.addEventListener('unhandledrejection', event => fixture.runtimeErrors.push(String(event.reason)));
    if (options.rememberedUser !== undefined) write.call(local, options.rememberedKey, options.rememberedUser);

    fixture.snapshot = () => {
        const entries = storage => Object.fromEntries(
            Array.from({ length: storage.length }, (_, index) => storage.key(index))
                .map(key => [key, read.call(storage, key)]),
        );
        return { local: entries(local), session: entries(session), writes: fixture.storageWrites };
    };
    const storageError = () => new window.DOMException('Fixture storage denied', 'SecurityError');
    prototype.getItem = function (key) {
        if (fixture.storageMode === 'blocked') throw storageError();
        return read.call(this, key);
    };
    prototype.setItem = function (key, value) {
        fixture.storageWrites.push({ area: this === local ? 'local' : 'session', key: String(key), value: String(value) });
        if (['blocked', 'write-blocked'].includes(fixture.storageMode)) throw storageError();
        return write.call(this, key, value);
    };
    prototype.removeItem = function (key) {
        if (['blocked', 'write-blocked'].includes(fixture.storageMode)) throw storageError();
        return remove.call(this, key);
    };
    if (fixture.storageMode === 'property-blocked') {
        for (const name of ['localStorage', 'sessionStorage']) {
            Object.defineProperty(window, name, { configurable: true, get: () => { throw storageError(); } });
        }
    }

    class FixturePasswordCredential {
        constructor(data) {
            fixture.constructions.push({ id: data.id, password: data.password });
            if (fixture.constructorMode === 'throw') throw new Error('Fixture constructor refused');
            this.type = 'password';
            this.id = data.id;
            this.password = data.password;
        }
    }
    const credentials = {
        get(settings) {
            const call = {
                password: settings.password, mediation: settings.mediation,
                hasSignal: settings.signal instanceof window.AbortSignal, aborted: Boolean(settings.signal?.aborted),
            };
            fixture.getCalls.push(call);
            if (fixture.getMode === 'throw') throw new Error('Fixture get threw');
            if (fixture.getMode === 'reject') return Promise.reject(new Error('Fixture get refused'));
            return new Promise((resolve, reject) => {
                let settled = false;
                const cleanup = () => settings.signal?.removeEventListener('abort', abort);
                const finish = value => {
                    if (settled) return;
                    settled = true; cleanup(); resolve(value);
                };
                const abort = () => {
                    call.aborted = true;
                    if (!fixture.respectAbort || settled) return;
                    settled = true; cleanup(); reject(new window.DOMException('Fixture get aborted', 'AbortError'));
                };
                settings.signal?.addEventListener('abort', abort, { once: true });
                if (settings.signal?.aborted) abort();
                if (fixture.getMode === 'pending') fixture.pendingGets.push(finish);
                else finish(fixture.getResult);
            });
        },
        store(value) {
            fixture.storeCalls.push({
                type: value.type, id: value.id, password: value.password,
                constructed: value instanceof FixturePasswordCredential,
            });
            if (fixture.storeMode === 'throw') throw new Error('Fixture store threw');
            if (fixture.storeMode === 'reject') return Promise.reject(new Error('Fixture store refused'));
            if (fixture.storeMode === 'pending') return new Promise(resolve => fixture.pendingStores.push(() => resolve(value)));
            return Promise.resolve(value);
        },
        preventSilentAccess() {
            fixture.preventSilentAccessCalls++;
            return Promise.resolve();
        },
    };
    fixture.resolveGets = value => fixture.pendingGets.splice(0).forEach(resolve => resolve(value));
    if (options.support === 'get-missing') credentials.get = undefined;
    if (options.support === 'store-missing') credentials.store = undefined;
    Object.defineProperty(window, 'PasswordCredential', {
        configurable: true,
        value: ['none', 'constructor-missing'].includes(options.support) ? undefined : FixturePasswordCredential,
    });
    Object.defineProperty(navigator, 'credentials', { configurable: true, value: options.support === 'none' ? undefined : credentials });
}

/** Drive only disposable contexts; the caller retains ownership of the browser. */
export async function verifyRememberedLogin(browser, origin, evidence) {
    const observations = [];
    const allowedOrigin = new URL(origin).origin;
    await mkdir(evidence, { recursive: true });

    async function scenario(description, options, run) {
        const context = await browser.newContext({
            ignoreHTTPSErrors: true, serviceWorkers: 'block', viewport: { width: 1440, height: 1000 },
        });
        let page;
        let releaseMe;
        const storageSnapshots = [];
        const meGate = new Promise(resolve => { releaseMe = resolve; });
        const api = { requests: [], unexpected: [], errors: [], loginFailure: false, meFailure: false, expired: false, holdMe: false };
        const actor = {
            id: '6'.repeat(32), userName, displayName: '密码回归只读用户', role: 'reader', roleRevision: 0,
            permissions: [], allNodes: false, nodes: [], allIpPools: false, ipPoolIds: [],
            allImageVersions: false, imageVersionIds: [],
        };
        try {
            await context.addInitScript(installCredentialFixture, { ...options, rememberedKey });
            await context.route('**/*', async route => {
                const request = route.request();
                const url = new URL(request.url());
                if (url.origin !== allowedOrigin) {
                    api.unexpected.push(`${request.method()} ${url.origin}${url.pathname}`);
                    return route.abort('blockedbyclient');
                }
                if (request.method() === 'GET' && url.pathname.startsWith('/ui/')) return route.continue();
                if (!url.pathname.startsWith('/api/')) {
                    api.unexpected.push(`${request.method()} ${url.pathname}`);
                    return route.abort('blockedbyclient');
                }
                const body = request.postData() ? request.postDataJSON() : null;
                api.requests.push({ path: url.pathname, method: request.method(), body, authorization: request.headers().authorization });
                const reply = (data, status = 200, message = '成功') => route.fulfill({
                    status, contentType: 'application/json',
                    body: JSON.stringify({ code: status === 200 ? 200100 : 411001, message, data: data ?? {}, time: 0 }),
                });
                if (url.pathname === '/api/v1/admin/auth/login' && request.method() === 'POST') {
                    if (api.loginFailure) return reply(null, 401, 'Fixture login refused');
                    if (body?.userName !== (options.submittedUser ?? userName) || body?.password !== password) {
                        return reply(null, 401, 'Fixture login payload mismatch');
                    }
                    return reply({ token, actor, expiresAt: '2099-01-01T00:00:00Z' });
                }
                if (api.expired || request.headers().authorization !== `Bearer ${token}`) return reply(null, 401, 'Fixture session expired');
                if (url.pathname === '/api/v1/admin/auth/me' && request.method() === 'GET') {
                    if (api.holdMe) await meGate;
                    if (api.meFailure) return reply(null, 503, 'Fixture identity refused');
                    return reply({ actor, expiresAt: '2099-01-01T00:00:00Z' });
                }
                if (url.pathname === '/api/v1/admin/auth/logout' && request.method() === 'POST') return reply(null);
                if (request.method() === 'GET') return reply([]);
                api.unexpected.push(`${request.method()} ${url.pathname}`);
                return route.abort('blockedbyclient');
            });
            page = await context.newPage();
            page.setDefaultTimeout(7000);
            page.on('pageerror', error => api.errors.push(error.message));
            const fixture = async () => {
                const state = await page.evaluate(() => {
                    const state = window.__kvmRememberedLoginFixture;
                    return {
                        constructions: state.constructions, gets: state.getCalls, stores: state.storeCalls,
                        storage: state.snapshot(), preventSilentAccessCalls: state.preventSilentAccessCalls,
                        runtimeErrors: state.runtimeErrors, pendingStores: state.pendingStores.length,
                    };
                });
                storageSnapshots.push(state.storage);
                return state;
            };
            const usernameInput = page.getByLabel('用户名', { exact: true });
            const passwordInput = page.getByLabel('密码', { exact: true });
            const remember = page.getByRole('checkbox', { name: rememberedLabel, exact: true });
            const session = page.getByRole('checkbox', { name: sessionLabel, exact: true });
            const submit = page.getByRole('button', { name: '登录', exact: true });
            const logins = () => api.requests.filter(request => request.path === '/api/v1/admin/auth/login');
            const setChecked = async (label, checked) => {
                const checkbox = page.getByRole('checkbox', { name: label, exact: true });
                if (await checkbox.isChecked() !== checked) await page.getByText(label, { exact: true }).click();
                await expect(checkbox).toBeChecked({ checked });
            };
            const showLogin = async () => {
                await expect(submit).toBeVisible();
                await expect(remember).toHaveCount(1);
                await expect(session).toHaveCount(1);
            };
            const workspace = async () => {
                await expect(page.getByRole('navigation', { name: '主导航', exact: true })).toBeVisible();
                await expect(page.getByRole('button', { name: '退出', exact: true })).toBeVisible();
            };
            const fill = async (name = userName) => {
                await usernameInput.fill(name);
                await passwordInput.fill(password);
            };
            const autofill = values => page.evaluate(({ name, secret }) => {
                const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, 'value').set;
                if (name !== undefined) setter.call(document.getElementById('login-user-name'), name);
                if (secret !== undefined) setter.call(document.getElementById('login-password'), secret);
            }, values);
            const settle = () => page.evaluate(() => new Promise(resolve => {
                window.requestAnimationFrame(() => window.requestAnimationFrame(() => window.setTimeout(resolve, 0)));
            }));
            const screenshot = name => page.screenshot({ path: path.join(evidence, `${name}.png`), fullPage: true, animations: 'disabled' });
            await page.goto(`${allowedOrigin}/ui/`);
            await showLogin();
            await run({
                page, api, fixture, usernameInput, passwordInput, remember, session, submit,
                logins, setChecked, showLogin, workspace, fill, autofill, settle, screenshot, releaseMe,
            });
            await settle();
            const state = await fixture();
            const storedValues = storageSnapshots.flatMap(storage => [
                ...Object.values(storage.local), ...Object.values(storage.session),
                ...storage.writes.map(write => write.value),
            ]);
            assert.ok(storedValues.every(value => !value.includes(password) && !value.includes(password.trim())), 'Passwords never enter either Web Storage area, even transiently');
            assert.ok(storageSnapshots.flatMap(storage => [...Object.values(storage.local), ...storage.writes.filter(write => write.area === 'local').map(write => write.value)])
                .every(value => !value.includes(token)), 'Tokens never enter localStorage');
            assert.deepEqual(state.runtimeErrors, [], 'Credential/storage failures do not cause unhandled rejections');
            assert.deepEqual(api.errors, [], 'No uncaught browser errors');
            assert.deepEqual(api.unexpected, [], 'All requests remain inside the UI and API fixtures');
            observations.push(description);
        } catch (error) {
            if (page && !page.isClosed()) {
                await page.screenshot({ path: path.join(evidence, 'login-remember-password-failure.png'), fullPage: true, animations: 'disabled' }).catch(() => {});
            }
            throw new Error(`Remembered login: ${description}: ${error.message}`, { cause: error });
        } finally {
            releaseMe();
            await context.close();
        }
    }

    await scenario('Login has two independent, initially unchecked password/session preferences', {}, async test => {
        const { page, remember, session, usernameInput, passwordInput, setChecked } = test;
        await expect(page.getByRole('checkbox')).toHaveCount(2);
        await expect(remember).not.toBeChecked();
        await expect(session).not.toBeChecked();
        await expect(usernameInput).toHaveValue('');
        await expect(passwordInput).toHaveValue('');
        await expect(usernameInput).toHaveAttribute('autocomplete', 'username');
        await expect(passwordInput).toHaveAttribute('autocomplete', 'current-password');
        await setChecked(rememberedLabel, true);
        await expect(session).not.toBeChecked();
        await setChecked(sessionLabel, true);
        await setChecked(rememberedLabel, false);
        await expect(session).toBeChecked();
        await setChecked(sessionLabel, false);
        assert.equal((await test.fixture()).gets.length, 0, 'No silent credential lookup without a remembered username');
        await test.screenshot('login-remember-password');
    });

    for (const failure of ['login', 'me']) {
        await scenario(`Failed ${failure} never constructs/stores credentials or remembers a username`, {}, async test => {
            test.api.loginFailure = failure === 'login';
            test.api.meFailure = failure === 'me';
            await test.fill();
            await test.setChecked(rememberedLabel, true);
            await test.setChecked(sessionLabel, true);
            await test.submit.click();
            await expect(test.page.getByText(failure === 'login' ? 'Fixture login refused' : 'Fixture identity refused', { exact: true })).toBeVisible();
            await expect(test.submit).toBeEnabled();
            const state = await test.fixture();
            assert.equal(test.logins().length, 1);
            assert.deepEqual(state.constructions, []);
            assert.deepEqual(state.stores, []);
            assert.equal(state.storage.local[rememberedKey], undefined);
            assert.equal(state.storage.session[tokenKey], undefined);
            assert.ok(!state.storage.writes.some(write => write.key === rememberedKey || write.key === tokenKey));
            await test.showLogin();
        });
    }

    await scenario('Remembering waits for auth/me, stores exact credentials, restores silently without auto-login, and opt-out clears only the preference', { getResult: credential }, async test => {
        test.api.holdMe = true;
        await test.fill(`  ${userName}  `);
        await test.setChecked(rememberedLabel, true);
        await test.submit.click();
        await expect.poll(() => test.api.requests.filter(request => request.path.endsWith('/auth/me')).length).toBeGreaterThan(0);
        const pending = await test.fixture();
        assert.deepEqual(pending.constructions, [], 'Do not construct credentials before identity verification');
        assert.deepEqual(pending.stores, []);
        assert.equal(pending.storage.local[rememberedKey], undefined);
        test.api.holdMe = false;
        test.releaseMe();
        await test.workspace();
        await expect.poll(async () => (await test.fixture()).stores.length).toBe(1);
        const saved = await test.fixture();
        assert.deepEqual(test.logins()[0].body, { userName, password });
        assert.deepEqual(saved.constructions, [{ id: userName, password }]);
        assert.deepEqual(saved.stores, [{ ...credential, constructed: true }]);
        assert.equal(saved.storage.local[rememberedKey], userName, 'The preference is a raw username string');
        assert.equal(saved.storage.session[tokenKey], undefined, 'Remember password does not enable tab session persistence');
        await test.screenshot('login-remember-password-saved');
        const count = test.logins().length;
        await test.page.reload();
        await test.showLogin();
        await expect(test.usernameInput).toHaveValue(userName);
        await expect(test.passwordInput).toHaveValue(password);
        await expect(test.remember).toBeChecked();
        await expect(test.session).not.toBeChecked();
        await test.settle();
        assert.equal(test.logins().length, count, 'Refreshing an in-memory session must require an explicit login');
        const restored = await test.fixture();
        assert.ok(restored.gets.length > 0);
        assert.ok(restored.gets.every(call => call.password === true && call.mediation === 'silent' && call.hasSignal));
        assert.deepEqual(restored.stores, []);
        await test.screenshot('login-remember-password-restored');
        await test.setChecked(rememberedLabel, false);
        assert.equal((await test.fixture()).storage.local[rememberedKey], undefined, 'Opt-out removes the preference immediately');
        assert.equal((await test.fixture()).preventSilentAccessCalls, 0, 'Opt-out must not pretend to delete browser credentials');
        await test.page.reload();
        await test.showLogin();
        await expect(test.usernameInput).toHaveValue('');
        await expect(test.passwordInput).toHaveValue('');
        await expect(test.remember).not.toBeChecked();
        assert.equal((await test.fixture()).gets.length, 0);
    });

    await scenario('Unchecked remember password saves neither username nor credentials; tab persistence works independently', {}, async test => {
        await test.fill();
        await test.setChecked(sessionLabel, true);
        await test.submit.click();
        await test.workspace();
        const state = await test.fixture();
        assert.deepEqual(state.constructions, []);
        assert.deepEqual(state.stores, []);
        assert.equal(state.storage.local[rememberedKey], undefined);
        assert.equal(state.storage.session[tokenKey], token);
        await test.page.reload();
        await test.workspace();
        assert.equal(test.logins().length, 1, 'The tab token restores a session without resubmitting credentials');
        await test.page.getByRole('button', { name: '退出', exact: true }).click();
        await test.showLogin();
        assert.equal((await test.fixture()).storage.session[tokenKey], undefined);
        await expect(test.remember).not.toBeChecked();
    });

    for (const exit of ['logout', '401']) {
        await scenario(`${exit} clears the tab token while retaining the remembered username preference`, {}, async test => {
            await test.fill();
            await test.setChecked(rememberedLabel, true);
            await test.setChecked(sessionLabel, true);
            await test.submit.click();
            await test.workspace();
            assert.equal((await test.fixture()).storage.session[tokenKey], token);
            if (exit === 'logout') await test.page.getByRole('button', { name: '退出', exact: true }).click();
            else { test.api.expired = true; await test.page.reload(); }
            await test.showLogin();
            await expect(test.usernameInput).toHaveValue(userName);
            await expect(test.remember).toBeChecked();
            await expect(test.session).not.toBeChecked();
            const state = await test.fixture();
            assert.equal(state.storage.local[rememberedKey], userName);
            assert.equal(state.storage.session[tokenKey], undefined);
            assert.equal(test.logins().length, 1);
            if (exit === 'logout') assert.equal(test.api.requests.filter(request => request.path.endsWith('/auth/logout')).length, 1);
        });
    }

    for (const edit of ['username', 'password', 'opt-out']) {
        await scenario(`A late silent credential result cannot overwrite ${edit}`, { rememberedUser: userName, getMode: 'pending', respectAbort: false }, async test => {
            await expect(test.usernameInput).toHaveValue(userName);
            await expect.poll(async () => (await test.fixture()).gets.length).toBeGreaterThan(0);
            if (edit === 'username') await test.usernameInput.fill('edited-reader');
            if (edit === 'password') await test.passwordInput.fill('manually-edited-password');
            if (edit === 'opt-out') await test.setChecked(rememberedLabel, false);
            await test.page.evaluate(value => window.__kvmRememberedLoginFixture.resolveGets(value), credential);
            await test.settle();
            await expect(test.usernameInput).toHaveValue(edit === 'username' ? 'edited-reader' : userName);
            await expect(test.passwordInput).toHaveValue(edit === 'password' ? 'manually-edited-password' : '');
            await expect(test.remember).toBeChecked({ checked: edit !== 'opt-out' });
            assert.equal(test.logins().length, 0);
            if (edit === 'opt-out') {
                const state = await test.fixture();
                assert.equal(state.storage.local[rememberedKey], undefined);
                assert.ok(state.gets.every(call => call.hasSignal), 'Silent lookups receive abort signals');
                assert.equal(state.preventSilentAccessCalls, 0);
            }
        });
    }

    for (const field of ['username', 'password', 'both']) {
        await scenario(`A late silent lookup preserves native DOM autofill (${field}) without React events`, { rememberedUser: userName, getMode: 'pending', respectAbort: false }, async test => {
            await expect.poll(async () => (await test.fixture()).gets.length).toBeGreaterThan(0);
            const name = field === 'password' ? userName : 'native-autofilled-reader';
            const secret = field === 'username' ? '' : 'native-autofilled-password';
            await test.autofill({ name, secret });
            await test.page.evaluate(value => window.__kvmRememberedLoginFixture.resolveGets(value), credential);
            await test.settle();
            await expect(test.usernameInput).toHaveValue(name);
            await expect(test.passwordInput).toHaveValue(secret);
            await expect(test.remember).toBeChecked();
            assert.equal(test.logins().length, 0);
            assert.deepEqual((await test.fixture()).stores, []);
        });
    }

    await scenario('Leaving the login form aborts a pending silent credential request', { rememberedUser: userName, getMode: 'pending' }, async test => {
        await expect.poll(async () => (await test.fixture()).gets.length).toBeGreaterThan(0);
        await test.fill();
        await test.submit.click();
        await test.workspace();
        await expect.poll(async () => (await test.fixture()).gets.every(call => call.hasSignal && call.aborted)).toBe(true);
    });

    for (const invalid of ['', '   ', 'x'.repeat(129)]) {
        await scenario(`Invalid remembered username (${invalid.length} characters) is ignored`, { rememberedUser: invalid, getResult: credential }, async test => {
            await expect(test.usernameInput).toHaveValue('');
            await expect(test.passwordInput).toHaveValue('');
            await expect(test.remember).not.toBeChecked();
            await test.settle();
            assert.equal((await test.fixture()).gets.length, 0);
            assert.equal(test.logins().length, 0);
        });
    }

    await scenario('A 128-character remembered username is accepted', { rememberedUser: 'u'.repeat(128) }, async test => {
        await expect(test.usernameInput).toHaveValue('u'.repeat(128));
        await expect(test.remember).toBeChecked();
        await expect.poll(async () => (await test.fixture()).gets.length).toBeGreaterThan(0);
        assert.equal(test.logins().length, 0);
    });

    for (const [name, options] of [
        ['null', { getResult: null }],
        ['rejected', { getMode: 'reject' }],
        ['throwing', { getMode: 'throw' }],
        ['different account', { getResult: { ...credential, id: 'another-reader' } }],
        ['different credential type', { getResult: { ...credential, type: 'public-key' } }],
    ]) {
        await scenario(`Silent lookup (${name}) leaves manual login available`, { rememberedUser: userName, ...options }, async test => {
            await expect.poll(async () => (await test.fixture()).gets.length).toBeGreaterThan(0);
            await test.settle();
            await expect(test.usernameInput).toHaveValue(userName);
            await expect(test.passwordInput).toHaveValue('');
            assert.equal(test.logins().length, 0);
            await test.fill();
            await test.submit.click();
            await test.workspace();
        });
    }

    for (const support of ['none', 'constructor-missing', 'store-missing', 'get-missing']) {
        await scenario(`Missing credential API (${support}) does not block login`, { rememberedUser: userName, support }, async test => {
            await expect(test.usernameInput).toHaveValue(userName);
            await expect(test.remember).toBeChecked();
            await test.fill();
            await test.submit.click();
            await test.workspace();
            const state = await test.fixture();
            assert.equal(state.storage.local[rememberedKey], userName);
            if (support !== 'get-missing') assert.deepEqual(state.stores, []);
            if (['none', 'get-missing'].includes(support)) assert.deepEqual(state.gets, []);
        });
    }

    for (const [name, options] of [
        ['constructor throws', { constructorMode: 'throw' }],
        ['store throws', { storeMode: 'throw' }],
        ['store rejects', { storeMode: 'reject' }],
        ['store stays pending', { storeMode: 'pending' }],
    ]) {
        await scenario(`Credential ${name} still reaches the authenticated workspace`, {}, async test => {
            await test.page.evaluate(value => Object.assign(window.__kvmRememberedLoginFixture, value), options);
            await test.fill();
            await test.setChecked(rememberedLabel, true);
            await test.submit.click();
            await test.workspace();
            const state = await test.fixture();
            assert.equal(state.storage.local[rememberedKey], userName);
            assert.equal(state.constructions.length, 1);
            assert.equal(state.stores.length, name === 'constructor throws' ? 0 : 1);
            if (name === 'store stays pending') assert.equal(state.pendingStores, 1, 'Login completes while the save prompt remains unresolved');
        });
    }

    for (const storageMode of ['blocked', 'write-blocked', 'property-blocked']) {
        await scenario(`Restricted Web Storage (${storageMode}) falls back to a usable in-memory session`, { storageMode }, async test => {
            await test.fill();
            await test.setChecked(rememberedLabel, true);
            await test.setChecked(sessionLabel, true);
            await test.submit.click();
            await test.workspace();
            const state = await test.fixture();
            assert.equal(state.storage.local[rememberedKey], undefined);
            assert.equal(state.storage.session[tokenKey], undefined);
            await test.page.getByRole('button', { name: '退出', exact: true }).click();
            await test.showLogin();
        });
    }

    await scenario('Browser autofill DOM values submit the actual username/password even without React input events', { submittedUser: 'autofilled-reader' }, async test => {
        await test.setChecked(rememberedLabel, true);
        await test.autofill({ name: 'autofilled-reader', secret: password });
        await expect(test.usernameInput).toHaveValue('autofilled-reader');
        await expect(test.passwordInput).toHaveValue(password);
        await test.submit.click();
        await test.workspace();
        assert.deepEqual(test.logins()[0].body, { userName: 'autofilled-reader', password });
        const state = await test.fixture();
        assert.equal(state.storage.local[rememberedKey], 'autofilled-reader');
        assert.deepEqual(state.stores, [{ ...credential, id: 'autofilled-reader', constructed: true }]);
    });

    return observations;
}
