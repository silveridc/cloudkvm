import type { Locale } from './messages';

const exactMessagesZh: Record<string, string> = {
    // API.resx
    'Bad Request': '请求参数错误',
    'Not Found': '资源不存在',
    'Success': '请求成功',
    'Invalid request parameters': '请求参数错误',
    'Resource not found': '资源不存在',
    'Your sign-in session is invalid or expired. Please sign in again.': '登录状态无效或已过期，请重新登录',
    'Incorrect username or password.': '用户名或密码错误',
    'Cluster request failed': '节点请求失败',
    'The supplied value is invalid.': '提供的值无效',
    'Action must be start, shutdown, reboot, or force-off.': '操作必须为 start、shutdown、reboot 或 force-off',
    'Type must be linux or open-vswitch.': '类型必须为 linux 或 open-vswitch',
    'Idempotency-Key is required and must be at most 128 characters.': '必须提供 Idempotency-Key，且长度不能超过 128 个字符',
    'Idempotency-Key was already used for a different request.': '该 Idempotency-Key 已用于其他请求',
    'Operation queue is full.': '操作队列已满',
    'Operation accepted.': '操作已受理',
    'waitSeconds must be between 0 and 30.': 'waitSeconds 必须在 0 到 30 之间',
    'Method not allowed.': '请求方法不允许',
    'Internal server error.': '服务器内部错误',
    'The operation owner stopped before completion; the outcome may be unknown.': '任务所属主控在完成前离线，操作结果可能未知',
    'Remove Sock Fail': 'sock 文件移除失败',

    // AdminRequestGuardMiddleware
    'Permission denied.': '无权执行此操作。',
    'Node is in maintenance mode and is not accepting host changes.': '节点处于维护模式，暂不接受宿主变更。',

    // NodeConnectionCheck
    'RPC token is not configured.': '尚未配置 RPC 令牌。',
    'Host connection succeeded; node inventory is unavailable. Check the agent version.': '宿主连接正常；节点清单不可用，请检查代理版本。',
    'Host and node inventory connections succeeded.': '宿主与节点清单连接正常。',
    'Agent is reachable; libvirt status check failed.': '代理可达；libvirt 状态检查未成功。',
    'Node rejected authentication. Check the RPC token.': '节点拒绝认证，请检查 RPC 令牌。',
    'Node check timed out. Check the address and network.': '节点检查超时，请检查地址与网络。',
    'Unable to connect to the node. Check the agent, HTTPS certificate, and network.': '无法连接节点，请检查代理、HTTPS 证书和网络。',

    // ResourceStore*
    'Only the built-in super administrator can confirm node agent identity.': '只有内置超级管理员可以确认节点代理身份。',
    'Node is already bound to another agent. Remediate related resources before running the agent replacement workflow.': '节点已绑定其他代理，必须先处理关联资源后再执行专用的代理更换流程。',
    'The resource was modified by another request. Refresh and try again.': '资源已被其他请求修改，请刷新后重试。',
    'Node directory ID must be a valid 32-character identifier.': '节点目录 ID 必须为有效的 32 位身份标识。',
    'Node or virtual machine identity changed. Reload before editing notes.': '节点或虚拟机身份已变化，请重新加载后再编辑备注。',
    'Node directory identity changed. Reload before editing notes.': '节点目录身份已变化，请重新加载后再编辑备注。',
    'Virtual machine metadata revision changed. Reload and try again.': '虚拟机备注版本已变化，请重新加载后重试。',
    'Region does not exist.': '区域不存在。',
    'Node group already contains nodes; its region cannot be changed directly.': '节点组已有节点，不能直接更换其区域。',
    'RPC token must contain printable ASCII characters and be at most 4096 characters.': 'RPC 令牌必须为可打印 ASCII 字符，且长度不得超过 4096。',
    'An RPC token is required when creating a node.': '创建节点必须提供 RPC 令牌。',
    'Node group does not exist.': '节点组不存在。',
    'Node and node group must belong to the same region.': '节点与节点组必须属于同一区域。',
    'Image must be a safe qcow2 file name and architecture must be x86_64.': '镜像必须为安全的 qcow2 文件名，架构必须为 x86_64。',
    'Node configuration changed during probe. Check again.': '探测期间节点配置已变化，请重新检查。',
    'Name or file name already exists.': '名称或文件名已存在。',
    'Resource is still referenced or a related resource changed.': '资源仍被引用，或关联资源已变化。',
    'Node name must be 1-63 letters, digits, dots, underscores, or hyphens.': '节点名称必须为 1–63 个字母、数字、点、下划线或短横线。',
    'Node address must be an HTTPS root URL without path, credentials, query, or fragment.': '节点地址必须为 HTTPS 根地址，不能包含路径、凭据、查询或片段。',
    'Resource not found.': '资源不存在。',

    // ClusterManagementService
    'Load the VM adoption preview first to confirm its UUID and configuration revision.': '请先获取当前虚拟机的接管预检，确认 UUID 和配置版本。',
    'Full adoption requires the current storage preview fingerprint. Refresh the preview and confirm the storage scope.': '完全接管需要当前存储预检指纹，请刷新预检并确认接管资源。',
    'Virtual machine name or adoption preview data is invalid.': '虚拟机名称或接管预检信息无效。',
    'Adoption is disabled on the node or the VM configuration changed. Refresh the preview and confirm again.': '节点未开放配置接管，或虚拟机配置已发生变化。请重新预检后确认。',
    'The node rejected adopting this virtual machine configuration.': '节点拒绝接管此虚拟机配置。',
    'The node agent does not support VM adoption yet. Upgrade the agent first.': '节点代理尚不支持配置接管，请先升级代理。',

    // VirtualMachineMetadataService / VmNetworkService
    'Provide the current node directory ID and virtual machine UUID before editing notes.': '请提供当前节点目录 ID 和虚拟机 UUID 后再编辑备注。',
    'Node or virtual machine identity changed, or the current connection could not be verified. Reload before editing notes.': '节点或虚拟机身份已变化，或无法确认当前连接；请重新加载后再编辑备注。',
    'Node or virtual machine identity changed, or the current connection could not be verified. Reload and try again.': '节点或虚拟机身份已变化，或无法确认当前连接，请重新加载。',

    // VmOperationsService / VmResourceLimitService
    'Provide the current virtual machine name and UUID.': '请提供当前虚拟机名称和 UUID。',
    'Provide a valid UUID, current revision, and in-range policy values.': '请提供有效 UUID、当前 revision 和范围内的策略值。',
    'Select 1-50 unique virtual machines with valid UUIDs and specify start or shutdown.': '请选择 1–50 台不重复的虚拟机，提供 UUID，并指定 start 或 shutdown。',
    'Missing permission for virtual machine power actions.': '没有虚拟机电源操作权限。',
    'Node or VM identity, policy, or revision changed, or the node cannot perform this operation. Reload and try again.': '节点或虚拟机身份、策略或 revision 已变化，或当前节点不可执行此操作，请重新加载。',
    'Invalid virtual machine operations request.': '虚拟机运维请求无效。',
    'Node, virtual machine, configuration revision, or device state changed. Reload and confirm again.': '节点、虚拟机、配置版本或设备状态已变化，请重新加载并确认。',
    'The current account is not authorized to access this node or perform this operation.': '当前账号无权访问该节点或执行此操作。',
};

