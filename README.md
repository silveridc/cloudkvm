# KvmControl

Administrative control plane for managed KVM hosts. Accounts, custom roles and object scopes delegate management access; they do not introduce a user self-service portal, tenants or a tenant-isolation boundary. Administrators put standalone qcow2 templates on the node via SSH/SCP and register them in place. There is no browser upload, URL import or physical-image deletion API.

The shared RPC definition is `cluster_agent.proto` in the repository root, with C# namespace `Kvm.Protos`. Control generates its client and Cluster generates its server directly from that file during the build.

## Runtime requirements

- .NET 10; MySQL 8.0+ for both Control and Cluster, using separate databases and accounts. MySQL is the only supported database provider; there is no SQLite or in-memory fallback for business resources.
- Control requires `ConnectionStrings:Redis` outside `Development`. Redis coordinates operation records, idempotency, instance heartbeats and one-use VNC tickets; executable work remains in a process-local queue.
- Cluster host operations require Linux `libvirt`/`virsh`, `qemu-img`, `ip`, `nft`, and optionally `ovs-vsctl`. Image registration additionally requires working Linux `bwrap` (bubblewrap) and `prlimit` sandboxing; missing tools or denied sandbox creation fail closed, with no unsandboxed fallback. Dependencies must be prepared by the host administrator; deployment does not install them.
- Network changes are deny-by-default. Configure `Network:AllowedBridgePrefixes`, `Network:AllowedPorts`, and NAT CIDR allowlists; VM creation has its own `Provisioning:AllowedBridges` list. Add any allowed Open vSwitch bridge to `Provisioning:OpenVSwitchBridges` so libvirt receives the correct virtualport metadata.
- Use HTTPS for Control-to-Cluster connections. Self-signed certificates can be allowed per node while retaining hostname validation.

## Databases and credentials

Create empty MySQL databases, for example `kvm_control` and a separate `kvm_cluster` database for each agent. Each service prepares its schema at startup; its account needs schema and table read/write permissions in its own database. The service does not create databases or reset database users.

Configure `ConnectionStrings__MySql` for each service; it is the only database setting. Keep Control and Cluster on their own databases and accounts.

Each application owns its EF Core model under `Data/Entity`, its context under `Data/Context` and its migrations under `Data/Migrations`. Control and Cluster apply their own migration history at startup (`__EFMigrationsHistory_Control` and `__EFMigrationsHistory_Cluster`). New empty databases are initialized automatically; there is no legacy SQL schema upgrade or compatibility path.

After changing an entity, create a migration for the application that owns it from the repository root:

```text
dotnet tool restore
dotnet ef migrations add <ControlChangeName> --project Control --context ControlDbContext --output-dir Data/Migrations
dotnet ef migrations add <ClusterChangeName> --project Cluster --context ClusterDbContext --output-dir Data/Migrations
```

Generate only the migration needed for the changed model, review it, and commit it with its snapshot. The design-time factories generate migrations without connecting to a server; running the service applies them using its configured MySQL connection.

Set secrets in the process environment or a secret store, not in source control:

```text
Control:
  ConnectionStrings__MySql=Server=<mysql-host>;Database=kvm_control;User ID=<control-user>;Password=<secret>;SslMode=VerifyFull;
  ConnectionStrings__Redis=127.0.0.1:6379,abortConnect=true
  DataProtection__KeyDirectory=<persistent-control-key-directory>
  Access__BootstrapUserName=<initial-admin>
  Access__BootstrapPassword=<12-to-128-character-password>
  Access__BootstrapDisplayName=<display-name>

Cluster:
  ConnectionStrings__MySql=Server=<mysql-host>;Database=kvm_cluster;User ID=<cluster-user>;Password=<secret>;SslMode=VerifyFull;
  Rpc__Token=<node-rpc-secret>
```

