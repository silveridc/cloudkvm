import { useCallback, useEffect, useRef, useState } from 'react';
import { IconDelete, IconPlus, IconSetting } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, errorMessage, hasPermission } from '../api';
import { summarizeAudit } from '../audit-summary';
import type { ApiClient } from '../api';
import { useI18n, type Locale } from '../i18n';
import { EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { formatDate, lines } from '../format';
import { useResource } from '../hooks';
import { createAdminUser, deleteAdminUser, getAdminUsers, getAuditEvents, updateAdminUser, getRoles } from '../resource-api';
import type { AdminActor, AdminRole, AdminRoleDescriptor, AdminUser, AdminUserWrite, AuditEvent } from '../resource-types';
import RoleEditor from './RoleEditor';
import { Button, Checkbox, Input, Modal, Select, SideSheet, Table, Tag, TextArea } from '../semi';
import './management-layout.css';

type UserDialog = { action: 'create' } | { action: 'edit' | 'delete'; record: AdminUser };

function useLifetime() {
    const active = useRef(false);
    useEffect(() => { active.current = true; return () => { active.current = false; }; }, []);
    return active;
}

const auditActionsZh: Record<string, string> = {
    'auth.login': '用户登录', 'auth.logout': '用户退出', 'auth.password.change': '修改密码',
    'region.create': '添加区域', 'region.update': '编辑区域', 'region.delete': '删除区域',
    'node-group.create': '添加节点组', 'node-group.update': '编辑节点组', 'node-group.delete': '删除节点组',
    'node.create': '添加节点', 'node.update': '编辑节点', 'node.delete': '删除节点', 'node.check': '检查节点连接',
    'image.create': '登记镜像', 'image.update': '编辑镜像记录', 'image.delete': '移除镜像记录',
    'access.user.create': '添加用户', 'access.user.update': '编辑用户', 'access.user.delete': '删除用户', 'access.user.bootstrap': '初始化管理员',
    'vm.create': '创建虚拟机', 'vm.delete': '删除虚拟机', 'vm.power': '虚拟机电源操作',
    'vm.config.update': '修改虚拟机配置', 'vm.disk.resize': '扩容虚拟机磁盘', 'vm.console': '创建控制台',
    'network.bridge.create': '创建网桥', 'network.bridge.delete': '删除网桥',
    'network.nat.create': '创建转发规则', 'network.nat.delete': '删除转发规则',
};
const auditActionsEn: Record<string, string> = {
    'auth.login': 'Sign in', 'auth.logout': 'Sign out', 'auth.password.change': 'Change password',
    'region.create': 'Create region', 'region.update': 'Update region', 'region.delete': 'Delete region',
    'node-group.create': 'Create node group', 'node-group.update': 'Update node group', 'node-group.delete': 'Delete node group',
    'node.create': 'Create node', 'node.update': 'Update node', 'node.delete': 'Delete node', 'node.check': 'Check node',
    'image.create': 'Register image', 'image.update': 'Update image', 'image.delete': 'Delete image',
    'access.user.create': 'Create user', 'access.user.update': 'Update user', 'access.user.delete': 'Delete user', 'access.user.bootstrap': 'Bootstrap admin',
    'vm.create': 'Create VM', 'vm.delete': 'Delete VM', 'vm.power': 'VM power action',
    'vm.config.update': 'Update VM config', 'vm.disk.resize': 'Resize VM disk', 'vm.console': 'Open console',
    'network.bridge.create': 'Create bridge', 'network.bridge.delete': 'Delete bridge',
    'network.nat.create': 'Create NAT rule', 'network.nat.delete': 'Delete NAT rule',
};
function auditActionLabel(action: string, locale: Locale) {
    const map = locale === 'en-US' ? auditActionsEn : auditActionsZh;
    return map[action] || action;
}

function isRole(value: unknown): value is AdminRole {
    return typeof value === 'string' && (['administrator', 'operator', 'reader'].includes(value) || /^custom:[a-f0-9]{32}$/.test(value));
}

export default function AccessPage({ api, section, actor, onIdentityChange }: {
    api: ApiClient; section: 'administrators' | 'audit'; actor: AdminActor; onIdentityChange?: () => void;
}) {
    const { t } = useI18n();
    const [session, setSession] = useState({ api, version: 0 });
    if (session.api !== api) setSession({ api, version: session.version + 1 });
    const identity = JSON.stringify([session.version, actor, section]);
    if (!hasPermission(actor, section === 'administrators' ? 'access.manage' : 'audit.read')) return <EmptyPanel title={t('access.noPermissionTitle')} description={t('access.noPermissionDesc')} />;
    return section === 'administrators' ? <div key={identity} className="page-stack management-page"><UsersDirectory api={api} actor={actor} onIdentityChange={onIdentityChange} /><RolesDirectory api={api} onIdentityChange={onIdentityChange} /></div> : <AuditDirectory key={identity} api={api} />;
}

function UsersDirectory({ api, actor, onIdentityChange }: { api: ApiClient; actor: AdminActor; onIdentityChange?: () => void }) {
    const { locale, t } = useI18n();
    const load = useCallback((signal: AbortSignal) => getAdminUsers(api, signal), [api]);
    const users = useResource(load);
    const [search, setSearch] = useState('');
    const [page, setPage] = useState(1);
    const [dialog, setDialog] = useState<UserDialog | null>(null);
    const filtered = (users.data || []).filter(user => `${user.userName} ${user.displayName}`.toLowerCase().includes(search.trim().toLowerCase()));
    const done = () => { setDialog(null); users.refresh(); onIdentityChange?.(); };
    const roleLabel = (role: string) => role === 'administrator' ? t('common.role.administrator') : role === 'operator' ? t('common.role.operator') : role === 'reader' ? t('common.role.reader') : role;
    const columns: ColumnProps<AdminUser>[] = [
        { title: t('access.colUser'), dataIndex: 'userName', width: 210, render: (_value, user) => <div>{user.displayName || user.userName}{user.id === actor.id && <Tag size="small">{t('access.currentUser')}</Tag>}<small className="muted mono"> · {user.userName}</small></div> },
        { title: t('access.colRole'), dataIndex: 'role', width: 130, render: (_value, user) => roleLabel(user.role) },
        { title: t('access.colNodeScope'), key: 'scope', width: 270, render: (_value, user) => user.allNodes ? <Tag color="blue">{t('common.allNodes')}</Tag> : user.nodes.length ? <span className="mono">{user.nodes.join(t('audit.listSep'))}</span> : <span className="muted">{t('access.noNodeAccess')}</span> },
        { title: t('access.colStatus'), dataIndex: 'enabled', width: 100, render: (_value, user) => <Tag color={user.enabled ? 'green' : 'grey'}>{t(user.enabled ? 'access.enabled' : 'access.disabled')}</Tag> },
        { title: t('access.colUpdated'), dataIndex: 'updatedAt', width: 190, render: (_value, user) => formatDate(user.updatedAt, locale) },
        { title: t('access.colActions'), key: 'actions', width: 160, render: (_value, user) => <div className="table-actions"><Button theme="borderless" icon={<IconSetting />} onClick={() => setDialog({ action: 'edit', record: user })}>{t('access.edit')}</Button>{user.id !== actor.id && <Button theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record: user })} aria-label={t('access.deleteUserAria', { name: user.userName })} />}</div> },
    ];
    const searching = Boolean(search.trim());
    return <div className="page-stack">
        <SectionHeading title={t('access.usersTitle')} description={t('access.usersDesc')}>
            <RefreshButton loading={users.loading} onClick={users.refresh} /><Button theme="solid" icon={<IconPlus />} onClick={() => setDialog({ action: 'create' })}>{t('access.addUser')}</Button>
        </SectionHeading>
        <ErrorNotice message={users.error} />
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label={t('access.searchUsersAria')} placeholder={t('access.searchUsersPlaceholder')} value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{searching && <Button theme="borderless" onClick={() => { setSearch(''); setPage(1); }}>{t('access.clearFilter')}</Button>}<span className="management-count muted" role="status">{users.loading && users.data ? t('access.refreshingPrefix') : users.error && users.data ? t('access.stalePrefix') : ''}{searching ? t('access.matchedPrefix', { count: filtered.length }) : t('access.totalPrefix')}{t('access.usersUnit', { total: users.data?.length ?? '—' })}</span></div>
            {users.loading && !users.data ? <LoadingPanel /> : users.data ? <Table<AdminUser> rowKey="id" columns={columns} dataSource={filtered} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(filtered.length / 10))), onPageChange: setPage }} scroll={{ x: 1060 }} empty={<EmptyPanel title={t(searching ? 'access.emptyUsersMatch' : 'access.emptyUsers')} description={t(searching ? 'access.emptyUsersMatchDesc' : 'access.emptyUsersDesc')} />} /> : <EmptyPanel title={t('access.usersLoadFailed')} description={t('access.retryTop')} />}
        </section>
        {dialog && <UserEditor api={api} actor={actor} dialog={dialog} onCancel={() => setDialog(null)} onSaved={done} onConflict={users.refresh} />}
    </div>;
}

