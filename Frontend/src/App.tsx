import { Component, lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, Select, SideSheet, Toast } from './semi';
import { IconDesktop, IconGridView, IconKey, IconMoon, IconSafeStroked, IconServerStroked, IconShield, IconSun } from '@douyinfe/semi-icons';
import { ApiClient, canAccessNode, hasPermission, errorMessage } from './api';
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
const roleLabels: Record<string, string> = { administrator: '管理员', operator: '操作员', reader: '只读用户' };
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
    useEffect(() => { document.title = '登录 · KvmControl'; }, []);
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
        if (!submittedUser || !submittedPassword) { setError('请输入用户名和密码。'); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const sessionToken = (await new ApiClient('').login(submittedUser, submittedPassword)).token;
            await new ApiClient(sessionToken).me();
            if (remember) { try { sessionStorage.setItem(tokenKey, sessionToken); } catch { Toast.warning('浏览器不允许会话存储，凭据仅保留在内存。'); } }
            else forgetSessionToken();
            if (rememberPassword) {
                if (!rememberUser(submittedUser)) Toast.warning('浏览器不允许保存账号偏好，下次请通过浏览器密码管理器填充。');
                // A browser save prompt must not keep a successful login waiting.
                void saveBrowserPassword(submittedUser, submittedPassword).then(result => {
                    if (result === 'unavailable') Toast.info('已登录；请使用浏览器自带的保存密码提示，当前浏览器不支持主动保存。');
                    else if (result === 'refused') Toast.warning('已登录，但浏览器未接受密码保存请求，请检查密码管理器设置。');
                });
            } else forgetRememberedUser();
            setPassword('');
            onLogin(sessionToken);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <div className="login-page">
        <div className="login-top"><Brand /><Button theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label="切换主题" /></div>
        <main className="login-layout"><section className="login-intro"><div className="eyebrow"><span className="connection-dot" />基础设施管理平台</div><h1>管理更从容，<br /><span>一切有迹可循。</span></h1><p>连接每一台宿主机，照看每一台虚拟机。<br />在一个清晰、可信的工作台里，完成日常调度与生命周期治理。</p><div className="login-features"><span><IconServerStroked /> 多节点统一纳管</span><span><IconDesktop /> 虚拟机全周期控制</span><span><IconSafeStroked /> 细粒度权限审计</span></div><div className="login-capability-list" aria-hidden="true"><div className="login-capability-item"><span className="login-capability-icon tone-blue"><IconServerStroked size="large" /></span><div><strong>节点与网络基础设施</strong><small>跨节点实时指标、网桥配置、转发规则与地址台账统一管理</small></div></div><div className="login-capability-item"><span className="login-capability-icon tone-green"><IconDesktop size="large" /></span><div><strong>虚拟机生命周期运维</strong><small>基于受控镜像版本创建、启停调整、在线扩容与独立加密控制台</small></div></div><div className="login-capability-item"><span className="login-capability-icon tone-purple"><IconSafeStroked size="large" /></span><div><strong>细粒度 RBAC 与操作留痕</strong><small>按节点与资源范围最小授权，关键变更幂等可追溯</small></div></div></div></section>
            <section className="login-card"><span className="login-symbol"><IconKey size="extra-large" /></span><h2>登录管理控制台</h2><p>使用分配给你的管理账号登录。</p>
                <form ref={form} method="post" autoComplete="on" onSubmit={submit}><ErrorNotice message={error} />
                    <label htmlFor="login-user-name">用户名</label><Input id="login-user-name" name="username" size="large" value={userName} onChange={value => { edited.current = true; setUserName(value); }} autoComplete="username" autoFocus maxLength={128} disabled={busy} />
                    <label htmlFor="login-password">密码</label><Input id="login-password" name="password" mode="password" size="large" value={password} onChange={value => { edited.current = true; setPassword(value); }} autoComplete="current-password" maxLength={128} disabled={busy} />
                    <div className="login-options">
                        <Checkbox checked={rememberPassword} onChange={event => { edited.current = true; setRememberPassword(Boolean(event.target.checked)); if (!event.target.checked) forgetRememberedUser(); }} disabled={busy} aria-describedby="remember-password-hint">记住密码</Checkbox>
                        <Checkbox checked={remember} onChange={event => setRemember(Boolean(event.target.checked))} disabled={busy}>在当前标签页保留会话</Checkbox>
                    </div>
                    <small id="remember-password-hint">记住密码由浏览器密码管理器保存和填充，请在浏览器提示中确认。公用设备请勿勾选。</small>
                    <Button htmlType="submit" aria-label="登录" theme="solid" size="large" block loading={busy} icon={<IconShield />}>登录</Button>
                    <small>会话默认仅保留在内存，退出时清除。取消勾选不删除浏览器已存密码；删除请到浏览器密码管理器操作。</small>
                </form><div className="login-origin"><span className="connection-dot" />{location.origin}</div>
            </section>
        </main><footer className="login-bottom">KvmControl <span>运维管理工作台</span></footer>
    </div>;
}

