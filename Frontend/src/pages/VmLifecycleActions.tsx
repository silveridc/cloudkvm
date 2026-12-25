import { useCallback, useRef, useState } from 'react';
import { Banner, Button, Checkbox, Input, Select, Tag, TextArea, Toast } from '../semi';
import { IconCopy, IconKey, IconRefresh, IconSetting, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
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
    const { t } = useI18n();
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
                <h2><span className="panel-title-icon"><IconKey aria-hidden="true" /></span>{t('vmLife.credTitle')}</h2>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmLife.credDesc')}</p>
                <div className="table-actions">
                    <Button theme="solid" icon={<IconKey />} disabled={!canCredentials || vm.state !== 'running'} onClick={() => setCredOpen(true)}>{t('vmLife.credBtn')}</Button>
                    {vm.state !== 'running' && <span className="muted">{t('vmLife.credRunningHint')}</span>}
                </div>
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>{t('vmLife.rescueTitle')}</h2>
                {!configOnly && <RefreshButton loading={rescue.loading} onClick={rescue.refresh} />}
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={rescue.error} />
                {configOnly ? <p className="muted">{t('vmLife.rescueConfigOnly')}</p>
                    : rescue.loading && !rescue.data ? <LoadingPanel />
                    : <>
                        <div className="table-actions">
                            <Tag color={rescue.data?.enabled ? 'orange' : 'green'}>{t(rescue.data?.enabled ? 'vmLife.rescueOn' : 'vmLife.rescueOff')}</Tag>
                            {rescue.data?.isoPath && <span className="mono muted">{rescue.data.isoPath}</span>}
                        </div>
                        <p className="muted">{t('vmLife.rescueDesc')}</p>
                        <div className="table-actions">
                            <Button theme={rescue.data?.enabled ? 'solid' : 'light'} disabled={!canRescue} onClick={() => setRescueOpen(true)}>
                                {t(rescue.data?.enabled ? 'vmLife.rescueExit' : 'vmLife.rescueEnter')}
                            </Button>
                        </div>
                    </>}
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconRefresh aria-hidden="true" /></span>{t('vmLife.reinstallTitle')}</h2>
            </div>
            <div className="panel-body page-stack">
                <p className="muted">{t('vmLife.reinstallDesc')}</p>
                {vm.fullAdopted && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmLife.reinstallAdopted')} />}
                {configOnly && <Banner type="info" fullMode={false} closeIcon={null} description={t('vmLife.reinstallConfigOnly')} />}
                <div className="table-actions">
                    <Button type="danger" icon={<IconRefresh />} disabled={!canReinstall} onClick={() => setReinstallOpen(true)}>{t('vmLife.reinstallTitle')}</Button>
                </div>
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconSetting aria-hidden="true" /></span>{t('vmLife.hwTitle')}</h2>
                <RefreshButton loading={hardware.loading} onClick={hardware.refresh} />
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={hardware.error} />
                {hardware.loading && !hardware.data ? <LoadingPanel />
                    : hardware.data ? <>
                        <dl className="detail-grid">
                            <div><dt>{t('vmLife.bootOrder')}</dt><dd className="mono">{hardware.data.bootOrder.join(' → ')}</dd></div>
                            <div><dt>{t('vmLife.machineBios')}</dt><dd>{hardware.data.machineType.toUpperCase()} / {hardware.data.bios === 'ovmf' ? 'OVMF (UEFI)' : 'SeaBIOS'}</dd></div>
                            <div><dt>{t('vmLife.cpuMode')}</dt><dd className="mono">{hardware.data.cpuMode}{hardware.data.cpuModel ? ` (${hardware.data.cpuModel})` : ''}</dd></div>
                            <div><dt>{t('vmLife.templateState')}</dt><dd><Tag color={hardware.data.isTemplate ? 'purple' : 'grey'}>{t(hardware.data.isTemplate ? 'vmLife.isTemplateTag' : 'vmLife.normalVmTag')}</Tag></dd></div>
                        </dl>
                        <div className="table-actions">
                            <Button disabled={!canConfigure} onClick={() => setHwOpen(true)}>{t('vmLife.editHwBtn')}</Button>
                            <Button disabled={!canConfigure || vm.fullAdopted} onClick={() => setCloudInitOpen(true)}>{t('vmLife.updateCiBtn')}</Button>
                        </div>
                    </> : <p className="muted">{t('vmLife.hwMissing')}</p>}
            </div>
        </section>

        <section className="panel">
            <div className="panel-heading">
                <h2><span className="panel-title-icon"><IconCopy aria-hidden="true" /></span>{t('vmLife.tplTitle')}</h2>
            </div>
            <div className="panel-body page-stack">
                <ErrorNotice message={templateError} />
                <p className="muted">{t('vmLife.tplDesc')}</p>
                <div className="table-actions">
                    <Button disabled={!canConfigure || vm.fullAdopted || vm.state !== 'shutoff' || Boolean(hardware.data?.isTemplate)} loading={templateBusy} onClick={() => { void markAsTemplate(); }}>
                        {t(hardware.data?.isTemplate ? 'vmLife.alreadyTemplate' : 'vmLife.toTemplate')}
                    </Button>
                    <Button theme="solid" icon={<IconCopy />} disabled={!canCreate || vm.state !== 'shutoff'} onClick={() => setCloneOpen(true)}>{t('vmLife.cloneBtn')}</Button>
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
    const { t } = useI18n();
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
            setError(t('vmLife.credInputRequired'));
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
                setError(t('vmLife.credAgentOffline', { state: reply.guestAgent }));
                return;
            }
            Toast.success(t('vmLife.credUpdated', { pwd: t(reply.passwordApplied ? 'vmLife.applied' : 'vmLife.unchanged'), ssh: t(reply.sshKeysApplied ? 'vmLife.applied' : 'vmLife.unchanged') }));
            onCancel();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false;
            setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmLife.credDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmLife.credDialogSubmit')}>
        <Banner type="info" fullMode={false} closeIcon={null} description={t('vmLife.credDialogHint')} />
        <Field label={t('vmLife.credUserLabel')} htmlFor="cred-user"><Input id="cred-user" value={userName} disabled={busy} onChange={setUserName} placeholder="root" autoComplete="off" /></Field>
        <Field label={t('vmLife.credPwdLabel')} htmlFor="cred-password"><Input id="cred-password" mode="password" value={password} disabled={busy} onChange={setPassword} autoComplete="new-password" placeholder={t('vmLife.credPwdPlaceholder')} /></Field>
        <Field label={t('vmLife.credSshLabel')} htmlFor="cred-ssh"><TextArea id="cred-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
    </ActionDialog>;
}