Bootstrap settings create the first administrator only when the account table is empty. They never reset an existing account or recreate deleted accounts. Remove all `Access__Bootstrap*` settings together after initialization; leaving the username but removing its password fails startup validation. Passwords use salted PBKDF2; only hashes of random session tokens are stored. Sessions expire after 12 hours; account enablement, role and node scope are read on each authenticated request. Five consecutive password failures lock that account for 15 minutes.

Management sessions authenticate exclusively with `Authorization: Bearer <session-token>` via ASP.NET Core Authentication (`AdminBearerAuthenticationHandler`); Cluster gRPC calls use `authorization: Bearer <rpc-token>` metadata, independent of management credentials.

Node RPC credentials are encrypted with ASP.NET DataProtection. Back up the key directory with the Control database; all Control instances sharing a database must use the same persistent keys and application name. `DataProtection:KeyDirectory` is required outside Development. Restrict filesystem permissions; a custom directory is not automatically encrypted at rest on every platform. Losing these keys requires replacing the stored node credentials.

## Resource directory and permissions

The management API includes:

- `/api/v1/admin/auth/login`, `/me`, `/logout` for accounts and sessions.
- `/api/v1/admin/resources/regions`, `/nodegroups`, `/nodes`, `/images` for the resource directory.
- `/api/v1/admin/resources/nodes/{id}/check` for a bounded connection check; `/api/v1/admin/clusters/{node}/capabilities` discovers the persistent agent identity and supported protocols.
- `/api/v1/admin/clusters/{node}/inventory` for actual agent image observations, approved provisioning bridges, tool presence and configured limits.
- `/api/v1/admin/access/users`, `/roles`, `/permissions` and `/api/v1/admin/audits` for management access and audit.
- `/api/v1/admin/ipam` for IPv4 pool/address/binding records; `/api/v1/admin/images` for immutable image versions, node replicas and registration attempts.
- Existing `/api/v1/admin/clusters/{node}` VM, network, metrics and operation routes. Cloud-init VM creation remains `POST /api/v1/admin/clusters/{node}/vms`, not a separate `createCloudinit` HTTP route.

Builtin administrator/operator/reader roles remain available, with custom management roles at `/api/v1/admin/access/roles` (`custom:{roleId}` assignments). Builtin roles are immutable; custom-role changes/deletes require revision, and assigned roles cannot be deleted. **Only builtin administrator has `access.manage`; custom roles cannot grant it**, so access administration is not delegated by custom grants. Read the permission catalog rather than assuming broad write access: VM power, configuration, resize, metadata, create/delete and console use separate actions (`vm.power`, `vm.configure`, `vm.resize`, `vm.metadata.write`, etc.). A write/register/use grant does not implicitly grant read access.

Authorization combines action permission, node scope and the applicable IP-pool/image-version object scope. Account fields `allIpPools`/`ipPoolIds` and `allImageVersions`/`imageVersionIds` are independent of `allNodes`/`nodes`; object scope does not grant actions or bypass node restrictions. New object scopes default empty for non-administrators, including builtin operator/reader: grant the required objects explicitly. Global grants require `allNodes`; `ipam.manage` and `images.manage` additionally require their all-object scope. The legacy `vm.write` alias expands only to create/power/delete/configure/resize, not console, adoption, metadata, image or IPAM actions. Lists are filtered server-side, and current account/role/scope is re-read for requests and before host admission. This is administrator-facing delegation, not user ownership/tenancy. Resource updates and deletes require current `revision`; stale requests return HTTP 409. Referenced resources cannot be deleted. Stable node names remain routing, metrics, finite operation-history and name-based permission keys; directory node IDs and persistent agent IDs provide the additional resource/host identity boundaries.

`Clusters:Nodes` is a one-time import source on the first resource-directory initialization. For example:

```text
Clusters__Nodes__local__Address=https://localhost:7226
Clusters__Nodes__local__Rpc__Token=<same-secret-as-cluster-Rpc__Token>
Clusters__Nodes__local__AllowSelfSignedCertificate=true
```

