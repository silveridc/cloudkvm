# KvmControl 管理前端

React 19、TypeScript、Vite 和 Semi Design。管理 API、noVNC 静态资源及 WebSocket 均通过同源 Control 访问。这是管理控制台，不是用户自助门户；管理账号、自定义角色和对象范围不代表租户隔离。

## 本地开发

需要 Node.js 22.12+、pnpm 10.33.0 和 .NET 10 SDK。使用 package.json 中固定的 pnpm 版本；可通过 Corepack 安装。依赖统一使用 pnpm-lock.yaml。在仓库根目录执行：

```powershell
pnpm --dir Frontend install --frozen-lockfile

# Control 终端：先按根 README 创建独立 MySQL 数据库并配置凭据。
$env:ConnectionStrings__MySql = 'Server=<host>;Database=kvm_control;User ID=<user>;Password=<secret>;SslMode=VerifyFull;'
$env:Access__BootstrapUserName = '<initial-admin>'
$env:Access__BootstrapPassword = '<12-to-128-character-password>'
$env:DataProtection__KeyDirectory = '<persistent-key-directory>'
dotnet run --project Control --no-launch-profile -- --environment Development --urls https://localhost:7075

# 另一个终端启动前端。
pnpm --dir Frontend run dev
```

打开 `https://localhost:5173/ui/`。首次访问需信任本机开发证书。默认使用管理账号登录，也可切换为兼容管理令牌登录；管理凭据与节点 RPC 令牌相互独立。首次账号只在账号表为空时由引导配置创建，不会在重启时重置。

开发代理默认连接 `https://localhost:7075`。需要更换地址时复制 `.env.example` 为 `.env.local`，设置 `KVM_CONTROL_URL`。如果 Node 不信任本机 Control 开发证书，可仅在本地设置 `KVM_PROXY_INSECURE=true`；该选项不影响后端对 Cluster 的 TLS 校验。不要将令牌放进 `VITE_*` 环境变量或前端构建产物。

## 构建与部署

```powershell
pnpm --dir Frontend run lint
pnpm --dir Frontend run build
pnpm --dir Frontend run deploy
```

`deploy` 会先构建，再将产物复制到 `Control/wwwroot/ui`。启动 HTTPS Control 后打开 `/ui/`；发布后端前运行部署命令，使 `dotnet publish` 包含前端静态文件。

若要作为服务直接预览构建产物，可在终端运行：

```powershell
pnpm --dir Frontend run preview --host 127.0.0.1 --port 4173
```

Vite 开发代理保持浏览器的 Host/Origin，noVNC 票据和 VNC WebSocket 都由 Control 同源处理。控制台使用现有 `/noVNC/vnc_lite.html?scale=true` 入口，保留工具栏、剪贴板和 CtrlAltDel；临时 VNC 密码仅通过 URL fragment 传入并在读取后清除，同源 `/api/v1/consoles` WebSocket 使用一次性 HttpOnly cookie。部署脚本只替换自身清单标记的旧产物，拒绝覆盖未标记文件；构建和部署目录被 Git 忽略。

## 浏览器复验

以下命令使用生产构建与隔离的 API 夹具复验界面，不连接实际宿主。

在仓库根目录执行：

```powershell
pnpm --dir Frontend exec playwright install chromium
pnpm --dir Frontend run build
pnpm --dir Frontend test
```

`pnpm test` 使用 `scripts/verify.mjs` 启动随机端口的 HTTPS 生产预览，并用 Chromium 操作实际界面。脚本拦截管理 API 和 noVNC 目标，阻止访问其他地址，无需连接真实 Cluster。结束时自动关闭浏览器和预览服务。

既有夹具场景包括账号/兼容令牌登录与会话恢复、资源增删改查和版本冲突、节点令牌隐藏与检查、镜像目录与实际清单、管理员与结构化审计分页、只读/操作员节点范围，以及缺失指标、配置部分成功和重试、磁盘目标容量、VNC 标签页令牌隔离、网络重试幂等键、任务书签与高精度游标、主题和 390px 布局。报告和截图保存在 `Frontend/test-results/browser`。这不是本轮新增 RBAC/IPAM/镜像/身份功能已通过的声明；夹具不验证 Linux 宿主操作或实际 VNC 数据传输。

## 管理流程

