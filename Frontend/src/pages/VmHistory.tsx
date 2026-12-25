import { useCallback, useMemo, useState } from 'react';
import { IconActivity, IconRefresh } from '@douyinfe/semi-icons';
import { vmPath, type ApiClient } from '../api';
import { EmptyPanel, ErrorNotice, LoadingPanel } from '../components';
import { finite, formatBytes, formatDate, formatNumber, formatPercent } from '../format';
import { useResource } from '../hooks';
import { useI18n, type MessageKey } from '../i18n';
import { MetricChart } from '../MetricChart';
import { Button } from '../semi';
import './monitoring-charts.css';

interface Measurements {
    cpuUsageRatio: number | null;
    memoryUsedBytes: number | null;
    rxBytesPerSecond: number | null;
    txBytesPerSecond: number | null;
    readBytesPerSecond: number | null;
    writeBytesPerSecond: number | null;
    readIops: number | null;
    writeIops: number | null;
}

type Sample = Measurements & { time: number };
type HistoryProps = { api: ApiClient; node: string; name: string; uuid: string };
type Plot = {
    titleKey: MessageKey;
    lines: [keyof Measurements, MessageKey][];
    format: (value: number) => string;
};

const periods = [1, 24, 168] as const;
type Hours = typeof periods[number];
const perSecond = (value: number) => formatBytes(value) + '/s';
const plots: Plot[] = [
    { titleKey: 'vmHist.cpuTitle', lines: [['cpuUsageRatio', 'CPU' as MessageKey]], format: formatPercent },
    { titleKey: 'vmHist.memTitle', lines: [['memoryUsedBytes', 'vmHist.memLine']], format: formatBytes },
    { titleKey: 'vmHist.netTitle', lines: [['rxBytesPerSecond', 'vmHist.rxLine'], ['txBytesPerSecond', 'vmHist.txLine']], format: perSecond },
    { titleKey: 'vmHist.diskTitle', lines: [['readBytesPerSecond', 'vmHist.readLine'], ['writeBytesPerSecond', 'vmHist.writeLine']], format: perSecond },
    { titleKey: 'vmHist.iopsTitle', lines: [['readIops', 'vmHist.readIops'], ['writeIops', 'vmHist.writeIops']], format: formatNumber },
];

const historyColors = ['#2563eb', '#10b981'];
const historyAreas = [
    ['rgba(37, 99, 235, 0.16)', 'rgba(37, 99, 235, 0.00)'],
    ['rgba(16, 185, 129, 0.14)', 'rgba(16, 185, 129, 0.00)'],
];

