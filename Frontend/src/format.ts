import { getActiveLocale, translate, type Locale, type MessageKey } from './i18n';
import type { MaybeNumber, VmState } from './types';

const numberFormatters: Record<Locale, Intl.NumberFormat> = {
    'zh-CN': new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 1 }),
    'en-US': new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 }),
};
function formatter(): Intl.NumberFormat {
    return numberFormatters[getActiveLocale()];
}
export function finite(value: MaybeNumber): value is number { return typeof value === 'number' && Number.isFinite(value); }
export function formatNumber(value: MaybeNumber): string { return finite(value) ? formatter().format(value) : '—'; }
export function formatBytes(value: MaybeNumber): string {
    if (!finite(value) || value < 0) return '—';
    const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
    let index = 0;
    while (value >= 1024 && index < units.length - 1) { value /= 1024; index++; }
    return `${formatter().format(value)} ${units[index]}`;
}
export function formatPercent(value: MaybeNumber): string { return finite(value) && value >= 0 ? `${formatter().format(value * 100)}%` : '—'; }
export function usedRatio(total: MaybeNumber, available: MaybeNumber): number | undefined {
    return finite(total) && total > 0 && finite(available) && available >= 0 && available <= total ? (total - available) / total : undefined;
}
export function formatDate(value?: string | Date | null, locale: Locale = getActiveLocale()): string {
    if (!value) return translate(locale, 'common.noSample');
    const date = new Date(value);
    return Number.isNaN(date.valueOf()) ? '—' : date.toLocaleString(locale, { hour12: false });
}
export function formatUptime(seconds: MaybeNumber, locale: Locale = getActiveLocale()): string {
    if (!finite(seconds) || seconds < 0) return '—';
    const days = Math.floor(seconds / 86400);
    const hours = Math.floor(seconds % 86400 / 3600);
    const dayUnit = translate(locale, 'common.dayUnit');
    const hourUnit = translate(locale, 'common.hourUnit');
    return `${days ? `${days} ${dayUnit} ` : ''}${hours} ${hourUnit}`;
}
export function requireInteger(value: number | string, name: string, min: number, max = Number.MAX_SAFE_INTEGER): number {
    const locale = getActiveLocale();
    if (typeof value === 'string' && !value.trim()) throw new Error(translate(locale, 'format.requireInput', { name }));
    const numeric = Number(value);
    if (!Number.isSafeInteger(numeric) || numeric < min || numeric > max) throw new Error(translate(locale, 'format.requireIntRange', { name, min, max }));
    return numeric;
}
export function lines(value: string): string[] { return value.split(/[\n,]+/).map(item => item.trim()).filter(Boolean); }
export const vmStateLabels: Record<VmState, string> = {
    running: '运行中', blocked: '阻塞', paused: '已暂停', shutdown: '正在关闭', shutoff: '已关机',
    crashed: '已崩溃', powerManagementSuspended: '节能挂起', unspecified: '未知',
};
export function getVmStateLabel(state: VmState, locale: Locale = getActiveLocale()): string {
    if (Object.hasOwn(vmStateLabels, state)) {
        return translate(locale, `vm.state.${state}` as MessageKey);
    }
    return state;
}
export const operationLabels: Record<string, string> = {
    'vm.provision': '持久创建虚拟机', 'images.upload': '镜像登记',
    'vm.create': '创建虚拟机', 'vm.delete': '删除虚拟机', 'vm.power': '电源操作', 'vm.adopt': '接管现有虚拟机',
    'vm.snapshot.create': '创建快照', 'vm.snapshot.revert': '回滚快照', 'vm.snapshot.delete': '删除快照',
    'vm.backup.create': '创建备份', 'vm.backup.restore': '恢复备份', 'vm.backup.delete': '删除备份',
    'vm.iso.mount': '挂载 ISO', 'vm.iso.eject': '卸载 ISO',
    'vm.disk.attach': '创建并挂载数据盘', 'vm.disk.resize': '扩容数据盘', 'vm.disk.detach': '卸载数据盘',
    'vm.migrate': '虚拟机迁移',
    'vm.pci.attach': '挂载 PCI 直通', 'vm.pci.detach': '卸载 PCI 直通',
    'vm.usb.attach': '挂载 USB 直通', 'vm.usb.detach': '卸载 USB 直通',
    'network.bridge.create': '创建网桥', 'network.bridge.delete': '删除网桥',
    'network.nat.create': '创建 NAT 规则', 'network.nat.delete': '删除 NAT 规则',
};
export function getOperationLabel(type: string, locale: Locale = getActiveLocale()): string {
    if (Object.hasOwn(operationLabels, type)) {
        return translate(locale, `op.type.${type}` as MessageKey);
    }
    return type;
}
