# AGENTS.md

This file provides guidance to Codex (claude.ai/code) when working with code in this repository.

## 构建与检查

在仓库根目录执行，使用 **.NET 10 SDK**。解决方案为 `kvm.slnx`，没有 `global.json` 固定 SDK 版本。

```powershell
dotnet restore kvm.slnx
dotnet build kvm.slnx --no-restore

# 格式与分析器检查，不修改文件
dotnet format kvm.slnx --verify-no-changes --no-restore

# 自定义回归测试入口
dotnet run --project Tests/Kvm.RegressionTests
```

所有项目启用 nullable、implicit usings、XML 文档生成和 `TreatWarningsAsErrors`，并使用 StyleCop.Analyzers。XML 文档按需添加：与参考项目一致，豁免缺少文档的 `CS1591` 和相应 StyleCop 诊断，但保留已有 XML 的正确性检查。格式约定见根目录 `.editorconfig`。

`Tests/Kvm.RegressionTests` 是控制台可执行程序，不是测试框架项目。断言失败即非零退出。入口 `Program.cs` 顺序执行缓存/幂等与 VNC 票据、VM 配置、指标、节点清单/执行日志、资源目录及访问控制检查；没有单个测试或测试组筛选参数，不能使用 `dotnet test --filter`。设置 `KVM_TEST_MYSQL` 后会在指定的可丢弃 MySQL 服务器上创建并删除独立的每次运行数据库，需要账号有 CREATE/DROP DATABASE 权限。Control 可通过 `KVM_TEST_MYSQL_CONTROL` 指定单独的测试服务器；未配置的集成检查打印 `SKIP`。

Redis 集成检查需要单独启用：

```powershell
$env:KVM_TEST_REDIS = 'localhost:6379,abortConnect=true'
try {
    dotnet run --project Tests/Kvm.RegressionTests
} finally {
    Remove-Item Env:KVM_TEST_REDIS -ErrorAction SilentlyContinue
}
```

使用可丢弃的测试 Redis。该分支验证两个服务实例之间的 Lua 原子操作和一次性票据 GETDEL 路径，使用独立的每次运行 key 前缀，不执行数据库 flush。未设置变量时会打印 `SKIP`；默认测试通过不代表 Redis 或 Linux/KVM 集成已验证。

## 管理前端

`Frontend` 是 React 19 + TypeScript + Vite + Semi Design 管理界面，使用 Node.js 22.12+。在仓库根目录运行：

```powershell
pnpm --dir Frontend install --frozen-lockfile
pnpm --dir Frontend run dev        # https://localhost:5173/ui/
pnpm --dir Frontend run lint
pnpm --dir Frontend run deploy     # 构建并复制到 Control/wwwroot/ui

# 首次安装浏览器，随后复验构建产物
pnpm --dir Frontend exec playwright install chromium
pnpm --dir Frontend run build
pnpm --dir Frontend test
```

开发代理默认指向 HTTPS Control `7075`；通过 `Frontend/.env.local` 的 `KVM_CONTROL_URL` 配置目标，仅本机证书不受 Node 信任时设置 `KVM_PROXY_INSECURE=true`。部署后由 Control 的 `/ui/` 同源提供静态文件；`dotnet publish` 前先运行前端部署命令。构建和部署目录均被 Git 忽略，干净克隆需要重建。完整说明见 `Frontend/README.md`。

`src/api.ts` 负责业务 envelope、认证、取消和超时，`hooks.ts` 管理采集刷新、变更幂等键及 hash 路由；页面按需加载。节点和操作 ID 属于路由的一部分，书签需保留节点。排队请求只代表受理，执行成功由操作终态判断。配置更新区分持久/运行结果，VNC 沿用同源 cookie 和一次性协议。令牌默认保留在内存，可选当前标签页 sessionStorage，不在前端环境变量中固化。

Semi React 19 adapter 必须在入口顶部导入；按组件导入时需要保留 `src/styles.css` 的基础主题 CSS 入口，否则组件变量缺失。`scripts/verify.mjs` 驱动生产构建的真实 Chromium 界面，用网络夹具隔离 API/控制台目的地，结果与截图写入 `test-results/browser`；这不验证实际宿主和 VNC 传输。复验方法见 `Frontend/.Codex/skills/verify/SKILL.md`。