After import, edit nodes through the resource API or UI. Restarting does not overwrite database edits or recreate removed entries. Enabled nodes resolve through an immutable local snapshot, refreshed immediately after local writes and every five seconds across Control instances. Maintenance allows reads but blocks new host changes, including queued work checked again before execution. Already-running RPCs continue. Disabling or deleting a directory entry does not delete VMs, disks, physical images or operation history. Reusing a stable node name reuses name-based history/scope, **not** its old directory ID, metadata, agent binding or durable resource proofs.

Each Cluster persists an `agentId` in its own database. Discover it through `GET /api/v1/admin/clusters/{node}/capabilities`, verify the deployed host, then let the builtin administrator explicitly confirm with `PUT /api/v1/admin/resources/nodes/{id}/agentbinding` (`agentId`, current node `revision`). Binding rechecks protocol/receipt/image capabilities and refuses to replace an already different bound ID; no general agent-replacement remediation workflow is provided. A connection check/address edit does not silently trust a different agent. Creation and image registration intents and replica evidence pin both directory node ID and agent ID; a replacement endpoint cannot reconcile or release the original attempt merely because its node name or RPC token matches. Preserve the Cluster database and investigate identity mismatch rather than rebinding to make an error disappear.

**Upgrade every Control instance and every Cluster agent together; no mixed old/new binaries or downgrade is supported for this feature set.** Custom assignments store the legacy raw `role=reader` sentinel and resolve the actual custom role through new tables. That sentinel prevents accidental legacy administrator interpretation; it is not an old-reader/object-scope compatibility guarantee. Old binaries do not implement the same scope and durable identity/receipt protocol. Back up both sides' databases, DataProtection keys and host storage, drain work and coordinate the upgrade; switching DLLs back does not undo schema/state changes.

## Image versions and node replicas

`/api/v1/admin/resources/images` remains the legacy metadata directory. A bounded node inventory, safe basename or valid qcow2 header is only an observation, **not** a verified replica. Use immutable `/api/v1/admin/images/versions` (SHA-256, physical/virtual byte lengths, OS/architecture metadata) and `/versions/{id}/replicas`. A version must be enabled and have a verified `Ready` replica for the selected directory node ID and confirmed agent ID before creation. The compatibility `baseImage` basename resolves only to one authorized, verified Ready replica on that agent; it never admits an arbitrary discovered file.

1. As a builtin administrator, select the node and open **镜像 → 登记镜像**. The UI reads the node's configured root from `GET /api/v1/admin/images/directory?node=local`. The service uses `Provisioning:BaseImageDirectory`.
2. Copy a standalone qcow2 file via SSH/SCP into that root under a new filename. Finish copying before registration. Use a regular file owned by root or the agent service account, readable by the validation sandbox and QEMU. Mode `0444` is suitable for a public template. Never overwrite a backing file. Names are limited to 63 ASCII characters including `.qcow2`. Start with a letter or digit. Single dots, underscores and hyphens are allowed. Subdirectories, traversal and links are rejected.
3. Enter the absolute path or basename. The UI proposes an editable name, OS and architecture. For a new version, `POST /api/v1/admin/images/pathregistrations` with an `Idempotency-Key` and JSON such as `{"node":"local","path":"centos-stream-9.qcow2","name":"CentOS Stream 9","osFamily":"CentOS","architecture":"x86_64"}`. To add a replica use `node`, `path`, `versionId` and `versionRevision`. The node computes SHA-256 and both lengths. They must match the chosen version exactly.
4. Keep the returned `uploadId` for status and reconciliation. A successful HTTP response can also report a failed or unresolved attempt. Only `ready` permits VM creation. Reuse the same key and unchanged inputs after a transport failure. A changed file digest or request causes a conflict. The binary upload endpoint and streaming RPC have been removed.