function Authenticated({ token, onLogout, dark, toggleTheme }: { token: string; onLogout: () => void; dark: boolean; toggleTheme: () => void }) {
    const api = useMemo(() => new ApiClient(token, onLogout), [token, onLogout]);
    const loadIdentity = useCallback((signal: AbortSignal) => api.me(signal), [api]);
    const identity = useResource(loadIdentity, 60_000);
    const logout = async () => {
        try { await api.logout(); }
        catch { Toast.warning('本地会话已退出；服务未确认撤销，请留意会话有效期。'); }
        finally { onLogout(); }
    };
    const actor = identity.data?.actor;
    const identityKey = actor ? JSON.stringify([actor.id, actor.role, actor.roleRevision, actor.permissions, actor.allNodes, actor.nodes, actor.allIpPools, actor.ipPoolIds, actor.allImageVersions, actor.imageVersionIds]) : '';
    if (!actor) return <main className="identity-check"><Brand /><ErrorNotice message={identity.error} />{identity.loading ? <LoadingPanel /> : <div className="table-actions"><Button onClick={identity.refresh}>重新验证身份</Button><Button onClick={onLogout}>返回登录</Button></div>}</main>;
    return <Workspace key={identityKey} api={api} actor={actor} identityError={identity.error} expiresAt={identity.data?.expiresAt} logout={() => { void logout(); }} dark={dark} toggleTheme={toggleTheme} refreshIdentity={identity.refresh} />;
}

