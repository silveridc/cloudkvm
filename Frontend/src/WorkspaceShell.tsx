import { useEffect, useRef, type ReactNode } from 'react';
import { IconChevronRight, IconDoubleChevronLeft, IconDoubleChevronRight, IconExit, IconMoon, IconShield, IconSun } from '@douyinfe/semi-icons';
import { useI18n, type MessageKey } from './i18n';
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
    const { locale, toggleLocale, t } = useI18n();
    const navigation = useRef<HTMLElement>(null);
    const group = groups.find(item => item.items.some(entry => entry.id === selected.id));
    const groupLabel = (section: WorkspaceNavigationGroup) => t(`nav.group.${section.id}` as MessageKey) || section.label;
    const itemLabel = (item: WorkspaceNavigationItem) => t(`nav.${item.id}` as MessageKey) || item.label;
    const sessionHint = expiresAt ? `${t('common.sessionExpiry')}：${new Date(expiresAt).toLocaleString(locale)}` : t('common.currentSession');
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
        <a className="skip-link" href="#main-content" onClick={event => { event.preventDefault(); document.getElementById('main-content')?.focus(); }}>{t('common.skipToContent')}</a>
        <header className="topbar">
            <div className="topbar-brand-slot">{brand}</div>
            <div className="topbar-mobile-brand">{brand}</div>
            <nav className="breadcrumb" aria-label={t('common.currentLocation')}><span className="breadcrumb-root">{t('common.console')}</span><IconChevronRight aria-hidden="true" /><span>{group ? groupLabel(group) : t('common.workspace')}</span><IconChevronRight aria-hidden="true" /><strong aria-current={detailLabel ? undefined : 'page'}>{itemLabel(selected)}</strong>{detailLabel && <><IconChevronRight aria-hidden="true" /><strong aria-current="page">{detailLabel}</strong></>}</nav>
            <div className="topbar-right">
                {nodeSelector}
                <span className="topbar-divider" />
                <Tooltip content={t('common.langToggleTitle')}><Button className="lang-button" type="tertiary" theme="borderless" onClick={toggleLocale} aria-label={t('common.switchLanguage')}>{t('common.langToggleLabel')}</Button></Tooltip>
                <Tooltip content={dark ? t('common.toLight') : t('common.toDark')}><Button className="theme-button" type="tertiary" theme="borderless" icon={dark ? <IconSun /> : <IconMoon />} onClick={toggleTheme} aria-label={t('common.switchTheme')} aria-pressed={dark} /></Tooltip>
                <div className="user-menu" title={`${actor.displayName || actor.userName} · ${roleLabel}${expiresAt ? ` · ${sessionHint}` : ''}`}><span className="user-avatar">{(actor.displayName || actor.userName || 'U').slice(0, 1).toUpperCase()}</span><span className="user-name">{actor.displayName || actor.userName}<small>{roleLabel}</small></span></div>
                <Tooltip content={t('common.logoutTooltip')}><Button className="logout-button" type="tertiary" theme="borderless" icon={<IconExit />} onClick={logout} aria-label={t('common.logout')} /></Tooltip>
            </div>
        </header>
        <aside className="sidebar" aria-label={t('nav.ariaConsoleNav')}>
            <nav ref={navigation} aria-label={t('nav.ariaMainNav')}>{groups.map((section, index) => <section className="nav-group" key={section.id} aria-label={groupLabel(section)}>{index > 0 && <div className="nav-group-divider" aria-hidden="true" />}<div className="sidebar-label">{groupLabel(section)}</div><div className="nav-group-items">{section.items.map(item => <button type="button" key={item.id} className={'nav-item ' + (item.id === selected.id ? 'active' : '')} aria-label={itemLabel(item)} title={collapsed ? itemLabel(item) : undefined} aria-current={item.id === selected.id ? 'page' : undefined} onClick={() => onNavigate(item.id)}><span className="nav-item-icon">{item.icon}</span><span>{itemLabel(item)}</span></button>)}</div></section>)}</nav>
            <div className="sidebar-bottom">
                <div className="workspace-identity" title={sessionHint}><span className="workspace-identity-icon"><IconShield /></span><div><strong>{roleLabel}</strong><p>{location.host}</p></div></div>
                <Tooltip content={collapsed ? t('common.expandNav') : t('common.collapseNav')} position="right"><Button className="sidebar-collapse" type="tertiary" theme="outline" size="small" icon={collapsed ? <IconDoubleChevronRight /> : <IconDoubleChevronLeft />} aria-label={collapsed ? t('common.expandNav') : t('common.collapseNav')} aria-expanded={!collapsed} onClick={onCollapse}><span className="sidebar-collapse-label">{collapsed ? '' : t('common.collapseNav')}</span></Button></Tooltip>
            </div>
        </aside>
        <div className="main-area"><main className="main-content" id="main-content" tabIndex={-1}>{children}</main><footer className="workspace-footer"><span>KvmControl <span className="footer-divider">/</span> {t('brand.subtitle')}</span><span>{t('common.footerTagline')}</span></footer></div>
    </div>;
}