Strict `qcow2-strict-v1` validation checks actual length/SHA-256, bounded qcow2 v2/v3 headers/tables/extensions, no backing chain, external data file, encryption, internal snapshots or unsupported feature bits/extensions. Sandboxed `qemu-img info` and non-repairing `check` must report the expected format/virtual size and no check errors, corruptions or leaks; content and regular-file identity are checked again afterwards. Linked, untrusted/group-or-other-writable files and unsafe roots fail closed. This is a deliberately narrow subset, not acceptance of every valid qcow2 or a guarantee that guest contents are trustworthy. The validator only accepts trusted tools at `/usr/bin/bwrap`, `/usr/bin/prlimit`, `/usr/bin/qemu-img`, running under a different nonzero UID/GID with namespace, CPU, memory, process, output and time bounds; alternate paths are not an unsandboxed escape hatch. Bubblewrap must support the full command, including explicit initial `--unshare-user` and both `--disable-userns` / `--assert-userns-disabled` restrictions; executable presence or a simpler sandbox probe is not enough. Capture sandbox output through pipes rather than ordinary files, which conflict with the zero file-growth limit. Memory, CPU, file-growth, descriptor and core limits enclose bubblewrap; the unchanged process limit is applied by trusted `prlimit` inside the isolated namespace/UID before QEMU starts. Applying `RLIMIT_NPROC` before namespace creation can charge the service UID's existing threads and fail `clone` with `EAGAIN` before validation begins.

The existing `POST /api/v1/admin/images/uploads/existing` route still accepts a version/revision, node, discovered basename and idempotency key. Both registration routes use a durable agent receipt and leave the file in place. Reconciliation rechecks the current administrator, enabled version, node and agent identity before admitting a recovered Ready receipt.

Under `/api/v1/admin/images`, `GET /uploads/{id}` reads the durable state. `POST /uploads/{id}/cancel` cancels a never-started pending intent. `POST /uploads/{id}/reconcile` checks the original agent's receipt. `POST /uploads/{id}/abort` requires durable proof that the attempt cannot publish and has released all reserved capacity. An unknown outcome continues to reserve quota. Disabling a version preserves files and existing VM backing dependencies.

Resource/account writes and their audit records share a database transaction. Queued host changes record acceptance, execution start and terminal outcomes; synchronous changes record start and result without recording request bodies or credentials. Database audit, Redis state and remote host operations do not form one atomic transaction. Terminal audit failures are logged without changing a completed host outcome. A crash can leave an audit gap; this is not a durable job broker and does not replay host mutations. Cluster journals interrupted work as `Unknown` at startup.

## IPv4 IPAM and durable creation

IPAM is a management ledger, not DHCP, network discovery or guest connectivity verification. `/api/v1/admin/ipam/pools` manages IPv4 pools and their node-ID/bridge bindings; `/pools/{id}/addresses` explicitly registers addresses and `/pools/{id}/bindings` lists allocations. Pools use canonical IPv4 network CIDRs `/0`–`/30`, with no overlap across the single managed address conflict domain; `/31`, `/32` and IPv6 pools are unsupported. Registration accepts individual usable unicast members, excluding network, broadcast and gateway, not a whole-CIDR scan/claim. Revisions protect pool/address edits; occupied addresses cannot be removed or made available by an ordinary edit, and occupied bindings block pool network/association changes.

VM Cloud-init creation selects `imageVersionId` and optionally `ipPoolId`. Pool mode atomically reserves a registered available address and snapshots the pool prefix, optional gateway, DNS, up to six independent search domains and selected node/bridge into the durable creation request. An omitted gateway produces no default route; search domains remain effective even without an explicit DNS server override. Do not also supply static IP/gateway/DNS/search-domain overrides. Without a pool, DHCP is outside IPAM; unmanaged static addressing requires explicit `allowUnmanagedStaticAddress=true` and the builtin administrator, and cannot overlap a managed pool. Generating Cloud-init does not prove the guest applied it or is reachable.

Keep the original `Idempotency-Key` and returned `provisioningIntentId` (`X-KvmControl-Provisioning-Intent`). The durable intent binds the actor, directory node ID, fixed agent ID, creation ID, planned VM UUID/MAC, image version/hash and request fingerprint. Queue rejection can leave its reservation intact; retry the same request/key or inspect the intent, rather than creating another request. Once dispatched, the create is not replayed, even when its operation record has expired.

