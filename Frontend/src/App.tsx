import { Component, lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, Select, SideSheet, Toast } from './semi';
import { IconDesktop, IconGridView, IconKey, IconMoon, IconSafeStroked, IconServerStroked, IconShield, IconSun } from '@douyinfe/semi-icons';
import { ApiClient, canAccessNode, hasPermission, errorMessage } from './api';
import { getActiveLocale, translate, useI18n, type MessageKey } from './i18n';
import type { AcceptedOperation } from './types';
import type { AdminActor } from './resource-types';
import { getManagedNodes } from './resource-api';
import { useHashRoute, useResource } from './hooks';
import { EmptyPanel, ErrorNotice, LoadingPanel } from './components';
import { forgetRememberedUser, readBrowserPassword, readRememberedUser, rememberUser, saveBrowserPassword } from './login-credentials';
import WorkspaceShell from './WorkspaceShell';
import { pagePermissions, workspaceLandingOrder, workspaceNavigation as navigation } from './workspace-navigation';
const OverviewPage = lazy(() => import('./pages/OverviewPage'));
const VirtualMachinesPage = lazy(() => import('./pages/VirtualMachinesPage'));
const NetworksPage = lazy(() => import('./pages/NetworksPage'));
const OperationsPage = lazy(() => import('./pages/OperationsPage'));
const ResourcesPage = lazy(() => import('./pages/ResourcesPage'));
const ImagesPage = lazy(() => import('./pages/ImagesPage'));
const StoragePage = lazy(() => import('./pages/StoragePage'));
const AdvancedOpsPage = lazy(() => import('./pages/AdvancedOpsPage'));
const AccessPage = lazy(() => import('./pages/AccessPage'));
const OpsSecurityPage = lazy(() => import('./pages/OpsSecurityPage'));

const tokenKey = 'kvmcontrol.tab-token';
const sidebarKey = 'kvmcontrol.sidebar-collapsed';
const roleKeys: Record<string, MessageKey> = { administrator: 'common.role.administrator', operator: 'common.role.operator', reader: 'common.role.reader' };
function readSessionToken(): string {
    try { return sessionStorage.getItem(tokenKey) || ''; } catch { return ''; }
}
function forgetSessionToken() { try { sessionStorage.removeItem(tokenKey); } catch { /* Storage can be unavailable in private browsers. */ } }
function readSidebarCollapsed(): boolean {
    try { return localStorage.getItem(sidebarKey) === 'true'; } catch { return false; }
}
const ProvisioningDetails = lazy(() => import('./pages/ProvisioningDetails'));
const IpamPage = lazy(() => import('./pages/IpamPage'));

export default function App() {
    const [token, setToken] = useState(readSessionToken);
    const [dark, setDark] = useState(() => {
        try { return localStorage.getItem('kvmcontrol.theme') === 'dark'; } catch { return false; }
    });
    const logout = useCallback(() => { forgetSessionToken(); setToken(''); }, []);
    useEffect(() => {
        document.body.setAttribute('theme-mode', dark ? 'dark' : 'light');
        try { localStorage.setItem('kvmcontrol.theme', dark ? 'dark' : 'light'); } catch { /* Theme persists only when storage is available. */ }
    }, [dark]);
    return <ErrorBoundary><div className="app-root">
        {token ? <Authenticated key={token} token={token} onLogout={logout} dark={dark} toggleTheme={() => setDark(value => !value)} />
            : <Login onLogin={setToken} dark={dark} toggleTheme={() => setDark(value => !value)} />}
    </div></ErrorBoundary>;
}

