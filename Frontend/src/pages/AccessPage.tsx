import { useCallback, useRef, useState } from 'react';
import { IconDelete, IconPlus, IconSetting } from '@douyinfe/semi-icons';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import { ApiError, errorMessage, hasPermission } from '../api';
import { summarizeAudit } from '../audit-summary';
import type { ApiClient } from '../api';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { formatDate, lines } from '../format';
import { useResource } from '../hooks';
import { createAdminUser, deleteAdminUser, getAdminUsers, getAuditEvents, updateAdminUser, getRoles } from '../resource-api';
import type { AdminActor, AdminRole, AdminRoleDescriptor, AdminUser, AdminUserWrite, AuditEvent } from '../resource-types';
import RoleEditor from './RoleEditor';
import { Button, Checkbox, Input, Select, SideSheet, Table, Tag, TextArea } from '../semi';

type UserDialog = { action: 'create' } | { action: 'edit' | 'delete'; record: AdminUser };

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
    if (!hasPermission(actor, section === 'administrators' ? 'access.manage' : 'audit.read')) return <EmptyPanel title="无访问权限" description="当前身份缺少此页面的权限。" />;
    return section === 'administrators' ? <div className="page-stack"><UsersDirectory api={api} actor={actor} onIdentityChange={onIdentityChange} /><RolesDirectory api={api} onIdentityChange={onIdentityChange} /></div> : <AuditDirectory api={api} />;
}

