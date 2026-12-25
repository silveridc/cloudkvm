import { useCallback, useState } from 'react';
import { Banner, Button, Input, InputNumber, Select, TabPane, Tabs, Table, Tag, Toast } from '../semi';
import { IconDelete, IconKey, IconPlus, IconSafeStroked, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import type { AdminActor } from '../resource-types';
import type { AlertEvent, AlertRule, ApiToken, IssuedApiToken, TotpEnable, TotpSetup } from '../types';
import { ActionDialog, ErrorNotice, Field, LoadingPanel, RefreshButton } from '../components';
import { CopyValue } from '../CopyValue';
import { formatDate } from '../format';
import { useResource } from '../hooks';

interface OpsSecurityPageProps {
    api: ApiClient;
    actor: AdminActor;
}

export default function OpsSecurityPage({ api, actor }: OpsSecurityPageProps) {
    const canReadAlerts = hasPermission(actor, 'alerts.read');
    const canManageAlerts = hasPermission(actor, 'alerts.manage');

    const loadRules = useCallback((signal: AbortSignal) => api.alertRules(signal), [api]);
    const loadEvents = useCallback((signal: AbortSignal) => api.alertEvents(signal), [api]);
    const loadTokens = useCallback((signal: AbortSignal) => api.apiTokens(signal), [api]);
    const loadTotp = useCallback((signal: AbortSignal) => api.totpStatus(signal), [api]);

    const rules = useResource(loadRules, 0, canReadAlerts);
    const events = useResource(loadEvents, 15_000, canReadAlerts);
    const tokens = useResource(loadTokens, 0, true);
    const totp = useResource(loadTotp, 0, true);

    const [ruleOpen, setRuleOpen] = useState(false);
    const [tokenOpen, setTokenOpen] = useState(false);
    const [issuedToken, setIssuedToken] = useState<IssuedApiToken>();
    const [totpSetup, setTotpSetup] = useState<TotpSetup>();
    const [totpCode, setTotpCode] = useState('');
    const [totpEnabled, setTotpEnabled] = useState<TotpEnable>();
    const [disableCode, setDisableCode] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');

    async function removeRule(id: string) {
        setError('');
        try { await api.deleteAlertRule(id); Toast.success('告警规则已删除'); rules.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function revokeToken(id: string) {
        setError('');
        try { await api.revokeApiToken(id); Toast.success('API 令牌已吊销'); tokens.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function startTotpSetup() {
        setBusy(true); setError(''); setTotpEnabled(undefined);
        try { setTotpSetup(await api.setupTotp()); totp.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    async function confirmTotpEnable() {
        setBusy(true); setError('');
        try {
            const reply = await api.enableTotp(totpCode.trim());
            setTotpEnabled(reply);
            setTotpSetup(undefined);
            setTotpCode('');
            Toast.success('TOTP 两步验证已启用');
            totp.refresh();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    async function confirmTotpDisable() {
        setBusy(true); setError('');
        try {
            await api.disableTotp(disableCode.trim());
            setDisableCode('');
            setTotpEnabled(undefined);
            Toast.success('TOTP 两步验证已关闭');
            totp.refresh();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>告警与安全凭据</h1>
                <p className="muted">管理阈值告警规则、个人自动化 API Token（最小权限）与可选 TOTP 两步验证。</p>
            </div>
        </div>
        <ErrorNotice message={error} />
        <Tabs type="line" defaultActiveKey={canReadAlerts ? 'alerts' : 'tokens'} tabPaneMotion={false}>
            {canReadAlerts && <TabPane tab="阈值告警" itemKey="alerts">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>告警规则</h2>
                            <div className="heading-actions">
                                {canManageAlerts && <Button theme="solid" icon={<IconPlus />} onClick={() => setRuleOpen(true)}>新建规则</Button>}
                                <RefreshButton loading={rules.loading} onClick={rules.refresh} />
                            </div>
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={rules.error} />
                            {rules.loading && !rules.data ? <LoadingPanel /> : (
                                <Table<AlertRule>
                                    rowKey="id"
                                    size="small"
                                    pagination={false}
                                    dataSource={rules.data ?? []}
                                    empty={<span className="muted">暂无告警规则</span>}
                                    columns={[
                                        { title: '名称', dataIndex: 'name' },
                                        { title: '指标', dataIndex: 'metric', render: (v: string) => <Tag size="small">{v}</Tag> },
                                        { title: '阈值', dataIndex: 'threshold', render: (v: number, row?: AlertRule) => row?.metric === 'offline' ? '离线触发' : `${v}%` },
                                        { title: '节点过滤', dataIndex: 'nodeFilter', render: (v: string) => v || '全部节点' },
                                        { title: 'Webhook', dataIndex: 'hasWebhook', render: (v: boolean) => v ? '已配置' : '无' },
                                        {
                                            title: '操作',
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: AlertRule) => row && canManageAlerts ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeRule(row.id); }}>删除</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>告警事件</h2>
                            <RefreshButton loading={events.loading} onClick={events.refresh} />
                        </div>
                        <div className="panel-body">
                            <ErrorNotice message={events.error} />
                            {events.loading && !events.data ? <LoadingPanel /> : (
                                <Table<AlertEvent>
                                    rowKey="id"
                                    size="small"
                                    pagination={{ pageSize: 10 }}
                                    dataSource={events.data ?? []}
                                    empty={<span className="muted">暂无告警记录</span>}
                                    columns={[
                                        { title: '规则', dataIndex: 'ruleName' },
                                        { title: '节点', dataIndex: 'nodeName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: '指标', dataIndex: 'metric' },
                                        { title: '当前值', dataIndex: 'observedValue' },
                                        { title: '状态', dataIndex: 'state', render: (v: string) => <Tag size="small" color={v === 'firing' ? 'red' : 'green'}>{v === 'firing' ? '触发中' : '已恢复'}</Tag> },
                                        { title: '触发时间', dataIndex: 'triggeredAt', render: (v: string) => formatDate(v) },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>}

            <TabPane tab="API 自动化令牌" itemKey="tokens">
                <section className="panel">
                    <div className="panel-heading">
                        <h2><span className="panel-title-icon"><IconKey aria-hidden="true" /></span>我的 API Token</h2>
                        <div className="heading-actions">
                            <Button theme="solid" icon={<IconPlus />} onClick={() => setTokenOpen(true)}>签发令牌</Button>
                            <RefreshButton loading={tokens.loading} onClick={tokens.refresh} />
                        </div>
                    </div>
                    <div className="panel-body page-stack">
                        {issuedToken && <Banner
                            type="warning"
                            fullMode={false}
                            description={<div>
                                <strong>新令牌仅展示一次，请立即保存：</strong>
                                <div className="mono" style={{ marginTop: 6 }}><CopyValue value={issuedToken.plainTextToken} label="API Token" /></div>
                            </div>}
                        />}
                        <ErrorNotice message={tokens.error} />
                        {tokens.loading && !tokens.data ? <LoadingPanel /> : (
                            <Table<ApiToken>
                                rowKey="id"
                                size="small"
                                pagination={false}
                                dataSource={tokens.data ?? []}
                                empty={<span className="muted">暂未签发 API 令牌</span>}
                                columns={[
                                    { title: '名称', dataIndex: 'name' },
                                    { title: '前缀', dataIndex: 'prefix', render: (v: string) => <span className="mono">{v}…</span> },
                                    { title: '状态', dataIndex: 'revoked', render: (v: boolean) => <Tag size="small" color={v ? 'grey' : 'green'}>{v ? '已吊销' : '有效'}</Tag> },
                                    { title: '过期时间', dataIndex: 'expiresAt', render: (v: string) => formatDate(v) },
                                    { title: '最近使用', dataIndex: 'lastUsedAt', render: (v?: string | null) => v ? formatDate(v) : '未使用' },
                                    {
                                        title: '操作',
                                        key: 'actions',
                                        width: 100,
                                        render: (_: unknown, row?: ApiToken) => row && !row.revoked ? <Button size="small" type="danger" onClick={() => { void revokeToken(row.id); }}>吊销</Button> : <span className="muted">—</span>,
                                    },
                                ]}
                            />
                        )}
                    </div>
                </section>
            </TabPane>

            <TabPane tab="TOTP 两步验证" itemKey="totp">
                <section className="panel">
                    <div className="panel-heading">
                        <h2><span className="panel-title-icon"><IconSafeStroked aria-hidden="true" /></span>TOTP 2FA（RFC 6238）</h2>
                        <RefreshButton loading={totp.loading} onClick={totp.refresh} />
                    </div>
                    <div className="panel-body page-stack">
                        <ErrorNotice message={totp.error} />
                        <p>当前状态：{totp.data?.enabled ? <Tag color="green">已启用（剩余恢复码 {totp.data.recoveryCodesRemaining}）</Tag> : <Tag color="grey">未启用</Tag>}</p>
                        {!totp.data?.enabled && !totpSetup && <Button theme="solid" loading={busy} onClick={() => { void startTotpSetup(); }}>生成密钥并绑定</Button>}
                        {totpSetup && <div className="page-stack">
                            <Banner type="info" fullMode={false} closeIcon={null} description={<div>
                                <div>请将以下 Base32 密钥录入验证器 App：</div>
                                <div className="mono" style={{ marginTop: 4 }}><CopyValue value={totpSetup.secretBase32} label="TOTP 密钥" /></div>
                                <div className="mono" style={{ marginTop: 4, fontSize: 12 }}><CopyValue value={totpSetup.otpAuthUri} label="otpauth URI" /></div>
                            </div>} />
                            <div className="table-actions">
                                <Input value={totpCode} maxLength={6} placeholder="输入 6 位动态码" style={{ width: 180 }} onChange={setTotpCode} />
                                <Button theme="solid" loading={busy} onClick={() => { void confirmTotpEnable(); }}>验证并启用</Button>
                            </div>
                        </div>}
                        {totpEnabled && <Banner type="warning" fullMode={false} description={<div>
                            <strong>请保存以下一次性恢复码（仅展示一次）：</strong>
                            <div className="mono" style={{ marginTop: 6 }}>{totpEnabled.recoveryCodes.join('  ')}</div>
                        </div>} />}
                        {totp.data?.enabled && <div className="table-actions">
                            <Input value={disableCode} placeholder="输入动态码或恢复码" style={{ width: 220 }} onChange={setDisableCode} />
                            <Button type="danger" loading={busy} onClick={() => { void confirmTotpDisable(); }}>关闭 2FA</Button>
                        </div>}
                    </div>
                </section>
            </TabPane>
        </Tabs>

        {ruleOpen && <CreateAlertRuleDialog api={api} onClose={() => setRuleOpen(false)} onDone={() => { setRuleOpen(false); rules.refresh(); }} />}
        {tokenOpen && <CreateTokenDialog api={api} onClose={() => setTokenOpen(false)} onIssued={reply => { setTokenOpen(false); setIssuedToken(reply); tokens.refresh(); }} />}
    </div>;
}

function CreateAlertRuleDialog({ api, onClose, onDone }: { api: ApiClient; onClose: () => void; onDone: () => void }) {
    const [name, setName] = useState('');
    const [metric, setMetric] = useState('cpu');
    const [threshold, setThreshold] = useState<number | string>(85);
    const [nodeFilter, setNodeFilter] = useState('');
    const [webhookUrl, setWebhookUrl] = useState('');
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try {
            await api.createAlertRule({ name: name.trim(), metric, threshold: Number(threshold) || 85, nodeFilter: nodeFilter.trim() || undefined, webhookUrl: webhookUrl.trim() || undefined, enabled: true });
            Toast.success('告警规则已创建');
            onDone();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title="新建阈值告警规则" busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认创建">
        <Field label="规则名称" htmlFor="alert-name"><Input id="alert-name" value={name} maxLength={64} onChange={setName} /></Field>
        <Field label="监控指标" htmlFor="alert-metric"><Select id="alert-metric" value={metric} style={{ width: '100%' }} optionList={[{ label: 'CPU 使用率 (%)', value: 'cpu' }, { label: '内存使用率 (%)', value: 'memory' }, { label: '磁盘使用率 (%)', value: 'disk' }, { label: '节点离线', value: 'offline' }]} onSelect={v => setMetric(String(v))} /></Field>
        {metric !== 'offline' && <Field label="触发阈值 (%)" htmlFor="alert-threshold"><InputNumber id="alert-threshold" min={1} max={100} value={threshold} onChange={setThreshold} /></Field>}
        <Field label="节点名称过滤（可选）" htmlFor="alert-node"><Input id="alert-node" value={nodeFilter} placeholder="留空监控全部节点" onChange={setNodeFilter} /></Field>
        <Field label="Webhook URL（可选）" htmlFor="alert-webhook"><Input id="alert-webhook" value={webhookUrl} placeholder="https://..." onChange={setWebhookUrl} /></Field>
    </ActionDialog>;
}

function CreateTokenDialog({ api, onClose, onIssued }: { api: ApiClient; onClose: () => void; onIssued: (reply: IssuedApiToken) => void }) {
    const [name, setName] = useState('');
    const [expiresInDays, setExpiresInDays] = useState<number | string>(30);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try {
            const reply = await api.createApiToken({ name: name.trim(), expiresInDays: Number(expiresInDays) || 30 });
            Toast.success('API Token 已签发');
            onIssued(reply);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title="签发 API Token" busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText="确认签发">
        <Banner type="info" fullMode={false} closeIcon={null} description="签发的令牌继承你当前权限的子集，且明文仅显示一次。请勿提交到代码仓库。" />
        <Field label="令牌名称" htmlFor="token-name"><Input id="token-name" value={name} maxLength={64} placeholder="如 ci-automation" onChange={setName} /></Field>
        <Field label="有效天数 (1–365)" htmlFor="token-days"><InputNumber id="token-days" min={1} max={365} precision={0} value={expiresInDays} onChange={setExpiresInDays} /></Field>
    </ActionDialog>;
}