function UserEditor({ api, actor, dialog, onCancel, onSaved, onConflict }: {
    api: ApiClient; actor: AdminActor; dialog: UserDialog; onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
    const { t } = useI18n();
    const record = dialog.action === 'create' ? undefined : dialog.record;
    const loadRoles = useCallback((signal: AbortSignal) => getRoles(api, signal), [api]);
    const roles = useResource(loadRoles);
    const [form, setForm] = useState({ userName: record?.userName || '', displayName: record?.displayName || '', password: '', role: record?.role || 'reader' as AdminRole, allNodes: record?.allNodes ?? false, nodes: record?.nodes.join('\n') || '', allIpPools: record?.allIpPools ?? false, ipPoolIds: record?.ipPoolIds?.join('\n') || '', allImageVersions: record?.allImageVersions ?? false, imageVersionIds: record?.imageVersionIds?.join('\n') || '', enabled: record?.enabled ?? true });
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const [conflicted, setConflicted] = useState(false);
    const errorRef = useRef<HTMLDivElement>(null);
    useEffect(() => {
        if (error) errorRef.current?.closest('.semi-modal-body')?.scrollTo({ top: 0 });
    }, [error]);
    const sending = useRef(false);
    const active = useLifetime();
    const deleting = dialog.action === 'delete';
    const self = record?.id === actor.id;
    const disabled = busy || conflicted;
    const field = (key: keyof typeof form, value: string | boolean) => setForm(current => ({ ...current, [key]: value }));
    const roleDesc = form.role === 'administrator' ? t('access.descAdmin') : form.role === 'operator' ? t('access.descOperator') : form.role === 'reader' ? t('access.descReader') : undefined;
    async function submit() {
        if (sending.current || conflicted) return;
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            if (deleting && record) {
                if (self) throw new Error(t('access.selfDeleteError'));
                await deleteAdminUser(api, record);
            } else {
                const userName = form.userName.trim();
                const displayName = form.displayName.trim();
                if (!userName || userName.length > 128 || /\p{Cc}/u.test(userName)) throw new Error(t('access.userNameInvalid'));
                if (!displayName || displayName.length > 256 || /\p{Cc}/u.test(displayName)) throw new Error(t('access.displayNameInvalid'));
                if ((!record || form.password.length > 0) && (form.password.length < 8 || form.password.length > 128 || /\p{Cc}/u.test(form.password))) throw new Error(t('access.passwordInvalid'));
                if (!isRole(form.role)) throw new Error(t('access.roleInvalid'));
                if (self && (!form.enabled || form.role !== 'administrator')) throw new Error(t('access.selfModifyError'));
                const allNodes = form.role === 'administrator' || form.allNodes;
                const nodes = allNodes ? [] : [...new Set(lines(form.nodes.replace(/，/g, ',')).map(node => node.toLowerCase()))];
                if (nodes.some(node => !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(node))) throw new Error(t('access.nodeScopeInvalid'));
                const request: AdminUserWrite = { displayName, role: form.role, allNodes, nodes, allIpPools: form.role === 'administrator' || form.allIpPools, ipPoolIds: form.allIpPools || form.role === 'administrator' ? [] : lines(form.ipPoolIds), allImageVersions: form.role === 'administrator' || form.allImageVersions, imageVersionIds: form.allImageVersions || form.role === 'administrator' ? [] : lines(form.imageVersionIds), enabled: form.enabled, ...(form.password.length ? { password: form.password } : {}) };
                if (record) await updateAdminUser(api, record.id, { ...request, userName, revision: record.revision });
                else await createAdminUser(api, { ...request, userName, password: form.password });
            }
            if (active.current) {
                setForm(current => ({ ...current, password: '' }));
                onSaved();
            }
        } catch (reason) {
            if (!active.current) return;
            const conflict = reason instanceof ApiError && reason.httpStatus === 409;
            setError(`${errorMessage(reason)}${conflict ? t('access.conflictSuffix') : ''}`);
            if (conflict) { setConflicted(true); onConflict(); }
        } finally { sending.current = false; if (active.current) setBusy(false); }
    }
    return <Modal visible centered className="action-dialog management-dialog management-account-dialog" width={880} style={{ maxWidth: 'calc(100vw - 32px)' }} title={t(deleting ? 'access.dialogDeleteUser' : record ? 'access.dialogEditUser' : 'access.dialogAddUser')}
        maskClosable={false} closeOnEsc={!busy} closable={!busy} onCancel={() => { if (!sending.current) onCancel(); }}
        footer={<div className="dialog-footer"><Button disabled={busy} onClick={onCancel}>{t('common.cancel')}</Button><Button theme="solid" type={deleting ? 'danger' : 'primary'} loading={busy} disabled={conflicted || (!deleting && !roles.data)} onClick={() => { void submit(); }}>{t(deleting ? 'ipam.submitDelete' : 'access.saveUser')}</Button></div>}>
        <div ref={errorRef}><ErrorNotice message={error} /></div>
        {deleting ? <div className="page-stack"><p>{t('access.deleteUserConfirm', { display: record?.displayName || record?.userName || '', user: record?.userName || '' })}</p><p className="muted">{t('access.deleteUserHint')}</p></div> : <div className="management-user-form">
            <div className="management-form"><section className="management-form-section"><h3>{t('access.secAccount')}</h3>
            <div className="form-grid">
                <Field label={t('access.fieldUserName')} htmlFor="admin-user-name" hint={t(record ? 'access.hintUserNameEdit' : 'access.hintUserNameNew')}><Input id="admin-user-name" value={form.userName} onChange={value => field('userName', value)} disabled={disabled} autoComplete="off" maxLength={128} /></Field>
                <Field label={t('access.fieldDisplayName')} htmlFor="admin-display-name"><Input id="admin-display-name" value={form.displayName} onChange={value => field('displayName', value)} disabled={disabled} maxLength={256} /></Field>
            </div>
            <Field label={t(record ? 'access.fieldNewPassword' : 'access.fieldPassword')} htmlFor="admin-password" hint={t(record ? 'access.hintPasswordEdit' : 'access.hintPasswordNew')}><Input id="admin-password" type="password" value={form.password} onChange={value => field('password', value)} disabled={disabled} maxLength={128} autoComplete="new-password" /></Field>
            </section><section className="management-form-section"><h3>{t('access.secRole')}</h3>
            <Field label={t('access.colRole')} htmlFor="admin-role" hint={roleDesc}><Select id="admin-role" style={{ width: '100%' }} value={form.role} disabled={disabled || self || roles.loading || !roles.data} optionList={(roles.data || []).map(role => ({ value: role.builtIn ? role.name : `custom:${role.id}`, label: role.displayName || role.name }))} onSelect={value => { if (isRole(value)) field('role', value); }} /></Field>
            {roles.loading && <p className="muted" role="status">{t('access.loadingRoles')}</p>}
            <ErrorNotice message={roles.error} />{roles.error && <RefreshButton loading={roles.loading} onClick={roles.refresh} />}
            <Checkbox checked={form.enabled} disabled={disabled || self} onChange={event => field('enabled', Boolean(event.target.checked))}>{t('access.enableUser')}</Checkbox>
            {self && <p className="muted">{t('access.selfHint')}</p>}
            </section></div><section className="management-form-section management-scopes"><h3>{t('access.secScopes')}</h3><p className="muted">{t('access.secScopesDesc')}</p>
            <div className="management-scope-card">
            <Checkbox checked={form.role === 'administrator' || form.allNodes} disabled={disabled || form.role === 'administrator'} onChange={event => field('allNodes', Boolean(event.target.checked))}>{t('access.allNodesCheck')}</Checkbox>
            {form.role !== 'administrator' && !form.allNodes && <Field label={t('access.allowedNodesLabel')} htmlFor="admin-node-scope" hint={t('access.allowedNodesHint')}><TextArea id="admin-node-scope" rows={3} value={form.nodes} onChange={value => field('nodes', value)} disabled={disabled} placeholder={'node-01\nnode-02'} /></Field>}
            </div>
            {(['IpPools', 'ImageVersions'] as const).map(kind => {
                const allKey = kind === 'IpPools' ? 'allIpPools' : 'allImageVersions';
                const idsKey = kind === 'IpPools' ? 'ipPoolIds' : 'imageVersionIds';
                const label = t(kind === 'IpPools' ? 'access.scopeIpPools' : 'access.scopeImageVersions');
                return <div className="management-scope-card" key={kind}><Checkbox checked={form.role === 'administrator' || form[allKey]} disabled={disabled || form.role === 'administrator'} onChange={event => field(allKey, Boolean(event.target.checked))}>{t('access.allowAllScope', { label })}</Checkbox>{form.role !== 'administrator' && !form[allKey] && <Field label={t('access.authorizedScopeIds', { label })} htmlFor={idsKey} hint={t('access.authorizedScopeHint')}><TextArea id={idsKey} rows={2} value={form[idsKey]} onChange={value => field(idsKey, value)} disabled={disabled} /></Field>}</div>;
            })}
            </section>
        </div>}
        {conflicted && <Button onClick={onSaved}>{t('access.refreshAndClose')}</Button>}
    </Modal>;
}