Use `GET /api/v1/admin/clusters/{node}/provisioning/{id}`, `POST .../{id}/reconcile` for original-agent evidence, and `POST .../{id}/terminate` for an explicitly authorized safe termination/cleanup request. Reads/reconciliation do not execute creation again; reconciling an undispatched reserved intent leaves it and its queued execution unchanged. Unknown or quarantined outcomes retain their address reservation. An operation marked `Failed`/`Aborted`, a missing same-name VM, lost receipt, elapsed time or manual acknowledgement is **not** release evidence. Release requires the original bound agent's durable terminal proof that late creation is fenced, the exact domain is absent and owned storage cleanup is complete. No blind release/force-free endpoint is provided.

VM deletion requires `expectedUuid` from the current detail view on `DELETE /api/v1/admin/clusters/{node}/vms/{name}`; a name alone is insufficient. IPAM reclamation remains subject to terminal cleanup proof, including when VM storage was preserved.

## VM metadata and operation history

`PUT /api/v1/admin/clusters/{node}/vms/{name}/metadata` accepts `nodeId`, `uuid`, `revision`, `displayName` (up to 100 characters) and `notes` (up to 1000). These are Control-only metadata, not libvirt renames or host configuration. The server verifies the current managed VM UUID and directory node identity; concurrent/stale changes return 409. Metadata is keyed by **node directory ID + VM UUID**, not technical name; recreating a same-name VM/node does not transfer it. VM list/detail responses carry `nodeId` and metadata (empty values with revision 0 before the first edit). VM frontend deep links retain UUID, node name and directory ID rather than falling back to a same-name replacement.

`GET /api/v1/admin/clusters/{node}/operations/page` returns `items`, `hasMore`, `nextCursor`, `scanLimitReached`, filtered by `type`, `status`, `actorId`, exact `target`, and inclusive UTC `from`/`to`. `limit` defaults to 50 (1–100). Opaque one-hour cursors bind the node, filters, limit and ordering; expired/changed anchors require reloading. A bounded 400-candidate scan may return a short/empty page with more history: follow `nextCursor`, not item count. Status is mutable; pages are not a snapshot.

Operations are **finite Redis/cache history**, not durable business intents or a job broker. `Cache:OperationRetentionHours` is declared as 24 but clamped to 168–720 hours when used (effective default seven days). Durable SQL provisioning and image registration intents and Cluster receipts survive independently; expired operation history does not authorize retry, replay or resource release. Work remains process-local, with no automatic replay after restart or owner loss.

## VM details and monitoring

The VM list shows authorized planned primary IPv4 addresses and supports IP search. Creation generates an editable locally administered unicast MAC. The detail page compares the saved network plan with guest-agent observations at `GET /api/v1/admin/clusters/{node}/vms/{name}/network?uuid={uuid}`. Newly provisioned guests get an agent channel and a virtio balloon configured to request memory statistics every ten seconds. Existing domain definitions are unchanged. Guests need a running QEMU guest agent to report interfaces.

The VM history route `GET /api/v1/admin/clusters/{node}/vms/{name}/metrics/history?uuid={uuid}&hours=24` supports 1, 24 or 168 hours. Control retains the latest valid sample per minute for up to seven days in MySQL. Missing measurements stay null. The overview separates managed and active counts. Operation details include a timeline and a downloadable log. Use `GET /api/v1/admin/clusters/{node}/operations/pending?kind=creation` or `kind=upload` to find authorized unresolved attempts after cached history expires.

## Configuration limits

Keys below are configuration sections; environment variables replace `:` with `__`. Bytes use binary GiB/TiB. These are current Options defaults, not proof of available host capacity. See the commented deployment templates for the individual keys.

