import type { ReactNode } from 'react';
import { IconArticle, IconBranch, IconDesktop, IconDisc, IconGridStroked, IconHistory, IconLayers, IconLink, IconMapPinStroked, IconSafeStroked, IconServerStroked } from '@douyinfe/semi-icons';

export interface WorkspaceNavigationItem {
    id: string;
    label: string;
    icon: ReactNode;
}

export interface WorkspaceNavigationGroup {
    id: string;
    label: string;
    items: WorkspaceNavigationItem[];
}

export const pagePermissions: Record<string, string> = {
    overview: 'nodes.read', 'virtual-machines': 'vm.read', networks: 'network.read', 'ha-passthrough': 'vm.read', storage: 'storage.read', operations: 'operation.read',
    regions: 'resources.write', 'node-groups': 'resources.write', nodes: 'nodes.read', images: 'images.read', ipam: 'ipam.read', administrators: 'access.manage', audit: 'audit.read', 'ops-security': 'alerts.read',
};

// Visual grouping must not change the first permitted page for a scoped session.
export const workspaceLandingOrder = ['overview', 'virtual-machines', 'networks', 'operations', 'regions', 'node-groups', 'nodes', 'ipam', 'images', 'storage', 'ha-passthrough', 'administrators', 'audit', 'ops-security'];

export const workspaceNavigation: WorkspaceNavigationGroup[] = [
    { id: 'workspace', label: '工作台', items: [
        { id: 'overview', label: '基础设施概览', icon: <IconGridStroked /> },
        { id: 'operations', label: '操作记录', icon: <IconHistory /> },
    ] },
    { id: 'compute', label: '计算与网络', items: [
        { id: 'virtual-machines', label: '虚拟机', icon: <IconDesktop /> },
        { id: 'nodes', label: '节点', icon: <IconServerStroked /> },
        { id: 'networks', label: '网络', icon: <IconBranch /> },
        { id: 'ha-passthrough', label: '高可用与直通', icon: <IconSafeStroked /> },
    ] },
    { id: 'resources', label: '资源管理', items: [
        { id: 'images', label: '镜像', icon: <IconDisc /> },
        { id: 'storage', label: '存储与 ISO', icon: <IconLayers /> },
        { id: 'ipam', label: 'IP 地址台账', icon: <IconLink /> },
        { id: 'regions', label: '区域', icon: <IconMapPinStroked /> },
        { id: 'node-groups', label: '节点组', icon: <IconLayers /> },
    ] },
    { id: 'system', label: '系统管理', items: [
        { id: 'administrators', label: '用户与权限', icon: <IconSafeStroked /> },
        { id: 'audit', label: '审计日志', icon: <IconArticle /> },
        { id: 'ops-security', label: '告警与令牌', icon: <IconSafeStroked /> },
    ] },
];
