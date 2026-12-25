import { useMemo } from 'react';
import { IconBarChartVStroked } from '@douyinfe/semi-icons';
import { useI18n } from '../i18n';
import type { ClusterNode } from '../types';
import { finite, formatNumber, formatPercent, usedRatio } from '../format';
import { MetricChart } from '../MetricChart';
import './monitoring-charts.css';

const resourceColors = ['#1d63ed', '#0d9488', '#6366f1'];

export default function ResourceCharts({ nodes }: { nodes: ClusterNode[] }) {
    const { t } = useI18n();
    const memoryLabel = t('overview.chartMemory');
    const storageLabel = t('overview.chartStorage');
    const unavailableLabel = t('common.unavailable');
    const option = useMemo(() => ({
        color: resourceColors,
        tooltip: { trigger: 'axis', renderMode: 'richText', axisPointer: { type: 'shadow', shadowStyle: { color: 'rgba(148,163,184,.08)' } }, valueFormatter: (value: unknown) => typeof value === 'number' ? `${value.toFixed(1)}%` : unavailableLabel },
        legend: { bottom: 0, icon: 'roundRect', itemWidth: 10, itemHeight: 10, itemGap: 24, textStyle: { fontSize: 12 } },
        grid: { left: 12, right: 16, top: 20, bottom: 78, containLabel: true },
        dataZoom: [
            { id: 'resource-inside', type: 'inside', xAxisIndex: 0, filterMode: 'none', zoomOnMouseWheel: true, moveOnMouseMove: true, moveOnMouseWheel: false },
            { id: 'resource-slider', type: 'slider', xAxisIndex: 0, filterMode: 'none', bottom: 30, height: 14, showDetail: false, brushSelect: false, borderColor: 'transparent', backgroundColor: 'rgba(148,163,184,.08)', fillerColor: 'rgba(29,99,237,.14)', handleStyle: { color: '#1d63ed', borderColor: '#1d63ed' }, dataBackground: { lineStyle: { color: '#94a3b8', opacity: .3 }, areaStyle: { color: '#94a3b8', opacity: .08 } }, selectedDataBackground: { lineStyle: { color: '#1d63ed', opacity: .55 }, areaStyle: { color: '#1d63ed', opacity: .15 } } },
        ],
        xAxis: { type: 'category', data: nodes.map(item => item.node), axisLine: { show: false }, axisTick: { show: false }, axisLabel: { interval: 0, margin: 12, rotate: nodes.length > 6 ? 30 : 0 } },
        yAxis: { type: 'value', min: 0, max: 100, axisLine: { show: false }, axisTick: { show: false }, axisLabel: { formatter: '{value}%', margin: 10 }, splitLine: { lineStyle: { color: 'rgba(148,163,184,.16)', type: 'dashed' } } },
        series: ['CPU', memoryLabel, storageLabel].map((name, index) => ({
            name, type: 'bar', barMaxWidth: 26, barGap: '28%', itemStyle: { color: resourceColors[index], borderRadius: [6, 6, 0, 0] }, emphasis: { focus: 'series' },
            data: nodes.map(item => {
                const ratio = index === 0 ? item.host?.cpuUsageRatio : index === 1
                    ? usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes)
                    : usedRatio(item.host?.diskTotalBytes, item.host?.diskAvailableBytes);
                return item.online && finite(ratio) && ratio >= 0 && ratio <= 1 ? ratio * 100 : null;
            }),
        })),
    }), [nodes, memoryLabel, storageLabel, unavailableLabel]);
    return <section className="panel resource-charts">
        <div className="panel-heading"><div><h2><span className="panel-title-icon" aria-hidden="true"><IconBarChartVStroked /></span>{t('overview.chartTitle')}</h2><p>{t('overview.chartDesc')}</p></div><span className="meta-time">{t('overview.chartOnlineCount', { count: formatNumber(nodes.filter(item => item.online).length) })}</span></div>
        {nodes.length ? <div className="panel-body"><MetricChart option={option} label={t('overview.chartLabel')} />
            <details className="chart-values"><summary>{t('overview.chartViewData')}</summary><table><thead><tr><th scope="col">{t('overview.colNode')}</th><th scope="col">CPU</th><th scope="col">{memoryLabel}</th><th scope="col">{storageLabel}</th></tr></thead><tbody>{nodes.map(item => <tr key={item.node}><th scope="row">{item.node}{item.online ? '' : item.lastSeen ? t('overview.chartSuffixOffline') : t('overview.chartSuffixPending')}</th>{[item.host?.cpuUsageRatio, usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes), usedRatio(item.host?.diskTotalBytes, item.host?.diskAvailableBytes)].map((ratio, index) => <td key={index} className="tabular">{item.online && finite(ratio) && ratio >= 0 && ratio <= 1 ? formatPercent(ratio) : unavailableLabel}</td>)}</tr>)}</tbody></table></details>
        </div> : <div className="empty-panel"><IconBarChartVStroked size="extra-large" aria-hidden="true" /><h3>{t('overview.chartEmptyTitle')}</h3><p>{t('overview.chartEmptyDesc')}</p></div>}
    </section>;
}