| Section | Defaults |
| --- | --- |
| Control `Ipam` | `MaxRegisteredAddressesPerPool=4096`, `MaxInflightPerAccount=256`, `MaxPageSize=100` |
| Control `ImageArtifacts` | `MaximumUploadBytes=68719476736` (64 GiB), `MaximumVirtualSizeBytes=17592186044416` (16 TiB), `MaximumConcurrentUploadsPerActor=1`, `MaximumConcurrentUploadsPerNode=2`, `MaximumReservedBytesPerNode=137438953472` (128 GiB), `IdleTimeoutSeconds=60`, `TotalTimeoutSeconds=3600` |
| Cluster `ImageTransfer` | `MaximumPhysicalBytes=68719476736`, `MaximumVirtualBytes=17592186044416`, `MaximumConcurrentTransfers=2`, `MaximumStagingBytes=137438953472`, `MinimumFreeBytes=2147483648` (2 GiB), `IdleTimeoutSeconds=60`, `OverallTimeoutSeconds=3600`, `ValidationTimeoutSeconds=180` |
| Cluster validation sandbox | `BubblewrapPath=/usr/bin/bwrap`, `PrlimitPath=/usr/bin/prlimit`, `QemuImgPath=/usr/bin/qemu-img`, `SandboxUid=65534`, `SandboxGid=65534`, `SandboxMemoryBytes=1073741824` (1 GiB), `SandboxProcessLimit=32`, `SandboxCpuSeconds=120`, `MaximumToolOutputBytes=1048576` (1 MiB) |
| Cluster `Provisioning` | `MaximumMemoryMiB=262144`, `MaximumVirtualCpuCount=64`, `MaximumVirtualMachines=256`, `AllowedBridges=[]`, `OpenVSwitchBridges=[]`, `AllowExistingVirtualMachineAdoption=false` |
| Control `Operations` | `QueueCapacity=64` (queued + running), `WorkerCount=4`, `ExecutionTimeoutMinutes=30` |

Cluster image-transfer settings have hard safety bounds; raising Control's accepted limits does not raise the agent's limits. In the service host, `ImageTransfer:ImageDirectory` follows `Provisioning:BaseImageDirectory` (default `/var/lib/kvmcontrol/images`); do not configure a separate upload root. Unknown attempts retain reservations and can exhaust admission quotas until safely reconciled.

## Management frontend

The React/TypeScript/Semi Design frontend lives in `Frontend`. Use Node.js 22.12+. Configure the databases and credentials first, then run from the repository root:

```powershell
dotnet restore kvm.slnx
dotnet build kvm.slnx --no-restore
# Control terminal, with an available HTTPS development certificate:
dotnet run --project Control --no-launch-profile -- --environment Development --urls https://localhost:7075

# Frontend terminal:
pnpm --dir Frontend install --frozen-lockfile
pnpm --dir Frontend run dev
```

Open `https://localhost:5173/ui/`. Log in with an administrator account or the compatibility management token. The grouped sidebar contains infrastructure, VM/network/operation pages, the image catalog, accounts and audit according to permissions. See [Frontend/README.md](Frontend/README.md) for proxy and certificate settings.

For deployment, run `pnpm --dir Frontend run deploy` before `dotnet publish`. It builds and copies static assets to `Control/wwwroot/ui`. Open `/ui/` on HTTPS Control; generated output is ignored by Git and must be rebuilt on a clean checkout. HTML uses `Cache-Control: no-store`.

## Linux deployment

Use [scripts/deploy-linux.sh](scripts/deploy-linux.sh) to build a complete release and install selected roles under systemd. The installer preserves existing credentials, certificates, DataProtection keys and VM storage; it does not install MySQL/Redis or modify host networking.

```bash
# Build on a machine with .NET 10 SDK (+ Node.js 22.12+ for Control).
bash scripts/deploy-linux.sh build --role all --runtime linux-x64 --output ./artifacts/linux-release
# Copy the whole release directory to the target Linux host, then inside it:
sudo bash deploy-linux.sh init-config --role control
sudoedit /etc/kvmcontrol/control.env
sudo bash deploy-linux.sh install --package "$PWD" --role control
```

Use `--role cluster` on the agent machine or `--role all` for a combined installation. Install the .NET 10 **ASP.NET Core runtime** on target hosts and prepare separate databases and valid HTTPS certificates first. See [deploy/README.md](deploy/README.md) for configuration, privileges, upgrade behavior and verification limits.

