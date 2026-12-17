import { useEffect, useRef, useState } from 'react';
import { init, use as registerCharts } from 'echarts/core';
import type { ECharts, EChartsCoreOption } from 'echarts/core';
import { BarChart, LineChart } from 'echarts/charts';
import { AriaComponent, DataZoomComponent, GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import { SVGRenderer } from 'echarts/renderers';
import { Button } from './semi';

registerCharts([BarChart, LineChart, DataZoomComponent, GridComponent, LegendComponent, TooltipComponent, AriaComponent, SVGRenderer]);

export function MetricChart({ option, label }: { option: EChartsCoreOption; label: string }) {
    const container = useRef<HTMLDivElement>(null);
    const instance = useRef<ECharts | null>(null);
    const [range, setRange] = useState<[number, number]>([0, 100]);
    useEffect(() => {
        const element = container.current;
        if (!element) return;
        const chart = init(element, undefined, { renderer: 'svg' });
        instance.current = chart;
        const render = () => {
            const colors = getComputedStyle(document.body);
            const secondary = colors.getPropertyValue('--app-secondary').trim();
            const border = colors.getPropertyValue('--app-border').trim();
            const panelBg = colors.getPropertyValue('--panel-bg').trim();
            const text = colors.getPropertyValue('--app-text').trim();
            chart.setOption({
                animation: false,
                color: ['#3987e5', '#28a08a', '#dd9750'],
                textStyle: { color: secondary, fontFamily: 'inherit' },
                backgroundColor: 'transparent',
                tooltip: { backgroundColor: panelBg, borderColor: border, textStyle: { color: text } },
                legend: { textStyle: { color: secondary } },
                xAxis: { axisLabel: { color: secondary }, axisLine: { lineStyle: { color: border } } },
                yAxis: { axisLabel: { color: secondary }, splitLine: { lineStyle: { color: border } } },
            });
        };
        render();
        chart.on('datazoom', () => {
            const zoom = (chart.getOption().dataZoom as { start?: number; end?: number }[] | undefined)?.[0];
            setRange([zoom?.start ?? 0, zoom?.end ?? 100]);
        });
        const resize = new ResizeObserver(() => chart.resize());
        resize.observe(element);
        const theme = new MutationObserver(render);
        theme.observe(document.body, { attributes: true, attributeFilter: ['theme-mode'] });
        return () => { resize.disconnect(); theme.disconnect(); instance.current = null; chart.dispose(); };
    }, []);
    useEffect(() => {
        // Merge new samples into the existing instance to preserve zoom and legend selection.
        instance.current?.setOption({ ...option, aria: { enabled: true, label: { description: label } } }, { replaceMerge: ['series'] });
    }, [option, label]);
    const reset = () => instance.current?.dispatchAction({ type: 'dataZoom', start: 0, end: 100 });
    return <div className="chart-container">
        <div className="chart-toolbar"><span>滚轮缩放 · 拖动平移 · 双击还原</span><span className="chart-range" aria-live="polite">显示范围 {Math.round(range[0])}–{Math.round(range[1])}%</span><Button size="small" theme="borderless" onClick={reset} aria-label={`重置${label}缩放`}>重置视图</Button></div>
        <div ref={container} className="metric-chart" role="img" aria-label={label} onDoubleClick={reset} />
    </div>;
}
