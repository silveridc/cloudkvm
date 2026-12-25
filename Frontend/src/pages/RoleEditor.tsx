import { useCallback, useRef, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import { useI18n } from '../i18n';
import type { AdminRoleDescriptor } from '../resource-types';
import { createRole, deleteRole, getPermissionCatalog, updateRole } from '../resource-api';
import { ActionDialog, ErrorNotice, Field, LoadingPanel } from '../components';
import { useResource } from '../hooks';
import { Checkbox, Input, TextArea } from '../semi';

export default function RoleEditor({ api, role, deleting, onCancel, onSaved }: { api: ApiClient; role?: AdminRoleDescriptor; deleting?: boolean; onCancel: () => void; onSaved: () => void }) {
    const { t } = useI18n();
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
                if (!name.trim() || !displayName.trim()) throw new Error(t('role.required'));
                if (!catalog.data) throw new Error(t('role.catalogMissing'));
                const request = { name: name.trim(), displayName: displayName.trim(), description: description.trim(), permissions };
                if (role) await updateRole(api, role.id, { ...request, revision: role.revision });
                else await createRole(api, request);
            }
            onSaved();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }
    return <ActionDialog visible title={t(deleting ? 'role.dialogDelete' : readOnly ? 'role.dialogBuiltIn' : role ? 'role.dialogEdit' : 'role.dialogCreate')} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { if (readOnly) onCancel(); else void save(); }} submitText={t(readOnly ? 'role.close' : deleting ? 'ipam.submitDelete' : 'role.save')} danger={deleting}>
        {deleting ? <p>{t('role.deleteConfirm', { name: role?.displayName || '' })}</p> : <div className="page-stack">
            <Field label={t('role.fieldName')} htmlFor="role-name"><Input id="role-name" value={name} onChange={setName} disabled={busy || readOnly} maxLength={64} /></Field>
            <Field label={t('role.fieldDisplay')} htmlFor="role-display"><Input id="role-display" value={displayName} onChange={setDisplayName} disabled={busy || readOnly} maxLength={100} /></Field>
            <Field label={t('role.fieldDesc')} htmlFor="role-description"><TextArea id="role-description" value={description} onChange={setDescription} disabled={busy || readOnly} maxLength={1000} /></Field>
            <p className="muted">{t('role.hint')}</p>
            <ErrorNotice message={catalog.error} />{catalog.loading && !catalog.data && <LoadingPanel />}
            <div className="checkbox-stack">{(catalog.data?.catalog || []).map(item => <Checkbox key={item.name} checked={permissions.includes(item.name)} disabled={busy || readOnly || item.name === 'access.manage'} onChange={event => setPermissions(current => event.target.checked ? [...current, item.name] : current.filter(value => value !== item.name))}><strong>{item.displayName || item.name}</strong> <span className="mono muted">{item.name} · {item.scope}</span><small className="muted"> {item.description}</small></Checkbox>)}</div>
        </div>}
    </ActionDialog>;
}