## Existing virtual machines

Existing unmanaged KVM guests are left untouched by default. To allow explicit, per-VM adoption, enable `Provisioning__AllowExistingVirtualMachineAdoption=true` on that Cluster and restart it. New deployment configuration can opt into this with `init-config --role cluster --existing-vms manual`; `keep` is the default. Neither option automatically adopts guests or overwrites existing configuration files.

Administrators use the VM page to inspect UUID/configuration and storage fingerprints, select a mode and type the guest name to confirm. A changed UUID, persistent definition or storage identity invalidates the preview. Adoption does not migrate disks, rewrite network/firmware/cloud-init devices, or start/stop the guest:

- **Configuration-only (`configOnly`)** adds persistent management metadata and permits CPU/memory and power changes. Domain deletion, disk resize and console credential modification remain denied.
- **Full (`fullAdopted`)** also records a durable UUID-bound immutable resource manifest in the Cluster database before changing metadata. Configuration-only guests can be upgraded after a fresh preview. Full adoption permits lifecycle and existing VNC management; disk growth and optional storage deletion are limited to explicitly approved, exclusive regular raw/qcow2 files and NVRAM. Shared files, backing chains, links, protected paths and base-image storage are retained, not inferred as owned. Domain snapshots or unverifiable references prevent full adoption/destructive validation; configuration-only remains available.

Deleting an adopted guest defaults to preserving storage in the UI. Explicit storage deletion removes only verified manifest files, never their containing directory or retained attachments; undefine keeps NVRAM for manifest-controlled handling. Missing or mismatched manifests disable destructive actions, and durable deletion tombstones prevent a retry from falling through to name-based cleanup. Image snapshots prevent growth. Control and Cluster database availability remain prerequisites.

The node flag controls new adoptions, not already-adopted guests. Stop competing configuration/storage writers and back up libvirt definitions and disks before adoption; the checks and process-local locks do not coordinate external management tools or remove filesystem/libvirt TOCTOU windows.

## Regression checks

**This documentation-only iteration did not run commands, tests, services or database checks. Runtime behavior and the current feature set remain unverified this iteration; results from earlier feature batches are not a PASS for this revision.** The commands below describe separate verification procedures, not results from this update.

The checks are a console executable; assertion failures exit nonzero. There are no test-group filters and `dotnet test --filter` does not apply.

```powershell
dotnet run --project Tests/Kvm.RegressionTests
pnpm --dir Frontend run lint
pnpm --dir Frontend run build
pnpm --dir Frontend test
```

Pure checks cover operation idempotency and one-use tickets, VM configuration, metrics, resource validation and inventory/journal failure boundaries. Enable integration branches explicitly:

```powershell
$env:KVM_TEST_MYSQL = 'Server=127.0.0.1;Port=<test-port>;Database=mysql;User ID=<disposable-test-user>;Password=<secret>;SslMode=None;'
$env:KVM_TEST_REDIS = '127.0.0.1:6379,abortConnect=true'
try {
    dotnet run --project Tests/Kvm.RegressionTests
} finally {
    Remove-Item Env:KVM_TEST_MYSQL, Env:KVM_TEST_REDIS -ErrorAction SilentlyContinue
}
```

Use disposable MySQL servers and Redis. The MySQL fixture creates and drops unique per-run databases and needs permission to create/drop them; `KVM_TEST_MYSQL_CONTROL` optionally selects a separate Control test server, otherwise Control suites use `KVM_TEST_MYSQL`. Redis integration uses independent service instances and unique key prefixes, deletes only its own keys, and never flushes a database. Unconfigured integration checks print `SKIP`; pure checks do not establish database, Redis or Linux/KVM integration success.

Browser checks drive the built UI in Chromium using isolated API/noVNC fixtures and save reports/screenshots under `Frontend/test-results/browser`. They do not mutate a real host or establish end-to-end VNC transport. Linux host operations still require verification against an authorized disposable KVM node.
