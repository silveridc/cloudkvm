# Linux / systemd 部署

入口：仓库的 `scripts/deploy-linux.sh`，或发布目录内自带的 `deploy-linux.sh`。目标为 Linux + systemd；Control 和 Cluster 可部署到不同机器。脚本不安装系统依赖、不创建数据库、不生成证书、不更改宿主网络，也不会运行 VM 变更。

## 1. 构建发布目录

构建机需要 **.NET 10 SDK**。包含 Control 时还需要 **Node.js 22.12+、pnpm 10.33.0**；Cluster 单独构建不需要前端工具。使用 Bash 和 GNU coreutils（Linux/WSL，Windows 也可用 Git Bash 构建）。从仓库根目录执行：

```bash
# 默认 all：Control + Cluster；也可以分别构建 --role control 或 --role cluster。
bash scripts/deploy-linux.sh build --role all --runtime linux-x64

# 指定输出目录（必须不存在，避免覆盖上一份发布）：
bash scripts/deploy-linux.sh build --role control --output ./artifacts/control-release
```

构建流程：`pnpm install --frozen-lockfile` → 前端 `deploy` → 各角色 `dotnet publish -c Release --self-contained false -p:UseAppHost=false`。请在独立源码工作目录构建；不要与运行中的 Windows Vite 共用 `node_modules`，否则 `pnpm install --frozen-lockfile` 无法替换被占用的原生依赖。使用锁文件，不运行任意远程安装脚本。Control 发布包含 `/ui/` 和 noVNC，不需要部署 Vite/Node 服务。默认输出到 `artifacts/kvmcontrol-<runtime>-<release>/`，含：

```text
Control/                  # 整个 dotnet publish 目录，按所选角色存在
Cluster/
config/*.env.example
RELEASE
RUNTIME
SHA256SUMS
deploy-linux.sh
DEPLOYMENT.md
```

**复制整个目录**，不要只复制 DLL。可先打包：

```bash
tar -C artifacts -czf kvmcontrol-release.tar.gz control-release
# 用自己的 scp/rsync 等受信通道传到目标机，解压到全新的暂存目录。
```

`SHA256SUMS` 检查所有普通文件与完整文件清单，额外夹带或缺失文件也会被拒绝；这只是传输完整性检查，不是签名或来源认证。root 只应安装自己构建或已验证来源的发布目录。目录不得有符号链接。不要把服务器凭据写入源码或发布包。升级时仍需完整的新发布目录，不覆盖旧包。

`linux-arm64` 适合支持该架构的 Control。**当前 Cluster 创建的客户机固定为 x86_64/q35，并使用 `/usr/bin/qemu-system-x86_64`**；脚本不会自动安装模拟器、调整固件或证明 ARM 上的 KVM 能力，常规 Cluster 请选择 x86_64 Linux。

## 2. 目标机先决条件

- **.NET 10 ASP.NET Core Runtime**（包含 `Microsoft.AspNetCore.App 10.*`），`/usr/bin/dotnet` 可用；只装基础 .NET Runtime 不够。
- systemd 正在运行，GNU coreutils、util-linux `flock`、`systemd-analyze`。
- MySQL 8.0+：Control 和每台 Cluster 分别使用独立数据库与账号。先由管理员创建空库和账号；应用账号在自己的库中需要 schema/DDL 和读写权限。应用启动时准备 schema，脚本不创建数据库或修改数据库账号。
- Control 的 Redis，以及持久的 DataProtection 密钥目录。共享 Control 数据库的实例还必须共享同一密钥；备份时数据库和密钥一起备份。
- 自备 HTTPS PFX 证书，名称匹配实际访问地址。脚本不使用开发证书，也不自动生成自签证书；Cluster 保持 HTTP/2。
- Cluster 宿主由管理员预先准备 libvirt、`virsh`、`qemu-img`、`qemu-system-x86_64`、`ip`、`bridge`、`nft`，按需准备 `ovs-vsctl`，并配置可用的 OVMF。镜像路径登记还必须具备 Linux **bubblewrap (`/usr/bin/bwrap`)**、**util-linux `prlimit` (`/usr/bin/prlimit`)** 和 `/usr/bin/qemu-img`；需允许配置的非特权 UID/GID 在隔离命名空间中读取只读验证输入。缺工具、禁止命名空间或资源限制失败时拒绝验证，不回退为非沙箱执行。目录权限、QEMU DAC、SELinux/AppArmor 和沙箱能力由宿主管理员验证，不能用递归放宽 VM 目录权限代替。