- 界面参考 classic 的白色顶栏、分组侧栏与浅灰卡片布局，统一表格、表单及深色主题。桌面侧栏可折叠；手机宽度使用紧凑分组导航，宽表格在卡片内横向滚动。概览 ECharts 支持滚轮缩放、拖动平移、双击及按钮还原，刷新与切换主题保留视图范围。
- 分组侧栏包含工作空间、资源目录和访问管理。区域、节点组、节点及镜像目录支持带版本号的编辑；冲突时保留错误并允许重新载入。节点名固定，RPC 令牌仅在写入时输入，留空编辑会保留原值。停用节点保留目录，维护节点允许查询并暂停新宿主变更。
- 内置 administrator/operator/reader 与自定义管理角色共同使用同一管理登录入口。内置管理员管理账号、角色及节点/IP 池/镜像版本对象范围；`access.manage` 只能属于内置 administrator，不可授予自定义角色。界面按动作权限显示功能，服务端仍逐次独立授权；对象范围不自动授予动作，写入/登记也不隐含读取。角色与账号更新需要当前 revision；退出撤销当前会话。
- 内置管理员选择母机，打开“镜像 → 登记镜像”，按页面显示的根目录通过 SSH/SCP 放入独立 qcow2。使用 root 或代理服务账号持有的普通文件，确保验证环境和 QEMU 可读。填写完整绝对路径或直属文件名即可新建版本，名称、系统和架构可调整。给已有版本添加副本时须匹配原内容。节点自动读取容量、计算 SHA-256 并隔离验证。浏览器仅提交登记信息，不传镜像文件。只有已启用且在目标节点有 Ready 副本的镜像可创建虚拟机。停用不会影响原文件或已有虚拟机。
- 基础设施概览通过 ECharts 对比在线节点的 CPU、内存和存储使用率，离线或缺失指标留空，可展开查看数据。图内滚轮缩放、拖动平移，底部滑块选择范围；双击或“重置视图”还原。自动刷新和主题切换保留当前缩放。虚拟机详情页显示近 1 小时、24 小时或 7 天的 CPU、内存、网络、磁盘吞吐及 IOPS 分钟采样，缺失值留空。
- 列表可搜索已规划的主 IP。独立详情页对照网络配置和客户机上报的地址，未配置或未运行 QEMU Guest Agent 时会标明缺失。新建虚拟机自动生成可修改的本地单播 MAC。虚拟机支持创建、查询、配置 CPU/内存、系统盘扩容、电源操作、删除与打开 noVNC。创建选择获授权的不可变镜像版本及当前节点已验证 Ready 副本；旧 basename 也不能绕过副本验证。VM 显示名称/备注仅保存在 Control，绑定节点目录 `nodeId` + VM UUID，保存使用 revision 和当前身份核对，不修改 libvirt 技术名。删除必须携带当前详情的 `expectedUuid`，不按同名对象推断身份。
- 现有虚拟机默认不接管。管理员可在节点显式启用 `Provisioning__AllowExistingVirtualMachineAdoption=true` 后，点击“接管现有虚拟机”逐台预检并输入名称确认；打开普通 VM 页不会自动发现外部域。接管请求绑定 UUID 与当前配置指纹，预检后变化需重新确认。“仅配置接管”允许 CPU/内存及电源管理，不显示删除、磁盘扩容或 VNC 功能，也不迁移原有磁盘。“完全接管”另要求存储预检指纹和独立确认，配置接管可通过新预检升级；预览逐项显示文件名、所有权、扩容能力与保留原因。完整接管的删除确认默认保留存储，显式删除只针对后端清单中已核验的文件，不删除保留资源或所在目录；不支持的快照/共享引用仍由节点拒绝。
- CPU/内存修改区分持久配置与运行配置；持久成功而运行失败时保留两个结果，可再次尝试应用运行配置。磁盘容量是扩容后的总 GiB，仅支持增长。
- 网络页管理 Linux/OVS 网桥和 IPv4 NAT。节点端的资源所有权和白名单校验仍生效。
- IP 台账管理 IPv4 池、显式登记地址及节点目录 ID/网桥绑定，不是 DHCP、扫描器或联网探测。创建可选池并由服务端原子预留、生成固定的 Cloud-init 网络快照，不能同时覆盖池内 IP/网关/DNS/搜索域；未选择池时 UI 使用 DHCP，不生成 IPAM 分配。生成配置不代表客户机已应用或联网。
- 节点能力对话框区分目录 ID、发现的持久 agent ID 和已绑定 ID；内置管理员核实后输入发现 ID 显式确认。改变地址不自动信任新代理，同名节点也不能代替原代理处理旧意图；已绑定的不同 agent ID 会被拒绝，当前没有通用替换/资源补救流程。
- 排队变更保留同一意图的幂等键用于网络失败后的重试；受理不等于执行成功。任务页使用 `/api/v1/admin/clusters/{node}/operations/page` 的服务端过滤和不透明游标；短页/空页也可能有 `hasMore`，按 `nextCursor` 继续。游标一小时过期、绑定过滤条件，锚点变化需重新载入；详情独立长轮询，支持查看时间线和下载脱敏日志。创建待核对和镜像待核对页面按当前节点和权限列出持久记录。有限任务历史不等于持久业务状态，也不提供自动重放。
- 创建受理返回独立 `provisioningIntentId`；持久意图页查询原代理证据，可请求对账或安全终结，不重新创建。Unknown/Quarantined 继续占用地址；任务 Failed/Aborted、历史过期、同名 VM 消失或人工确认不是回收依据。只有固定原代理的持久终结、迟到创建隔离和精确域/存储清理证明才能释放，不提供强制空闲。
- 保留登记 ID，超时后先查询状态。查询和对账不会改动镜像。仅从未开始的 pending 意图可取消。原代理确认未发布且已清理后可安全终结，否则保持 Unknown 并保留配额。

默认管理令牌仅保留在内存中；可选择保留在当前标签页的 `sessionStorage`，退出或认证失败时清除。主题偏好单独存入 `localStorage`。操作详情 URL 包含节点；VM 详情书签为 `#/virtual-machines/{uuid}?node={name}&nodeId={directoryId}`，必须保留 UUID 与节点目录 ID，身份不匹配时拒绝回退到同名 VM。VNC 新窗口以 `noopener` 创建，不复制管理标签页的会话存储；票据与密码仍沿用后端的一次性协议。

部署此批功能必须统一升级前端、所有 Control 实例和所有 Cluster。自定义角色的旧 `role=reader` 哨兵仅避免旧代码误读为管理员，不保证旧二进制理解对象范围；禁止混跑或降级。容量、超时及 Linux `bwrap`/`prlimit`/`qemu-img` 沙箱依赖见[根 README](../README.md#configuration-limits)及[部署说明](../deploy/README.md)。

真实 VM、网络和 VNC 需要可用的 Linux Cluster。Windows 上可以验证界面、HTTP 鉴权及纯逻辑回归检查，但不能据此认定宿主操作可用。