## 开发运行与配置

`Control` 和 `Cluster` 是分别启动的服务。先按 `README.md` 配置各进程的环境变量；下面的端口只是本地示例，不是仓库默认值：

```powershell
# 在两个终端分别运行，使用本机可用的 HTTPS 开发证书
dotnet run --project Control --no-launch-profile -- --environment Development --urls https://localhost:7075
dotnet run --project Cluster --no-launch-profile -- --environment Development --urls https://localhost:7226
```

`Properties/launchSettings.json` 被 Git 忽略，不要依赖其中的端口或 profile 作为干净克隆的启动约定。

- **两端均须配置独立的 MySQL 8.0+ 数据库。** 数据库仅需设置 `ConnectionStrings__MySql`。服务启动时应用各自 EF Core 迁移，自动初始化空库中的表，不创建数据库或数据库账号，也没有旧 SQL 升级兼容、SQLite 或业务资源内存回退。持久化代码按应用内的 `Data/Entity`、`Data/Context`、`Data/Migrations` 组织。
- Control 通过 `Access__BootstrapUserName` / `Access__BootstrapPassword` 在空账号表创建首个管理员，已有账号不会在重启时重置。管理 API 通过 ASP.NET Core Authentication 仅接受账号会话 `Authorization: Bearer <token>`；节点 gRPC 调用也使用 `authorization: Bearer <rpc-token>`。
- 节点 RPC 令牌与管理凭据独立。`Clusters:Nodes` 仅在第一次初始化资源目录时导入；后续从数据库编辑，不会用配置覆盖或重建已删除记录。
- Control 在非 Development 环境必须配置 `ConnectionStrings__Redis`；Development 缺省可退回进程内存缓存。
- `DataProtection__KeyDirectory` 在非 Development 环境必填，用来保护数据库内的节点 RPC 令牌；保留、备份并在共享数据库的 Control 实例间共享同一密钥目录。自定义目录需自行设置文件权限与静态加密。
- 节点地址必须是 HTTPS 根地址；`AllowSelfSignedCertificate=true` 仍保留主机名验证，不是跳过全部 TLS 校验。
- Cluster 的宿主功能需要 Linux 上的 libvirt、`qemu-img`、`ip`、`nft`；使用 Open vSwitch 时还需要 `ovs-vsctl`。Windows 上能构建并运行纯逻辑回归检查，不等于能执行宿主操作。
- 网络变更默认拒绝：先配置 `Network:AllowedBridgePrefixes`、`Network:AllowedPorts` 和 NAT CIDR 白名单。创建 VM 使用的桥另由 `Provisioning:AllowedBridges` 控制。

## 整体架构

主链路为 **管理 HTTP → Control 控制器 → 后台队列或直接 RPC → HTTPS gRPC → Cluster 宿主服务 → libvirt/QEMU/Linux 网络命令**。

- **Control**：ASP.NET Core 管理 HTTP API、异步操作状态、指标快照和静态 noVNC 资源。`Control/Program.cs` 组织配置绑定、DI、后台服务与中间件。
- **Cluster**：每个 Linux 宿主上的 gRPC 代理。`Cluster/Program.cs` 同时启用 HTTP/1.1 与 HTTP/2，在 `/rpc` 下映射 `ClusterAgentService`，另在 `/consoles` 提供经节点认证的 WebSocket 转发；Control 的 `RpcPathHandler` 为 gRPC 请求添加 `/rpc` 前缀。旧的 `Cluster/Controllers/ApiController.cs` 已从编译中排除，不是活动 API。
- **根目录 `cluster_agent.proto`**：共享 protobuf 契约，C# 命名空间为 `Kvm.Protos`。Control 直接生成客户端，Cluster 直接生成服务端；不要编辑 `obj` 下的生成文件。协议变更通常需同时调整 Control 的请求/响应映射和 Cluster 实现。回归项目通过 `ClusterApp` 程序集别名引用 Cluster，区分两端各自生成的消息类型。
- `Control/wwwroot/noVNC` 是静态控制台前端；`pve-manager` 不在 .NET 解决方案或当前服务调用链中，不应当作运行依赖。

### 请求、异步操作与状态

