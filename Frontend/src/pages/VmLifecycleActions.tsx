import { useCallback, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Input, Select, Tag, TextArea, Toast } from '../semi';
import { IconCopy, IconKey, IconRefresh, IconSetting, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { getReplicas, getVersions } from '../management-api';
import type { AdminActor } from '../resource-types';
import type { AcceptedOperation, Vm } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { useIntentKey, useResource } from '../hooks';

interface VmLifecycleActionsProps {
    api: ApiClient;
    node: string;
    vm: Vm;
    actor: AdminActor;
    canManage: boolean;
    configOnly: boolean;
    onAccepted?: (accepted: AcceptedOperation) => void;
}

export default function VmLifecycleActions({ api, node, vm, actor, canManage, configOnly, onAccepted }: VmLifecycleActionsProps) {
    const canCredentials = canManage && hasPermission(actor, 'vm.credentials');
    const canRescue = canManage && !configOnly && hasPermission(actor, 'vm.rescue');
    const canReinstall = canManage && !configOnly && !vm.fullAdopted && hasPermission(actor, 'vm.reinstall');
    const canConfigure = canManage && !configOnly && hasPermission(actor, 'vm.configure');
    const canCreate = canManage && !configOnly && !vm.fullAdopted && hasPermission(actor, 'vm.create');

    const loadRescue = useCallback(
        (signal: AbortSignal) => api.rescueMode(node, vm.name, vm.uuid, signal),
        [api, node, vm.name, vm.uuid],
    );
    const rescue = useResource(loadRescue, 0, !configOnly && hasPermission(actor, 'vm.read'));

    const loadHardware = useCallback(
        (signal: AbortSignal) => api.hardwareOptions(node, vm.name, vm.uuid, signal),
        [api, node, vm.name, vm.uuid],
    );
    const hardware = useResource(loadHardware, 0, hasPermission(actor, 'vm.read'));

    const [credOpen, setCredOpen] = useState(false);
    const [rescueOpen, setRescueOpen] = useState(false);
    const [reinstallOpen, setReinstallOpen] = useState(false);
    const [hwOpen, setHwOpen] = useState(false);
    const [cloneOpen, setCloneOpen] = useState(false);
    const [cloudInitOpen, setCloudInitOpen] = useState(false);
    const [templateBusy, setTemplateBusy] = useState(false);
    const [templateError, setTemplateError] = useState('');
    const templateIntent = useIntentKey();

    async function markAsTemplate() {
        if (templateBusy || !canConfigure || vm.fullAdopted) return;
        setTemplateBusy(true);
        setTemplateError('');
        try {
            const reply = await api.convertToTemplate(node, vm.name, vm.uuid, templateIntent.key({ node, name: vm.name, uuid: vm.uuid }));
            templateIntent.reset();
            hardware.refresh();
            onAccepted?.(reply);
        } catch (reason) {
            setTemplateError(errorMessage(reason));
        } finally {
            setTemplateBusy(false);
        }
    }

    return <div className="page-stack">
        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconKey aria-hidden="true" /></span>凭据重置（密码 / SSH 公钥）</h2>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">通过 QEMU Guest Agent 在线重置客户机用户密码或 SSH 公钥。密码不会被记录、缓存或写入审计日志。</p>
                <div className="table-actions">
                    <Button theme="solid" icon={<IconKey />} disabled={!canCredentials || vm.state !== 'running'} onClick={() => setCredOpen(true)}>重置密码 / SSH 公钥</Button>
                    {vm.state !== 'running' && <span className="muted">需要虚拟机处于运行状态且 Guest Agent 在线。</span>}
                </div>
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>救援模式</h2>
                {!configOnly && <RefreshButton loading={rescue.loading} onClick={rescue.refresh} />}
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={rescue.error} />
                {configOnly ? <p className="muted">仅配置接管虚拟机不支持挂载救援 ISO。</p>
                    : rescue.loading && !rescue.data ? <LoadingPanel />
                    : <>
                        <div className="table-actions">
                            <Tag color={rescue.data?.enabled ? 'orange' : 'green'}>{rescue.data?.enabled ? '处于救援模式' : '正常启动模式'}</Tag>
                            {rescue.data?.isoPath && <span className="mono muted">{rescue.data.isoPath}</span>}
                        </div>
                        <p className="muted">进入救援模式会挂载节点配置的只读救援 ISO 并调整启动顺序；退出时自动还原原始启动配置。</p>
                        <div className="table-actions">
                            <Button theme={rescue.data?.enabled ? 'solid' : 'light'} disabled={!canRescue} onClick={() => setRescueOpen(true)}>
                                {rescue.data?.enabled ? '退出救援模式' : '进入救援模式'}
                            </Button>
                        </div>
                    </>}
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconRefresh aria-hidden="true" /></span>重装系统</h2>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">使用节点上的 Ready 镜像重建系统盘并重新生成 Cloud-Init，保留原 UUID、MAC、网桥与 IP 绑定。删除保护开启时禁止重装。</p>
                {vm.fullAdopted && <Banner type="info" fullMode={false} closeIcon={null} description="完全接管虚拟机当前不支持重装系统，仅原生受管虚拟机可重建系统盘。" />}
                {configOnly && <Banner type="info" fullMode={false} closeIcon={null} description="仅配置接管虚拟机不支持重装系统。" />}
                <div className="table-actions">
                    <Button type="danger" icon={<IconRefresh />} disabled={!canReinstall} onClick={() => setReinstallOpen(true)}>重装系统</Button>
                </div>
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconSetting aria-hidden="true" /></span>启动与硬件选项</h2>
                <RefreshButton loading={hardware.loading} onClick={hardware.refresh} />
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={hardware.error} />
                {hardware.loading && !hardware.data ? <LoadingPanel />
                    : hardware.data ? <>
                        <dl className="detail-grid">
                            <div><dt>启动顺序</dt><dd className="mono">{hardware.data.bootOrder.join(' → ')}</dd></div>
                            <div><dt>机型 / BIOS</dt><dd>{hardware.data.machineType.toUpperCase()} / {hardware.data.bios === 'ovmf' ? 'OVMF (UEFI)' : 'SeaBIOS'}</dd></div>
                            <div><dt>CPU 模式</dt><dd className="mono">{hardware.data.cpuMode}{hardware.data.cpuModel ? ` (${hardware.data.cpuModel})` : ''}</dd></div>
                            <div><dt>模板状态</dt><dd><Tag color={hardware.data.isTemplate ? 'purple' : 'grey'}>{hardware.data.isTemplate ? '受管模板（禁止启动）' : '普通虚拟机'}</Tag></dd></div>
                        </dl>
                        <div className="table-actions">
                            <Button disabled={!canConfigure} onClick={() => setHwOpen(true)}>编辑硬件与启动顺序</Button>
                            <Button disabled={!canConfigure || vm.fullAdopted} onClick={() => setCloudInitOpen(true)}>更新 Cloud-Init</Button>
                        </div>
                    </> : <p className="muted">暂未获取到硬件选项。</p>}
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconCopy aria-hidden="true" /></span>模板与克隆</h2>
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={templateError} />
                <p className="muted">将已关机的原生受管虚拟机转为模板后禁止误启动；可基于模板创建链接克隆（共享只读底座），或对普通已关机 VM 创建完整克隆。</p>
                <div className="table-actions">
                    <Button disabled={!canConfigure || vm.fullAdopted || vm.state !== 'shutoff' || Boolean(hardware.data?.isTemplate)} loading={templateBusy} onClick={() => { void markAsTemplate(); }}>
                        {hardware.data?.isTemplate ? '已是模板' : '转为模板'}
                    </Button>
                    <Button theme="solid" icon={<IconCopy />} disabled={!canCreate || vm.state !== 'shutoff'} onClick={() => setCloneOpen(true)}>克隆虚拟机</Button>
                </div>
            </div>
        </section>

        {credOpen && <CredentialsDialog api={api} node={node} vm={vm} onCancel={() => setCredOpen(false)} />}
        {rescueOpen && <RescueDialog api={api} node={node} vm={vm} currentEnabled={Boolean(rescue.data?.enabled)} onCancel={() => setRescueOpen(false)} onAccepted={reply => { setRescueOpen(false); rescue.refresh(); onAccepted?.(reply); }} />}
        {reinstallOpen && <ReinstallDialog api={api} node={node} vm={vm} actor={actor} onCancel={() => setReinstallOpen(false)} onAccepted={reply => { setReinstallOpen(false); onAccepted?.(reply); }} />}
        {hwOpen && hardware.data && <HardwareDialog api={api} node={node} vm={vm} current={hardware.data} onCancel={() => setHwOpen(false)} onSaved={() => { setHwOpen(false); hardware.refresh(); }} />}
        {cloneOpen && <CloneDialog api={api} node={node} vm={vm} isTemplate={Boolean(hardware.data?.isTemplate)} onCancel={() => setCloneOpen(false)} onAccepted={reply => { setCloneOpen(false); onAccepted?.(reply); }} />}
        {cloudInitOpen && <CloudInitDialog api={api} node={node} vm={vm} onCancel={() => setCloudInitOpen(false)} onSaved={() => setCloudInitOpen(false)} />}
    </div>;
}

function CredentialsDialog({ api, node, vm, onCancel }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void }) {
    const [userName, setUserName] = useState('root');
    const [password, setPassword] = useState('');
    const [sshKeys, setSshKeys] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);

    async function submit() {
        if (sending.current) return;
        const keys = sshKeys.split('\n').map(line => line.trim()).filter(Boolean);
        if (!password && keys.length === 0) {
            setError('请输入新密码或至少一个 SSH 公钥。');
            return;
        }
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            const reply = await api.resetCredentials(node, vm.name, {
                expectedUuid: vm.uuid,
                userName: userName.trim(),
                ...(password ? { password } : {}),
                ...(keys.length > 0 ? { sshAuthorizedKeys: keys } : {}),
            });
            setPassword('');
            if (reply.guestAgent !== 'online') {
                setError(`客户机 Guest Agent 当前状态为 ${reply.guestAgent}，未能完成凭据重置。`);
                return;
            }
            Toast.success(`已重置凭据（密码：${reply.passwordApplied ? '已更新' : '未变更'}，SSH 公钥：${reply.sshKeysApplied ? '已更新' : '未变更'}）。`);
            onCancel();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false;
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`重置凭据 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="确认重置">
        <Banner type="info" fullMode={false} closeIcon={null} description="新密码仅通过内存透传至 Guest Agent，不会持久化到数据库、Redis 或审计日志。" />
        <Field label="客户机用户名" htmlFor="cred-user"><Input id="cred-user" value={userName} disabled={busy} onChange={setUserName} placeholder="root" autoComplete="off" /></Field>
        <Field label="新密码（可选，8–256 位）" htmlFor="cred-password"><Input id="cred-password" mode="password" value={password} disabled={busy} onChange={setPassword} autoComplete="new-password" placeholder="留空则不修改密码" /></Field>
        <Field label="SSH 公钥（可选，每行一个）" htmlFor="cred-ssh"><TextArea id="cred-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
    </ActionDialog>;
}

function RescueDialog({ api, node, vm, currentEnabled, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; currentEnabled: boolean; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const enable = !currentEnabled;
    const [reboot, setReboot] = useState(true);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();

    async function submit() {
        if (sending.current) return;
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            const body = { expectedUuid: vm.uuid, enable, reboot };
            const reply = await api.setRescueMode(node, vm.name, body, intent.key({ node, name: vm.name, ...body }));
            intent.reset();
            onAccepted(reply);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false;
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`${enable ? '进入' : '退出'}救援模式 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={enable ? '进入救援模式' : '退出救援模式'}>
        <Banner type={enable ? 'warning' : 'info'} fullMode={false} closeIcon={null} description={enable ? '将挂载只读救援 ISO 并将启动项调整为光驱优先。若勾选重启，运行中的虚拟机将冷重启以立即生效。' : '将卸载救援 ISO 并还原原始启动顺序。'} />
        <Checkbox checked={reboot} disabled={busy} onChange={event => setReboot(Boolean(event.target.checked))}>若正在运行，立即冷重启使配置生效</Checkbox>
    </ActionDialog>;
}