function UsersDirectory({ api, actor, onIdentityChange }: { api: ApiClient; actor: AdminActor; onIdentityChange?: () => void }) {
    const load = useCallback((signal: AbortSignal) => getAdminUsers(api, signal), [api]);
    const users = useResource(load);
    const [search, setSearch] = useState('');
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
    return <div className="page-stack">
        <SectionHeading title="用户与权限" description="按角色和节点范围分配管理访问权限。">
            <RefreshButton loading={users.loading} onClick={users.refresh} /><Button theme="solid" icon={<IconPlus />} onClick={() => setDialog({ action: 'create' })}>添加用户</Button>
        </SectionHeading>
        <ErrorNotice message={users.error} />
        <section className="panel">
            <div className="toolbar"><Input aria-label="搜索管理用户" placeholder="搜索用户名或显示名称" value={search} onChange={setSearch} showClear style={{ width: 280 }} /><span className="muted">共 {users.data?.length ?? '—'} 个用户</span></div>
            {users.loading && !users.data ? <LoadingPanel /> : users.data && <Table<AdminUser> rowKey="id" columns={columns} dataSource={filtered} pagination={{ pageSize: 10 }} scroll={{ x: 1060 }} empty={<EmptyPanel title={search ? '没有匹配的用户' : '暂无管理用户'} description={search ? '调整搜索内容后重试。' : '添加用户并设置角色与节点访问范围。'} />} />}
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
    const sending = useRef(false);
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
                if (!record && (!userName || userName.length > 128 || /\p{Cc}/u.test(userName))) throw new Error('用户名应为 1–128 个非控制字符。');
                if (!displayName || displayName.length > 256 || /\p{Cc}/u.test(displayName)) throw new Error('显示名称应为 1–256 个非控制字符。');
                if ((!record || form.password.length > 0) && (form.password.length < 12 || form.password.length > 128 || /\p{Cc}/u.test(form.password))) throw new Error('密码应为 12–128 个非控制字符。');
                if (!isRole(form.role)) throw new Error('请选择有效的用户角色。');
                if (self && (!form.enabled || form.role !== 'administrator')) throw new Error('不能停用当前登录用户或降低自身角色。');
                const allNodes = form.role === 'administrator' || form.allNodes;
                const nodes = allNodes ? [] : [...new Set(lines(form.nodes.replace(/，/g, ',')).map(node => node.toLowerCase()))];
                if (nodes.some(node => !/^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}$/.test(node))) throw new Error('节点范围应填写有效的节点标识，每项最多 63 个字符，以逗号或换行分隔。');
                const request: AdminUserWrite = { displayName, role: form.role, allNodes, nodes, allIpPools: form.role === 'administrator' || form.allIpPools, ipPoolIds: form.allIpPools || form.role === 'administrator' ? [] : lines(form.ipPoolIds), allImageVersions: form.role === 'administrator' || form.allImageVersions, imageVersionIds: form.allImageVersions || form.role === 'administrator' ? [] : lines(form.imageVersionIds), enabled: form.enabled, ...(form.password.length ? { password: form.password } : {}) };
                if (record) await updateAdminUser(api, record.id, { ...request, revision: record.revision });
                else await createAdminUser(api, { ...request, userName, password: form.password });
            }
            setForm(current => ({ ...current, password: '' }));
            onSaved();
        } catch (reason) {
            const conflict = reason instanceof ApiError && reason.httpStatus === 409;
            setError(`${errorMessage(reason)}${conflict ? '\n请刷新用户列表并重新打开，确认最新权限后再提交。' : ''}`);
            if (conflict) { setConflicted(true); onConflict(); }
        } finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={deleting ? '删除管理用户' : record ? '编辑管理用户' : '添加管理用户'} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={deleting ? '确认删除' : '保存用户'} danger={deleting}>
        {deleting ? <div className="page-stack"><p>确认删除用户 <strong>{record?.displayName || record?.userName}</strong>（<span className="mono">{record?.userName}</span>）？</p><p className="muted">删除后该用户将失去管理访问权限，已有审计记录仍会保留。</p></div> : <div className="page-stack">
            <div className="form-grid">
                <Field label="用户名" htmlFor="admin-user-name" hint={record ? '用户名保存后不可修改。' : '用于登录管理控制台，最多 128 个字符。'}><Input id="admin-user-name" value={form.userName} onChange={value => field('userName', value)} disabled={disabled || Boolean(record)} autoComplete="off" maxLength={128} /></Field>
                <Field label="显示名称" htmlFor="admin-display-name"><Input id="admin-display-name" value={form.displayName} onChange={value => field('displayName', value)} disabled={disabled} maxLength={256} /></Field>
            </div>
            <Field label={record ? '新密码（可选）' : '登录密码'} htmlFor="admin-password" hint={record ? '留空保留当前密码；替换时需输入 12–128 个字符。' : '12–128 个字符，请为每位用户设置独立密码。'}><Input id="admin-password" type="password" value={form.password} onChange={value => field('password', value)} disabled={disabled} maxLength={128} autoComplete="new-password" /></Field>
            <Field label="角色" htmlFor="admin-role" hint={roleDescriptions[form.role]}><Select id="admin-role" style={{ width: '100%' }} value={form.role} disabled={disabled || self} optionList={(roles.data || []).map(role => ({ value: role.builtIn ? role.name : `custom:${role.id}`, label: role.displayName || role.name }))} onSelect={value => { if (isRole(value)) field('role', value); }} /></Field>
            <Checkbox checked={form.role === 'administrator' || form.allNodes} disabled={disabled || form.role === 'administrator'} onChange={event => field('allNodes', Boolean(event.target.checked))}>允许访问全部节点（包括后续新增节点）</Checkbox>
            {form.role !== 'administrator' && !form.allNodes && <Field label="允许访问的节点" htmlFor="admin-node-scope" hint="填写稳定节点标识，以逗号或换行分隔；留空表示无节点访问权限。"><TextArea id="admin-node-scope" rows={3} value={form.nodes} onChange={value => field('nodes', value)} disabled={disabled} placeholder={'node-01\nnode-02'} /></Field>}
            <ErrorNotice message={roles.error} />
            {(['IpPools', 'ImageVersions'] as const).map(kind => {
                const allKey = kind === 'IpPools' ? 'allIpPools' : 'allImageVersions';
                const idsKey = kind === 'IpPools' ? 'ipPoolIds' : 'imageVersionIds';
                const label = kind === 'IpPools' ? 'IP 池' : '镜像版本';
                return <div key={kind}><Checkbox checked={form.role === 'administrator' || form[allKey]} disabled={disabled || form.role === 'administrator'} onChange={event => field(allKey, Boolean(event.target.checked))}>允许访问全部{label}</Checkbox>{form.role !== 'administrator' && !form[allKey] && <Field label={`授权${label} ID`} htmlFor={idsKey} hint="每行一个稳定资源 ID；留空不获得任何对象权限。对象范围不自动授予动作权限。"><TextArea id={idsKey} rows={3} value={form[idsKey]} onChange={value => field(idsKey, value)} disabled={disabled} /></Field>}</div>;
            })}
            <Checkbox checked={form.enabled} disabled={disabled || self} onChange={event => field('enabled', Boolean(event.target.checked))}>启用此用户</Checkbox>
            {self && <p className="muted">当前登录用户不能停用或删除。</p>}
        </div>}
        {conflicted && <Button onClick={onSaved}>刷新列表并关闭</Button>}
    </ActionDialog>;
}