function RolesDirectory({ api, onIdentityChange }: { api: ApiClient; onIdentityChange?: () => void }) {
    const { t } = useI18n();
    const load = useCallback((signal: AbortSignal) => getRoles(api, signal), [api]);
    const roles = useResource(load);
    const [editor, setEditor] = useState<{ role?: AdminRoleDescriptor; deleting?: boolean }>();
    const active = useLifetime();
    return <section className="panel"><div className="toolbar management-toolbar"><div><h2>{t('access.rolesTitle')}</h2><p className="muted">{t('access.rolesDesc')}</p></div><div className="table-actions"><RefreshButton loading={roles.loading} onClick={roles.refresh} /><Button onClick={() => setEditor({})}>{t('access.createRole')}</Button></div></div><ErrorNotice message={roles.error} />{roles.loading && !roles.data ? <LoadingPanel /> : !roles.data ? <EmptyPanel title={t('access.rolesLoadFailed')} description={t('access.rolesLoadFailedDesc')} /> : <Table<AdminRoleDescriptor> rowKey="id" dataSource={roles.data} pagination={false} scroll={{ x: 720 }} empty={<EmptyPanel title={t('access.rolesEmpty')} description={t('access.rolesEmptyDesc')} />} columns={[
        { title: t('access.colRole'), dataIndex: 'displayName', render: (_, role) => <span>{role.displayName} <small className="mono muted">{role.name}</small></span> },
        { title: t('access.colType'), render: (_, role) => t(role.builtIn ? 'access.builtIn' : 'access.custom') },
        { title: t('access.colPerms'), render: (_, role) => t('access.permCount', { count: role.permissions.length, revision: role.revision }) },
        { title: t('access.colActions'), render: (_, role) => <div className="table-actions"><Button theme="borderless" onClick={() => setEditor({ role })}>{t(role.builtIn ? 'access.viewPerms' : 'access.edit')}</Button>{!role.builtIn && <Button theme="borderless" type="danger" onClick={() => setEditor({ role, deleting: true })}>{t('common.delete')}</Button>}</div> },
    ]} />}{editor && <RoleEditor api={api} {...editor} onCancel={() => setEditor(undefined)} onSaved={() => { if (!active.current) return; setEditor(undefined); roles.refresh(); onIdentityChange?.(); }} />}</section>;
}