function RescueDialog({ api, node, vm, currentEnabled, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; currentEnabled: boolean; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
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

    return <ActionDialog visible title={t(enable ? 'vmLife.rescueDialogEnterTitle' : 'vmLife.rescueDialogExitTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t(enable ? 'vmLife.rescueEnter' : 'vmLife.rescueExit')}>
        <Banner type={enable ? 'warning' : 'info'} fullMode={false} closeIcon={null} description={t(enable ? 'vmLife.rescueDialogEnterWarn' : 'vmLife.rescueDialogExitWarn')} />
        <Checkbox checked={reboot} disabled={busy} onChange={event => setReboot(Boolean(event.target.checked))}>{t('vmLife.rescueRebootCheck')}</Checkbox>
    </ActionDialog>;
}

function ReinstallDialog({ api, node, vm, actor, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; actor: AdminActor; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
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
        if (confirmation !== vm.name) { setError(t('vmLife.reinstallNameMismatch')); return; }
        const keys = sshKeys.split('\n').map(line => line.trim()).filter(Boolean);
        if (!imageVersionId.trim()) { setError(t('vmLife.reinstallSelectImage')); return; }
        if (!keys.length) { setError(t('vmLife.reinstallSshRequired')); return; }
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

    return <ActionDialog visible title={t('vmLife.reinstallDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmLife.reinstallDialogSubmit')} danger>
        <Banner type="danger" fullMode={false} closeIcon={null} description={t('vmLife.reinstallBanner')} />
        {canReadImages
            ? <Field label={t('vmLife.reinstallImageLabel')} htmlFor="reinstall-image"><Select id="reinstall-image" style={{ width: '100%' }} value={imageVersionId || undefined} disabled={busy || catalog.loading} placeholder={t(catalog.loading ? 'vmLife.reinstallImageLoading' : 'vmLife.reinstallImagePlaceholder')} optionList={(catalog.data || []).map(image => ({ label: `${image.name} · ${image.versionId.slice(0, 8)}`, value: image.versionId }))} onChange={value => setImageVersionId(String(value))} /></Field>
            : <Field label={t('vmLife.reinstallImageIdLabel')} htmlFor="reinstall-image-id"><Input id="reinstall-image-id" value={imageVersionId} disabled={busy} onChange={setImageVersionId} /></Field>}
        <Field label={t('vmLife.reinstallUserLabel')} htmlFor="reinstall-user"><Input id="reinstall-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label={t('vmLife.reinstallSshLabel')} htmlFor="reinstall-ssh"><TextArea id="reinstall-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
        <div className="checkbox-stack">
            <Checkbox checked={force} disabled={busy} onChange={event => setForce(Boolean(event.target.checked))}>{t('vmDel.checkForce')}</Checkbox>
            <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>{t('vmLife.reinstallStartCheck')}</Checkbox>
            <Checkbox checked={resetNvram} disabled={busy} onChange={event => setResetNvram(Boolean(event.target.checked))}>{t('vmLife.reinstallNvramCheck')}</Checkbox>
        </div>
        <Field label={t('vmLife.reinstallConfirmLabel', { name: vm.name })} htmlFor="reinstall-confirm"><Input id="reinstall-confirm" value={confirmation} disabled={busy} onChange={setConfirmation} autoComplete="off" /></Field>
    </ActionDialog>;
}

function HardwareDialog({ api, node, vm, current, onCancel, onSaved }: { api: ApiClient; node: string; vm: Vm; current: import('../types').VmHardwareOptions; onCancel: () => void; onSaved: () => void }) {
    const { t } = useI18n();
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
            Toast.success(t('vmLife.hwUpdated'));
            onSaved();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false; setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmLife.hwDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmDetail.cfgSave')}>
        <Field label={t('vmLife.hwBootLabel')} htmlFor="hw-boot"><Input id="hw-boot" value={bootOrder} disabled={busy} onChange={setBootOrder} placeholder="hd,cdrom,network" /></Field>
        <div className="form-grid">
            <Field label={t('vmLife.hwMachineLabel')} htmlFor="hw-machine"><Select id="hw-machine" style={{ width: '100%' }} value={machineType} disabled={busy} onChange={value => setMachineType(String(value))} optionList={[{ label: t('vmLife.hwQ35'), value: 'q35' }, { label: 'pc (i440fx)', value: 'pc' }]} /></Field>
            <Field label={t('vmLife.hwBiosLabel')} htmlFor="hw-bios"><Select id="hw-bios" style={{ width: '100%' }} value={bios} disabled={busy} onChange={value => setBios(String(value))} optionList={[{ label: 'OVMF (UEFI)', value: 'ovmf' }, { label: 'SeaBIOS', value: 'seabios' }]} /></Field>
        </div>
        <Field label={t('vmLife.hwCpuModeLabel')} htmlFor="hw-cpu-mode"><Select id="hw-cpu-mode" style={{ width: '100%' }} value={cpuMode} disabled={busy} onChange={value => setCpuMode(String(value))} optionList={[{ label: 'host-passthrough', value: 'host-passthrough' }, { label: 'host-model', value: 'host-model' }, { label: t('vmLife.hwCpuCustom'), value: 'custom' }]} /></Field>
        {cpuMode === 'custom' && <Field label={t('vmLife.hwCpuModelLabel')} htmlFor="hw-cpu-model"><Input id="hw-cpu-model" value={cpuModel} disabled={busy} onChange={setCpuModel} placeholder="Skylake-Server" /></Field>}
    </ActionDialog>;
}

function CloneDialog({ api, node, vm, isTemplate, onCancel, onAccepted }: { api: ApiClient; node: string; vm: Vm; isTemplate: boolean; onCancel: () => void; onAccepted: (reply: AcceptedOperation) => void }) {
    const { t } = useI18n();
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
        if (!targetName.trim()) { setError(t('vmLife.cloneTargetRequired')); return; }
        if (!keys.length) { setError(t('vmLife.reinstallSshRequired')); return; }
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

    return <ActionDialog visible title={t('vmLife.cloneDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmLife.cloneDialogSubmit')}>
        <Field label={t('vmLife.cloneTargetLabel')} htmlFor="clone-target"><Input id="clone-target" value={targetName} disabled={busy} onChange={setTargetName} /></Field>
        <Field label={t('vmLife.cloneBridgeLabel')} htmlFor="clone-bridge"><Input id="clone-bridge" value={bridgeName} disabled={busy} onChange={setBridgeName} placeholder={t('vmLife.cloneBridgePlaceholder')} /></Field>
        <Field label={t('vmLife.cloneUserLabel')} htmlFor="clone-user"><Input id="clone-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label={t('vmLife.reinstallSshLabel')} htmlFor="clone-ssh"><TextArea id="clone-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
        <div className="checkbox-stack">
            <Checkbox checked={linked} disabled={busy || !isTemplate} onChange={event => setLinked(Boolean(event.target.checked))}>{t('vmLife.cloneLinkedCheck')}</Checkbox>
            <Checkbox checked={start} disabled={busy} onChange={event => setStart(Boolean(event.target.checked))}>{t('vmLife.cloneStartCheck')}</Checkbox>
        </div>
    </ActionDialog>;
}

function CloudInitDialog({ api, node, vm, onCancel, onSaved }: { api: ApiClient; node: string; vm: Vm; onCancel: () => void; onSaved: () => void }) {
    const { t } = useI18n();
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
        if (!keys.length) { setError(t('vmLife.reinstallSshRequired')); return; }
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
            Toast.success(t('vmLife.ciUpdated'));
            onSaved();
        } catch (reason) {
            setError(errorMessage(reason));
        } finally {
            sending.current = false; setBusy(false);
        }
    }

    return <ActionDialog visible title={t('vmLife.ciDialogTitle', { name: vm.name })} busy={busy} error={error} onCancel={onCancel} onSubmit={() => { void submit(); }} submitText={t('vmLife.ciDialogSubmit')}>
        <Field label={t('vmCreate.fieldUser')} htmlFor="ci-user"><Input id="ci-user" value={userName} disabled={busy} onChange={setUserName} /></Field>
        <Field label={t('vmLife.ciIpLabel')} htmlFor="ci-ip"><Input id="ci-ip" value={ipv4Address} disabled={busy} onChange={setIpv4Address} /></Field>
        <div className="form-grid">
            <Field label={t('vmLife.ciGwLabel')} htmlFor="ci-gw"><Input id="ci-gw" value={ipv4Gateway} disabled={busy} onChange={setIpv4Gateway} /></Field>
            <Field label={t('vmLife.ciDnsLabel')} htmlFor="ci-dns"><Input id="ci-dns" value={dnsServers} disabled={busy} onChange={setDnsServers} /></Field>
        </div>
        <Field label={t('vmCreate.fieldDomain')} htmlFor="ci-domain"><Input id="ci-domain" value={searchDomain} disabled={busy} onChange={setSearchDomain} /></Field>
        <Field label={t('vmLife.reinstallSshLabel')} htmlFor="ci-ssh"><TextArea id="ci-ssh" rows={3} value={sshKeys} disabled={busy} onChange={setSshKeys} placeholder="ssh-ed25519 AAAA..." /></Field>
    </ActionDialog>;
}
