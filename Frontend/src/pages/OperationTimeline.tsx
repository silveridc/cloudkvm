import Timeline from '@douyinfe/semi-ui/lib/es/timeline';
import { Button } from '../semi';
import { operationLabels } from '../format';
import type { Operation, OperationStatus } from '../types';
import './operation-timeline.css';

const stages: Record<string, string> = {
    queue: '等待 Worker 接手', prepare: '记录开始审计并复核执行权限', execute: '执行任务', worker: 'Worker 处理',
    provisionCheck: '复核创建意图、节点和镜像', agentCheck: '核对原代理身份和能力', dispatch: '审计并登记派发',
    createRequest: '向代理请求创建', readEvidence: '读取创建回执', verifyAndBind: '验证回执并登记绑定',
};
const states: Record<OperationStatus, string> = { queued: '排队中', running: '进行中', succeeded: '已完成', failed: '失败', aborted: '中止', cancelled: '已取消' };
const errors: Record<string, string> = {
    PermissionDenied: '权限校验未通过', Unauthenticated: '身份校验未通过', Unavailable: '依赖服务暂不可用',
    FailedPrecondition: '执行条件不满足', Cancelled: '操作已取消', DeadlineExceeded: '等待超时，请核对实际结果',
    InvalidArgument: '参数未通过校验', NotFound: '未找到所需资源', AlreadyExists: '资源已存在',
    ResourceExhausted: '资源不足', Internal: '执行时发生内部错误', Aborted: '操作已中止',
};
interface Step {
    stage: string; status: OperationStatus; startedAt: string; completedAt?: string | null;
    durationMs?: number | null; error?: string | null;
}
type Tracked = Operation & { steps?: Step[] };

function label(values: Record<string, string>, key: string, fallback: string) {
    return Object.hasOwn(values, key) ? values[key] : fallback;
}
function timestamp(value?: string | null) {
    if (!value) return '—';
    const date = new Date(value);
    return Number.isFinite(date.valueOf()) ? date.toISOString() : '—';
}
function duration(ms?: number | null) {
    if (typeof ms !== 'number' || !Number.isFinite(ms) || ms < 0) return '—';
    if (ms < 1000) return ms > 0 && ms < 0.01 ? '< 0.01 ms' : Number(ms.toFixed(2)) + ' ms';
    return (ms / 1000).toFixed(2) + ' 秒';
}
function errorText(operation: Operation) {
    if (operation.status === 'aborted') return 'Worker 心跳丢失，实际结果待核对';
    if (operation.status !== 'failed') return '';
    return label(errors, operation.grpcStatusCode || '', '执行失败，请核对业务记录');
}
function interval(step: Step) {
    const start = timestamp(step.startedAt);
    const end = timestamp(step.completedAt);
    const unfinished = step.status === 'running' || step.status === 'queued';
    return start + ' → ' + (end === '—' ? unfinished ? step.status === 'queued' ? '等待执行' : '进行中' : '结束时间未知' : end);
}

// Deliberately exclude actor, node, target, request, result, business IDs and all free-form messages.
function download(operation: Tracked) {
    const text = [
        '操作日志 · UTC · 脱敏快照',
        '操作编号  ' + (/^[a-f0-9]{64}$/.test(operation.id) ? operation.id : '已隐藏'),
        '操作  ' + label(operationLabels, operation.type, '其他操作'),
        '状态  ' + label(states, operation.status, '未知'),
        '受理  ' + timestamp(operation.createdAt),
        '开始处理  ' + timestamp(operation.startedAt),
        '终态记录  ' + timestamp(operation.completedAt),
        errorText(operation), '',
        ...(operation.steps || []).map(step => [label(stages, step.stage, '其他阶段'), label(states, step.status, '未知'), interval(step), duration(step.durationMs)].join(' · ')),
    ].join('\n');
    const url = URL.createObjectURL(new Blob(['\ufeff', text], { type: 'text/plain;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'operation-log.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export default function OperationTimeline({ operation }: { operation: Tracked }) {
    return <section className="operation-timeline">
        <div className="detail-heading"><h3>执行时间线</h3><Button onClick={() => download(operation)}>导出脱敏文本</Button></div>
        <p className="muted">时间为 UTC。耗时包含控制端记录和等待时间。宿主执行情况以业务证据为准。</p>
        {operation.steps?.length ? <Timeline aria-label="任务执行阶段">
            {operation.steps.map((step, index) => <Timeline.Item key={`${index}:${step.stage}`} type={step.status === 'succeeded' ? 'success' : step.status === 'failed' ? 'error' : step.status === 'aborted' ? 'warning' : step.status === 'cancelled' ? 'default' : 'ongoing'}>
                <div className="operation-stage"><strong>{label(stages, step.stage, '其他阶段')}</strong>
                    <span>{label(states, step.status, '未知')}{step.durationMs != null && ' · ' + duration(step.durationMs)}</span></div>
                <div className="operation-interval muted">{interval(step)}</div>
                {(step.status === 'failed' || step.status === 'aborted') && <div className="operation-failure">{errorText(operation)}</div>}
            </Timeline.Item>)}
        </Timeline> : <p className="muted">此记录没有可用的分步时间。</p>}
    </section>;
}