function AuditDirectory({ api }: { api: ApiClient }) {
    const { t } = useI18n();
    const [cursors, setCursors] = useState<number[]>([]);
    const [selected, setSelected] = useState<AuditEvent>();
    const cursor = cursors[cursors.length - 1];
    return <div className="page-stack management-page">
        <AuditList key={cursor === undefined ? 'latest' : String(cursor)} api={api} cursor={cursor} hasPrevious={cursors.length > 0} onNext={before => setCursors(current => [...current, before])} onPrevious={() => setCursors(current => current.slice(0, -1))} onLatest={() => setCursors([])} onSelect={setSelected} />
        <SideSheet title={t('access.auditDetailsTitle')} placement="right" visible={Boolean(selected)} onCancel={() => setSelected(undefined)} width="min(640px, 100%)" motion={false}>
            {selected && <AuditDetails event={selected} />}
        </SideSheet>
    </div>;
}

function AuditList({ api, cursor, hasPrevious, onNext, onPrevious, onLatest, onSelect }: {
    api: ApiClient; cursor?: number; hasPrevious: boolean; onNext: (before: number) => void;
    onPrevious: () => void; onLatest: () => void; onSelect: (event: AuditEvent) => void;
}) {
    const { locale, t } = useI18n();
    const auditOutcome = (value: string): { label: string; color: 'green' | 'red' | 'orange' | 'grey' } => {
        switch (value.toLowerCase()) {
            case 'success': case 'succeeded': return { label: t('access.outcomeSuccess'), color: 'green' };
            case 'failure': case 'failed': return { label: t('access.outcomeFailed'), color: 'red' };
            case 'denied': case 'forbidden': return { label: t('access.outcomeDenied'), color: 'red' };
            case 'accepted': case 'queued': return { label: t('access.outcomeAccepted'), color: 'orange' };
            default: return { label: value || t('access.notProvided'), color: 'grey' };
        }
    };
    const load = useCallback((signal: AbortSignal) => getAuditEvents(api, cursor, signal), [api, cursor]);
    const events = useResource(load);
    const records = events.data || [];
    const oldest = records[records.length - 1];
    const canNext = records.length === 50 && oldest !== undefined && (cursor === undefined || oldest.id < cursor);
    const columns: ColumnProps<AuditEvent>[] = [
        { title: t('access.colTime'), dataIndex: 'time', width: 190, render: (_value, event) => formatDate(event.time, locale) },
        { title: t('access.colActor'), dataIndex: 'actorName', width: 150 },
        { title: t('access.colAction'), dataIndex: 'action', width: 180, render: (_value, event) => auditActionLabel(event.action, locale) },
        { title: t('access.colTarget'), dataIndex: 'target', width: 220, render: (_value, event) => <span className="mono">{event.target || '—'}</span> },
        { title: t('access.colNode'), dataIndex: 'node', width: 130, render: (_value, event) => <span className="mono">{event.node || '—'}</span> },
        { title: t('access.colOutcome'), key: 'outcome', width: 100, render: (_value, event) => { const outcome = auditOutcome(event.outcome); return <Tag color={outcome.color}>{outcome.label}</Tag>; } },
        { title: t('access.colDetails'), key: 'details', width: 100, render: (_value, event) => <Button theme="borderless" onClick={() => onSelect(event)} aria-label={t('access.viewAuditAria', { id: event.id })}>{t('access.view')}</Button> },
    ];
    return <>
        <SectionHeading title={t('access.auditTitle')} description={t('access.auditDesc')}><RefreshButton loading={events.loading} onClick={events.refresh} /></SectionHeading>
        <ErrorNotice message={events.error} />
        <section className="panel">
            {events.loading && !events.data ? <LoadingPanel /> : events.data ? <Table<AuditEvent> rowKey="id" columns={columns} dataSource={records} pagination={false} scroll={{ x: 1080 }} empty={<EmptyPanel title={t('access.auditEmpty')} description={t('access.auditEmptyDesc')} />} /> : <EmptyPanel title={t('access.auditLoadFailed')} description={t('access.retryTop')} />}
            <div className="toolbar"><span className="muted">{t('access.auditPageCount', { title: t(cursor === undefined ? 'access.latestRecords' : 'access.historyRecords'), count: events.data ? records.length : '—' })}</span><div className="table-actions">
                {hasPrevious && <><Button disabled={events.loading} onClick={onLatest}>{t('access.backLatest')}</Button><Button disabled={events.loading} onClick={onPrevious}>{t('access.prevPage')}</Button></>}
                <Button disabled={events.loading || !canNext} onClick={() => { if (canNext && oldest) onNext(oldest.id); }}>{t('access.earlier')}</Button>
            </div></div>
        </section>
    </>;
}

