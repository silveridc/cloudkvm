import { useEffect, useRef, useState } from 'react';
import { init, use as registerCharts } from 'echarts/core';
import type { ECharts, EChartsCoreOption } from 'echarts/core';
import { BarChart, LineChart } from 'echarts/charts';
import { AriaComponent, DataZoomComponent, GridComponent, LegendComponent, TooltipComponent } from 'echarts/components';
import { SVGRenderer } from 'echarts/renderers';
import { Button } from './semi';
import { useI18n } from './i18n';

registerCharts([BarChart, LineChart, DataZoomComponent, GridComponent, LegendComponent, TooltipComponent, AriaComponent, SVGRenderer]);

export function MetricChart({ option, label }: { option: EChartsCoreOption; label: string }) {
    const { t } = useI18n();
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
            const dark = document.body.getAttribute('theme-mode') === 'dark';
            chart.setOption({
                animation: false,
                color: dark ? ['#60a5fa', '#2dd4bf', '#a78bfa'] : ['#1d63ed', '#0d9488', '#6366f1'],
                textStyle: { color: secondary, fontFamily: 'inherit' },
                backgroundColor: 'transparent',
                tooltip: {
                    backgroundColor: panelBg,
                    borderColor: border,
                    borderRadius: 8,
                    padding: [8, 12],
                    textStyle: { color: text, fontSize: 12 },
                    extraCssText: dark ? 'box-shadow: 0 8px 24px rgba(0, 0, 0, 0.45);' : 'box-shadow: 0 8px 24px rgba(15, 23, 42, 0.12);',
                },
                legend: { textStyle: { color: secondary, fontSize: 12 } },
                xAxis: { axisLabel: { color: secondary }, axisLine: { lineStyle: { color: border } } },
                yAxis: { axisLabel: { color: secondary }, splitLine: { lineStyle: { color: border, type: 'dashed' } } },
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
        <div className="chart-toolbar"><span>{t('overview.chartHint')}</span><span className="chart-range" aria-live="polite">{t('overview.chartRange', { start: Math.round(range[0]), end: Math.round(range[1]) })}</span><Button size="small" theme="borderless" onClick={reset} aria-label={t('overview.chartResetAria', { label })}>{t('overview.chartReset')}</Button></div>
        <div ref={container} className="metric-chart" role="img" aria-label={label} onDoubleClick={reset} />
    </div>;
}
