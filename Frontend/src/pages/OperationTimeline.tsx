import Timeline from '@douyinfe/semi-ui/lib/es/timeline';
import { Button } from '../semi';
import { getOperationLabel, operationLabels } from '../format';
import { useI18n, type Locale, type MessageKey } from '../i18n';
import type { Operation, OperationStatus } from '../types';
import './operation-timeline.css';

const stageKeys = new Set(['queue', 'prepare', 'execute', 'worker', 'provisionCheck', 'agentCheck', 'dispatch', 'createRequest', 'readEvidence', 'verifyAndBind']);
const stateKeys = new Set<string>(['queued', 'running', 'succeeded', 'failed', 'aborted', 'cancelled']);
const errorKeys = new Set(['PermissionDenied', 'Unauthenticated', 'Unavailable', 'FailedPrecondition', 'Cancelled', 'DeadlineExceeded', 'InvalidArgument', 'NotFound', 'AlreadyExists', 'ResourceExhausted', 'Internal', 'Aborted']);
interface Step {
    stage: string; status: OperationStatus; startedAt: string; completedAt?: string | null;
    durationMs?: number | null; error?: string | null;
}
type Tracked = Operation & { steps?: Step[] };

function timestamp(value?: string | null) {
    if (!value) return '—';
    const date = new Date(value);
    return Number.isFinite(date.valueOf()) ? date.toISOString() : '—';
}

export default function OperationTimeline({ operation }: { operation: Tracked }) {
    const { locale, t } = useI18n();
    const stageLabel = (key: string) => t((stageKeys.has(key) ? `opTime.stage.${key}` : 'opTime.stage.other') as MessageKey);
    const stateLabel = (key: string) => t((stateKeys.has(key) ? `opTime.state.${key}` : 'opTime.state.unknown') as MessageKey);
    const duration = (ms?: number | null) => {
        if (typeof ms !== 'number' || !Number.isFinite(ms) || ms < 0) return '—';
        if (ms < 1000) return ms > 0 && ms < 0.01 ? '< 0.01 ms' : Number(ms.toFixed(2)) + ' ms';
        return (ms / 1000).toFixed(2) + t('opTime.secUnit');
    };
    const errorText = (op: Operation) => {
        if (op.status === 'aborted') return t('opTime.err.abortedHeartbeat');
        if (op.status !== 'failed') return '';
        const code = op.grpcStatusCode || '';
        return t((errorKeys.has(code) ? `opTime.err.${code}` : 'opTime.err.fallback') as MessageKey);
    };
    const interval = (step: Step) => {
        const start = timestamp(step.startedAt);
        const end = timestamp(step.completedAt);
        const unfinished = step.status === 'running' || step.status === 'queued';
        return start + ' → ' + (end === '—' ? unfinished ? t(step.status === 'queued' ? 'opTime.waiting' : 'opTime.inProgress') : t('opTime.endUnknown') : end);
    };
    // Deliberately exclude actor, node, target, request, result, business IDs and all free-form messages.
    const download = (activeLocale: Locale) => {
        const opName = Object.hasOwn(operationLabels, operation.type) ? getOperationLabel(operation.type, activeLocale) : t('opTime.otherOp');
        const text = [
            t('opTime.logHeader'),
            t('opTime.logId', { id: /^[a-f0-9]{64}$/.test(operation.id) ? operation.id : t('opTime.hidden') }),
            t('opTime.logOp', { op: opName }),
            t('opTime.logState', { state: stateLabel(operation.status) }),
            t('opTime.logAccepted', { at: timestamp(operation.createdAt) }),
            t('opTime.logStarted', { at: timestamp(operation.startedAt) }),
            t('opTime.logCompleted', { at: timestamp(operation.completedAt) }),
            errorText(operation), '',
            ...(operation.steps || []).map(step => [stageLabel(step.stage), stateLabel(step.status), interval(step), duration(step.durationMs)].join(' · ')),
        ].join('\n');
        const url = URL.createObjectURL(new Blob(['\ufeff', text], { type: 'text/plain;charset=utf-8' }));
        const link = document.createElement('a');
        link.href = url;
        link.download = 'operation-log.txt';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
    };
    return <section className="operation-timeline">
        <div className="detail-heading"><h3>{t('opTime.title')}</h3><Button onClick={() => download(locale)}>{t('opTime.export')}</Button></div>
        <p className="muted">{t('opTime.hint')}</p>
        {operation.steps?.length ? <Timeline aria-label={t('opTime.aria')}>
            {operation.steps.map((step, index) => <Timeline.Item key={`${index}:${step.stage}`} type={step.status === 'succeeded' ? 'success' : step.status === 'failed' ? 'error' : step.status === 'aborted' ? 'warning' : step.status === 'cancelled' ? 'default' : 'ongoing'}>
                <div className="operation-stage"><strong>{stageLabel(step.stage)}</strong>
                    <span>{stateLabel(step.status)}{step.durationMs != null && ' · ' + duration(step.durationMs)}</span></div>
                <div className="operation-interval muted">{interval(step)}</div>
                {(step.status === 'failed' || step.status === 'aborted') && <div className="operation-failure">{errorText(operation)}</div>}
            </Timeline.Item>)}
        </Timeline> : <p className="muted">{t('opTime.empty')}</p>}
    </section>;
}