function AuditDetails({ event }: { event: AuditEvent }) {
    const { locale, t } = useI18n();
    const auditOutcome = (value: string): { label: string; color: 'green' | 'red' | 'orange' | 'grey' } => {
        switch (value.toLowerCase()) {
            case 'success': case 'succeeded': return { label: t('access.outcomeSuccess'), color: 'green' };
            case 'failure': case 'failed': return { label: t('access.outcomeFailed'), color: 'red' };
            case 'denied': case 'forbidden': return { label: t('access.outcomeDenied'), color: 'red' };
            case 'accepted': case 'queued': return { label: t('access.outcomeAccepted'), color: 'orange' };
            default: return { label: value || t('access.notProvided'), color: 'grey' };
        }
    };
    const summary = summarizeAudit(event);
    const outcome = auditOutcome(event.outcome);
    return <div className="page-stack">
        <div className="detail-heading"><h2>{auditActionLabel(event.action, locale)}</h2><Tag color={outcome.color}>{outcome.label}</Tag></div>
        <dl className="detail-grid">
            <div><dt>{t('access.eventId')}</dt><dd className="mono">{event.id}</dd></div><div><dt>{t('access.colTime')}</dt><dd>{formatDate(event.time, locale)}</dd></div>
            <div><dt>{t('access.colActor')}</dt><dd>{event.actorName || t('access.notProvided')}</dd></div><div><dt>{t('access.actorId')}</dt><dd className="mono">{event.actorId || t('access.notProvided')}</dd></div>
            <div><dt>{t('access.colAction')}</dt><dd className="mono">{event.action}</dd></div><div><dt>{t('access.colTarget')}</dt><dd className="mono">{event.target || '—'}</dd></div>
            <div><dt>{t('access.colNode')}</dt><dd className="mono">{event.node || '—'}</dd></div><div><dt>{t('access.opId')}</dt><dd className="mono">{event.operationId || '—'}</dd></div><div><dt>{t('access.corrId')}</dt><dd className="mono">{event.correlationId || '—'}</dd></div>
        </dl>
        <section aria-labelledby="audit-changes-heading"><h3 id="audit-changes-heading">{t('access.safeSummary')}</h3><dl className="operation-details">{summary.rows.map((row, index) => <div key={index}><dt>{row.label}</dt><dd style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{row.value}</dd></div>)}</dl>{summary.partial && <p className="muted">{t('access.partialSummary')}</p>}{!summary.rows.length && !summary.partial && <p className="muted">{t('access.noSummary')}</p>}</section>
    </div>;
}
