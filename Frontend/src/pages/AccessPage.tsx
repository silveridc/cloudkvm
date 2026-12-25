import { useCallback, useEffect, useRef, useState } from 'react';
import { IconDelete, IconPlus, IconSetting } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, errorMessage, hasPermission } from '../api';
import { summarizeAudit } from '../audit-summary';
import type { ApiClient } from '../api';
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

const roleLabels: Record<string, string> = { administrator: '管理员', operator: '操作员', reader: '只读用户' };
const roleDescriptions: Record<string, string> = {
    administrator: '可管理全部节点、资源目录、用户权限和审计。',
    operator: '可在授权节点范围内管理虚拟机与网络。',
    reader: '可查看授权节点的状态与资源，不能提交变更。',
};
const auditActions: Record<string, string> = {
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

function isRole(value: unknown): value is AdminRole {
    return typeof value === 'string' && (['administrator', 'operator', 'reader'].includes(value) || /^custom:[a-f0-9]{32}$/.test(value));
}

function auditOutcome(value: string): { label: string; color: 'green' | 'red' | 'orange' | 'grey' } {
    switch (value.toLowerCase()) {
        case 'success': case 'succeeded': return { label: '成功', color: 'green' };
        case 'failure': case 'failed': return { label: '失败', color: 'red' };
        case 'denied': case 'forbidden': return { label: '已拒绝', color: 'red' };
        case 'accepted': case 'queued': return { label: '已受理', color: 'orange' };
        default: return { label: value || '未提供', color: 'grey' };
    }
}

export default function AccessPage({ api, section, actor, onIdentityChange }: {
    api: ApiClient; section: 'administrators' | 'audit'; actor: AdminActor; onIdentityChange?: () => void;
}) {
    const [session, setSession] = useState({ api, version: 0 });
    if (session.api !== api) setSession({ api, version: session.version + 1 });
    const identity = JSON.stringify([session.version, actor, section]);
    if (!hasPermission(actor, section === 'administrators' ? 'access.manage' : 'audit.read')) return <EmptyPanel title="无访问权限" description="当前身份缺少此页面的权限。" />;
    return section === 'administrators' ? <div key={identity} className="page-stack management-page"><UsersDirectory api={api} actor={actor} onIdentityChange={onIdentityChange} /><RolesDirectory api={api} onIdentityChange={onIdentityChange} /></div> : <AuditDirectory key={identity} api={api} />;
}

function UsersDirectory({ api, actor, onIdentityChange }: { api: ApiClient; actor: AdminActor; onIdentityChange?: () => void }) {
    const load = useCallback((signal: AbortSignal) => getAdminUsers(api, signal), [api]);
    const users = useResource(load);
    const [search, setSearch] = useState('');
    const [page, setPage] = useState(1);
    const [dialog, setDialog] = useState<UserDialog | null>(null);
    const filtered = (users.data || []).filter(user => `${user.userName} ${user.displayName}`.toLowerCase().includes(search.trim().toLowerCase()));
    const done = () => { setDialog(null); users.refresh(); onIdentityChange?.(); };
    const columns: ColumnProps<AdminUser>[] = [
        { title: '用户', dataIndex: 'userName', width: 210, render: (_value, user) => <div>{user.displayName || user.userName}{user.id === actor.id && <Tag size="small">当前用户</Tag>}<small className="muted mono"> · {user.userName}</small></div> },
        { title: '角色', dataIndex: 'role', width: 130, render: (_value, user) => roleLabels[user.role] || user.role },
        { title: '节点范围', key: 'scope', width: 270, render: (_value, user) => user.allNodes ? <Tag color="blue">全部节点</Tag> : user.nodes.length ? <span className="mono">{user.nodes.join('、')}</span> : <span className="muted">无节点访问权限</span> },
        { title: '状态', dataIndex: 'enabled', width: 100, render: (_value, user) => <Tag color={user.enabled ? 'green' : 'grey'}>{user.enabled ? '已启用' : '已停用'}</Tag> },
        { title: '更新时间', dataIndex: 'updatedAt', width: 190, render: (_value, user) => formatDate(user.updatedAt) },
        { title: '操作', key: 'actions', width: 160, render: (_value, user) => <div className="table-actions"><Button theme="borderless" icon={<IconSetting />} onClick={() => setDialog({ action: 'edit', record: user })}>编辑</Button>{user.id !== actor.id && <Button theme="borderless" type="danger" icon={<IconDelete />} onClick={() => setDialog({ action: 'delete', record: user })} aria-label={`删除用户 ${user.userName}`} />}</div> },
    ];
    const searching = Boolean(search.trim());
    return <div className="page-stack">
        <SectionHeading title="用户与权限" description="按角色和节点范围分配管理访问权限。">
            <RefreshButton loading={users.loading} onClick={users.refresh} /><Button theme="solid" icon={<IconPlus />} onClick={() => setDialog({ action: 'create' })}>添加用户</Button>
        </SectionHeading>
        <ErrorNotice message={users.error} />
        <section className="panel">
            <div className="toolbar management-toolbar"><Input aria-label="搜索管理用户" placeholder="搜索用户名或显示名称" value={search} onChange={value => { setSearch(value); setPage(1); }} showClear className="management-search" />{searching && <Button theme="borderless" onClick={() => { setSearch(''); setPage(1); }}>清除筛选</Button>}<span className="management-count muted" role="status">{users.loading && users.data ? '正在刷新 · ' : users.error && users.data ? '上次加载 · ' : ''}{searching ? `匹配 ${filtered.length} / ` : '共 '}{users.data?.length ?? '—'} 个用户</span></div>
            {users.loading && !users.data ? <LoadingPanel /> : users.data ? <Table<AdminUser> rowKey="id" columns={columns} dataSource={filtered} pagination={{ pageSize: 10, currentPage: Math.min(page, Math.max(1, Math.ceil(filtered.length / 10))), onPageChange: setPage }} scroll={{ x: 1060 }} empty={<EmptyPanel title={searching ? '没有匹配的用户' : '暂无管理用户'} description={searching ? '调整搜索内容，或清除筛选查看全部。' : '添加用户并设置角色与节点访问范围。'} />} /> : <EmptyPanel title="用户加载失败" description="请使用页首刷新重试。" />}
        </section>
        {dialog && <UserEditor api={api} actor={actor} dialog={dialog} onCancel={() => setDialog(null)} onSaved={done} onConflict={users.refresh} />}
    </div>;
}

function UserEditor({ api, actor, dialog, onCancel, onSaved, onConflict }: {
    api: ApiClient; actor: AdminActor; dialog: UserDialog; onCancel: () => void; onSaved: () => void; onConflict: () => void;
}) {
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
    async function submit() {
        if (sending.current || conflicted) return;
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            if (deleting && record) {
                if (self) throw new Error('不能删除当前登录用户。');
                await deleteAdminUser(api, record);
            } else {
                const userName = form.userName.trim();
                const displayName = form.displayName.trim();
                if (!userName || userName.length > 128 || /\p{Cc}/u.test(userName)) throw new Error('用户名应为 1–128 个非控制字符。');
                if (!displayName || displayName.length > 256 || /\p{Cc}/u.test(displayName)) throw new Error('显示名称应为 1–256 个非控制字符。');
                if ((!record || form.password.length > 0) && (form.password.length < 8 || form.password.length > 128 || /\p{Cc}/u.test(form.password))) throw new Error('密码应为 8–128 个非控制字符，并满足服务器的最低长度要求（默认 12 位）。');
                if (!isRole(form.role)) throw new Error('请选择有效的用户角色。');
                if (self && (!form.enabled || form.role !== 'administrator')) throw new Error('不能停用当前登录用户或降低自身角色。');
                const allNodes = form.role === 'administrator' || form.allNodes;
                const nodes = allNodes ? [] : [...new Set(lines(form.nodes.replace(/，/g, ',')).map(node => node.toLowerCase()))];
                if (nodes.some(node => !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(node))) throw new Error('节点范围应填写有效的节点标识，每项最多 63 个字符，以逗号或换行分隔。');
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
            setError(`${errorMessage(reason)}${conflict ? '\n请刷新用户列表并重新打开，确认最新权限后再提交。' : ''}`);
            if (conflict) { setConflicted(true); onConflict(); }
        } finally { sending.current = false; if (active.current) setBusy(false); }
    }
    return <Modal visible centered className="action-dialog management-dialog management-account-dialog" width={880} style={{ maxWidth: 'calc(100vw - 32px)' }} title={deleting ? '删除管理用户' : record ? '编辑管理用户' : '添加管理用户'}
        maskClosable={false} closeOnEsc={!busy} closable={!busy} onCancel={() => { if (!sending.current) onCancel(); }}
        footer={<div className="dialog-footer"><Button disabled={busy} onClick={onCancel}>取消</Button><Button theme="solid" type={deleting ? 'danger' : 'primary'} loading={busy} disabled={conflicted || (!deleting && !roles.data)} onClick={() => { void submit(); }}>{deleting ? '确认删除' : '保存用户'}</Button></div>}>
        <div ref={errorRef}><ErrorNotice message={error} /></div>
        {deleting ? <div className="page-stack"><p>确认删除用户 <strong>{record?.displayName || record?.userName}</strong>（<span className="mono">{record?.userName}</span>）？</p><p className="muted">删除后该用户将失去管理访问权限，已有审计记录仍会保留。</p></div> : <div className="management-user-form">
            <div className="management-form"><section className="management-form-section"><h3>账号信息</h3>
            <div className="form-grid">
                <Field label="用户名" htmlFor="admin-user-name" hint={record ? '修改用户名会使该账号的已有会话失效，需要重新登录。' : '用于登录管理控制台，最多 128 个字符。'}><Input id="admin-user-name" value={form.userName} onChange={value => field('userName', value)} disabled={disabled} autoComplete="off" maxLength={128} /></Field>
                <Field label="显示名称" htmlFor="admin-display-name"><Input id="admin-display-name" value={form.displayName} onChange={value => field('displayName', value)} disabled={disabled} maxLength={256} /></Field>
            </div>
            <Field label={record ? '新密码（可选）' : '登录密码'} htmlFor="admin-password" hint={(record ? '留空保留当前密码；新密码' : '密码') + '最多 128 个字符；最低长度由服务器配置，默认 12 位，测试环境可设为 8 位。'}><Input id="admin-password" type="password" value={form.password} onChange={value => field('password', value)} disabled={disabled} maxLength={128} autoComplete="new-password" /></Field>
            </section><section className="management-form-section"><h3>角色与状态</h3>
            <Field label="角色" htmlFor="admin-role" hint={roleDescriptions[form.role]}><Select id="admin-role" style={{ width: '100%' }} value={form.role} disabled={disabled || self || roles.loading || !roles.data} optionList={(roles.data || []).map(role => ({ value: role.builtIn ? role.name : `custom:${role.id}`, label: role.displayName || role.name }))} onSelect={value => { if (isRole(value)) field('role', value); }} /></Field>
            {roles.loading && <p className="muted" role="status">正在加载可用角色…</p>}
            <ErrorNotice message={roles.error} />{roles.error && <RefreshButton loading={roles.loading} onClick={roles.refresh} />}
            <Checkbox checked={form.enabled} disabled={disabled || self} onChange={event => field('enabled', Boolean(event.target.checked))}>启用此用户</Checkbox>
            {self && <p className="muted">当前登录用户不能停用或删除。</p>}
            </section></div><section className="management-form-section management-scopes"><h3>资源访问范围</h3><p className="muted">角色决定可执行的动作，以下范围决定可访问的资源。</p>
            <div className="management-scope-card">
            <Checkbox checked={form.role === 'administrator' || form.allNodes} disabled={disabled || form.role === 'administrator'} onChange={event => field('allNodes', Boolean(event.target.checked))}>允许访问全部节点（包括后续新增节点）</Checkbox>
            {form.role !== 'administrator' && !form.allNodes && <Field label="允许访问的节点" htmlFor="admin-node-scope" hint="填写稳定节点标识，以逗号或换行分隔；留空表示无节点访问权限。"><TextArea id="admin-node-scope" rows={3} value={form.nodes} onChange={value => field('nodes', value)} disabled={disabled} placeholder={'node-01\nnode-02'} /></Field>}
            </div>
            {(['IpPools', 'ImageVersions'] as const).map(kind => {
                const allKey = kind === 'IpPools' ? 'allIpPools' : 'allImageVersions';
                const idsKey = kind === 'IpPools' ? 'ipPoolIds' : 'imageVersionIds';
                const label = kind === 'IpPools' ? 'IP 池' : '镜像版本';
                return <div className="management-scope-card" key={kind}><Checkbox checked={form.role === 'administrator' || form[allKey]} disabled={disabled || form.role === 'administrator'} onChange={event => field(allKey, Boolean(event.target.checked))}>允许访问全部{label}</Checkbox>{form.role !== 'administrator' && !form[allKey] && <Field label={`授权${label} ID`} htmlFor={idsKey} hint="每行一个稳定资源 ID；留空不获得任何对象权限。对象范围不自动授予动作权限。"><TextArea id={idsKey} rows={2} value={form[idsKey]} onChange={value => field(idsKey, value)} disabled={disabled} /></Field>}</div>;
            })}
            </section>
        </div>}
        {conflicted && <Button onClick={onSaved}>刷新列表并关闭</Button>}
    </Modal>;
}

function RolesDirectory({ api, onIdentityChange }: { api: ApiClient; onIdentityChange?: () => void }) {
    const load = useCallback((signal: AbortSignal) => getRoles(api, signal), [api]);
    const roles = useResource(load);
    const [editor, setEditor] = useState<{ role?: AdminRoleDescriptor; deleting?: boolean }>();
    const active = useLifetime();
    return <section className="panel"><div className="toolbar management-toolbar"><div><h2>管理角色</h2><p className="muted">内置角色只读；自定义角色按需分配动作权限。</p></div><div className="table-actions"><RefreshButton loading={roles.loading} onClick={roles.refresh} /><Button onClick={() => setEditor({})}>创建自定义角色</Button></div></div><ErrorNotice message={roles.error} />{roles.loading && !roles.data ? <LoadingPanel /> : !roles.data ? <EmptyPanel title="角色加载失败" description="请刷新角色列表后重试。" /> : <Table<AdminRoleDescriptor> rowKey="id" dataSource={roles.data} pagination={false} scroll={{ x: 720 }} empty={<EmptyPanel title="暂无角色" description="角色列表为空，请刷新后确认。" />} columns={[
        { title: '角色', dataIndex: 'displayName', render: (_, role) => <span>{role.displayName} <small className="mono muted">{role.name}</small></span> },
        { title: '类型', render: (_, role) => role.builtIn ? '内置（不可修改）' : '自定义' },
        { title: '权限', render: (_, role) => `${role.permissions.length} 项 · revision ${role.revision}` },
        { title: '操作', render: (_, role) => <div className="table-actions"><Button theme="borderless" onClick={() => setEditor({ role })}>{role.builtIn ? '查看权限' : '编辑'}</Button>{!role.builtIn && <Button theme="borderless" type="danger" onClick={() => setEditor({ role, deleting: true })}>删除</Button>}</div> },
    ]} />}{editor && <RoleEditor api={api} {...editor} onCancel={() => setEditor(undefined)} onSaved={() => { if (!active.current) return; setEditor(undefined); roles.refresh(); onIdentityChange?.(); }} />}</section>;
}

function AuditDirectory({ api }: { api: ApiClient }) {
    const [cursors, setCursors] = useState<number[]>([]);
    const [selected, setSelected] = useState<AuditEvent>();
    const cursor = cursors[cursors.length - 1];
    return <div className="page-stack management-page">
        <AuditList key={cursor === undefined ? 'latest' : String(cursor)} api={api} cursor={cursor} hasPrevious={cursors.length > 0} onNext={before => setCursors(current => [...current, before])} onPrevious={() => setCursors(current => current.slice(0, -1))} onLatest={() => setCursors([])} onSelect={setSelected} />
        <SideSheet title="审计详情" placement="right" visible={Boolean(selected)} onCancel={() => setSelected(undefined)} width="min(640px, 100%)" motion={false}>
            {selected && <AuditDetails event={selected} />}
        </SideSheet>
    </div>;
}

function AuditList({ api, cursor, hasPrevious, onNext, onPrevious, onLatest, onSelect }: {
    api: ApiClient; cursor?: number; hasPrevious: boolean; onNext: (before: number) => void;
    onPrevious: () => void; onLatest: () => void; onSelect: (event: AuditEvent) => void;
}) {
    const load = useCallback((signal: AbortSignal) => getAuditEvents(api, cursor, signal), [api, cursor]);
    const events = useResource(load);
    const records = events.data || [];
    const oldest = records[records.length - 1];
    const canNext = records.length === 50 && oldest !== undefined && (cursor === undefined || oldest.id < cursor);
    const columns: ColumnProps<AuditEvent>[] = [
        { title: '时间', dataIndex: 'time', width: 190, render: (_value, event) => formatDate(event.time) },
        { title: '操作人', dataIndex: 'actorName', width: 150 },
        { title: '动作', dataIndex: 'action', width: 180, render: (_value, event) => auditActions[event.action] || event.action },
        { title: '目标', dataIndex: 'target', width: 220, render: (_value, event) => <span className="mono">{event.target || '—'}</span> },
        { title: '节点', dataIndex: 'node', width: 130, render: (_value, event) => <span className="mono">{event.node || '—'}</span> },
        { title: '结果', key: 'outcome', width: 100, render: (_value, event) => { const outcome = auditOutcome(event.outcome); return <Tag color={outcome.color}>{outcome.label}</Tag>; } },
        { title: '详情', key: 'details', width: 100, render: (_value, event) => <Button theme="borderless" onClick={() => onSelect(event)} aria-label={`查看审计记录 ${event.id}`}>查看</Button> },
    ];
    return <>
        <SectionHeading title="审计日志" description="查看管理访问和资源变更记录；每页最多 50 条，手动刷新当前页。"><RefreshButton loading={events.loading} onClick={events.refresh} /></SectionHeading>
        <ErrorNotice message={events.error} />
        <section className="panel">
            {events.loading && !events.data ? <LoadingPanel /> : events.data ? <Table<AuditEvent> rowKey="id" columns={columns} dataSource={records} pagination={false} scroll={{ x: 1080 }} empty={<EmptyPanel title="暂无审计记录" description="此范围内没有审计事件，可返回最新记录查看后续管理活动。" />} /> : <EmptyPanel title="审计日志加载失败" description="请使用页首刷新重试。" />}
            <div className="toolbar"><span className="muted">{cursor === undefined ? '最新记录' : '历史记录'} · 当前页 {events.data ? records.length : '—'} 条</span><div className="table-actions">
                {hasPrevious && <><Button disabled={events.loading} onClick={onLatest}>返回最新</Button><Button disabled={events.loading} onClick={onPrevious}>上一页</Button></>}
                <Button disabled={events.loading || !canNext} onClick={() => { if (canNext && oldest) onNext(oldest.id); }}>更早记录</Button>
            </div></div>
        </section>
    </>;
}

function AuditDetails({ event }: { event: AuditEvent }) {
    const summary = summarizeAudit(event);
    const outcome = auditOutcome(event.outcome);
    return <div className="page-stack">
        <div className="detail-heading"><h2>{auditActions[event.action] || event.action}</h2><Tag color={outcome.color}>{outcome.label}</Tag></div>
        <dl className="detail-grid">
            <div><dt>记录编号</dt><dd className="mono">{event.id}</dd></div><div><dt>时间</dt><dd>{formatDate(event.time)}</dd></div>
            <div><dt>操作人</dt><dd>{event.actorName || '未提供'}</dd></div><div><dt>操作人编号</dt><dd className="mono">{event.actorId || '未提供'}</dd></div>
            <div><dt>动作</dt><dd className="mono">{event.action}</dd></div><div><dt>目标</dt><dd className="mono">{event.target || '—'}</dd></div>
            <div><dt>节点</dt><dd className="mono">{event.node || '—'}</dd></div><div><dt>操作编号</dt><dd className="mono">{event.operationId || '—'}</dd></div><div><dt>关联编号</dt><dd className="mono">{event.correlationId || '—'}</dd></div>
        </dl>
        <section aria-labelledby="audit-changes-heading"><h3 id="audit-changes-heading">安全变更摘要</h3><dl className="operation-details">{summary.rows.map((row, index) => <div key={index}><dt>{row.label}</dt><dd style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{row.value}</dd></div>)}</dl>{summary.partial && <p className="muted">部分未展示：未知字段、旧格式或类型异常不会以原始内容显示。</p>}{!summary.rows.length && !summary.partial && <p className="muted">此事件没有附加变更详情。</p>}</section>
    </div>;
}
