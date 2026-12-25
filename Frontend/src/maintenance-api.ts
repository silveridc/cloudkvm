import { ApiError, apiPath, vmPath, type ApiClient } from './api';
import type { HostDiagnostics, VmLimits, VmLimitsWrite, VmLimitsResult, VmPolicy, VmPolicyWrite } from './maintenance-types';
import type { AcceptedOperation, Operation, Vm } from './types';

export function assertVmIdentity(actual: Pick<Vm, 'name' | 'uuid'>, expected: Pick<Vm, 'name' | 'uuid'>) {
    if (!actual || actual.name !== expected.name || typeof actual.uuid !== 'string' || actual.uuid.toLowerCase() !== expected.uuid.toLowerCase()) throw new Error('虚拟机身份不匹配，请返回列表重新选择。');
}
export async function getVmPolicy(api: ApiClient, node: string, vm: Vm, signal?: AbortSignal) {
    const result = (await api.request<VmPolicy>(vmPath(node, vm.name, '/policy?expectedUuid=' + encodeURIComponent(vm.uuid)), 'GET', undefined, signal)).data;
    assertVmIdentity(result, vm);
    if (!/^[a-f0-9]{64}$/i.test(result.revision) || typeof result.deleteProtection !== 'boolean' || typeof result.autoStart !== 'boolean'
        || !Number.isInteger(result.startupOrder) || !Number.isInteger(result.startupDelaySeconds) || !Number.isInteger(result.shutdownTimeoutSeconds)) throw new Error('策略数据不完整，已禁止保存。');
    return result;
}
export async function putVmPolicy(api: ApiClient, node: string, vm: Vm, request: VmPolicyWrite, signal: AbortSignal) {
    const result = (await api.request<VmPolicy>(vmPath(node, vm.name, '/policy'), 'PUT', request, signal)).data;
    assertVmIdentity(result, vm);
    if (!/^[a-f0-9]{64}$/i.test(result.revision)) throw new Error('策略保存响应不完整，请重新读取确认。');
    return result;
}
function validateLimits(result: VmLimits, vm: Vm) {
    assertVmIdentity(result, vm);
    if (result.nodeId !== vm.nodeId || !result.agentId || !/^[a-f0-9]{64}$/i.test(result.revision) || typeof result.configOnly !== 'boolean'
        || !Array.isArray(result.interfaces) || !Array.isArray(result.disks)) throw new Error('限速数据身份不匹配或不完整，已禁止保存。');
    for (const item of result.interfaces) if (!item.interfaceMac || ![item.inboundMbps, item.outboundMbps, item.inboundKiBPerSecond, item.outboundKiBPerSecond].every(value => Number.isFinite(value) && value >= 0)) throw new Error('网卡限速数据不完整。');
    for (const item of result.disks) if (!item.diskTarget || ![item.totalBytesPerSecond, item.readBytesPerSecond, item.writeBytesPerSecond, item.totalIops, item.readIops, item.writeIops].every(value => Number.isSafeInteger(value) && value >= 0)) throw new Error('磁盘限速数据不完整。');
    return result;
}
export async function getVmLimits(api: ApiClient, node: string, vm: Vm, signal: AbortSignal) {
    return validateLimits((await api.request<VmLimits>(vmPath(node, vm.name, '/limits?uuid=' + encodeURIComponent(vm.uuid)), 'GET', undefined, signal)).data, vm);
}
export async function putVmLimits(api: ApiClient, node: string, vm: Vm, request: VmLimitsWrite, signal: AbortSignal) {
    const result = (await api.request<VmLimitsResult>(vmPath(node, vm.name, '/limits?uuid=' + encodeURIComponent(vm.uuid)), 'PUT', request, signal, undefined, 130_000)).data;
    validateLimits(result.limits, vm);
    if (typeof result.persistentApplied !== 'boolean' || typeof result.liveApplied !== 'boolean') throw new Error('限速保存结果不完整，请重新读取。');
    return result;
}
export async function batchPower(api: ApiClient, node: string, action: 'start' | 'shutdown', targets: { name: string; uuid: string }[], key: string, signal: AbortSignal): Promise<AcceptedOperation> {
    const reply = await api.request<Operation>(apiPath(node, '/vms/power/batch'), 'POST', { action, targets }, signal, key);
    if (reply.data.node.toLowerCase() !== node.toLowerCase() || reply.data.type !== 'vm.power.batch' || !reply.data.id) throw new Error('受理记录与请求不匹配，请在操作记录中核对。');
    return { operation: reply.data, location: reply.location || apiPath(node, '/operations/' + encodeURIComponent(reply.data.id)) };
}
export async function getHostDiagnostics(api: ApiClient, node: string, minutes: number, lines: number, signal: AbortSignal) {
    const result = (await api.request<HostDiagnostics>(apiPath(node, '/diagnostics?minutes=' + minutes + '&lines=' + lines), 'GET', undefined, signal)).data;
    if (result.node?.toLowerCase() !== node.toLowerCase() || result.minutes !== minutes || result.lines !== lines
        || !Number.isFinite(Date.parse(result.observedAt)) || !Array.isArray(result.units) || !Array.isArray(result.journal)) throw new Error('诊断响应不完整或节点不匹配。');
    return result;
}
export async function cancelOperation(api: ApiClient, node: string, id: string, signal: AbortSignal) {
    try {
        const result = (await api.request<Operation>(apiPath(node, '/operations/' + encodeURIComponent(id) + '/cancel'), 'POST', undefined, signal)).data;
        if (result.id !== id || result.node.toLowerCase() !== node.toLowerCase() || result.status !== 'cancelled') throw new Error('取消结果不匹配，请刷新操作记录核对。');
        return result;
    } catch (reason) {
        if (reason instanceof ApiError && reason.httpStatus === 409) throw new ApiError('任务状态已变化，当前不能取消。请刷新详情；已执行的变更不会回滚。', 409);
        throw reason;
    }
}
