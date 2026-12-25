import { useCallback, useState } from 'react';
import { Banner, Button, Input, InputNumber, Select, TabPane, Tabs, Table, Tag, Toast } from '../semi';
import { IconDelete, IconKey, IconPlus, IconSafeStroked, IconShield } from '@douyinfe/semi-icons';
import type { ApiClient } from '../api';
import { errorMessage, hasPermission } from '../api';
import { useI18n } from '../i18n';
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
    const { locale, t } = useI18n();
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
        try { await api.deleteAlertRule(id); Toast.success(t('opsSecurity.ruleDeleted')); rules.refresh(); }
        catch (reason) { setError(errorMessage(reason)); }
    }

    async function revokeToken(id: string) {
        setError('');
        try { await api.revokeApiToken(id); Toast.success(t('opsSecurity.tokenRevoked')); tokens.refresh(); }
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
            Toast.success(t('opsSecurity.totpEnabledToast'));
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
            Toast.success(t('opsSecurity.totpDisabledToast'));
            totp.refresh();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }

    return <div className="page-stack">
        <div className="section-heading">
            <div>
                <h1>{t('opsSecurity.title')}</h1>
                <p className="muted">{t('opsSecurity.subtitle')}</p>
            </div>
        </div>
        <ErrorNotice message={error} />
        <Tabs type="line" defaultActiveKey={canReadAlerts ? 'alerts' : 'tokens'} tabPaneMotion={false}>
            {canReadAlerts && <TabPane tab={t('opsSecurity.tabAlerts')} itemKey="alerts">
                <div className="page-stack">
                    <section className="panel">
                        <div className="panel-heading">
                            <h2><span className="panel-title-icon"><IconShield aria-hidden="true" /></span>{t('opsSecurity.alertRules')}</h2>
                            <div className="heading-actions">
                                {canManageAlerts && <Button theme="solid" icon={<IconPlus />} onClick={() => setRuleOpen(true)}>{t('opsSecurity.newRule')}</Button>}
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
                                    empty={<span className="muted">{t('opsSecurity.noRules')}</span>}
                                    columns={[
                                        { title: t('opsSecurity.colName'), dataIndex: 'name' },
                                        { title: t('opsSecurity.colMetric'), dataIndex: 'metric', render: (v: string) => <Tag size="small">{v}</Tag> },
                                        { title: t('opsSecurity.colThreshold'), dataIndex: 'threshold', render: (v: number, row?: AlertRule) => row?.metric === 'offline' ? t('opsSecurity.offlineTrigger') : `${v}%` },
                                        { title: t('opsSecurity.colNodeFilter'), dataIndex: 'nodeFilter', render: (v: string) => v || t('common.allNodes') },
                                        { title: 'Webhook', dataIndex: 'hasWebhook', render: (v: boolean) => v ? t('common.configured') : t('common.none') },
                                        {
                                            title: t('opsSecurity.colActions'),
                                            key: 'actions',
                                            width: 100,
                                            render: (_: unknown, row?: AlertRule) => row && canManageAlerts ? <Button size="small" type="danger" icon={<IconDelete />} onClick={() => { void removeRule(row.id); }}>{t('common.delete')}</Button> : <span className="muted">—</span>,
                                        },
                                    ]}
                                />
                            )}
                        </div>
                    </section>

                    <section className="panel">
                        <div className="panel-heading">
                            <h2>{t('opsSecurity.alertEvents')}</h2>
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
                                    empty={<span className="muted">{t('opsSecurity.noEvents')}</span>}
                                    columns={[
                                        { title: t('opsSecurity.colRule'), dataIndex: 'ruleName' },
                                        { title: t('opsSecurity.colNode'), dataIndex: 'nodeName', render: (v: string) => <span className="mono">{v}</span> },
                                        { title: t('opsSecurity.colMetric'), dataIndex: 'metric' },
                                        { title: t('opsSecurity.colObservedValue'), dataIndex: 'observedValue' },
                                        { title: t('opsSecurity.colState'), dataIndex: 'state', render: (v: string) => <Tag size="small" color={v === 'firing' ? 'red' : 'green'}>{v === 'firing' ? t('opsSecurity.firing') : t('opsSecurity.resolved')}</Tag> },
                                        { title: t('opsSecurity.colTriggeredAt'), dataIndex: 'triggeredAt', render: (v: string) => formatDate(v, locale) },
                                    ]}
                                />
                            )}
                        </div>
                    </section>
                </div>
            </TabPane>}

            <TabPane tab={t('opsSecurity.tabTokens')} itemKey="tokens">
                <section className="panel">
                    <div className="panel-heading">
                        <h2><span className="panel-title-icon"><IconKey aria-hidden="true" /></span>{t('opsSecurity.myTokens')}</h2>
                        <div className="heading-actions">
                            <Button theme="solid" icon={<IconPlus />} onClick={() => setTokenOpen(true)}>{t('opsSecurity.issueToken')}</Button>
                            <RefreshButton loading={tokens.loading} onClick={tokens.refresh} />
                        </div>
                    </div>
                    <div className="panel-body page-stack">
                        {issuedToken && <Banner
                            type="warning"
                            fullMode={false}
                            description={<div>
                                <strong>{t('opsSecurity.tokenOnceBanner')}</strong>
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
                                empty={<span className="muted">{t('opsSecurity.noTokens')}</span>}
                                columns={[
                                    { title: t('opsSecurity.colName'), dataIndex: 'name' },
                                    { title: t('opsSecurity.colPrefix'), dataIndex: 'prefix', render: (v: string) => <span className="mono">{v}…</span> },
                                    { title: t('opsSecurity.colState'), dataIndex: 'revoked', render: (v: boolean) => <Tag size="small" color={v ? 'grey' : 'green'}>{v ? t('common.revoked') : t('common.active')}</Tag> },
                                    { title: t('opsSecurity.colExpiresAt'), dataIndex: 'expiresAt', render: (v: string) => formatDate(v, locale) },
                                    { title: t('opsSecurity.colLastUsedAt'), dataIndex: 'lastUsedAt', render: (v?: string | null) => v ? formatDate(v, locale) : t('common.unused') },
                                    {
                                        title: t('opsSecurity.colActions'),
                                        key: 'actions',
                                        width: 100,
                                        render: (_: unknown, row?: ApiToken) => row && !row.revoked ? <Button size="small" type="danger" onClick={() => { void revokeToken(row.id); }}>{t('opsSecurity.revoke')}</Button> : <span className="muted">—</span>,
                                    },
                                ]}
                            />
                        )}
                    </div>
                </section>
            </TabPane>

            <TabPane tab={t('opsSecurity.tabTotp')} itemKey="totp">
                <section className="panel">
                    <div className="panel-heading">
                        <h2><span className="panel-title-icon"><IconSafeStroked aria-hidden="true" /></span>TOTP 2FA（RFC 6238）</h2>
                        <RefreshButton loading={totp.loading} onClick={totp.refresh} />
                    </div>
                    <div className="panel-body page-stack">
                        <ErrorNotice message={totp.error} />
                        <p>{t('opsSecurity.totpStatusLabel')}{totp.data?.enabled ? <Tag color="green">{t('opsSecurity.totpEnabledStatus', { count: totp.data.recoveryCodesRemaining })}</Tag> : <Tag color="grey">{t('common.notEnabled')}</Tag>}</p>
                        {!totp.data?.enabled && !totpSetup && <Button theme="solid" loading={busy} onClick={() => { void startTotpSetup(); }}>{t('opsSecurity.totpSetupBtn')}</Button>}
                        {totpSetup && <div className="page-stack">
                            <Banner type="info" fullMode={false} closeIcon={null} description={<div>
                                <div>{t('opsSecurity.totpSetupHint')}</div>
                                <div className="mono" style={{ marginTop: 4 }}><CopyValue value={totpSetup.secretBase32} label={t('opsSecurity.totpSecretLabel')} /></div>
                                <div className="mono" style={{ marginTop: 4, fontSize: 12 }}><CopyValue value={totpSetup.otpAuthUri} label="otpauth URI" /></div>
                            </div>} />
                            <div className="table-actions">
                                <Input value={totpCode} maxLength={6} placeholder={t('opsSecurity.totpCodePlaceholder')} style={{ width: 180 }} onChange={setTotpCode} />
                                <Button theme="solid" loading={busy} onClick={() => { void confirmTotpEnable(); }}>{t('opsSecurity.totpEnableBtn')}</Button>
                            </div>
                        </div>}
                        {totpEnabled && <Banner type="warning" fullMode={false} description={<div>
                            <strong>{t('opsSecurity.totpRecoveryBanner')}</strong>
                            <div className="mono" style={{ marginTop: 6 }}>{totpEnabled.recoveryCodes.join('  ')}</div>
                        </div>} />}
                        {totp.data?.enabled && <div className="table-actions">
                            <Input value={disableCode} placeholder={t('opsSecurity.totpDisablePlaceholder')} style={{ width: 220 }} onChange={setDisableCode} />
                            <Button type="danger" loading={busy} onClick={() => { void confirmTotpDisable(); }}>{t('opsSecurity.totpDisableBtn')}</Button>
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
    const { t } = useI18n();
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
            Toast.success(t('opsSecurity.ruleCreated'));
            onDone();
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('opsSecurity.dialogRuleTitle')} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('opsSecurity.dialogRuleSubmit')}>
        <Field label={t('opsSecurity.fieldRuleName')} htmlFor="alert-name"><Input id="alert-name" value={name} maxLength={64} onChange={setName} /></Field>
        <Field label={t('opsSecurity.fieldMetric')} htmlFor="alert-metric"><Select id="alert-metric" value={metric} style={{ width: '100%' }} optionList={[{ label: t('opsSecurity.metricCpu'), value: 'cpu' }, { label: t('opsSecurity.metricMemory'), value: 'memory' }, { label: t('opsSecurity.metricDisk'), value: 'disk' }, { label: t('opsSecurity.metricOffline'), value: 'offline' }]} onSelect={v => setMetric(String(v))} /></Field>
        {metric !== 'offline' && <Field label={t('opsSecurity.fieldThreshold')} htmlFor="alert-threshold"><InputNumber id="alert-threshold" min={1} max={100} value={threshold} onChange={setThreshold} /></Field>}
        <Field label={t('opsSecurity.fieldNodeFilter')} htmlFor="alert-node"><Input id="alert-node" value={nodeFilter} placeholder={t('opsSecurity.fieldNodeFilterPlaceholder')} onChange={setNodeFilter} /></Field>
        <Field label={t('opsSecurity.fieldWebhook')} htmlFor="alert-webhook"><Input id="alert-webhook" value={webhookUrl} placeholder="https://..." onChange={setWebhookUrl} /></Field>
    </ActionDialog>;
}