管理路由采用 `Asp.Versioning.Mvc`（默认 `v1.0`）并从 `/api/v1/admin/clusters` 开始（路由段不使用连字符，如 `vms`、`nodegroups`、`natrules`、`audits`），控制器位于 `Control/Controllers` 且仅负责请求转发，业务逻辑集中在 `Control/Services`。VM 创建、删除、开关机、接管以及 bridge/NAT 变更走 `OperationQueue` → `OperationWorker` → gRPC，返回 **202 和指向操作资源的 `Location`**；同步查询与创建/更新/控制台接口返回 **200**，未知路径由 `Control/Middlewares/AdminRequestGuardMiddleware` 放行返回 **404**；集群列表的指标读取本地快照。

`INodeRegistry` 由数据库资源目录构造不可变快照，本实例变更后刷新，其他实例每 5 秒刷新。`ClusterClientFactory` 每次 RPC 调用重新解析当前节点地址、令牌及维护状态，按连接指纹复用通道；替换的通道等待活动调用结束。它不缓存查询结果。

排队接口要求去除首尾空白后长度为 1–128 的 `Idempotency-Key`。`OperationCache` 按小写节点名、操作类型和幂等键确定预留范围，用请求体的 SHA-256 指纹检查是否一致：同范围同请求复用操作，不同请求返回 409。Redis Lua 保证跨 Control 实例的原子预留与状态更新；Development 的内存回退只有进程内语义。

区分**共享记录**和**本地执行**：队列是有界的进程内待执行链表，以 `Channel` 唤醒 worker，保存可执行委托，容量包括排队和执行中的工作。Redis 保存操作记录、幂等预留、节点历史、实例心跳及 VNC 票据，**不是持久任务队列，没有任务重放机制**。查询未完成操作时，若其所属 Control 实例心跳已消失，会将操作标记为 `Aborted`。

`POST /clusters/{node}/operations/{id}/cancel` 仅能把 `Queued` 原子转换为 `Cancelled`，与 worker 的执行认领竞争。需要 `operation.read`、原动作权限及原操作者身份或内置管理员身份，节点和对象范围仍生效。`vm.provision`、`images.upload` 的持久意图必须由业务接口协调，不接受通用取消。取消保留幂等预留；修改队列或缓存写入时必须保留执行代次和取消终态保护，并升级全部 Control 实例，不支持与旧写入路径混跑。

### 宿主能力与资源边界

`ClusterAgentService` 把 protobuf 请求转换为 `Cluster/Interface` 的调用；宿主命令执行集中在 `Cluster/Services`，使用 `ProcessStartInfo.ArgumentList`、禁用 shell，并处理超时与取消。`VirshClient` 操作 libvirt，`VirtualMachineProvisioner` 管理 VM 和存储，`VirtualMachineConfigurationManager` 协调配置，`HostNetworkClient` 操作 bridge、OVS 和 nftables NAT。

操作仅针对受管资源：域 UUID 必须匹配 `urn:kvmcontrol:managed` 元数据，VM 存储使用匹配的 `.managed-by-kvmcontrol` 标记并检查目录边界；bridge 和 NAT 也有各自的所有权标记。不要绕开这些校验。

现有域默认保持不接管；Cluster 的 `Provisioning:AllowExistingVirtualMachineAdoption` 缺省 false。启用后管理员以 `vm.adopt` 权限逐台发现、预检并经队列确认，绑定 UUID 和 inactive XML 指纹，不在安装或启动时自动接管。配置接管仅修改持久管理元数据，保留原有设备和状态；`configOnly` VM 允许 CPU/内存和电源管理，禁止删除、扩容和控制台凭据修改，配置 DTO 的 `systemDisk` 缺失/null。完整接管 `fullAdopted` 先持久化 UUID/存储指纹绑定的不可变清单再写元数据；配置接管可经新预检升级。只有清单中通过独占普通文件身份校验的 raw/qcow2 磁盘与 NVRAM 可以取得存储所有权；域快照或无法验证的引用阻止完整接管/危险操作，配置接管仍可用。删除默认保留存储，显式删除只处理清单精确文件，不递归目录，并保留删除 tombstone 防止重试落回同名目录清理。共享文件、backing chain、链接、系统路径和基础镜像保留。部署 `init-config --role cluster --existing-vms keep|manual` 只决定新配置是否开放手动接管，已有配置不被覆盖。