没有自动下载依赖、执行数据库管理 SQL、创建网桥、绑定物理网口、修改 nft/sysctl 或开放防火墙。节点白名单和存储均由管理员准备。

## 3. 创建并编辑配置

在解压后的发布目录运行：

```bash
sudo bash deploy-linux.sh init-config --role control
# 被控机单独用 --role cluster；同机两端可用 --role all。
sudoedit /etc/kvmcontrol/control.env
```

只在文件不存在时复制模板，权限 `0600`；已有配置原样保留。模板内 **所有未注释的 `CHANGE_ME` 都必须替换**，否则安装拒绝继续。配置在独立文件内：

- `/etc/kvmcontrol/control.env`：Control 数据库、Redis、证书、持久密钥、首次管理员。
- `/etc/kvmcontrol/cluster.env`：Cluster 自己的数据库、RPC 令牌、证书、libvirt/存储/固件和白名单。

数据库仅需配置 `ConnectionStrings__MySql`。Control 与每台 Cluster 使用独立的 MySQL 数据库。安装脚本会校验连接串必填及配置语法，配置错误时在检查或停止服务前退出；不会连接数据库验证凭据。

这是 **systemd EnvironmentFile**，不是 shell：每项写成单行 `KEY=value`，不要加 `export`，不要 `source` 或 `eval`。安装校验拒绝不配对的引号、多行值以及重复的配置键（不区分大小写）。包含空格、分号、$ 的连接串应使用示例中的双引号；systemd 不展开变量。双引号或反斜线按 systemd 规则转义。复杂密码若包含连接串分隔符，还要遵守 MySqlConnector 的连接串引用规则。

默认 HTTPS 只监听 **127.0.0.1**。需要远程访问时，把 `Kestrel__Endpoints__Https__Url` 改为实际私网接口或明确选择的 `0.0.0.0`，证书与客户端地址保持匹配；防火墙由管理员单独配置。Control 默认 7075，Cluster 默认 7226；它们是模板约定，不是代码强制端口。

证书放在 `/etc/kvmcontrol/certs/` 或其他受保护绝对路径。Control 使用非特权用户 **`kvmcontrol-control`**，必须能遍历证书父目录并读取证书文件。首次安装可用 `--no-start` 先创建服务用户，再为证书设置合适的 root/group 所有权和 `0640` 权限，然后启动。Cluster 使用 **root**，因为当前实现直接执行宿主网络命令，普通 libvirt 组成员身份不足以覆盖全部功能。不要在不核对宿主能力的情况下直接改成任意非 root 用户。

Control 默认密钥目录 `/var/lib/kvmcontrol/control-keys` 在首次安装时创建为服务用户所有、`0700`；**已有目录不自动改所有权/权限**。自定义或共享密钥目录由管理员预先准备。自定义文件密钥存储并不自动提供所有平台上的静态加密，应加密备份并限制访问。

首次管理员使用 `Access__BootstrapUserName` / `Access__BootstrapPassword`（12–128 个非控制字符）。成功登录后，**一起移除三个 `Access__Bootstrap*` 配置行**；只移除密码但保留用户名会导致下次启动校验失败。已有账号不会因为引导设置变化而重置。管理端仅支持账号会话 Bearer 认证。

这是管理端，不是用户门户或租户平台。内置管理员可在账号/角色管理中分配自定义动作权限及独立的节点/IP 池/镜像版本对象范围；`access.manage` 只属于内置 administrator，不能授予自定义角色。写入/登记/使用权限不隐含读取，对象范围也不自动授予动作。升级不会把旧目录镜像或文件头观测自动提升为已验证副本。

Cluster 的 `Rpc__Token` 必须与 UI 中保存的节点 RPC 令牌一致，升级不更换此值。Control 节点地址用 HTTPS 根地址，不加 `/rpc`。`Clusters:Nodes` 只首次导入；建议部署后通过 UI 管理。默认 `local` 是未配置的导入节点，可通过 UI 编辑或移除。改变配置源并不会覆盖数据库节点。