function CreateTokenDialog({ api, onClose, onIssued }: { api: ApiClient; onClose: () => void; onIssued: (reply: IssuedApiToken) => void }) {
    const { t } = useI18n();
    const [name, setName] = useState('');
    const [expiresInDays, setExpiresInDays] = useState<number | string>(30);
    const [busy, setBusy] = useState(false);
    const [error, setError] = useState('');
    async function submit() {
        setBusy(true); setError('');
        try {
            const reply = await api.createApiToken({ name: name.trim(), expiresInDays: Number(expiresInDays) || 30 });
            Toast.success(t('opsSecurity.tokenIssued'));
            onIssued(reply);
        } catch (reason) { setError(errorMessage(reason)); }
        finally { setBusy(false); }
    }
    return <ActionDialog visible title={t('opsSecurity.dialogTokenTitle')} busy={busy} error={error} onCancel={onClose} onSubmit={() => { void submit(); }} submitText={t('opsSecurity.dialogTokenSubmit')}>
        <Banner type="info" fullMode={false} closeIcon={null} description={t('opsSecurity.dialogTokenHint')} />
        <Field label={t('opsSecurity.fieldTokenName')} htmlFor="token-name"><Input id="token-name" value={name} maxLength={64} placeholder={t('opsSecurity.fieldTokenNamePlaceholder')} onChange={setName} /></Field>
        <Field label={t('opsSecurity.fieldTokenDays')} htmlFor="token-days"><InputNumber id="token-days" min={1} max={365} precision={0} value={expiresInDays} onChange={setExpiresInDays} /></Field>
    </ActionDialog>;
}