function Login({ onLogin, dark, toggleTheme }: { onLogin: (token: string) => void; dark: boolean; toggleTheme: () => void }) {
    const { toggleLocale, t } = useI18n();
    const [rememberedUser] = useState(readRememberedUser);
    const [userName, setUserName] = useState(rememberedUser);
    const [password, setPassword] = useState('');
    const [remember, setRemember] = useState(false);
    const [rememberPassword, setRememberPassword] = useState(Boolean(rememberedUser));
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const edited = useRef(false);
    const form = useRef<HTMLFormElement>(null);
    useEffect(() => { document.title = t('login.pageTitle'); }, [t]);
    useEffect(() => {
        if (!rememberedUser) return;
        const controller = new AbortController();
        void readBrowserPassword(rememberedUser, controller.signal).then(savedPassword => {
            if (controller.signal.aborted || edited.current || savedPassword === null || !form.current) return;
            const values = new FormData(form.current);
            if (values.get('username') === rememberedUser && !values.get('password')) setPassword(savedPassword);
        });
        return () => controller.abort();
    }, [rememberedUser]);
    async function submit(event: React.FormEvent<HTMLFormElement>) {
        event.preventDefault();
        if (sending.current) return;
        // Read the submitted controls as well as React state so native password-manager autofill works.
        const values = new FormData(event.currentTarget);
        const submittedUser = String(values.get('username') || '').trim();
        const submittedPassword = String(values.get('password') || '');
        edited.current = true;
        if (!submittedUser || !submittedPassword) { setError(t('login.emptyCredentials')); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const sessionToken = (await new ApiClient('').login(submittedUser, submittedPassword)).token;
            await new ApiClient(sessionToken).me();
            if (remember) { try { sessionStorage.setItem(tokenKey, sessionToken); } catch { Toast.warning(t('login.sessionStorageDenied')); } }
            else forgetSessionToken();
            if (rememberPassword) {
                if (!rememberUser(submittedUser)) Toast.warning(t('login.rememberUserDenied'));
                // A browser save prompt must not keep a successful login waiting.
                void saveBrowserPassword(submittedUser, submittedPassword).then(result => {
                    if (result === 'unavailable') Toast.info(t('login.savePasswordUnavailable'));
                    else if (result === 'refused') Toast.warning(t('login.savePasswordRefused'));
                });
            } else forgetRememberedUser();
            setPassword('');
            onLogin(sessionToken);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <div className="login-page">
        <div className="login-top"><Brand /><div className="table-actions"><Button theme="borderless" onClick={toggleLocale} aria-label={t('common.switchLanguage')} title={t('common.langToggleTitle')}>{t('common.langToggleLabel')}</Button><Button theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label={t('common.switchTheme')} /></div></div>
        <main className="login-layout"><section className="login-intro"><div className="eyebrow"><span className="connection-dot" />{t('login.eyebrow')}</div><h1>{t('login.heroLine1')}<br /><span>{t('login.heroLine2')}</span></h1><p>{t('login.heroDesc1')}<br />{t('login.heroDesc2')}</p><div className="login-features"><span><IconServerStroked /> {t('login.featureNodes')}</span><span><IconDesktop /> {t('login.featureVm')}</span><span><IconSafeStroked /> {t('login.featureRbac')}</span></div><div className="login-capability-list" aria-hidden="true"><div className="login-capability-item"><span className="login-capability-icon tone-blue"><IconServerStroked size="large" /></span><div><strong>{t('login.capInfraTitle')}</strong><small>{t('login.capInfraDesc')}</small></div></div><div className="login-capability-item"><span className="login-capability-icon tone-green"><IconDesktop size="large" /></span><div><strong>{t('login.capVmTitle')}</strong><small>{t('login.capVmDesc')}</small></div></div><div className="login-capability-item"><span className="login-capability-icon tone-purple"><IconSafeStroked size="large" /></span><div><strong>{t('login.capRbacTitle')}</strong><small>{t('login.capRbacDesc')}</small></div></div></div></section>
            <section className="login-card"><span className="login-symbol"><IconKey size="extra-large" /></span><h2>{t('login.cardTitle')}</h2><p>{t('login.cardSubtitle')}</p>
                <form ref={form} method="post" autoComplete="on" onSubmit={submit}><ErrorNotice message={error} />
                    <label htmlFor="login-user-name">{t('login.username')}</label><Input id="login-user-name" name="username" size="large" value={userName} onChange={value => { edited.current = true; setUserName(value); }} autoComplete="username" autoFocus maxLength={128} disabled={busy} />
                    <label htmlFor="login-password">{t('login.password')}</label><Input id="login-password" name="password" mode="password" size="large" value={password} onChange={value => { edited.current = true; setPassword(value); }} autoComplete="current-password" maxLength={128} disabled={busy} />
                    <div className="login-options">
                        <Checkbox checked={rememberPassword} onChange={event => { edited.current = true; setRememberPassword(Boolean(event.target.checked)); if (!event.target.checked) forgetRememberedUser(); }} disabled={busy} aria-describedby="remember-password-hint">{t('login.rememberPassword')}</Checkbox>
                        <Checkbox checked={remember} onChange={event => setRemember(Boolean(event.target.checked))} disabled={busy}>{t('login.rememberSession')}</Checkbox>
                    </div>
                    <small id="remember-password-hint">{t('login.rememberPasswordHint')}</small>
                    <Button htmlType="submit" aria-label={t('login.submit')} theme="solid" size="large" block loading={busy} icon={<IconShield />}>{t('login.submit')}</Button>
                    <small>{t('login.sessionHint')}</small>
                </form><div className="login-origin"><span className="connection-dot" />{location.origin}</div>
            </section>
        </main><footer className="login-bottom">KvmControl <span>{t('login.footerSubtitle')}</span></footer>
    </div>;
}

function Authenticated({ token, onLogout, dark, toggleTheme }: { token: string; onLogout: () => void; dark: boolean; toggleTheme: () => void }) {
    const { t } = useI18n();
    const api = useMemo(() => new ApiClient(token, onLogout), [token, onLogout]);
    const loadIdentity = useCallback((signal: AbortSignal) => api.me(signal), [api]);
    const identity = useResource(loadIdentity, 60_000);
    const logout = async () => {
        try { await api.logout(); }
        catch { Toast.warning(t('common.logoutUnconfirmed')); }
        finally { onLogout(); }
    };
    const actor = identity.data?.actor;
    const identityKey = actor ? JSON.stringify([actor.id, actor.role, actor.roleRevision, actor.permissions, actor.allNodes, actor.nodes, actor.allIpPools, actor.ipPoolIds, actor.allImageVersions, actor.imageVersionIds]) : '';
    if (!actor) return <main className="identity-check"><Brand /><ErrorNotice message={identity.error} />{identity.loading ? <LoadingPanel /> : <div className="table-actions"><Button onClick={identity.refresh}>{t('common.reverifyIdentity')}</Button><Button onClick={onLogout}>{t('common.backToLogin')}</Button></div>}</main>;
    return <Workspace key={identityKey} api={api} actor={actor} identityError={identity.error} expiresAt={identity.data?.expiresAt} logout={() => { void logout(); }} dark={dark} toggleTheme={toggleTheme} refreshIdentity={identity.refresh} />;
}

function Workspace({ api, actor, identityError, expiresAt, logout, dark, toggleTheme, refreshIdentity }: {
    api: ApiClient; actor: AdminActor; identityError: string; expiresAt?: string | null; logout: () => void;
    dark: boolean; toggleTheme: () => void; refreshIdentity: () => void;
}) {
    const { t } = useI18n();
    const [provisioning, setProvisioning] = useState<{ id: string; node: string }>();
    const [collapsed, setCollapsed] = useState(readSidebarCollapsed);
    const { page: route, operationId, vmUuid, nodeId: routeNodeId, node: routeNode, navigate } = useHashRoute();
    const entries = navigation.flatMap(group => group.items);
    const permitted = (id: string) => {
        const alternatives: Record<string, string[]> = { 'virtual-machines': ['vm.read', 'vm.power', 'vm.console', 'vm.create', 'vm.configure', 'vm.resize', 'vm.adopt', 'vm.delete', 'vm.metadata.write'], networks: ['network.read', 'network.bridge.create', 'network.bridge.delete', 'network.nat.create', 'network.nat.delete'], images: ['images.read', 'images.upload', 'images.manage'] };
        return (alternatives[id] || [pagePermissions[id] || '']).some(permission => hasPermission(actor, permission)) && (!['regions', 'node-groups', 'audit'].includes(id) || actor.allNodes);
    };
    const landingPage = workspaceLandingOrder.find(id => permitted(id));
    const selectedPage = entries.find(item => item.id === route) || entries.find(item => item.id === landingPage) || entries[0]!;
    const page = selectedPage.id;
    const selectedLabel = t(`nav.${selectedPage.id}` as MessageKey) || selectedPage.label;
    const administrator = hasPermission(actor, 'resources.write') && actor.allNodes;
    const permittedPage = permitted(page);
    const groups = navigation.map(group => ({ ...group, items: group.items.filter(item => permitted(item.id)) })).filter(group => group.items.length);
    const loadNodes = useCallback((signal: AbortSignal) => api.clusters(signal), [api]);
    const loadDirectory = useCallback((signal: AbortSignal) => getManagedNodes(api, signal), [api]);
    const needsNodes = permittedPage && ['overview', 'virtual-machines', 'networks', 'ha-passthrough', 'storage', 'operations', 'nodes', 'images', 'ipam'].includes(page);
    const canReadNodes = hasPermission(actor, 'nodes.read');
    const clusters = useResource(loadNodes, 15_000, needsNodes && canReadNodes);
    const directory = useResource(loadDirectory, 15_000, needsNodes && canReadNodes);
    const nodes = clusters.data?.filter(item => canAccessNode(actor, item.node));
    const availableNames = nodes?.map(item => item.node) || directory.data?.map(item => item.name) || (actor.allNodes ? routeNode ? [routeNode] : [] : actor.nodes);
    const requestedNode = routeNode || availableNames[0] || '';
    const deniedNode = Boolean(requestedNode) && !canAccessNode(actor, requestedNode) || Boolean(vmUuid && (!routeNode || !routeNodeId));
    const node = deniedNode ? '' : availableNames.find(item => item.toLowerCase() === requestedNode.toLowerCase()) || requestedNode;
    const current = nodes?.find(item => item.node === node);
    const managedNode = directory.data?.find(item => item.name.toLowerCase() === node.toLowerCase());
    // Server independently enforces current maintenance and enabled policy for capability-only actors.
    const canMutate = canAccessNode(actor, node) && (!canReadNodes || Boolean(managedNode?.enabled) && !managedNode?.maintenance && !directory.error);
    const nodePage = ['virtual-machines', 'networks', 'ha-passthrough', 'storage', 'operations'].includes(page);
    useEffect(() => {
        document.title = nodePage && node ? `${selectedLabel} · ${node} · KvmControl` : `${selectedLabel} · KvmControl`;
    }, [selectedLabel, nodePage, node]);
    useEffect(() => {
        window.scrollTo({ top: 0, left: 0, behavior: 'instant' });
    }, [page, operationId, routeNode, routeNodeId]);
    useEffect(() => {
        try { localStorage.setItem(sidebarKey, String(collapsed)); } catch { /* Ignore storage restrictions. */ }
    }, [collapsed]);
    const accepted = (reply: AcceptedOperation) => {
        const canonical = nodes?.find(item => item.node.toLowerCase() === reply.operation.node.toLowerCase())?.node || reply.operation.node;
        if (reply.operation.provisioningIntentId) {
            Toast.info(t('common.provisioningIntentAccepted', { id: reply.operation.provisioningIntentId }));
            if (hasPermission(actor, 'vm.read') && hasPermission(actor, 'images.read')) setProvisioning({ id: reply.operation.provisioningIntentId, node: canonical });
        }
        if (hasPermission(actor, 'operation.read')) navigate('operations', reply.operation.id, canonical);
        else Toast.info(t('common.operationAcceptedNoRead', { id: reply.operation.id }));
        Toast.info(t('common.requestAccepted'));
    };
    const openNode = (name: string) => navigate('virtual-machines', undefined, name);
    const roleLabel = actor.roleDisplayName || (Object.hasOwn(roleKeys, actor.role) ? t(roleKeys[actor.role]!) : t('common.customRole'));
    return <>
        <WorkspaceShell actor={actor} roleLabel={roleLabel}
            groups={groups} selected={selectedPage} detailLabel={vmUuid ? t('common.vmDetails') : operationId ? t('common.operationDetails') : undefined}
            collapsed={collapsed} onCollapse={() => setCollapsed(value => !value)} onNavigate={id => navigate(id, undefined, node)}
            brand={<Brand />} expiresAt={expiresAt} logout={logout} dark={dark} toggleTheme={toggleTheme}
            nodeSelector={needsNodes ? <div className="node-switcher"><label htmlFor="current-node"><IconServerStroked />{t('common.currentNode')}</label><Select id="current-node" aria-label={t('common.currentNode')} value={node || undefined} placeholder={t('common.noAccessibleNodes')} disabled={!availableNames.length} style={{ width: 164 }} optionList={availableNames.map(name => ({ label: name, value: name }))} onSelect={value => navigate(page, undefined, String(value))} /></div> : undefined}>
            <Suspense fallback={<LoadingPanel />}>
                <ErrorNotice message={identityError} />
                {nodePage && <><ErrorNotice message={clusters.error} /><ErrorNotice message={directory.error} />{managedNode && (!managedNode.enabled || managedNode.maintenance) && <Banner type="warning" fullMode={false} closeIcon={null} description={t('common.nodePausedBanner', { node, status: !managedNode.enabled ? t('common.disabled') : t('common.maintenance') })} />}{current && !current.online && <Banner type="warning" fullMode={false} closeIcon={null} className="offline-banner" description={t(current.lastSeen ? 'common.nodeOfflineWithSeen' : 'common.nodeOfflineNoSeen', { node })} />}</>}
                {!permittedPage ? <EmptyPanel title={t('common.noPermissionTitle')} description={t('common.noPermissionDesc')} />
                    : page === 'regions' || page === 'node-groups' || page === 'nodes' ? <ResourcesPage api={api} section={page} onOpenNode={openNode} canManage={administrator} actor={actor} />
                    : page === 'administrators' || page === 'audit' ? <AccessPage api={api} section={page} actor={actor} onIdentityChange={refreshIdentity} />
                    : page === 'ops-security' ? <OpsSecurityPage api={api} actor={actor} />
                    : page === 'images' ? <ImagesPage key={node} api={api} node={node} canManage={hasPermission(actor, 'images.manage') && actor.allNodes && actor.allImageVersions} actor={actor} />
                    : page === 'storage' ? <StoragePage key={node} api={api} node={node} />
                    : page === 'ha-passthrough' ? <AdvancedOpsPage key={node} api={api} node={node} actor={actor} canManage={canMutate} />
                    : page === 'ipam' ? <IpamPage key={node} api={api} actor={actor} node={node} />
                    : deniedNode ? <EmptyPanel title={t('common.noNodeAccessTitle')} description={t('common.noNodeAccessDesc')} />
                    : page === 'overview' ? <OverviewPage api={api} node={node} nodes={nodes} loading={clusters.loading} error={clusters.error} updatedAt={clusters.updatedAt} refresh={clusters.refresh} onOpenNode={openNode} />
                    : !node ? <EmptyPanel title={clusters.loading ? t('common.loadingNodes') : t('common.noNodesTitle')} description={t('common.noNodesDesc')} />
                    : page === 'virtual-machines' ? <VirtualMachinesPage key={node} api={api} node={node} nodeId={routeNodeId || managedNode?.id || ''} vmUuid={vmUuid} onSelect={(uuid, selectedNodeId) => navigate('virtual-machines', uuid, node, uuid ? selectedNodeId || routeNodeId || managedNode?.id : undefined)} onAccepted={accepted} canManage={canMutate} canAdopt={hasPermission(actor, 'vm.adopt') && canMutate} actor={actor} />
                    : page === 'networks' ? <NetworksPage key={node} api={api} node={node} onAccepted={accepted} canManage={canMutate} actor={actor} />
                    : <OperationsPage key={node} api={api} node={node} operationId={operationId} onSelect={id => navigate('operations', id, node)} />}
            </Suspense>
        </WorkspaceShell>
        {provisioning && <SideSheet visible title={t('common.provisioningIntentTitle')} width="min(720px, 100vw)" motion={false} onCancel={() => setProvisioning(undefined)}><Suspense fallback={<LoadingPanel />}><ProvisioningDetails api={api} node={provisioning.node} id={provisioning.id} canTerminate={hasPermission(actor, 'vm.create') && hasPermission(actor, 'images.use') && hasPermission(actor, 'ipam.release')} /></Suspense></SideSheet>}
    </>;
}
function Brand() {
    const { t } = useI18n();
    return <div className="brand"><span className="brand-mark"><IconGridView size="large" /></span><div>KvmControl<small>{t('brand.subtitle')}</small></div></div>;
}
class ErrorBoundary extends Component<{ children: ReactNode }, { error: boolean }> {
    state = { error: false };
    static getDerivedStateFromError() { return { error: true }; }
    componentDidCatch() { /* Never log state that may contain credentials. */ }
    render() {
        if (!this.state.error) return this.props.children;
        const locale = getActiveLocale();
        return <div className="empty-panel"><h1>{translate(locale, 'common.errorBoundaryTitle')}</h1><p>{translate(locale, 'common.errorBoundaryDesc')}</p><Button theme="solid" onClick={() => location.reload()}>{translate(locale, 'common.errorBoundaryReload')}</Button></div>;
    }
}
