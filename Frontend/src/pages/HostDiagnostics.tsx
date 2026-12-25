import { useCallback, useState } from 'react';
import type { ApiClient } from '../api';
import { errorMessage } from '../api';
import { ErrorNotice, Field, LoadingPanel } from '../components';
import { formatDate, requireInteger } from '../format';
import { getHostDiagnostics } from '../maintenance-api';
import { useMaintenanceResource } from '../maintenance-hooks';
import { Banner, Button, InputNumber, SideSheet, Tag } from '../semi';
import './maintenance.css';

const units = ['libvirtd.service', 'virtqemud.service', 'virtnetworkd.service', 'websockify.service'];
const availability: Record<string, string> = { available: '可用', unavailable: '不可用', timedOut: '超时', notFound: '未安装' };
const categories = ['critical', 'error', 'warning', 'notice', 'info', 'debug', 'unknown'];
function status(value: string) { return availability[value] || '未知 / 不可用'; }
type Props = { api: ApiClient; node: string; onClose: () => void };

export default function HostDiagnostics(props: Props) {
    return <DiagnosticsSheet key={props.node} {...props} />;
}

function DiagnosticsSheet({ api, node, onClose }: Props) {
    const [minutes, setMinutes] = useState<number | string>(15);
    const [lines, setLines] = useState<number | string>(100);
    const [query, setQuery] = useState({ minutes: 15, lines: 100 });
    const [error, setError] = useState('');
    const load = useCallback((signal: AbortSignal) => getHostDiagnostics(api, node, query.minutes, query.lines, signal), [api, node, query]);
    const resource = useMaintenanceResource(load);
    function refresh() {
        try {
            setQuery({ minutes: requireInteger(minutes, '时间范围', 1, 60), lines: requireInteger(lines, '日志条数', 1, 200) });
            setError('');
        } catch (reason) { setError(errorMessage(reason)); }
    }
    const data = resource.data;
    const journal = data?.journal.filter(entry => units.includes(entry.unit)).slice(0, data.lines) || [];
    return <SideSheet visible className="maintenance-diagnostics-sheet" title={'宿主诊断 · ' + node} width="min(840px, 100%)" bodyStyle={{ padding: 16 }} motion={false} onCancel={onClose}>
        <div className="maintenance-panel maintenance-diagnostics page-stack" aria-label="宿主诊断">
            <p className="maintenance-note">仅显示固定服务状态与日志分类，不包含日志正文。不可用、超时或未安装不代表健康。</p>
            <div className="maintenance-diagnostics-query">
                <Field label="时间范围（分钟）" htmlFor="diagnostics-minutes"><InputNumber id="diagnostics-minutes" min={1} max={60} precision={0} value={minutes} onChange={setMinutes} /></Field>
                <Field label="日志条数" htmlFor="diagnostics-lines"><InputNumber id="diagnostics-lines" min={1} max={200} precision={0} value={lines} onChange={setLines} /></Field>
                <Button theme="solid" loading={resource.loading} onClick={refresh}>读取宿主诊断</Button>
            </div>
            <ErrorNotice message={error || resource.error} />
            {resource.loading && <LoadingPanel />}
            {data && <>
                <dl className="maintenance-grid maintenance-diagnostics-summary">
                    <div><dt>观测时间</dt><dd>{formatDate(data.observedAt)}</dd></div>
                    <div><dt>实际范围</dt><dd>{data.minutes} 分钟 / 最多 {data.lines} 条</dd></div>
                    <div><dt>systemd 采集</dt><dd><Tag color={data.systemdStatus === 'available' ? 'grey' : 'orange'}>{status(data.systemdStatus)}</Tag></dd></div>
                    <div><dt>journal 采集</dt><dd><Tag color={data.journalStatus === 'available' ? 'grey' : 'orange'}>{status(data.journalStatus)}</Tag></dd></div>
                </dl>
                {data.truncated && <Banner type="warning" fullMode={false} closeIcon={null} description="结果已截断，仅显示本次范围内的部分记录。" />}
                <section className="maintenance-diagnostics-section"><h3>固定服务</h3>
                    <ul className="maintenance-list maintenance-unit-list">{units.map(unit => {
                        const entry = data.units.find(item => item.unit === unit);
                        return <li key={unit}><div><strong className="mono">{unit}</strong><Tag color={entry?.availability === 'available' ? 'grey' : 'orange'}>{status(entry?.availability || 'unavailable')}</Tag></div><p>{entry?.loadState || '—'} / {entry?.activeState || '—'} / {entry?.subState || '—'}</p></li>;
                    })}</ul>
                </section>
                <section className="maintenance-diagnostics-section"><h3>日志分类</h3>
                    {data.journalStatus !== 'available' ? <p>日志采集{status(data.journalStatus)}，不能据此判断没有异常。</p>
                        : !journal.length ? <p className="maintenance-note">此范围内没有返回日志分类。</p>
                        : <div className="maintenance-journal-scroll" role="region" aria-label="诊断日志分类" tabIndex={0}><ul className="maintenance-list maintenance-journal-list">{journal.map((entry, index) => <li key={index}>
                            <time>{formatDate(entry.timestamp)}</time><span className="mono">{entry.unit}</span>
                            <span>priority {entry.priority ?? '—'} · {categories.includes(entry.category) ? entry.category : 'unknown'}</span>
                        </li>)}</ul></div>}
                </section>
            </>}
        </div>
    </SideSheet>;
}