function Workspace({ api, actor, identityError, expiresAt, logout, dark, toggleTheme, refreshIdentity }: {
    api: ApiClient; actor: AdminActor; identityError: string; expiresAt?: string | null; logout: () => void;
    dark: boolean; toggleTheme: () => void; refreshIdentity: () => void;
}) {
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
        document.title = nodePage && node ? `${selectedPage.label} · ${node} · KvmControl` : `${selectedPage.label} · KvmControl`;
    }, [selectedPage.label, nodePage, node]);
    useEffect(() => {
        window.scrollTo({ top: 0, left: 0, behavior: 'instant' });
    }, [page, operationId, routeNode, routeNodeId]);
    useEffect(() => {
        try { localStorage.setItem(sidebarKey, String(collapsed)); } catch { /* Ignore storage restrictions. */ }
    }, [collapsed]);
    const accepted = (reply: AcceptedOperation) => {
        const canonical = nodes?.find(item => item.node.toLowerCase() === reply.operation.node.toLowerCase())?.node || reply.operation.node;
        if (reply.operation.provisioningIntentId) {
            Toast.info(`创建业务意图 ${reply.operation.provisioningIntentId} 已持久受理；任务状态不代表 IP 已分配生效或回收。`);
            if (hasPermission(actor, 'vm.read') && hasPermission(actor, 'images.read')) setProvisioning({ id: reply.operation.provisioningIntentId, node: canonical });
        }
        if (hasPermission(actor, 'operation.read')) navigate('operations', reply.operation.id, canonical);
        else Toast.info(`操作 ${reply.operation.id} 已受理；当前身份无 operation.read，无法读取终态，请由获授权管理员跟进。`);
        Toast.info('请求已受理，请在操作记录中查看执行结果。');
    };
    const openNode = (name: string) => navigate('virtual-machines', undefined, name);
    return <>
        <WorkspaceShell actor={actor} roleLabel={actor.roleDisplayName || roleLabels[actor.role] || '自定义角色'}
            groups={groups} selected={selectedPage} detailLabel={vmUuid ? '虚拟机详情' : operationId ? '操作详情' : undefined}
            collapsed={collapsed} onCollapse={() => setCollapsed(value => !value)} onNavigate={id => navigate(id, undefined, node)}
            brand={<Brand />} expiresAt={expiresAt} logout={logout} dark={dark} toggleTheme={toggleTheme}
            nodeSelector={needsNodes ? <div className="node-switcher"><label htmlFor="current-node"><IconServerStroked />当前节点</label><Select id="current-node" aria-label="当前节点" value={node || undefined} placeholder="暂无可访问节点" disabled={!availableNames.length} style={{ width: 164 }} optionList={availableNames.map(name => ({ label: name, value: name }))} onSelect={value => navigate(page, undefined, String(value))} /></div> : undefined}>
            <Suspense fallback={<LoadingPanel />}>
                <ErrorNotice message={identityError} />
                {nodePage && <><ErrorNotice message={clusters.error} /><ErrorNotice message={directory.error} />{managedNode && (!managedNode.enabled || managedNode.maintenance) && <Banner type="warning" fullMode={false} closeIcon={null} description={`${node} ${!managedNode.enabled ? '已停用' : '处于维护模式'}，暂停宿主变更。`} />}{current && !current.online && <Banner type="warning" fullMode={false} closeIcon={null} className="offline-banner" description={`${node} ${current.lastSeen ? '当前离线，所示指标为最后成功快照；节点操作可能失败。' : '尚未取得指标快照，请确认节点连接和采集服务。'}`} />}</>}
                {!permittedPage ? <EmptyPanel title="无访问权限" description="此页面需要管理员权限。" />
                    : page === 'regions' || page === 'node-groups' || page === 'nodes' ? <ResourcesPage api={api} section={page} onOpenNode={openNode} canManage={administrator} actor={actor} />
                    : page === 'administrators' || page === 'audit' ? <AccessPage api={api} section={page} actor={actor} onIdentityChange={refreshIdentity} />
                    : page === 'ops-security' ? <OpsSecurityPage api={api} actor={actor} />
                    : page === 'images' ? <ImagesPage key={node} api={api} node={node} canManage={hasPermission(actor, 'images.manage') && actor.allNodes && actor.allImageVersions} actor={actor} />
                    : page === 'storage' ? <StoragePage key={node} api={api} node={node} />
                    : page === 'ha-passthrough' ? <AdvancedOpsPage key={node} api={api} node={node} actor={actor} canManage={canMutate} />
                    : page === 'ipam' ? <IpamPage key={node} api={api} actor={actor} node={node} />
                    : deniedNode ? <EmptyPanel title="无节点访问权限" description="当前书签的节点不在你的授权范围内，请选择可访问节点。" />
                    : page === 'overview' ? <OverviewPage api={api} node={node} nodes={nodes} loading={clusters.loading} error={clusters.error} updatedAt={clusters.updatedAt} refresh={clusters.refresh} onOpenNode={openNode} />
                    : !node ? <EmptyPanel title={clusters.loading ? '正在获取节点…' : '尚无可访问节点'} description="请联系管理员添加节点或调整你的节点授权范围。" />
                    : page === 'virtual-machines' ? <VirtualMachinesPage key={node} api={api} node={node} nodeId={routeNodeId || managedNode?.id || ''} vmUuid={vmUuid} onSelect={(uuid, selectedNodeId) => navigate('virtual-machines', uuid, node, uuid ? selectedNodeId || routeNodeId || managedNode?.id : undefined)} onAccepted={accepted} canManage={canMutate} canAdopt={hasPermission(actor, 'vm.adopt') && canMutate} actor={actor} />
                    : page === 'networks' ? <NetworksPage key={node} api={api} node={node} onAccepted={accepted} canManage={canMutate} actor={actor} />
                    : <OperationsPage key={node} api={api} node={node} operationId={operationId} onSelect={id => navigate('operations', id, node)} />}
            </Suspense>
        </WorkspaceShell>
        {provisioning && <SideSheet visible title="持久创建意图" width="min(720px, 100vw)" motion={false} onCancel={() => setProvisioning(undefined)}><Suspense fallback={<LoadingPanel />}><ProvisioningDetails api={api} node={provisioning.node} id={provisioning.id} canTerminate={hasPermission(actor, 'vm.create') && hasPermission(actor, 'images.use') && hasPermission(actor, 'ipam.release')} /></Suspense></SideSheet>}
    </>;
}
function Brand() { return <div className="brand"><span className="brand-mark"><IconGridView size="large" /></span><div>KvmControl<small>基础设施管理</small></div></div>; }
class ErrorBoundary extends Component<{ children: ReactNode }, { error: boolean }> {
    state = { error: false };
    static getDerivedStateFromError() { return { error: true }; }
    componentDidCatch() { /* Never log state that may contain credentials. */ }
    render() { return this.state.error ? <div className="empty-panel"><h1>界面遇到了问题</h1><p>请刷新后重新连接管理服务。</p><Button theme="solid" onClick={() => location.reload()}>刷新页面</Button></div> : this.props.children; }
}