function RolesDirectory({ api, onIdentityChange }: { api: ApiClient; onIdentityChange?: () => void }) {
    const load = useCallback((signal: AbortSignal) => getRoles(api, signal), [api]);
    const roles = useResource(load);
    const [editor, setEditor] = useState<{ role?: AdminRoleDescriptor; deleting?: boolean }>();
    return <section className="panel"><div className="toolbar"><h2>管理角色</h2><div className="table-actions"><RefreshButton loading={roles.loading} onClick={roles.refresh} /><Button onClick={() => setEditor({})}>创建自定义角色</Button></div></div><ErrorNotice message={roles.error} />{roles.loading && !roles.data ? <LoadingPanel /> : <Table<AdminRoleDescriptor> rowKey="id" dataSource={roles.data || []} pagination={false} columns={[
        { title: '角色', dataIndex: 'displayName', render: (_, role) => <span>{role.displayName} <small className="mono muted">{role.name}</small></span> },
        { title: '类型', render: (_, role) => role.builtIn ? '内置（不可修改）' : '自定义' },
        { title: '权限', render: (_, role) => `${role.permissions.length} 项 · revision ${role.revision}` },
        { title: '操作', render: (_, role) => <div className="table-actions"><Button theme="borderless" onClick={() => setEditor({ role })}>{role.builtIn ? '查看权限' : '编辑'}</Button>{!role.builtIn && <Button theme="borderless" type="danger" onClick={() => setEditor({ role, deleting: true })}>删除</Button>}</div> },
    ]} />}{editor && <RoleEditor api={api} {...editor} onCancel={() => setEditor(undefined)} onSaved={() => { setEditor(undefined); roles.refresh(); onIdentityChange?.(); }} />}</section>;
}

function AuditDirectory({ api }: { api: ApiClient }) {
    const [cursors, setCursors] = useState<number[]>([]);
    const [selected, setSelected] = useState<AuditEvent>();
    const cursor = cursors[cursors.length - 1];
    return <div className="page-stack">
        <AuditList key={cursor === undefined ? 'latest' : String(cursor)} api={api} cursor={cursor} hasPrevious={cursors.length > 0} onNext={before => setCursors(current => [...current, before])} onPrevious={() => setCursors(current => current.slice(0, -1))} onLatest={() => setCursors([])} onSelect={setSelected} />
        <SideSheet title="审计详情" placement="right" visible={Boolean(selected)} onCancel={() => setSelected(undefined)} width="min(640px, 100vw)" motion={false}>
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
            {events.loading && !events.data ? <LoadingPanel /> : events.data && <Table<AuditEvent> rowKey="id" columns={columns} dataSource={records} pagination={false} scroll={{ x: 1080 }} empty={<EmptyPanel title="暂无审计记录" description="此范围内没有审计事件，可返回最新记录查看后续管理活动。" />} />}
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
