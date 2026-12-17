import { useMemo } from 'react';
import { IconBarChartVStroked } from '@douyinfe/semi-icons';
import type { ClusterNode } from '../types';
import { finite, formatNumber, formatPercent, usedRatio } from '../format';
import { MetricChart } from '../MetricChart';

const resourceColors = ['#6366f1', '#14b8a6', '#f59e0b'];

export default function ResourceCharts({ nodes }: { nodes: ClusterNode[] }) {
    const option = useMemo(() => ({
        color: resourceColors,
        tooltip: { trigger: 'axis', renderMode: 'richText', axisPointer: { type: 'shadow', shadowStyle: { color: 'rgba(148,163,184,.08)' } }, valueFormatter: (value: unknown) => typeof value === 'number' ? `${value.toFixed(1)}%` : '不可用' },
        legend: { bottom: 0, icon: 'roundRect', itemWidth: 10, itemHeight: 10, itemGap: 24, textStyle: { fontSize: 12 } },
        grid: { left: 48, right: 16, top: 24, bottom: 100 },
        dataZoom: [
            { id: 'resource-inside', type: 'inside', xAxisIndex: 0, filterMode: 'none', zoomOnMouseWheel: true, moveOnMouseMove: true, moveOnMouseWheel: false },
            { id: 'resource-slider', type: 'slider', xAxisIndex: 0, filterMode: 'none', bottom: 36, height: 20, showDetail: false, brushSelect: false, borderColor: 'transparent', backgroundColor: 'rgba(148,163,184,.06)', fillerColor: 'rgba(99,102,241,.12)', handleStyle: { color: '#6366f1', borderColor: '#6366f1' }, dataBackground: { lineStyle: { color: '#94a3b8', opacity: .3 }, areaStyle: { color: '#94a3b8', opacity: .1 } }, selectedDataBackground: { lineStyle: { color: '#6366f1', opacity: .5 }, areaStyle: { color: '#6366f1', opacity: .15 } } },
        ],
        xAxis: { type: 'category', data: nodes.map(item => item.node), axisLine: { show: false }, axisTick: { show: false }, axisLabel: { interval: 0, margin: 14, rotate: nodes.length > 6 ? 30 : 0 } },
        yAxis: { type: 'value', min: 0, max: 100, axisLine: { show: false }, axisTick: { show: false }, axisLabel: { formatter: '{value}%', margin: 12 }, splitLine: { lineStyle: { color: 'rgba(148,163,184,.16)', type: 'dashed' } } },
        series: ['CPU', '内存', '存储'].map((name, index) => ({
            name, type: 'bar', barMaxWidth: 24, barGap: '30%', itemStyle: { color: resourceColors[index], borderRadius: [5, 5, 0, 0] }, emphasis: { focus: 'series' },
            data: nodes.map(item => {
                const ratio = index === 0 ? item.host?.cpuUsageRatio : index === 1
                    ? usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes)
                    : usedRatio(item.host?.diskTotalBytes, item.host?.diskAvailableBytes);
                return item.online && finite(ratio) && ratio >= 0 && ratio <= 1 ? ratio * 100 : null;
            }),
        })),
    }), [nodes]);
    return <section className="panel">
        <div className="panel-heading"><div><h2><span className="panel-title-icon" aria-hidden="true"><IconBarChartVStroked /></span>节点资源对比</h2><p>显示在线节点的最后成功采样；离线与缺失指标留空。</p></div><span className="meta-time">{formatNumber(nodes.filter(item => item.online).length)} 个在线节点</span></div>
        {nodes.length ? <div className="panel-body"><MetricChart option={option} label="节点 CPU、内存和存储使用率对比" />
            <details className="chart-values"><summary>查看图表数据</summary><table><thead><tr><th scope="col">节点</th><th scope="col">CPU</th><th scope="col">内存</th><th scope="col">存储</th></tr></thead><tbody>{nodes.map(item => <tr key={item.node}><th scope="row">{item.node}{item.online ? '' : item.lastSeen ? '（离线）' : '（等待采样）'}</th>{[item.host?.cpuUsageRatio, usedRatio(item.host?.memoryTotalBytes, item.host?.memoryAvailableBytes), usedRatio(item.host?.diskTotalBytes, item.host?.diskAvailableBytes)].map((ratio, index) => <td key={index} className="tabular">{item.online && finite(ratio) && ratio >= 0 && ratio <= 1 ? formatPercent(ratio) : '不可用'}</td>)}</tr>)}</tbody></table></details>
        </div> : <div className="empty-panel"><IconBarChartVStroked size="extra-large" aria-hidden="true" /><h3>等待节点采样数据</h3><p>节点上报后，将在这里展示 CPU、内存与存储使用率。</p></div>}
    </section>;
}