IPAM/镜像/执行默认限额见[根 README](../README.md#configuration-limits)及两份环境模板的注释项；模板不会自动启用新动作。Control `Ipam` 默认为每池 4096 个登记地址、每账号 256 个在途意图、每页上限 100；`ImageArtifacts` 默认为单镜像 64 GiB/虚拟 16 TiB、每操作者 1 个/每节点 2 个登记、每节点预留 128 GiB、空闲 60 秒/总计 3600 秒。Cluster `ImageTransfer` 对应物理 64 GiB/虚拟 16 TiB、2 个传输、暂存 128 GiB、保留空闲 2 GiB、60/3600 秒及验证 180 秒；验证器默认 UID/GID 65534、内存 1 GiB、32 个进程、CPU 120 秒、输出 1 MiB。Agent 上限不可通过提高 Control 设置绕开；服务内镜像根跟随 `Provisioning:BaseImageDirectory`。这些不是实际容量或沙箱可用性保证。

## 4. 现有虚拟机：默认不接管 / 手动接管配置

安装和启动不会自动接管宿主上已有的 KVM 虚拟机。首次创建 Cluster 配置时可以明确选择：

```bash
# 默认：保留现有虚拟机，不开放接管。
sudo bash deploy-linux.sh init-config --role cluster --existing-vms keep

# 仅开放管理员在 UI 逐台预检并确认接管的能力，不会自动接管任何 VM。
sudo bash deploy-linux.sh init-config --role cluster --existing-vms manual
```

该参数只影响**新建**的 Cluster 环境文件；已有 `/etc/kvmcontrol/cluster.env` 始终保留，后续要改变策略时由管理员显式编辑 `Provisioning__AllowExistingVirtualMachineAdoption=true` 并重启代理。关闭该策略阻止新增接管，不会撤销已经完成的接管。

启用后，在虚拟机页面点击“接管现有虚拟机”，选择持久域，查看 UUID、配置与存储预检，选择模式并输入名称确认。操作绑定当前 UUID 和指纹，预检后变化会拒绝执行，必须重新检查。不迁移磁盘、不重新创建 VM、不自动开关机、不改变网卡或 Cloud-init。

- **仅配置接管**允许 CPU/内存配置和电源管理；不会取得磁盘所有权，删除域、扩容和 VNC 密码修改继续禁止。
- **完整接管**先在 Cluster 自己的数据库保存不可变 UUID 资源清单，再写管理元数据；配置接管可经新预检升级。允许生命周期和已有 VNC 管理，扩容/删除仅针对清单中通过独占普通文件身份检查的 raw/qcow2 磁盘和 NVRAM。共享文件、backing chain、链接、系统目录和基础镜像保留；域快照或不能安全解析的存储引用使完整接管/破坏性校验失败。镜像内部快照阻止扩容。

UI 删除默认保留存储；HTTP 删除还必须提供当前 VM 的 `expectedUuid` 查询参数，不接受只按名称删除。显式勾选删除也只删除经重新验证的清单文件，不递归删除目录、保留的附件或模板。undefine 使用保留 NVRAM 的方式，再按清单决定其处理。清单缺失、身份不一致或文件后来共享时拒绝危险操作；删除后保留 tombstone，防止重试误删同名目录。数据库、libvirt XML 和文件之间没有跨系统原子事务。

未选择接管的 VM 保持不变。标记冲突、不受支持的域或临时域不会强行接管。该功能不是跨平台协作锁；接管前应停止其他平台的配置/存储写入，备份 libvirt XML 和磁盘；检查不能消除外部修改的竞态。

## 5. 安装 / 升级

```bash
# Control 机器
sudo bash deploy-linux.sh install --package "$PWD" --role control

# Cluster 机器（在包含 Cluster 的发布目录运行）
sudo bash deploy-linux.sh install --package "$PWD" --role cluster

# 同机部署两端
sudo bash deploy-linux.sh install --package "$PWD" --role all

# 只安装、不启动：会先停止选中角色的旧服务，再切换，结束后保持停止
sudo bash deploy-linux.sh install --package "$PWD" --role control --no-start
sudo systemctl enable --now kvmcontrol-control
```

第一次安装若配置不存在，会先生成模板并拒绝占位配置；编辑后重跑即可。脚本校验校验和、架构、运行时、配置必需键与权限，分角色生成 unit，并把完整发布目录放入：

```text
/opt/kvmcontrol/.managed-by-kvmcontrol
/opt/kvmcontrol/control/releases/<release>/
/opt/kvmcontrol/control/current -> releases/<release>
/opt/kvmcontrol/control/previous -> releases/<previous-release>
/opt/kvmcontrol/cluster/releases/<release>/
/etc/systemd/system/kvmcontrol-control.service
/etc/systemd/system/kvmcontrol-cluster.service
```

先在各角色 `releases` 所在文件系统内暂存并提交完整发布，再停服务、原子切换同目录的 `current` 链接。相同发布 ID 仅在已安装内容与本包完全一致时复用，因此启动或激活失败后可修正配置并重跑同一命令，不会把 `previous` 改成自身。停止阶段失败会尝试恢复原先运行的服务；一旦开始激活则不自动回滚数据库或已切换的角色，按日志处理后重跑即可。已有配置和证书目录权限保持不变。发布目录 root 所有，Control 服务不能修改应用。`WorkingDirectory` 指向该角色 `current`；使用 `dotnet .../Control.dll` 或 `Cluster.dll`，采用 `Type=simple`。仅覆盖带本脚本标记的 service unit；拒绝接管含未知文件的 `/opt/kvmcontrol` 或非受管 current/previous 目录。配置、证书、密钥、镜像和 VM 目录都不放在 release 内，脚本不递归删除旧版本或持久目录。

升级会中断进程本地队列和控制台连接，应先等待任务完成并安排维护窗口。脚本不重放任务，也不保证两个服务或多个数据库间的原子升级。构建或暂存失败不切换当前版本；切换/启动失败需按日志处理，**不自动回退已经执行的数据库迁移**。首次启动后必须检查可用性，不把 systemd 的启动成功等同于数据库迁移、RPC、libvirt 或 VM 功能全部正常。

**本批功能要求所有 Control 实例和所有 Cluster 代理统一升级，禁止混跑旧二进制或降级。** 自定义角色在旧账号 `role` 列保留原始 `reader` 哨兵值，由新授权层解析真正角色；它只避免旧代码误读为管理员，不保证旧读路径理解 IP 池/镜像对象范围。旧代理也不保证支持固定身份、持久创建回执、UUID 删除或镜像发布协议。先停止旧实例并保留两端数据库、Control 密钥、镜像及 VM 存储，再统一切换；不能靠回退 DLL 撤销迁移。

升级后用节点能力查询核对持久 `agentId`，再由内置管理员显式绑定；已绑定不同 ID 时拒绝替换，当前没有通用代理替换/资源补救流程。地址、名称、RPC token 相同不等于同一代理；替换/丢失 Cluster 数据库可能产生不同身份，旧意图不能改投新代理。SQL 创建/镜像登记意图与 Cluster 回执独立于有限 Redis 任务历史；Unknown/quarantined 保留 IP/容量占用，不能因任务失败、历史过期或同名 VM 消失就回收。对账只核对原代理证据，安全终结需其持久终态和精确清理证明，不自动重放创建或登记。

镜像旧目录记录/文件头观测不会自动成为 Ready。使用不可变版本与节点副本；旧 basename 也只能解析为当前绑定代理的已验证副本。由管理员通过 SSH/SCP 将独立 qcow2 放在母机的 `Provisioning:BaseImageDirectory` 根目录，使用 root 或代理服务账号持有的普通文件，确保验证沙箱和 QEMU 可读。然后在“镜像 → 登记镜像”填写绝对路径或直属文件名。节点自动计算摘要和容量，再隔离验证。禁止子目录、链接、URL 导入和物理镜像删除。验证器只接受可信、不可由 group/other 写入的固定 `/usr/bin/bwrap`、`/usr/bin/prlimit`、`/usr/bin/qemu-img`；镜像根及其祖先目录需可信且无链接，私有暂存目录默认为同级 `.<镜像目录名>-staging`，不能由其他用户访问，并须支持同文件系统无覆盖 rename 与目录 fsync。登记不移动/修改已有文件；沙箱非特权 UID/GID 必须不同于服务身份。部署脚本不会自动登记/搬移镜像、接管 VM 或执行真实 VM 变更。

安装了 bubblewrap 不代表镜像沙箱可用：所装构建必须支持 `--disable-userns` 和 `--assert-userns-disabled`，且完整命名空间、降权和只读挂载命令需能实际运行。旧构建可能拒绝这些参数；不得删除参数或用非隔离工具回退。`qemu-img` 及其动态加载器/库也必须在沙箱挂载范围内可用。验证命令在外层限制内存、CPU、文件增长、描述符和 core；进程数上限由隔离命名空间内的可信 `prlimit` 在降权后、启动 QEMU 前设置，不提高上限。不要把 `RLIMIT_NPROC` 提前到命名空间创建前：同 UID 服务线程可能使 `clone` 返回 `EAGAIN`。服务启动、文件头观测或普通 `bwrap /usr/bin/true` 成功都不等于镜像已验证；先按 `.claude/skills/verify/SKILL.md` 在可丢弃环境执行真实路径登记。不要把镜像根放在可被其他用户写入的 `/tmp` 祖先下，也不要为验收放宽共享目录权限。

## 6. 检查与故障排查

```bash
sudo systemctl status kvmcontrol-control --no-pager
sudo journalctl -u kvmcontrol-control -n 100 --no-pager
sudo systemctl status kvmcontrol-cluster --no-pager
sudo journalctl -u kvmcontrol-cluster -n 100 --no-pager
/usr/bin/dotnet --list-runtimes

# 使用受信证书，不默认 curl -k。未登录的管理接口应返回401。
curl -I https://control.example.com:7075/ui/index.html
curl -i https://control.example.com:7075/api/v1/admin/auth/me
```

在浏览器打开 `https://control.example.com:7075/ui/` 登录；再添加 Cluster、检查连接和读取节点清单。没有获准网桥时 VM 创建被拒绝；工具存在不等于 libvirt 权限可用。不要为了通过检查对生产 VM 做强制关机、删除、磁盘或网络变更。当前未自动配置反向代理：VNC 有同源 HTTPS 检查，应用未接入 forwarded headers；默认直接 HTTPS Kestrel。

查看 unit，无需 root 或修改服务：

```bash
bash scripts/deploy-linux.sh render-unit --role control
bash scripts/deploy-linux.sh render-unit --role cluster
```

`previous` 只是旧发布路径，**不是数据库或持久状态备份，也不是本批功能的降级入口**。本次迁移后不支持混跑/回退旧二进制；故障恢复应保留证据并统一修复到匹配版本。需要灾难恢复时，必须由管理员规划相互一致的数据库、密钥、回执、镜像及宿主状态，不能直接删库、恢复旧密钥或清空 Redis 来“回滚”。

## 验证边界

可重复运行的隔离安装回归：

```bash
bash -n scripts/deploy-linux.sh
bash -n scripts/test-deploy-linux.sh
sudo bash scripts/test-deploy-linux.sh
```

`test-deploy-linux.sh` 需要 Linux root、`unshare`/`mount` 和 .NET 10 ASP.NET Core runtime。它创建私有挂载命名空间，为 `/etc`、`/opt`、`/var/lib`、安装锁绑定临时目录，使用模拟 `systemctl`，不修改真实服务或宿主配置。测试占位配置拒绝、两端安装、配置/证书权限/密钥保留、重复执行、升级链接、停止失败恢复、激活重试、所有权拒绝、额外/损坏文件，以及单独挂载发布目录。真实 `systemd-analyze verify` 检查生成的 unit；不以测试代替实际宿主验收。

本轮文档更新未执行命令、测试、服务启动或数据库访问，**当前功能、安装包及运行时均未在本轮复验**；不能把之前功能批次的构建/测试结果视作本版本通过。Windows/WSL 构建、浏览器夹具或 unit 检查也不代表实际 Linux KVM 宿主验收。证书、数据库账户、沙箱、QEMU 文件权限、SELinux/AppArmor 和实际 VNC 传输需另行在获授权环境验收；不要为检查部署而修改真实 VM。
