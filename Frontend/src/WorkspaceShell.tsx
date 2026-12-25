import { useEffect, useRef, type ReactNode } from 'react';
import { IconChevronRight, IconDoubleChevronLeft, IconDoubleChevronRight, IconExit, IconMoon, IconShield, IconSun } from '@douyinfe/semi-icons';
import type { AdminActor } from './resource-types';
import type { WorkspaceNavigationGroup, WorkspaceNavigationItem } from './workspace-navigation';
import { Button, Tooltip } from './semi';
import './workspace-shell.css';

interface WorkspaceShellProps {
    actor: AdminActor;
    roleLabel: string;
    groups: WorkspaceNavigationGroup[];
    selected: WorkspaceNavigationItem;
    detailLabel?: string;
    collapsed: boolean;
    onCollapse: () => void;
    onNavigate: (id: string) => void;
    brand: ReactNode;
    nodeSelector?: ReactNode;
    expiresAt?: string | null;
    logout: () => void;
    dark: boolean;
    toggleTheme: () => void;
    children: ReactNode;
}

export default function WorkspaceShell({ actor, roleLabel, groups, selected, detailLabel, collapsed, onCollapse, onNavigate, brand, nodeSelector, expiresAt, logout, dark, toggleTheme, children }: WorkspaceShellProps) {
    const navigation = useRef<HTMLElement>(null);
    const group = groups.find(item => item.items.some(entry => entry.id === selected.id));
    useEffect(() => {
        const nav = navigation.current;
        const active = nav?.querySelector<HTMLElement>('[aria-current="page"]');
        if (!nav || !active) return;
        const reveal = () => {
            if (!window.matchMedia('(max-width: 760px)').matches) return;
            // Scroll only the navigation strip, including after a desktop-to-mobile resize.
            const bounds = nav.getBoundingClientRect();
            const item = active.getBoundingClientRect();
            if (item.left < bounds.left || item.right > bounds.right) {
                nav.scrollTo({ left: nav.scrollLeft + item.left - bounds.left - (bounds.width - item.width) / 2, behavior: 'instant' });
            }
        };
        reveal();
        const observer = new ResizeObserver(reveal);
        observer.observe(nav);
        window.addEventListener('resize', reveal);
        return () => { observer.disconnect(); window.removeEventListener('resize', reveal); };
    }, [selected.id]);
    return <div className={'workspace console-workspace' + (collapsed ? ' is-collapsed' : '') + (nodeSelector ? ' has-node-context' : '')}>
        <a className="skip-link" href="#main-content" onClick={event => { event.preventDefault(); document.getElementById('main-content')?.focus(); }}>跳转到主内容</a>
        <header className="topbar">
            <div className="topbar-brand-slot">{brand}</div>
            <div className="topbar-mobile-brand">{brand}</div>
            <nav className="breadcrumb" aria-label="当前位置"><span className="breadcrumb-root">控制台</span><IconChevronRight aria-hidden="true" /><span>{group?.label || '工作台'}</span><IconChevronRight aria-hidden="true" /><strong aria-current={detailLabel ? undefined : 'page'}>{selected.label}</strong>{detailLabel && <><IconChevronRight aria-hidden="true" /><strong aria-current="page">{detailLabel}</strong></>}</nav>
            <div className="topbar-right">
                {nodeSelector}
                <span className="topbar-divider" />
                <Tooltip content={dark ? '切换到浅色模式' : '切换到深色模式'}><Button className="theme-button" type="tertiary" theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label="切换主题" aria-pressed={dark} /></Tooltip>
                <div className="user-menu" title={(actor.displayName || actor.userName) + ' · ' + roleLabel + (expiresAt ? ' · 会话到期：' + new Date(expiresAt).toLocaleString('zh-CN') : '')}><span className="user-avatar">{(actor.displayName || actor.userName || 'U').slice(0, 1).toUpperCase()}</span><span className="user-name">{actor.displayName || actor.userName}<small>{roleLabel}</small></span></div>
                <Tooltip content="退出登录"><Button className="logout-button" type="tertiary" theme="borderless" icon={<IconExit />} onClick={logout} aria-label="退出" /></Tooltip>
            </div>
        </header>
        <aside className="sidebar" aria-label="控制台导航">
            <nav ref={navigation} aria-label="主导航">{groups.map((section, index) => <section className="nav-group" key={section.label} aria-label={section.label}>{index > 0 && <div className="nav-group-divider" aria-hidden="true" />}<div className="sidebar-label">{section.label}</div><div className="nav-group-items">{section.items.map(item => <button type="button" key={item.id} className={'nav-item ' + (item.id === selected.id ? 'active' : '')} aria-label={item.label} title={collapsed ? item.label : undefined} aria-current={item.id === selected.id ? 'page' : undefined} onClick={() => onNavigate(item.id)}><span className="nav-item-icon">{item.icon}</span><span>{item.label}</span></button>)}</div></section>)}</nav>
            <div className="sidebar-bottom">
                <div className="workspace-identity" title={expiresAt ? '会话到期：' + new Date(expiresAt).toLocaleString('zh-CN') : '当前会话'}><span className="workspace-identity-icon"><IconShield /></span><div><strong>{roleLabel}</strong><p>{location.host}</p></div></div>
                <Tooltip content={collapsed ? '展开导航' : '收起导航'} position="right"><Button className="sidebar-collapse" theme="borderless" icon={collapsed ? <IconDoubleChevronRight /> : <IconDoubleChevronLeft />} aria-label={collapsed ? '展开导航' : '收起导航'} aria-expanded={!collapsed} onClick={onCollapse} /></Tooltip>
            </div>
        </aside>
        <div className="main-area"><main className="main-content" id="main-content" tabIndex={-1}>{children}</main><footer className="workspace-footer"><span>KvmControl <span className="footer-divider">/</span> 基础设施管理</span><span>统一管理 · 操作可追溯</span></footer></div>
    </div>;
}
