import { useCallback, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import type { AdminRoleDescriptor } from '../resource-types';
import { createRole, deleteRole, getPermissionCatalog, updateRole } from '../resource-api';
import { ActionDialog, ErrorNotice, Field, LoadingPanel } from '../components';
import { useResource } from '../hooks';
import { Checkbox, Input, TextArea } from '../semi';

export default function RoleEditor({ api, role, deleting, onCancel, onSaved }: { api: ApiClient; role?: AdminRoleDescriptor; deleting?: boolean; onCancel: () => void; onSaved: () => void }) {
    const load = useCallback((signal: AbortSignal) => getPermissionCatalog(api, signal), [api]);
    const catalog = useResource(load);
    const [name, setName] = useState(role?.name || '');
    const [displayName, setDisplayName] = useState(role?.displayName || '');
    const [description, setDescription] = useState(role?.description || '');
    const [permissions, setPermissions] = useState(role?.permissions || []);
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const sending = useRef(false);
    const readOnly = Boolean(role?.builtIn);
    async function save() {
        if (sending.current || readOnly) return;
        sending.current = true; setBusy(true); setError('');
        try {
            if (deleting && role) await deleteRole(api, role);
            else {
                if (!name.trim() || !displayName.trim()) throw new Error('请填写角色标识和显示名称。');
                if (!catalog.data) throw new Error('权限目录尚未加载。');
                const request = { name: name.trim(), displayName: displayName.trim(), description: description.trim(), permissions };
                if (role) await updateRole(api, role.id, { ...request, revision: role.revision });
                else await createRole(api, request);
            }
            onSaved();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={deleting ? '删除自定义角色' : readOnly ? '内置角色权限' : role ? '编辑自定义角色' : '创建自定义角色'} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { if (readOnly) onCancel(); else void save(); }} submitText={readOnly ? '关闭' : deleting ? '确认删除' : '保存角色'} danger={deleting}>
        {deleting ? <p>删除 {role?.displayName}？已分配给账号的角色不能删除；请先调整全部账号。</p> : <div className="page-stack">
            <Field label="角色标识" htmlFor="role-name"><Input id="role-name" value={name} onChange={setName} disabled={busy || readOnly} maxLength={64} /></Field>
            <Field label="显示名称" htmlFor="role-display"><Input id="role-display" value={displayName} onChange={setDisplayName} disabled={busy || readOnly} maxLength={100} /></Field>
            <Field label="说明" htmlFor="role-description"><TextArea id="role-description" value={description} onChange={setDescription} disabled={busy || readOnly} maxLength={1000} /></Field>
            <p className="muted">每项权限独立，不自动补充读取权限或资源范围。access.manage 仅限内置管理员。全局权限需要相应全部资源范围，服务端会检查所有已分配账号。</p>
            <ErrorNotice message={catalog.error} />{catalog.loading && !catalog.data && <LoadingPanel />}
            <div className="checkbox-stack">{(catalog.data?.catalog || []).map(item => <Checkbox key={item.name} checked={permissions.includes(item.name)} disabled={busy || readOnly || item.name === 'access.manage'} onChange={event => setPermissions(current => event.target.checked ? [...current, item.name] : current.filter(value => value !== item.name))}><strong>{item.displayName || item.name}</strong> <span className="mono muted">{item.name} · {item.scope}</span><small className="muted"> {item.description}</small></Checkbox>)}</div>
        </div>}
    </ActionDialog>;
}
