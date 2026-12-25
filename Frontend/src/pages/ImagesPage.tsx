import { useCallback, useRef, useState } from 'react';
import type { ColumnProps } from '@douyinfe/semi-ui/lib/es/table/interface';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import type { ImageRegistration, ImageReplica, ImageUpload, ImageVersion } from '../management-api';
import { abortUpload, cancelUpload, getImageDirectory, getReplicas, getUpload, getVersions, reconcileUpload, registerImagePath, setVersionEnabled } from '../management-api';
import { ActionDialog, EmptyPanel, ErrorNotice, Field, LoadingPanel, RefreshButton, SectionHeading } from '../components';
import { CopyValue } from '../CopyValue';
import { formatBytes, formatDate } from '../format';
import { useIntentKey, useResource } from '../hooks';
import { Banner, Button, Input, Radio, Select, SideSheet, Table, Tag } from '../semi';
import './ImagesPage.css';

const phases: Record<string, string> = {
    registered: '已登记', pending: '等待开始', receiving: '处理中', received: '已接收', validating: '正在验证',
    validated: '验证通过，等待发布', publishing: '正在发布', ready: 'Ready（已发布）', unknown: '未知，保留占用等待对账',
    quarantined: '已隔离', failed: '已确认失败', cancelled: '已取消',
};
function Phase({ status }: { status: string }) { return <Tag color={status === 'ready' ? 'green' : ['unknown', 'quarantined'].includes(status) ? 'orange' : 'grey'}>{phases[status] || status}</Tag>; }
export default function ImagesPage({ api, node, canManage, actor }: { api: ApiClient; node: string; canManage: boolean; actor: AdminActor }) {
    const load = useCallback((signal: AbortSignal) => getVersions(api, signal), [api]);
    const versions = useResource(load, 0, hasPermission(actor, 'images.read'));
    const [search, setSearch] = useState('');
    const [selected, setSelected] = useState<ImageVersion>();
    const canRegister = actor.role === 'administrator' && canManage && hasPermission(actor, 'images.upload') && hasPermission(actor, 'inventory.read');
    const [registering, setRegistering] = useState(false);
    const intent = useIntentKey();
    const [observedUpload, setObservedUpload] = useState<ImageUpload>();
    const [uploadId, setUploadId] = useState('');
    const [lookingUp, setLookingUp] = useState(false);
    const [error, setError] = useState(''); const [busy, setBusy] = useState(false); const sending = useRef(false);
    async function toggle(version: ImageVersion) {
        if (!canManage || sending.current) return; sending.current = true; setBusy(true); setError('');
        try { await setVersionEnabled(api, version, !version.enabled); versions.refresh(); } catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    async function lookup() {
        if (lookingUp || !uploadId.trim()) return;
        setLookingUp(true);
        setError('');
        try { setObservedUpload(await getUpload(api, uploadId.trim())); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setLookingUp(false); }
    }
    const columns: ColumnProps<ImageVersion>[] = [
        { title: '不可变版本', width: 240, render: (_, version) => <CopyValue value={version.versionId} label="镜像版本 ID" display={<button className="resource-link" onClick={() => setSelected(version)}>{version.name}<small className="mono">{version.versionId}</small></button>} /> },
        { title: '系统 / 架构', width: 140, render: (_, version) => `${version.osFamily} / ${version.architecture}` },
        { title: '状态', width: 170, render: (_, version) => <><Phase status={version.status} /> <span>{version.enabled ? '启用' : '停用'}</span></> },
        { title: '物理 / 虚拟容量', width: 170, render: (_, version) => `${formatBytes(version.sizeBytes)} / ${formatBytes(version.virtualSizeBytes)}` },
        { title: 'SHA-256', width: 200, render: (_, version) => <span className="mono" title={version.sha256}><CopyValue value={version.sha256} label="镜像 SHA-256" display={`${version.sha256.slice(0, 16)}…`} /></span> },
        { title: '操作', width: 200, render: (_, version) => <div className="table-actions copy-value-actions"><Button size="small" theme="borderless" onClick={() => setSelected(version)}>节点副本</Button>{canManage && <Button size="small" theme="borderless" disabled={busy} onClick={() => { void toggle(version); }}>{version.enabled ? '停用' : '启用'}</Button>}</div> },
    ];
    return <div className="page-stack">
        <SectionHeading title="镜像版本与节点副本" description="查看镜像版本及各节点的验证状态。只有已启用且在目标节点有 Ready 副本的版本可用于新建虚拟机。">
            <RefreshButton loading={versions.loading} onClick={versions.refresh} />
            {canRegister && <Button theme="solid" disabled={!node || lookingUp} onClick={() => setRegistering(true)}>登记镜像</Button>}
        </SectionHeading>
        {canRegister && !node && <Banner type="info" fullMode={false} closeIcon={null} description="请先选择要登记镜像的母机。" />}
        <ErrorNotice message={error || versions.error} />
        <section className="panel">
            <div className="toolbar">
                <Input aria-label="搜索镜像版本" placeholder="搜索名称、版本 ID 或摘要" value={search} onChange={setSearch} style={{ width: 320 }} />
                <span className="muted">最多显示 100 个授权版本。停用不会删除文件或影响已有虚拟机。</span>
            </div>
            {versions.loading && !versions.data ? <LoadingPanel /> : <Table<ImageVersion> rowKey="versionId" columns={columns}
                dataSource={(versions.data || []).filter(version => `${version.name} ${version.versionId} ${version.sha256}`.toLowerCase().includes(search.toLowerCase()))}
                pagination={{ pageSize: 10 }} scroll={{ x: 1120 }} empty={<EmptyPanel title="没有匹配的镜像版本" description="请检查搜索条件或联系管理员登记镜像。" />} />}
        </section>
        <SideSheet visible={Boolean(selected)} title={selected?.name || '节点副本'} width="min(900px, 100vw)" onCancel={() => setSelected(undefined)} motion={false}>{selected && <ReplicaDetails key={selected.versionId} api={api} version={selected} />}</SideSheet>
        {(canRegister || hasPermission(actor, 'images.upload')) && <section className="panel panel-body image-lookup">
            <h2>查询镜像登记</h2>
            <div className="image-lookup-actions">
                <Input id="image-registration-id" aria-label="登记 ID" value={uploadId} onChange={setUploadId} placeholder="输入登记 ID" disabled={lookingUp} onEnterPress={() => { void lookup(); }} />
                <Button loading={lookingUp} disabled={!uploadId.trim()} onClick={() => { void lookup(); }}>查询登记</Button>
            </div>
        </section>}
        {observedUpload && <SideSheet visible title="镜像登记状态" width="min(700px, 100vw)" motion={false} onCancel={() => { setObservedUpload(undefined); versions.refresh(); }}>
            <UploadStatus api={api} initial={observedUpload} />
        </SideSheet>}
        {canRegister && node && registering && <RegistrationDialog key={node} api={api} node={node} versions={versions.data || []}
            onCancel={() => setRegistering(false)} onRegister={async body => {
                const result = await registerImagePath(api, body, intent.key(body));
                intent.reset();
                setRegistering(false);
                setError('');
                setUploadId(result.uploadId);
                setObservedUpload(result);
                versions.refresh();
            }} />}
    </div>;
}
function UploadStatus({ api, initial }: { api: ApiClient; initial: ImageUpload }) {
    const load = useCallback((signal: AbortSignal) => getUpload(api, initial.uploadId, signal), [api, initial.uploadId]);
    const polled = useResource(load, ['ready', 'cancelled', 'failed'].includes(initial.status) ? 0 : 3000);
    const current = polled.data && polled.data.revision >= initial.revision ? polled.data : initial;
    const [busy, setBusy] = useState(false); const [error, setError] = useState(''); const sending = useRef(false);
    async function mutate(kind: 'cancel' | 'reconcile' | 'abort') {
        if (sending.current) return;
        if (kind === 'abort' && !window.confirm('请求原代理持久终结此尝试。仅在能证明未发布且清理完成时终结失败并释放配额；不能证明时保持 Unknown，不能强制重试。继续？')) return;
        sending.current = true; setBusy(true); setError('');
        try { await (kind === 'cancel' ? cancelUpload(api, current) : kind === 'abort' ? abortUpload(api, current) : reconcileUpload(api, current)); polled.refresh(); }
        catch (reason) { setError(errorMessage(reason)); } finally { sending.current = false; setBusy(false); }
    }
    return <div className="page-stack">
        <ErrorNotice message={error || polled.error} />
        <div><Phase status={current.status} /></div>
        <dl className="operation-details">
            <dt>登记 ID</dt><dd className="mono"><CopyValue value={current.uploadId} label="登记 ID" /></dd>
            <dt>尝试 ID</dt><dd className="mono"><CopyValue value={current.attemptId} label="尝试 ID" /></dd>
            <dt>版本 ID</dt><dd className="mono"><CopyValue value={current.versionId} label="镜像版本 ID" /></dd>
            <dt>节点 / 代理</dt><dd><CopyValue value={current.node} label="节点技术名" /> / <CopyValue value={current.agentId} label="代理 ID" /></dd>
            <dt>SHA-256</dt><dd className="mono"><CopyValue value={current.sha256} label="镜像 SHA-256" /></dd>
            <dt>物理 / 虚拟容量</dt><dd>{formatBytes(current.sizeBytes)} / {formatBytes(current.virtualSizeBytes)}</dd>
            <dt>revision</dt><dd>{current.revision}</dd>
        </dl>
        <div className="table-actions">
            <RefreshButton loading={polled.loading} onClick={polled.refresh} />
            {current.status === 'pending' && <Button disabled={busy} onClick={() => { void mutate('cancel'); }}>取消从未开始的意图</Button>}
            {!['pending', 'ready', 'cancelled', 'failed'].includes(current.status) && <Button disabled={busy} onClick={() => { void mutate('reconcile'); }}>与原代理证据对账</Button>}
            {['receiving', 'validated', 'unknown'].includes(current.status) && <Button type="danger" disabled={busy} onClick={() => { void mutate('abort'); }}>请求安全终结未发布尝试</Button>}
        </div>
        <Banner type="info" fullMode={false} closeIcon={null} description="请保留登记 ID 以便查询。状态未知时请先对账。只有原代理确认未发布并完成清理，才能安全终结。" />
    </div>;
}
function ReplicaDetails({ api, version }: { api: ApiClient; version: ImageVersion }) {
    const load = useCallback((signal: AbortSignal) => getReplicas(api, version.versionId, signal), [api, version.versionId]);
    const replicas = useResource(load, 5000);
    return <div className="page-stack">
        <dl className="detail-grid">
            <div><dt>版本 ID</dt><dd className="mono"><CopyValue value={version.versionId} label="镜像版本 ID" /></dd></div>
            <div><dt>SHA-256</dt><dd className="mono"><CopyValue value={version.sha256} label="镜像 SHA-256" /></dd></div>
            <div><dt>受控文件名</dt><dd>{version.fileName}</dd></div>
            <div><dt>更新时间</dt><dd>{formatDate(version.updatedAt)}</dd></div>
        </dl>
        <div className="detail-heading"><h3>节点副本</h3><RefreshButton loading={replicas.loading} onClick={replicas.refresh} /></div>
        <ErrorNotice message={replicas.error} />
        <Table<ImageReplica> rowKey="nodeId" dataSource={replicas.data || []} pagination={false} scroll={{ x: 960 }} columns={[
            { title: '节点', dataIndex: 'node', render: (_, replica) => <CopyValue value={replica.node} label="节点技术名" /> },
            { title: '副本文件名', dataIndex: 'fileName' },
            { title: '代理身份', render: (_, replica) => <span className="mono"><CopyValue value={replica.agentId} label="代理 ID" /></span> },
            { title: '状态', render: (_, replica) => <Phase status={replica.status} /> },
            { title: '验证版本', dataIndex: 'validationVersion' },
            { title: '观测时间', render: (_, replica) => formatDate(replica.observedAt) },
        ]} />
    </div>;
}
function pathError(path: string, root: string) {
    if (path.startsWith('/') && !path.startsWith(root)) return `路径超出镜像根目录。请使用 ${root} 下的文件。`;
    const file = path.startsWith('/') ? path.slice(root.length) : path;
    if (!file || file.includes('/') || file.includes('\\') || file === '.' || file === '..') {
        return '只能登记镜像根目录下的直属文件。请填写纯文件名或完整绝对路径，不能包含子目录或上级目录。';
    }
    if (!/^.+\.qcow2$/.test(file)) return '请选择以 .qcow2 结尾的独立镜像文件。';
    if (!/^[A-Za-z0-9][A-Za-z0-9_.-]{0,56}\.qcow2$/.test(file) || file.includes('..')) {
        return '文件名最长 63 个字符，须以英文字母或数字开头，仅允许英文字母、数字、下划线、点和短横线，不能含连续的点。';
    }
    return '';
}

function RegistrationDialog({ api, node, versions, onCancel, onRegister }: {
    api: ApiClient; node: string; versions: ImageVersion[]; onCancel: () => void;
    onRegister: (body: ImageRegistration) => Promise<void>;
}) {
    const load = useCallback((signal: AbortSignal) => getImageDirectory(api, node, signal), [api, node]);
    const directory = useResource(load);
    const base = directory.data?.directory;
    const root = base?.startsWith('/') ? base.replace(/\/+$/, '') + '/' : '';
    const [path, setPath] = useState('');
    const [replica, setReplica] = useState(false);
    const [versionId, setVersionId] = useState('');
    const [customName, setCustomName] = useState<string>();
    const [customOs, setCustomOs] = useState<string>();
    const [architecture, setArchitecture] = useState('x86_64');
    const [error, setError] = useState('');
    const [busy, setBusy] = useState(false);
    const sending = useRef(false);
    const input = path.trim();
    const stem = (input.split('/').pop() || '').replace(/\.qcow2$/i, '');
    const name = customName ?? stem.slice(0, 100);
    const osFamily = customOs ?? (stem.split(/[-_.\s]/)[0]?.replace(/\d+$/, '').slice(0, 100) || 'Linux');
    const invalidPath = root && input && pathError(input, root);

    async function submit() {
        if (sending.current || directory.loading || invalidPath) return;
        if (directory.error || !root) { directory.refresh(); return; }
        if (!input) { setError('请输入镜像的绝对路径或文件名。'); return; }
        let body: ImageRegistration;
        if (replica) {
            const version = versions.find(item => item.versionId === versionId);
            if (!version) { setError('请选择要添加副本的镜像版本。'); return; }
            body = { node, path: input, versionId: version.versionId, versionRevision: version.revision };
        } else {
            if (!name.trim() || !osFamily.trim() || !architecture.trim()) { setError('请填写镜像名称、系统和架构。'); return; }
            body = { node, path: input, name: name.trim(), osFamily: osFamily.trim(), architecture: architecture.trim() };
        }
        sending.current = true;
        setBusy(true);
        setError('');
        try { await onRegister(body); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { sending.current = false; setBusy(false); }
    }

    const directoryError = directory.error || (!root && !directory.loading ? '未取得母机的镜像根目录。' : '');
    const submitText = directory.loading ? '正在读取目录…' : directoryError ? '重新读取目录' : replica ? '登记副本' : '登记新版本';
    return <ActionDialog visible title={`登记镜像 · ${node}`} busy={busy} error={directoryError || error} onCancel={onCancel}
        onSubmit={() => { void submit(); }} submitText={submitText}>
        {directory.loading ? <LoadingPanel /> : !directoryError && <div className="image-registration">
            <div className="image-directory">
                <div>镜像根目录 <code className="mono">{base}</code></div>
                <p>请先通过 SSH / SCP 放好文件。仅支持镜像根目录下的直属独立 .qcow2 文件。请使用 root 或节点服务账号持有的只读文件，确保母机服务可读，切勿覆盖已登记的文件。</p>
            </div>
            <Field label="镜像路径" htmlFor="image-path" hint={`示例：${root}ubuntu-24.04.qcow2 或 ubuntu-24.04.qcow2`}>
                <Input id="image-path" value={path} placeholder="宿主绝对路径或纯文件名" disabled={busy}
                    validateStatus={invalidPath ? 'error' : 'default'} onChange={value => { setPath(value); setError(''); }} />
                {invalidPath && <span className="image-path-error" role="alert">{invalidPath}</span>}
            </Field>
            <Field label="登记方式" htmlFor="image-mode">
                <Radio.Group id="image-mode" aria-label="登记方式" type="button" value={replica ? 'replica' : 'new'} disabled={busy}
                    options={[{ label: '新建版本', value: 'new' }, { label: '添加副本', value: 'replica' }]}
                    onChange={event => { setReplica(event.target.value === 'replica'); setError(''); }} />
            </Field>
            {replica ? <Field label="已有版本" htmlFor="image-version" hint="文件内容须与所选版本完全一致。">
                <Select id="image-version" aria-label="已有版本" filter value={versionId || undefined} disabled={busy || !versions.length}
                    placeholder={versions.length ? '搜索名称或版本 ID' : '暂无可选版本'}
                    optionList={versions.map(item => ({ label: `${item.name} · ${item.versionId}`, value: item.versionId }))}
                    onSelect={value => { setVersionId(String(value)); setError(''); }} />
            </Field> : <div className="image-metadata">
                <Field label="镜像名称" htmlFor="image-name">
                    <Input id="image-name" value={name} placeholder="默认取文件名" disabled={busy} maxLength={100} onChange={value => { setCustomName(value); setError(''); }} />
                </Field>
                <Field label="系统" htmlFor="image-os">
                    <Input id="image-os" value={osFamily} disabled={busy} maxLength={100} onChange={value => { setCustomOs(value); setError(''); }} />
                </Field>
                <Field label="架构" htmlFor="image-architecture">
                    <Input id="image-architecture" value={architecture} disabled={busy} maxLength={32} onChange={value => { setArchitecture(value); setError(''); }} />
                </Field>
            </div>}
            <p className="muted" role="status">{busy ? '正在校验镜像并登记，大文件可能需要较长时间，请勿重复操作。' : '母机会校验镜像并计算摘要和容量，大文件可能需要较长时间。'}</p>
        </div>}
    </ActionDialog>;
}