const fieldLabelsZh: Record<string, string> = {
    'Agent identity': '代理身份',
    'Virtual machine identity': '虚拟机身份',
    'Region name': '区域名称',
    'Node group name': '节点组名称',
    'Display name': '显示名称',
    'Image name': '镜像名称',
};

const patternMessagesZh: [RegExp, (match: RegExpMatchArray) => string][] = [
    [/^(.+) must be a valid UUID\.$/, match => `${fieldLabelsZh[match[1] ?? ''] ?? match[1]}必须为有效的 UUID。`],
    [/^Virtual machine (notes|display name) must not exceed (\d+) characters and must not contain unsupported control characters\.$/, match => `虚拟机${match[1] === 'notes' ? '备注' : '显示名称'}长度不得超过 ${match[2]}，且不能包含不支持的控制字符。`],
    [/^(.+) is required and must be at most (\d+) characters\.$/, match => `${fieldLabelsZh[match[1] ?? ''] ?? match[1]}不能为空，且长度不得超过 ${match[2]}。`],
    [/^Description must be at most (\d+) characters\.$/, match => `说明长度不得超过 ${match[1]}。`],
];

export function translateApiMessage(message: string, locale: Locale): string {
    if (!message || locale === 'en-US') return message;
    const trimmed = message.trim();
    const direct = exactMessagesZh[trimmed];
    if (direct) return direct;
    for (const [pattern, format] of patternMessagesZh) {
        const match = trimmed.match(pattern);
        if (match) return format(match);
    }
    return message;
}
