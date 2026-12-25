import { useCallback, useMemo, useState } from 'react';
import { IconActivity, IconRefresh } from '@douyinfe/semi-icons';
import { vmPath, type ApiClient } from '../api';
import { EmptyPanel, ErrorNotice, LoadingPanel } from '../components';
import { finite, formatBytes, formatDate, formatNumber, formatPercent } from '../format';
import { useResource } from '../hooks';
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
    title: string;
    lines: [keyof Measurements, string][];
    format: (value: number) => string;
};

const periods = [1, 24, 168] as const;
type Hours = typeof periods[number];
const perSecond = (value: number) => formatBytes(value) + '/s';
const plots: Plot[] = [
    { title: 'CPU 使用率', lines: [['cpuUsageRatio', 'CPU']], format: formatPercent },
    { title: '内存用量', lines: [['memoryUsedBytes', '已用内存']], format: formatBytes },
    { title: '网络吞吐', lines: [['rxBytesPerSecond', '接收'], ['txBytesPerSecond', '发送']], format: perSecond },
    { title: '磁盘吞吐', lines: [['readBytesPerSecond', '读取'], ['writeBytesPerSecond', '写入']], format: perSecond },
    { title: '磁盘 IOPS', lines: [['readIops', '读 IOPS'], ['writeIops', '写 IOPS']], format: formatNumber },
];

const historyColors = ['#2563eb', '#10b981'];
const historyAreas = [
    ['rgba(37, 99, 235, 0.16)', 'rgba(37, 99, 235, 0.00)'],
    ['rgba(16, 185, 129, 0.14)', 'rgba(16, 185, 129, 0.00)'],
];

function HistoryChart({ plot, samples }: { plot: Plot; samples: Sample[] }) {
    const { option, hasValues, latest } = useMemo(() => {
        const series = plot.lines.map(([field, name], seriesIndex) => {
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
    }, [plot, samples]);
    return <article className="vm-plot">
        <div className="detail-heading"><h3>{plot.title}</h3><span className="muted tabular">末次采样 · {latest}</span></div>
        {hasValues ? <MetricChart option={option} label={plot.title + '历史趋势'} /> : <p className="muted">该时段暂无有效采样</p>}
    </article>;
}

export default function VmHistory(props: HistoryProps) {
    const [hours, setHours] = useState<Hours>(1);
    return <HistoryWindow key={hours} {...props} hours={hours} onChange={setHours} />;
}

function HistoryWindow({ api, node, name, uuid, hours, onChange }: HistoryProps & { hours: Hours; onChange: (value: Hours) => void }) {
    const load = useCallback(async (signal: AbortSignal) => {
        const path = vmPath(node, name, '/metrics/history?uuid=' + encodeURIComponent(uuid) + '&hours=' + hours);
        const { data } = await api.request<{ points: (Measurements & { at: string })[] }>(path, 'GET', undefined, signal);
        if (!Array.isArray(data.points)) throw new Error('未收到有效的监控数据。');
        return data.points.map(point => ({ ...point, time: Date.parse(point.at) }))
            .filter(point => Number.isFinite(point.time)).sort((a, b) => a.time - b.time);
    }, [api, node, name, uuid, hours]);
    const { data, loading, error, refresh } = useResource(load, 60_000);
    return <section className="panel vm-history" aria-labelledby="历史监控">
        <div className="panel-heading">
            <div>
                <h2 id="历史监控" tabIndex={-1}><span className="panel-title-icon"><IconActivity aria-hidden="true" /></span>历史监控</h2>
                {data && data.length > 0 && !error && <p>{formatNumber(data.length)} 个采样点 · 末次 {formatDate(data.at(-1)?.at)} · 缺失值留空</p>}
            </div>
            <div className="vm-period" role="group" aria-label="监控时间范围">
                {periods.map(value => <Button key={value} size="small" theme={hours === value ? 'solid' : 'borderless'}
                    aria-pressed={hours === value} onClick={() => onChange(value)}>{value === 168 ? '7d' : value + 'h'}</Button>)}
                <Button theme="borderless" size="small" icon={<IconRefresh />} aria-label="刷新历史监控" loading={loading} onClick={refresh}>刷新</Button>
            </div>
        </div>
        {error ? <div className="panel-body"><ErrorNotice message={error} /></div> : !data ? <LoadingPanel />
            : !data.length ? <EmptyPanel title="暂无历史监控数据" description="该时间范围内没有有效采样点，请切换时间范围或稍后刷新。" />
            : <div className="vm-plots">{plots.map(plot => <HistoryChart key={plot.title} plot={plot} samples={data} />)}</div>}
    </section>;
}