VM 创建、删除、配置读取/更新和扩容共享按名称散列的**进程内**锁；创建另有全局 provisioning 锁。它们不是分布式锁，也不覆盖所有电源或 VNC 操作。

配置更新走 inactive XML → 定向修改 → `virsh define` → 持久配置读回校验；可选的 live 修改与持久结果分开，live 失败不代表持久更新回滚。磁盘仅允许扩容：原生受管 VM 要求唯一的 qcow2 `vda` 指向受管目录的 `disk.qcow2`；完整接管按已验证清单和 boot target 选择 raw/qcow2 文件，扩容前重查身份、引用和快照。复用现有 XML parser、mutator、configuration policy 和锁，不在 HTTP/gRPC 层另建实现。

### VM 运维与诊断

VM policy 使用独立 `urn:kvmcontrol:vm-operations` 元数据，绑定 UUID 与 inactive XML revision；删除保护必须同时覆盖预检、实际删除和创建回滚，不得把目录所有权 marker 当作未保护的证明。批量启停仅处理明确选择的 1–50 台 VM，按策略排序，逐台返回真实结果；正常关机超时不会强制断电。宿主自启另由 `VmOperations:Enabled` 默认关闭，开启后还需每 VM opt-in；Linux 可信目录中的 boot fence 必须先于枚举和宿主动作持久化，同一次 boot 不重放，agent 晚于启动窗口启动也不补开机。

VM limits 以 UUID、revision 和明确 MAC/磁盘 target 定位，null 保留、0 清除，Mbps 为十进制单位。持久 define 与读回先于可选 live 应用，部分成功不得宣称回滚；configOnly 禁止设备限速修改，fullAdopted 保留清单验证。宿主诊断仅限内置超级管理员且需要 `inventory.read`，固定读取四个 systemd units；只返回 allowlist 结构，不返回 journal MESSAGE、任意命令或原始 stderr。

### 指标与控制台

- Control 的 `MetricsPollingService` 有界并发轮询节点，`MetricsStore` 保存进程内快照；集群列表不做请求时节点扇出。轮询失败保留最后成功值，在线状态依据成功时间判断。Cluster 从 procfs 和受管活动域的 `virsh domstats` 采集指标；VM CPU 需要前后样本。protobuf 可选字段的缺失应保留为缺失/null，不要补成零。
- VNC 链路为 **浏览器 noVNC → 同源 Control WebSocket → YARP/HTTPS → Cluster WebSocket → loopback websockify → loopback VNC TCP**，不是公开宿主 VNC 端口。Cluster HTTPS 同时启用 HTTP/1.1 与 HTTP/2。创建控制台时生成临时节点会话/密码，再由 Control 发一次性票据；密码放在 noVNC URL fragment，票据放在 Secure、HttpOnly、SameSite=Strict cookie 中。`VncConsoleProxy` 校验同源并原子消费票据（Redis GETDEL），仅向当前可用且非维护节点注入服务端 Bearer 与 session header，不透传浏览器敏感头。Cluster 原子消费会话、重查受管 VM UUID 和 VNC 端口后，将 session ID 注入内部 Host；websockify 通过 `--host-token` 和 `JSONTokenApi` 从独立 loopback HTTP 回调一次性取回端口，不写每次连接的 token 文件。websockify 由 Cluster 惰性启动并仅管理自己的子进程，默认独立端口 `6081`，回调端口 `0` 自动分配；不要接管或停止其他 websockify。两端 cleanup 服务清理过期资源。

### 认证与响应

管理接口位于 `/api/v1/admin` 下：`auth` 管理账号会话，`resources` 管理区域/节点组/节点/镜像元数据，`access` 管理账号和权限，`audits` 按数字 ID 游标读取审计；现有宿主接口保持 `/clusters/{node}`。角色为 administrator/operator/reader；节点范围同时约束接口和全局列表，非 `access.manage` 账号不返回角色列表；仅超级管理员可执行的操作使用 `[AdminSuperAdmin]` 策略。资源更新/删除要求当前 `revision`，冲突返回 409，关联资源删除受外键约束。资源和账号变更与审计在同一数据库事务中。

