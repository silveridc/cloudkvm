import type { Operation } from '../types';
import { Tag } from '../semi';
import './maintenance.css';

const statuses: Record<string, string> = { succeeded: '已完成', failed: '失败', skipped: '已跳过', timedOut: '超时', cancelled: '已取消', unknown: '结果待核对', started: '已启动', stopped: '已关机', unchanged: '无需变更' };
export default function BatchPowerDetails({ operation }: { operation: Operation }) {
    const result = operation.result && 'results' in operation.result ? operation.result : undefined;
    const results = result && Array.isArray(result.results) ? result.results : undefined;
    const succeeded = results?.filter(item => item.status === 'succeeded').length ?? 0;
    const skipped = results?.filter(item => item.status === 'skipped').length ?? 0;
    return <section className="maintenance-panel" aria-label="批量电源逐台结果"><h3>批量电源逐台结果</h3>
        <p className="muted">任务终态与逐台结果分别核对；关机超时后不会强制断电。</p>
        {!results?.length ? <p>尚未返回逐台结果，请以操作终态和实际资源状态核对。</p> : <>
            <p role="status">共 {results.length} 台 · 已完成 {succeeded} · 已跳过 {skipped} · 需核对 {results.length - succeeded - skipped}</p>
            <ul className="maintenance-list">{results.map(item => <li key={JSON.stringify([item.name, item.uuid])}><div className="detail-heading"><strong>{item.name}</strong><Tag color={item.status === 'succeeded' ? 'green' : item.status === 'failed' || item.status === 'timedOut' ? 'red' : 'grey'}>{Object.hasOwn(statuses, item.status) ? statuses[item.status] : '结果待核对'}</Tag></div><p className="mono">{item.uuid}</p><p>{item.message || '未提供说明'}</p></li>)}</ul>
        </>}
    </section>;
}