function ReinstallDialog({ api, node, vm, actor, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; actor: AdminActor; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const canReadImages = hasPermission(actor, 'images.read');
    const loadCatalog = useCallback(async (signal: AbortSignal) => {
        const versions = await getVersions(api, signal);
        const eligible = versions.filter(version => version.enabled && version.status === 'ready');
        const replicas = await Promise.all(eligible.map(version => getReplicas(api, version.versionId, signal)));
        return eligible.filter((_, index) => replicas[index]?.some(replica => replica.node.toLowerCase() === node.toLowerCase() && (!vm.nodeId || replica.nodeId === vm.nodeId) && replica.status === 'ready'));
    }, [api, node, vm.nodeId]);
    const catalog = useResource(loadCatalog, 0, canReadImages);

    const [imageVersionId, setImageVersionId] = useState('');
    const [userName, setUserName] = useState('cloud');
    const [sshKeys, setSshKeys] = useState('');
    const [force, setForce] = useState(false);
    const [start, setStart] = useState(true);
    const [resetNvram, setResetNvram] = useState(false);
    const [confirmation, setConfirmation] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();

    async function submit() {
        if (sending.current) return;
        if (confirmation !== vm.name) { setError('输入的名称不匹配，请输入完整虚拟机技术名。'); return; }
        const keys = sshKeys.split('\n').map(line => line.trim()).filter(Boolean);
        if (!imageVersionId.trim()) { setError('请选择目标镜像版本。'); return; }
        if (!keys.length) { setError('请至少提供一个 SSH 公钥。'); return; }
        sending.current = true;
        setBusy(true);
        setError('');
        try {
            const body = {
                expectedUuid: vm.uuid,
                imageVersionId: imageVersionId.trim(),
                force,
                start,
                resetNvram,
                cloudInit: { userName: userName.trim(), sshAuthorizedKeys: keys, ipv4Address: '', ipv4Gateway: null, dnsServers: [], searchDomain: '' },
            };
            const reply = await api.reinstallVm(node, vm.name, body, intent.key({ node, name: vm.name, ...body }));
            intent.reset();
            onAccepted(reply);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false;
            setBusy(false);
        }
    }

    return <ActionDialog visible title={`重装系统 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="确认重装" danger>
        <Banner type="danger" fullMode={false} closeIcon={null} description="重装会重建系统盘并清空盘内全部数据；原 UUID、MAC 地址、网桥及 IP 绑定将保留。" />
        {canReadImages
            ? <Field label="目标镜像版本" htmlFor="reinstall-image"><Select id="reinstall-image" style={{ width: '100%' }} value={imageVersionId || undefined} disabled={busy || catalog.loading} placeholder={catalog.loading ? '正在加载镜像…' : '选择节点 Ready 镜像'} optionList={(catalog.data || []).map(image => ({ label: `${image.name} · ${image.versionId.slice(0, 8)}`, value: image.versionId }))} onChange={value => setImageVersionId(String(value))} /></Field>
            : <Field label="镜像版本 ID" htmlFor="reinstall-image-id"><Input id="reinstall-image-id" value={imageVersionId} disabled={busy} onChange={setImageVersionId} /></Field>}
        <Field label="Cloud-Init 登录用户" htmlFor="reinstall-user"><Input id="reinstall-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label="SSH 公钥（每行一个）" htmlFor="reinstall-ssh"><TextArea id="reinstall-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
        <div className="checkbox-stack">
            <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>若正在运行，先强制断电</Checkbox>
            <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>重装完成后自动开机</Checkbox>
            <Checkbox checked={resetNvram} disabled={busy} onChange={event => setResetNvram(Boolean(event.target.checked))}>同时重置 UEFI NVRAM</Checkbox>
        </div>
        <Field label={`输入 ${vm.name} 以确认重装`} htmlFor="reinstall-confirm"><Input id="reinstall-confirm" value={confirmation} disabled={busy} onChange={setConfirmation} autoComplete="off" /></Field>
    </ActionDialog>;
}

function HardwareDialog({ api, node, vm, current, onCancel, onSaved }: { api: ApiClient; node: string; vm: Vm; current: import('../types').VmHardwareOptions; onCancel: () => void; onSaved: () => void }) {
    const [bootOrder, setBootOrder] = useState(current.bootOrder.join(','));
    const [machineType, setMachineType] = useState(current.machineType);
    const [bios, setBios] = useState(current.bios);
    const [cpuMode, setCpuMode] = useState(current.cpuMode);
    const [cpuModel, setCpuModel] = useState(current.cpuModel);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);

    async function submit() {
        if (sending.current) return;
        const parsedBoot = bootOrder.split(',').map(item => item.trim()).filter(Boolean);
        sending.current = true; setBusy(true); setError('');
        try {
            await api.updateHardwareOptions(node, vm.name, {
                expectedUuid: vm.uuid,
                expectedRevision: current.revision,
                bootOrder: parsedBoot,
                machineType,
                bios,
                cpuMode,
                ...(cpuMode === 'custom' ? { cpuModel: cpuModel.trim() } : {}),
            });
            Toast.success('硬件与启动选项已更新，冷重启后生效。');
            onSaved();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false; setBusy(false);
        }
    }

    return <ActionDialog visible title={`启动与硬件选项 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="保存配置">
        <Field label="启动顺序（逗号分隔：hd, cdrom, network）" htmlFor="hw-boot"><Input id="hw-boot" value={bootOrder} disabled={busy} onChange={setBootOrder} placeholder="hd,cdrom,network" /></Field>
        <div className="form-grid">
            <Field label="机型" htmlFor="hw-machine"><Select id="hw-machine" style={{ width: '100%' }} value={machineType} disabled={busy} onChange={value => setMachineType(String(value))} optionList={[{ label: 'q35（推荐）', value: 'q35' }, { label: 'pc (i440fx)', value: 'pc' }]} /></Field>
            <Field label="BIOS 固件" htmlFor="hw-bios"><Select id="hw-bios" style={{ width: '100%' }} value={bios} disabled={busy} onChange={value => setBios(String(value))} optionList={[{ label: 'OVMF (UEFI)', value: 'ovmf' }, { label: 'SeaBIOS', value: 'seabios' }]} /></Field>
        </div>
        <Field label="CPU 模式" htmlFor="hw-cpu-mode"><Select id="hw-cpu-mode" style={{ width: '100%' }} value={cpuMode} disabled={busy} onChange={value => setCpuMode(String(value))} optionList={[{ label: 'host-passthrough', value: 'host-passthrough' }, { label: 'host-model', value: 'host-model' }, { label: 'custom（指定型号）', value: 'custom' }]} /></Field>
        {cpuMode === 'custom' && <Field label="CPU 型号" htmlFor="hw-cpu-model"><Input id="hw-cpu-model" value={cpuModel} disabled={busy} onChange={setCpuModel} placeholder="例如 Skylake-Server" /></Field>}
    </ActionDialog>;
}

function CloneDialog({ api, node, vm, isTemplate, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; isTemplate: boolean; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const [targetName, setTargetName] = useState(`${vm.name}-clone`);
    const [linked, setLinked] = useState(isTemplate);
    const [bridgeName, setBridgeName] = useState('');
    const [userName, setUserName] = useState('cloud');
    const [sshKeys, setSshKeys] = useState('');
    const [start, setStart] = useState(false);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);
    const intent = useIntentKey();

    async function submit() {
        if (sending.current) return;
        const keys = sshKeys.split('\n').map(line => line.trim()).filter(Boolean);
        if (!targetName.trim()) { setError('请输入目标虚拟机名称。'); return; }
        if (!keys.length) { setError('请至少提供一个 SSH 公钥。'); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            const body = {
                sourceExpectedUuid: vm.uuid,
                targetName: targetName.trim(),
                linked,
                bridgeName: bridgeName.trim(),
                macAddress: '',
                memoryMiB: vm.memoryMiB,
                virtualCpuCount: vm.virtualCpuCount,
                start,
                cloudInit: { userName: userName.trim(), sshAuthorizedKeys: keys, ipv4Address: 'dhcp', ipv4Gateway: null, dnsServers: [], searchDomain: '' },
            };
            const reply = await api.cloneVm(node, vm.name, body, intent.key({ node, source: vm.name, ...body }));
            intent.reset();
            onAccepted(reply);
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false; setBusy(false);
        }
    }

    return <ActionDialog visible title={`克隆虚拟机 · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="开始克隆">
        <Field label="目标虚拟机名称" htmlFor="clone-target"><Input id="clone-target" value={targetName} disabled={busy} onChange={setTargetName} /></Field>
        <Field label="网桥（留空继承源虚拟机网桥）" htmlFor="clone-bridge"><Input id="clone-bridge" value={bridgeName} disabled={busy} onChange={setBridgeName} placeholder="留空自动继承" /></Field>
        <Field label="Cloud-Init 用户" htmlFor="clone-user"><Input id="clone-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label="SSH 公钥（每行一个）" htmlFor="clone-ssh"><TextArea id="clone-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
        <div className="checkbox-stack">
            <Checkbox checked={linked} disabled={busy || !isTemplate} onChange={event => setLinked(Boolean(event.target.checked))}>链接克隆（仅源为受管模板时可用）</Checkbox>
            <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>克隆完成后立即启动</Checkbox>
        </div>
    </ActionDialog>;
}

function CloudInitDialog({ api, node, vm, onCancel, onSaved }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onSaved: () => void }) {
    const [userName, setUserName] = useState('cloud');
    const [sshKeys, setSshKeys] = useState('');
    const [ipv4Address, setIpv4Address] = useState('dhcp');
    const [ipv4Gateway, setIpv4Gateway] = useState('');
    const [dnsServers, setDnsServers] = useState('');
    const [searchDomain, setSearchDomain] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    const sending = useRef(false);

    async function submit() {
        if (sending.current) return;
        const keys = sshKeys.split('\n').map(line => line.trim()).filter(Boolean);
        if (!keys.length) { setError('请至少提供一个 SSH 公钥。'); return; }
        sending.current = true; setBusy(true); setError('');
        try {
            await api.updateCloudInit(node, vm.name, {
                expectedUuid: vm.uuid,
                cloudInit: {
                    userName: userName.trim(),
                    sshAuthorizedKeys: keys,
                    ipv4Address: ipv4Address.trim() || 'dhcp',
                    ipv4Gateway: ipv4Gateway.trim() || null,
                    dnsServers: dnsServers.split(',').map(s => s.trim()).filter(Boolean),
                    searchDomain: searchDomain.trim(),
                },
            });
            Toast.success('Cloud-Init seed ISO 已重新生成。');
            onSaved();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false; setBusy(false);
        }
    }

    return <ActionDialog visible title={`更新 Cloud-Init · ${vm.name}`} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText="重新生成 Seed">
        <Field label="登录用户" htmlFor="ci-user"><Input id="ci-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label="IPv4（dhcp 或 CIDR）" htmlFor="ci-ip"><Input id="ci-ip" value={ipv4Address} disabled={busy} onChange={setIpv4Address} /></Field>
        <div className="form-grid">
            <Field label="网关（可选）" htmlFor="ci-gw"><Input id="ci-gw" value={ipv4Gateway} disabled={busy} onChange={setIpv4Gateway} /></Field>
            <Field label="DNS（逗号分隔，可选）" htmlFor="ci-dns"><Input id="ci-dns" value={dnsServers} disabled={busy} onChange={setDnsServers} /></Field>
        </div>
        <Field label="搜索域（可选）" htmlFor="ci-domain"><Input id="ci-domain" value={searchDomain} disabled={busy} onChange={setSearchDomain} /></Field>
        <Field label="SSH 公钥（每行一个）" htmlFor="ci-ssh"><TextArea id="ci-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
    </ActionDialog>;
}