管理账号使用 PBKDF2 密码哈希和仅存哈希的 12 小时随机会话；每次请求重读账号启用状态、角色及范围。Control 使用 ASP.NET Core Authentication 和权限策略，仅接受 Bearer 会话；节点 RPC 使用独立的 Bearer 令牌。Control 中间件统一位于 `Control/Middlewares`（`ApiResponseMiddleware`、`AdminRequestGuardMiddleware`），负责响应包装、默认拒绝和维护模式检查；两端 RPC interceptor 处理节点认证与 RPC 异常。异常在 HTTP/RPC 边界转换为脱敏响应，不直接暴露宿主命令错误。

所有管理控制器的普通权限均集中在 `AdminEndpointPermissionCatalog.CreateDefault()`（18 个控制器 / 132 个 action，含 127 个普通权限声明），使用 `For<TController>().Require(permission, nameof(Action))` 精确声明。MVC convention 为每个 selector 添加原 `AdminPermissionAttribute` metadata，由标准授权中间件执行；不按 HTTP verb 猜权限，不自动给未登记 action 放行。`AdminSuperAdmin`、`AdminSelfService`、`AllowAnonymous`、`ManagementMetadataOnly` 与业务对象 scope 校验仍独立保留。

队列记录操作者、目标与关联 ID，并在执行前重新校验账号和节点策略；直接配置/扩容/控制台变更由 `ManagementAuditFilter` 审计。数据库、Redis 与宿主 RPC 没有跨系统原子事务；开始审计失败阻止宿主变更，终态审计失败记录错误且保留实际宿主结果，后续任务查询可重试写入。Cluster 在自身数据库保存清单快照和执行日志，启动时把中断记录标记为 `Unknown`，不重放操作。

HTTP 响应复用 `Control/Model/Response` 与 `Control/Middlewares/ApiResponseMiddleware`，格式为 `{status,message,data,time}`，其中 `status` 是业务码，`time` 是 Unix 秒。JSON 属性与字符串枚举使用 camelCase；本地化资源在 `Control/Resources/Localization`，默认 `zh-CN`，另支持 `en-US`。

## 代码格式与保留约定

用户指定 `D:\projects\hutao\server` 的**当前手写源码**作为 C# 风格参考；对应规则落实到本仓库根目录 `.editorconfig`。不要仅依据参考仓库旧指导文档推断，也不引入其业务结构或依赖。

- 四空格缩进、LF、末尾换行；采用 Allman 大括号和带大括号的控制流。方法使用块体，即使只有一个 `return`；自动属性、短初始化器和表达式 lambda 可以保持简洁。
- 使用显式局部类型，不使用普通 `var` 声明；允许目标类型 `new(...)`、集合表达式和主构造函数注入依赖。保持 nullable 和 implicit usings 启用。
- 文件作用域 namespace，using 放在文件顶部、namespace 外，按普通字母顺序排列，不强制 `System` 置顶或额外分组；共用导入维护在现有 `GlobalUsing.cs`。参考仓库对此有配置冲突，遵循其手写源码的排列方式。
- 私有字段（含静态字段和私有常量）为 `_camelCase`；类型和非字段成员使用 PascalCase，接口使用 `I` 前缀。通常不添加 `this.`。
- **XML 文档按需添加，不写中文 XML，也不为显而易见的类型、参数、属性批量补注释。** 必要说明使用简洁英文，重点解释单位、所有权、并发、部分成功或协议约束，而不是复述代码。DI 生命周期说明使用 `// Scoped`、`// Singleton`、`// Transient`。这不要求修改中文本地化资源或用户可见文案。
- 按功能组织相关类型和成员，不强制按访问级别或 static/instance 重排。
- 参考服务普遍使用 `.ConfigureAwait(false)`，本仓库现有异步路径没有统一采用；这是涉及 continuation 行为的差异，不作为格式批量添加。新增异步代码结合调用上下文决定，并保留取消语义。
- **保持 `Control/Program.cs` 与 `Cluster/Program.cs` 现有硬编码 Sentry 配置**：不要迁移 DSN 到 appsettings、环境变量或 secret store，也不要顺带改采样或 PII 设置，除非用户明确要求。