function HistoryChart({ plot, samples }: { plot: Plot; samples: Sample[] }) {
    const { t } = useI18n();
    const title = t(plot.titleKey);
    const { option, hasValues, latest } = useMemo(() => {
        const series = plot.lines.map(([field, nameKey], seriesIndex) => {
            const name = nameKey === ('CPU' as MessageKey) ? 'CPU' : t(nameKey);
            const data = samples.flatMap((sample, index) => {
                const value = sample[field];
                const point = [sample.time, finite(value) && value >= 0 ? value : null] as const;
                const previous = samples[index - 1];
                return previous && sample.time - previous.time > 60_000 ? [[previous.time + 60_000, null] as const, point] : [point];
            });
            // A sample surrounded by gaps has no line segment, so keep its marker even in a dense window.
            const isolated = (index: number) => data[index]?.[1] != null && data[index - 1]?.[1] == null && data[index + 1]?.[1] == null;
            const sparse = data.length <= 60;
            const [topStop, bottomStop] = historyAreas[seriesIndex % historyAreas.length]!;
            return {
                type: 'line', name, data, encode: { x: 0, y: 1, tooltip: [1] },
                connectNulls: false, showSymbol: sparse || data.some((_, index) => isolated(index)), symbolSize: 5,
                symbol: sparse ? 'circle' : (_: unknown, { dataIndex }: { dataIndex: number }) => isolated(dataIndex) ? 'circle' : 'none',
                lineStyle: { width: 2 },
                areaStyle: { color: { type: 'linear', x: 0, y: 0, x2: 0, y2: 1, colorStops: [{ offset: 0, color: topStop }, { offset: 1, color: bottomStop }] } },
                emphasis: { focus: 'series' },
            };
        });
        const hasValues = series.some(line => line.data.some(([, value]) => value !== null));
        const label = (value: unknown) => typeof value === 'number' && Number.isFinite(value) ? plot.format(value) : '—';
        const latest = series.map(line => line.name + ' ' + label(line.data.at(-1)?.[1])).join(' · ');
        const option = {
            color: historyColors,
            tooltip: { trigger: 'axis', confine: true, renderMode: 'richText', valueFormatter: label },
            legend: { show: series.length > 1, bottom: 0, itemGap: 22, itemWidth: 14, itemHeight: 8 },
            grid: { left: 14, right: 18, top: 18, bottom: series.length > 1 ? 66 : 44, containLabel: true },
            xAxis: { type: 'time', splitNumber: 4, axisLabel: { hideOverlap: true }, axisTick: { show: false } },
            yAxis: {
                type: 'value', min: 0, splitNumber: 4, axisLabel: { formatter: label, margin: 10 },
                splitLine: { lineStyle: { color: 'rgba(148,163,184,.18)', type: 'dashed' } },
            },
            dataZoom: [
                { type: 'inside', xAxisIndex: 0, filterMode: 'none', zoomOnMouseWheel: true, moveOnMouseMove: true, moveOnMouseWheel: false },
                { type: 'slider', xAxisIndex: 0, filterMode: 'none', bottom: series.length > 1 ? 30 : 6, height: 14, showDetail: false, borderColor: 'transparent', backgroundColor: 'rgba(148,163,184,.08)', fillerColor: 'rgba(37,99,235,.14)', handleStyle: { color: '#2563eb', borderColor: '#2563eb' } },
            ],
            series,
        };
        return { option, hasValues, latest };
    }, [plot, samples, t]);
    return <article className="vm-plot">
        <div className="detail-heading"><h3>{title}</h3><span className="muted tabular">{t('vmHist.latest', { latest })}</span></div>
        {hasValues ? <MetricChart option={option} label={t('vmHist.trendAria', { title })} /> : <p className="muted">{t('vmHist.noValues')}</p>}
    </article>;
}

export default function VmHistory(props: HistoryProps) {
    const [hours, setHours] = useState<Hours>(1);
    return <HistoryWindow key={hours} {...props} hours={hours} onChange={setHours} />;
}

function HistoryWindow({ api, node, name, uuid, hours, onChange }: HistoryProps & { hours: Hours; onChange: (value: Hours) => void }) {
    const { t } = useI18n();
    const load = useCallback(async (signal: AbortSignal) => {
        const path = vmPath(node, name, '/metrics/history?uuid=' + encodeURIComponent(uuid) + '&hours=' + hours);
        const { data } = await api.request<{ points: (Measurements & { at: string })[] }>(path, 'GET', undefined, signal);
        if (!Array.isArray(data.points)) throw new Error(t('vmHist.invalidPayload'));
        return data.points.map(point => ({ ...point, time: Date.parse(point.at) }))
            .filter(point => Number.isFinite(point.time)).sort((a, b) => a.time - b.time);
    }, [api, node, name, uuid, hours, t]);
    const { data, loading, error, refresh } = useResource(load, 60_000);
    return <section className="panel vm-history" aria-labelledby="历史监控">
        <div className="panel-heading">
            <div>
                <h2 id="历史监控" tabIndex={-1}><span className="panel-title-icon"><IconActivity aria-hidden="true" /></span>{t('vmHist.title')}</h2>
                {data && data.length > 0 && !error && <p>{t('vmHist.summary', { count: formatNumber(data.length), last: formatDate(data.at(-1)?.at) })}</p>}
            </div>
            <div className="vm-period" role="group" aria-label={t('vmHist.periodAria')}>
                {periods.map(value => <Button key={value} size="small" theme={hours === value ? 'solid' : 'borderless'}
                    aria-pressed={hours === value} onClick={() => onChange(value)}>{value === 168 ? '7d' : value + 'h'}</Button>)}
                <Button theme="borderless" size="small" icon={<IconRefresh />} aria-label={t('vmHist.refreshAria')} loading={loading} onClick={refresh}>{t('common.refresh')}</Button>
            </div>
        </div>
        {error ? <div className="panel-body"><ErrorNotice message={error} /></div> : !data ? <LoadingPanel />
            : !data.length ? <EmptyPanel title={t('vmHist.emptyTitle')} description={t('vmHist.emptyDesc')} />
            : <div className="vm-plots">{plots.map(plot => <HistoryChart key={plot.titleKey} plot={plot} samples={data} />)}</div>}
    </section>;
}
