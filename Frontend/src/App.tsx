import { Component, lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { Banner, Button, Checkbox, Input, Select, SideSheet, Toast } from './semi';
import { IconActivity, IconDesktop, IconDoubleChevronLeft, IconDoubleChevronRight, IconExit, IconGlobe, IconGridView, IconKey, IconMoon, IconServer, IconSun, IconShield } from '@douyinfe/semi-icons';
import { ApiClient, canAccessNode, hasPermission, errorMessage } from './api';
import type { AcceptedOperation } from './types';
import type { AdminActor } from './resource-types';
import { getManagedNodes } from './resource-api';
import { useHashRoute, useResource } from './hooks';
import { EmptyPanel, ErrorNotice, LoadingPanel } from './components';
const OverviewPage = lazy(() => import('./pages/OverviewPage'));
const VirtualMachinesPage = lazy(() => import('./pages/VirtualMachinesPage'));
const NetworksPage = lazy(() => import('./pages/NetworksPage'));
const OperationsPage = lazy(() => import('./pages/OperationsPage'));
const ResourcesPage = lazy(() => import('./pages/ResourcesPage'));
const ImagesPage = lazy(() => import('./pages/ImagesPage'));
const AccessPage = lazy(() => import('./pages/AccessPage'));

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
const pagePermissions: Record<string, string> = {
    overview: 'nodes.read', 'virtual-machines': 'vm.read', networks: 'network.read', operations: 'operation.read',
    regions: 'resources.write', 'node-groups': 'resources.write', nodes: 'nodes.read', images: 'images.read', ipam: 'ipam.read', administrators: 'access.manage', audit: 'audit.read',
};
const navigation = [
    { label: '工作空间', items: [
        { id: 'overview', label: '基础设施概览', icon: <IconGridView />, admin: false },
        { id: 'virtual-machines', label: '虚拟机', icon: <IconDesktop />, admin: false },
        { id: 'networks', label: '网络', icon: <IconGlobe />, admin: false },
        { id: 'operations', label: '操作记录', icon: <IconActivity />, admin: false },
    ] },
    { label: '资源目录', items: [
        { id: 'regions', label: '区域', icon: <IconGlobe />, admin: true },
        { id: 'node-groups', label: '节点组', icon: <IconGridView />, admin: true },
        { id: 'nodes', label: '节点', icon: <IconServer />, admin: false },
        { id: 'ipam', label: 'IP 地址台账', icon: <IconGlobe />, admin: false },
        { id: 'images', label: '镜像', icon: <IconDesktop />, admin: false },
    ] },
    { label: '访问管理', items: [
        { id: 'administrators', label: '用户与权限', icon: <IconShield />, admin: true },
        { id: 'audit', label: '审计日志', icon: <IconActivity />, admin: true },
    ] },
];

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
    const [userName, setUserName] = useState('');
    const [password, setPassword] = useState('');
    const [remember, setRemember] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    useEffect(() => { document.title = '登录 · KvmControl'; }, []);
    async function submit(event: React.FormEvent) {
        event.preventDefault();
        if (sending.current) return;
        if (!userName.trim() || !password) { setError('请输入用户名和密码。'); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const sessionToken = (await new ApiClient('').login(userName.trim(), password)).token;
            await new ApiClient(sessionToken).me();
            if (remember) { try { sessionStorage.setItem(tokenKey, sessionToken); } catch { Toast.warning('浏览器不允许会话存储，凭据仅保留在内存。'); } }
            else forgetSessionToken();
            setPassword('');
            onLogin(sessionToken);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <div className="login-page">
        <div className="login-top"><Brand /><Button theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label="切换主题" /></div>
        <main className="login-layout"><section className="login-intro"><div className="eyebrow"><span className="connection-dot" />你的基础设施工作空间</div><h1>管理更从容，<br /><span>一切有迹可循。</span></h1><p>连接每一个节点，照看每一台虚拟机。<br />在一个工作台里，掌握基础设施的日常。</p><div className="login-features"><span><IconServer /> 多节点管理</span><span><IconDesktop /> 虚拟机控制</span><span><IconShield /> 精确访问授权</span></div><div className="login-illustration" aria-hidden="true"><div className="illustration-hub"><IconGridView size="extra-large" /></div><span className="illustration-line line-one" /><span className="illustration-line line-two" /><span className="illustration-line line-three" /><div className="illustration-node node-one"><IconServer size="large" /><span>节点资源<small>统一连接与管理</small></span><i /></div><div className="illustration-node node-two"><IconDesktop size="large" /><span>虚拟机<small>从创建到日常运维</small></span><i /></div><div className="illustration-node node-three"><IconShield size="large" /><span>访问权限<small>各司其职，操作留痕</small></span><i /></div></div></section>
            <section className="login-card"><span className="login-symbol"><IconKey size="extra-large" /></span><h2>登录管理控制台</h2><p>使用分配给你的管理账号登录。</p>
                <form onSubmit={submit}><ErrorNotice message={error} />
                    <label htmlFor="login-user-name">用户名</label><Input id="login-user-name" size="large" value={userName} onChange={setUserName} autoComplete="username" autoFocus maxLength={128} disabled={busy} />
                    <label htmlFor="login-password">密码</label><Input id="login-password" mode="password" size="large" value={password} onChange={setPassword} autoComplete="current-password" maxLength={128} disabled={busy} />
                    <Checkbox checked={remember} onChange={event => setRemember(Boolean(event.target.checked))} disabled={busy}>在当前标签页保留会话</Checkbox>
                    <Button htmlType="submit" aria-label="登录" theme="solid" size="large" block loading={busy} icon={<IconShield />}>登录</Button>
                    <small>默认仅在内存中保存会话凭据。勾选后在当前标签页保留，退出时清除；账号密码不会保存。</small>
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
    return <><ErrorNotice message={identity.error} /><Workspace key={identityKey} api={api} actor={actor} expiresAt={identity.data?.expiresAt} logout={() => { void logout(); }} dark={dark} toggleTheme={toggleTheme} refreshIdentity={identity.refresh} /></>;
}

function Workspace({ api, actor, expiresAt, logout, dark, toggleTheme, refreshIdentity }: {
    api: ApiClient; actor: AdminActor; expiresAt?: string | null; logout: () => void;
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
    const selectedPage = entries.find(item => item.id === route) || entries.find(item => permitted(item.id)) || entries[0]!;
    const page = selectedPage.id;
    const administrator = hasPermission(actor, 'resources.write') && actor.allNodes;
    const permittedPage = permitted(page);
    const groups = navigation.map(group => ({ ...group, items: group.items.filter(item => permitted(item.id)) })).filter(group => group.items.length);
    const loadNodes = useCallback((signal: AbortSignal) => api.clusters(signal), [api]);
    const loadDirectory = useCallback((signal: AbortSignal) => getManagedNodes(api, signal), [api]);
    const needsNodes = permittedPage && ['overview', 'virtual-machines', 'networks', 'operations', 'nodes', 'images', 'ipam'].includes(page);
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
    const nodePage = ['virtual-machines', 'networks', 'operations'].includes(page);
    useEffect(() => {
        document.title = nodePage && node ? `${selectedPage.label} · ${node} · KvmControl` : `${selectedPage.label} · KvmControl`;
    }, [selectedPage.label, nodePage, node]);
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
    return <div className={'workspace' + (collapsed ? ' is-collapsed' : '')}>
        <a className="skip-link" href="#main-content" onClick={event => { event.preventDefault(); document.getElementById('main-content')?.focus(); }}>跳转到主内容</a>
        <header className="topbar">
            <div className="topbar-brand"><Brand /><span className="console-label">控制台</span></div>
            <div className="breadcrumb">工作空间 <span>/</span> <strong>{selectedPage.label}</strong></div>
            <div className="topbar-right"><div className="node-switcher"><label htmlFor="current-node"><IconServer />当前节点</label><Select id="current-node" aria-label="当前节点" value={node || undefined} placeholder="暂无可访问节点" disabled={!availableNames.length} style={{ width: 164 }} optionList={availableNames.map(name => ({ label: name, value: name }))} onSelect={value => navigate(page, undefined, String(value))} /></div><span className="topbar-divider" /><Button className="theme-button" theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label="切换主题" /><div className="user-menu" title={actor.roleDisplayName || roleLabels[actor.role] || '自定义角色'}><span className="user-avatar">{(actor.displayName || actor.userName || 'U').slice(0, 1).toUpperCase()}</span><span className="user-name">{actor.displayName || actor.userName}</span></div><Button theme="borderless" icon={<IconExit />} onClick={logout} aria-label="退出" /></div>
        </header>
        <aside className="sidebar"><div className="sidebar-heading"><span>控制面板</span><span className="sidebar-counter">{groups.reduce((count, group) => count + group.items.length, 0)}</span></div><nav aria-label="主导航">{groups.map(group => <div className="nav-group" key={group.label}><div className="sidebar-label">{group.label}</div><div className="nav-group-items">{group.items.map(item => <button type="button" key={item.id} className={'nav-item ' + (item.id === page ? 'active' : '')} aria-label={item.label} title={collapsed ? item.label : undefined} aria-current={item.id === page ? 'page' : undefined} onClick={() => navigate(item.id, undefined, node)}>{item.icon}<span>{item.label}</span></button>)}</div></div>)}</nav>
            <div className="sidebar-bottom"><div className="workspace-identity" title={expiresAt ? '会话到期：' + new Date(expiresAt).toLocaleString('zh-CN') : '当前会话'}><span className="workspace-identity-icon"><IconShield /></span><div><strong>{actor.roleDisplayName || roleLabels[actor.role] || '自定义角色'}</strong><p>{location.host}</p></div></div><Button className="sidebar-collapse" theme="borderless" block icon={collapsed ? <IconDoubleChevronRight /> : <IconDoubleChevronLeft />} aria-label={collapsed ? '展开导航' : '收起导航'} aria-expanded={!collapsed} onClick={() => setCollapsed(value => !value)}><span>{collapsed ? '' : '收起导航'}</span></Button></div>
        </aside>
        <div className="main-area">
            <main className="main-content" id="main-content" tabIndex={-1}><Suspense fallback={<LoadingPanel />}>
                {nodePage && <><ErrorNotice message={clusters.error} /><ErrorNotice message={directory.error} />{managedNode && (!managedNode.enabled || managedNode.maintenance) && <Banner type="warning" fullMode={false} closeIcon={null} description={`${node} ${!managedNode.enabled ? '已停用' : '处于维护模式'}，暂停宿主变更。`} />}{current && !current.online && <Banner type="warning" fullMode={false} closeIcon={null} className="offline-banner" description={`${node} ${current.lastSeen ? '当前离线，所示指标为最后成功快照；节点操作可能失败。' : '尚未取得指标快照，请确认节点连接和采集服务。'}`} />}</>}
                {!permittedPage ? <EmptyPanel title="无访问权限" description="此页面需要管理员权限。" />
                    : page === 'regions' || page === 'node-groups' || page === 'nodes' ? <ResourcesPage api={api} section={page} onOpenNode={openNode} canManage={administrator} actor={actor} />
                    : page === 'administrators' || page === 'audit' ? <AccessPage api={api} section={page} actor={actor} onIdentityChange={refreshIdentity} />
                    : page === 'images' ? <ImagesPage api={api} node={node} canManage={hasPermission(actor, 'images.manage') && actor.allNodes && actor.allImageVersions} actor={actor} />
                    : page === 'ipam' ? <IpamPage api={api} actor={actor} node={node} />
                    : deniedNode ? <EmptyPanel title="无节点访问权限" description="当前书签的节点不在你的授权范围内，请选择可访问节点。" />
                    : page === 'overview' ? <OverviewPage api={api} node={node} nodes={nodes} loading={clusters.loading} error={clusters.error} updatedAt={clusters.updatedAt} refresh={clusters.refresh} onOpenNode={openNode} />
                    : !node ? <EmptyPanel title={clusters.loading ? '正在获取节点…' : '尚无可访问节点'} description="请联系管理员添加节点或调整你的节点授权范围。" />
                    : page === 'virtual-machines' ? <VirtualMachinesPage key={node} api={api} node={node} nodeId={routeNodeId || managedNode?.id || ''} vmUuid={vmUuid} onSelect={(uuid, selectedNodeId) => navigate('virtual-machines', uuid, node, uuid ? selectedNodeId || routeNodeId || managedNode?.id : undefined)} onAccepted={accepted} canManage={canMutate} canAdopt={hasPermission(actor, 'vm.adopt') && canMutate} actor={actor} />
                    : page === 'networks' ? <NetworksPage key={node} api={api} node={node} onAccepted={accepted} canManage={canMutate} actor={actor} />
                    : <OperationsPage key={node} api={api} node={node} operationId={operationId} onSelect={id => navigate('operations', id, node)} />}
            </Suspense></main><footer className="workspace-footer"><span>KvmControl</span><span>节点指标自动更新 · 未提供的测量值保持未知</span></footer>
        </div>
        {provisioning && <SideSheet visible title="持久创建意图" width="min(720px, 100vw)" motion={false} onCancel={() => setProvisioning(undefined)}><Suspense fallback={<LoadingPanel />}><ProvisioningDetails api={api} node={provisioning.node} id={provisioning.id} canTerminate={hasPermission(actor, 'vm.create') && hasPermission(actor, 'images.use') && hasPermission(actor, 'ipam.release')} /></Suspense></SideSheet>}
    </div>;
}
function Brand() { return <div className="brand"><span className="brand-mark"><IconGridView size="large" /></span><div>KvmControl<small>基础设施管理</small></div></div>; }
class ErrorBoundary extends Component<{ children: ReactNode }, { error: boolean }> {
    state = { error: false };
    static getDerivedStateFromError() { return { error: true }; }
    componentDidCatch() { /* Never log state that may contain credentials. */ }
    render() { return this.state.error ? <div className="empty-panel"><h1>界面遇到了问题</h1><p>请刷新后重新连接管理服务。</p><Button theme="solid" onClick={() => location.reload()}>刷新页面</Button></div> : this.props.children; }
}
