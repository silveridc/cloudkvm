#!/usr/bin/env bash
set -Eeuo pipefail

# Build as an ordinary user; install only trusted release directories as root.
SCRIPT_DIR=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
COMMAND=${1:-help}
[[ $# == 0 ]] || shift
ROLE=all
RUNTIME=linux-x64
OUTPUT=
PACKAGE=
NO_START=false
EXISTING_VMS=keep
EXISTING_VMS_SET=false
STAGE=
TEMP_DIRS=()
STOPPED_ACTIVE=()
ACTIVATING=false
declare -A UNIT_PRESENT
MARKER='# Managed by KvmControl deploy-linux.sh'

log() { printf '%s\n' "$*"; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }
usage() {
    printf '%s\n' \
        'KvmControl Linux deployment (Bash 4+, systemd, .NET 10 ASP.NET Core runtime)' \
        '' \
        '  bash scripts/deploy-linux.sh build [--role control|cluster|all]' \
        '       [--runtime linux-x64|linux-arm64] [--output DIRECTORY]' \
        '  sudo bash deploy-linux.sh init-config [--role control|cluster|all]' \
        '       [--existing-vms keep|manual]' \
        '  sudo bash deploy-linux.sh install --package DIRECTORY' \
        '       [--role control|cluster|all] [--no-start]' \
        '  bash deploy-linux.sh render-unit --role control|cluster' \
        '' \
        'build: installs locked frontend dependencies, builds UI, publishes complete releases.' \
        'install: preserves /etc/kvmcontrol/*.env, certificates, keys, images and VM disks.' \
        '--no-start: stop selected running services before switching, then leave them stopped.' \
        '--existing-vms: new Cluster config only; keep (default) or enable manual per-VM adoption.' \
        'No MySQL/Redis installation, database creation, certificate generation or host networking changes.' \
        'Read deploy/README.md before installation. Never run an untrusted release as root.'
}
need() { command -v "$1" >/dev/null 2>&1 || die "Missing command: $1"; }
cleanup() {
    local status=$? directory unit
    set +e
    if (( status != 0 )) && [[ "$ACTIVATING" == false ]]; then
        for unit in "${STOPPED_ACTIVE[@]}"; do
            systemctl start "$unit" || printf 'Unable to restore previously active service: %s\n' "$unit" >&2
        done
    elif (( status != 0 )) && [[ "$ACTIVATING" == true ]]; then
        printf '%s\n' 'Activation incomplete. Fix the reported failure and rerun the SAME release to resume; no database rollback was attempted.' >&2
    fi
    for directory in "${TEMP_DIRS[@]}"; do
        [[ ! -d "$directory" ]] || rm -rf -- "$directory"
    done
    if [[ -n "$STAGE" && -d "$STAGE" ]]; then rm -rf -- "$STAGE"; fi
    return "$status"
}
trap cleanup EXIT

while [[ $# -gt 0 ]]; do
    case "$1" in
        --role|--runtime|--output|--package|--existing-vms)
            [[ $# -ge 2 && -n "$2" && "$2" != --* ]] || die "Missing value for $1"
            case "$1" in
                --role) ROLE=$2 ;;
                --runtime) RUNTIME=$2 ;;
                --output) OUTPUT=$2 ;;
                --package) PACKAGE=$2 ;;
                --existing-vms) EXISTING_VMS=$2; EXISTING_VMS_SET=true ;;
            esac
            shift 2 ;;
        --no-start) NO_START=true; shift ;;
        -h|--help) usage; exit 0 ;;
        *) die "Unknown option: $1" ;;
    esac
done
case "$ROLE" in control|cluster|all) ;; *) die 'Role must be control, cluster or all.' ;; esac
ROLES=("$ROLE")
[[ "$ROLE" != all ]] || ROLES=(control cluster)
case "$COMMAND" in help|-h|--help) usage; exit 0 ;; build|init-config|install|render-unit) ;; *) die "Unknown command: $COMMAND" ;; esac
[[ "$COMMAND" == build || -z "$OUTPUT" ]] || die '--output is only valid with build.'
[[ "$COMMAND" == install || -z "$PACKAGE" ]] || die '--package is only valid with install.'
[[ "$COMMAND" == install || "$NO_START" == false ]] || die '--no-start is only valid with install.'
case "$EXISTING_VMS" in keep|manual) ;; *) die 'Existing VM mode must be keep or manual.' ;; esac
if [[ "$EXISTING_VMS_SET" == true ]]; then
    [[ "$COMMAND" == init-config && "$ROLE" != control ]] || die '--existing-vms requires init-config with cluster or all.'
fi
case "$RUNTIME" in linux-x64|linux-arm64) ;; *) die 'Supported runtimes: linux-x64, linux-arm64.' ;; esac

project() { if [[ "$1" == control ]]; then printf Control; else printf Cluster; fi; }
render_unit() {
    local role=$1 assembly user group
    assembly=$(project "$role")
    user=root
    group=root
    if [[ "$role" == control ]]; then user=kvmcontrol-control; group=kvmcontrol-control; fi
    printf '%s\n' "$MARKER" '[Unit]' "Description=KvmControl $assembly" 'Wants=network-online.target' 'After=network-online.target' '' \
        '[Service]' 'Type=simple' "User=$user" "Group=$group" \
        "WorkingDirectory=/opt/kvmcontrol/$role/current" "EnvironmentFile=/etc/kvmcontrol/$role.env" \
        "ExecStart=/usr/bin/dotnet /opt/kvmcontrol/$role/current/$assembly.dll" \
        'Restart=on-failure' 'RestartSec=5' 'TimeoutStopSec=90' 'UMask=0077' \
        'StandardOutput=journal' 'StandardError=journal' "SyslogIdentifier=kvmcontrol-$role"
    if [[ "$role" == control ]]; then printf '%s\n' 'NoNewPrivileges=true' 'PrivateTmp=true'; fi
    printf '%s\n' '' '[Install]' 'WantedBy=multi-user.target'
}

if [[ "$COMMAND" == render-unit ]]; then
    [[ "$ROLE" != all ]] || die 'render-unit requires one role.'
    render_unit "$ROLE"
    exit 0
fi

if [[ "$COMMAND" == build ]]; then
    need dotnet; need sha256sum; need realpath; need mktemp; need find; need sort
    REPO=$(cd -- "$SCRIPT_DIR/.." && pwd)
    [[ -f "$REPO/kvm.slnx" ]] || die 'Run build from the repository copy of this script.'
    [[ $(dotnet --version) == 10.* ]] || die 'Build requires the .NET 10 SDK.'
    if [[ "$ROLE" != cluster ]]; then
        need node; need pnpm
        node -e 'const [a,b]=process.versions.node.split(".").map(Number); if(a<22||(a===22&&b<12)) process.exit(1)' || die 'Frontend requires Node.js 22.12+.'
    fi
    RELEASE="$(date -u +%Y%m%dT%H%M%SZ)-$RANDOM-$RANDOM"
    OUTPUT=${OUTPUT:-"$REPO/artifacts/kvmcontrol-$RUNTIME-$RELEASE"}
    OUTPUT=$(realpath -m -- "$OUTPUT")
    [[ ! -e "$OUTPUT" && ! -L "$OUTPUT" ]] || die "Output already exists: $OUTPUT"
    mkdir -p -- "$(dirname -- "$OUTPUT")"
    STAGE=$(mktemp -d "$(dirname -- "$OUTPUT")/.kvm-build.XXXXXXXX")
    umask 022
    if [[ "$ROLE" != cluster ]]; then
        pnpm --dir "$REPO/Frontend" install --frozen-lockfile
        pnpm --dir "$REPO/Frontend" run deploy
    fi
    for role in "${ROLES[@]}"; do
        assembly=$(project "$role")
        dotnet publish "$REPO/$assembly/$assembly.csproj" --configuration Release --runtime "$RUNTIME" --self-contained false -p:UseAppHost=false --output "$STAGE/$assembly"
        [[ -s "$STAGE/$assembly/$assembly.dll" && -s "$STAGE/$assembly/$assembly.runtimeconfig.json" ]] || die "Incomplete $assembly publish."
        # This is our new staging directory, never an operator's installed content root.
        rm -f -- "$STAGE/$assembly/appsettings.Development.json"
        if [[ "$role" == control ]]; then
            [[ -s "$STAGE/Control/wwwroot/ui/index.html" && -s "$STAGE/Control/wwwroot/noVNC/kvm-console.html" ]] || die 'The Control publish is missing UI or noVNC assets.'
        fi
    done
    mkdir -- "$STAGE/config"
    cp -- "$SCRIPT_DIR/../deploy/"*.env.example "$STAGE/config/"
    cp -- "$SCRIPT_DIR/../deploy/README.md" "$STAGE/DEPLOYMENT.md"
    cp -- "${BASH_SOURCE[0]}" "$STAGE/deploy-linux.sh"
    printf '%s\n' "$RELEASE" > "$STAGE/RELEASE"
    printf '%s\n' "$RUNTIME" > "$STAGE/RUNTIME"
    (
        cd -- "$STAGE"
        find . -type f ! -path ./SHA256SUMS -print0 | LC_ALL=C sort -z | xargs -0 sha256sum > SHA256SUMS
    )
    mv -Tn -- "$STAGE" "$OUTPUT"
    [[ ! -d "$STAGE" ]] || die "Output was created by another build: $OUTPUT"
    STAGE=
    log "Release built: $OUTPUT"
    log "Copy the WHOLE directory to Linux; then run: sudo bash '$OUTPUT/deploy-linux.sh' install --package '$OUTPUT' --role $ROLE"
    exit 0
fi

[[ $(uname -s) == Linux ]] || die 'init-config and install require Linux.'
[[ $EUID == 0 ]] || die 'init-config and install require root (sudo).'
need install; need stat; need flock
# One installer owns configuration and release switches at a time.
exec 9>/run/lock/kvmcontrol-deploy.lock
flock -n 9 || die 'Another KvmControl deployment is running.'

assert_directory() {
    [[ ! -L "$1" ]] || die "Refusing symbolic-link directory: $1"
    [[ ! -e "$1" || -d "$1" ]] || die "Not a directory: $1"
    if [[ -e "$1" ]]; then
        [[ $(stat -c %u -- "$1") == 0 ]] || die "Directory must be root-owned: $1"
        local permissions
        permissions=$(stat -c %a -- "$1")
        (( (8#$permissions & 0022) == 0 )) || die "Directory must not be group/world writable: $1"
    fi
}
ensure_directory() {
    assert_directory "$1"
    if [[ ! -e "$1" ]]; then install -d -m 0755 -- "$1"; fi
}
assert_marker() {
    [[ ! -L "$1" && -f "$1" && $(stat -c %u -- "$1") == 0 ]] || die "Invalid ownership marker: $1"
    [[ $(< "$1") == "$MARKER" ]] || die "Unknown ownership marker: $1"
}
config_source() {
    if [[ -f "$SCRIPT_DIR/config/$1.env.example" ]]; then
        printf '%s/config/%s.env.example' "$SCRIPT_DIR" "$1"
    else
        printf '%s/../deploy/%s.env.example' "$SCRIPT_DIR" "$1"
    fi
}
# Read literal values only; configuration must never be sourced or evaluated as shell code.
config_value() {
    local file=$1 key=$2 line assignment value= candidate quote body character seen=false escaped index
    while IFS= read -r line || [[ -n "$line" ]]; do
        line=${line#"${line%%[![:space:]]*}"}
        line=${line%"${line##*[![:space:]]}"}
        [[ -n "$line" && "$line" != \#* && "$line" != \;* ]] || continue
        [[ "$line" =~ ^[A-Za-z_][A-Za-z0-9_]*[[:space:]]*= ]] || die "Expected a single-line KEY=value assignment in $file"
        assignment=${line%%=*}
        assignment=${assignment%"${assignment##*[![:space:]]}"}
        candidate=${line#*=}
        candidate=${candidate#"${candidate%%[![:space:]]*}"}
        candidate=${candidate%"${candidate##*[![:space:]]}"}
        quote=${candidate:0:1}
        if [[ "$quote" == \" || "$quote" == \' ]]; then
            (( ${#candidate} >= 2 )) && [[ "${candidate: -1}" == "$quote" ]] || die "Unpaired quote or multiline $assignment in $file"
            body=${candidate:1:${#candidate}-2}
            escaped=false
            for (( index=0; index<${#body}; index++ )); do
                character=${body:index:1}
                if [[ "$quote" == \" && "$escaped" == true ]]; then
                    escaped=false
                elif [[ "$quote" == \" && "$character" == \\ ]]; then
                    escaped=true
                elif [[ "$character" == "$quote" ]]; then
                    die "Unexpected quote in single-line $assignment in $file"
                fi
            done
            [[ "$escaped" == false ]] || die "Escaped closing quote or multiline $assignment in $file"
            candidate=$body
        else
            # A trailing unescaped backslash continues a systemd assignment on the next line.
            escaped=false
            for (( index=${#candidate}-1; index>=0; index-- )); do
                [[ "${candidate:index:1}" == \\ ]] || break
                if [[ "$escaped" == true ]]; then escaped=false; else escaped=true; fi
            done
            [[ "$escaped" == false ]] || die "Multiline $assignment is not supported in $file"
        fi
        [[ "${assignment,,}" == "${key,,}" ]] || continue
        [[ "$seen" == false ]] || die "Duplicate $key in $file"
        seen=true
        value=$candidate
    done < "$file"
    printf '%s' "$value"
}
init_config() {
    ensure_directory /etc/kvmcontrol
    ensure_directory /etc/kvmcontrol/certs
    for role in "${ROLES[@]}"; do
        local target="/etc/kvmcontrol/$role.env"
        [[ ! -L "$target" ]] || die "Refusing symbolic-link configuration: $target"
        if [[ ! -e "$target" ]]; then
            install -m 0600 -- "$(config_source "$role")" "$target"
            if [[ "$role" == cluster && "$EXISTING_VMS" == manual ]]; then
                printf '\n%s\n' '# Enable explicit administrator adoption; never adopts existing guests at installation/startup.' 'Provisioning__AllowExistingVirtualMachineAdoption=true' >> "$target"
            fi
            log "Created $target; edit it before installation."
        else
            log "Preserved $target"
            if [[ "$role" == cluster && "$EXISTING_VMS_SET" == true ]]; then
                log 'Existing Cluster config unchanged. Edit Provisioning__AllowExistingVirtualMachineAdoption explicitly, then restart the agent.'
            fi
        fi
    done
}
init_config
if [[ "$COMMAND" == init-config ]]; then exit 0; fi

need systemctl; need systemd-analyze; need sha256sum; need realpath; need getent; need cp; need find; need readlink; need diff; need cmp; need sort; need xargs; need grep; need mktemp
[[ -d /run/systemd/system ]] || die 'A running systemd host is required.'
[[ -x /usr/bin/dotnet ]] || die 'Install .NET 10 ASP.NET Core runtime with /usr/bin/dotnet available.'
/usr/bin/dotnet --list-runtimes | grep -q '^Microsoft.AspNetCore.App 10\.' || die 'The .NET 10 ASP.NET Core runtime is required.'
[[ -n "$PACKAGE" ]] || die 'install requires --package DIRECTORY.'
PACKAGE=$(realpath -e -- "$PACKAGE")
[[ -d "$PACKAGE" && -f "$PACKAGE/SHA256SUMS" && -f "$PACKAGE/RELEASE" && -f "$PACKAGE/RUNTIME" ]] || die 'Not a KvmControl release directory.'
IFS= read -r RELEASE < "$PACKAGE/RELEASE"
IFS= read -r PACKAGE_RUNTIME < "$PACKAGE/RUNTIME"
[[ "$RELEASE" =~ ^[A-Za-z0-9][A-Za-z0-9_.-]{0,79}$ ]] || die 'Invalid release identifier.'
case "$(uname -m):$PACKAGE_RUNTIME" in x86_64:linux-x64|aarch64:linux-arm64|arm64:linux-arm64) ;; *) die "Release architecture does not match this host: $PACKAGE_RUNTIME" ;; esac
[[ -z $(find "$PACKAGE" ! -type d ! -type f -print -quit) ]] || die 'Release directories must contain only regular files and directories.'
inventory_stage=$(mktemp -d /tmp/kvmcontrol-inventory.XXXXXXXX)
TEMP_DIRS+=("$inventory_stage")
(
    cd -- "$PACKAGE"
    find . -type f ! -path ./SHA256SUMS -print0 | LC_ALL=C sort -z | xargs -0 sha256sum
) > "$inventory_stage/SHA256SUMS"
cmp -s -- "$PACKAGE/SHA256SUMS" "$inventory_stage/SHA256SUMS" || die 'Release checksum or file inventory verification failed (missing, changed or extra files).'
for role in "${ROLES[@]}"; do
    assembly=$(project "$role")
    [[ -s "$PACKAGE/$assembly/$assembly.dll" ]] || die "Release does not contain $assembly. Build the requested role first."
    config="/etc/kvmcontrol/$role.env"
    [[ -f "$config" && $(stat -c %u -- "$config") == 0 ]] || die "Configuration must be a root-owned regular file: $config"
    permissions=$(stat -c %a -- "$config")
    (( (8#$permissions & 0077) == 0 )) || die "Restrict configuration permissions: chmod 600 $config"
    if grep -Eq '^[[:space:]]*[^#;[:space:]][^=]*=.*CHANGE_ME' "$config"; then die "Configure all active CHANGE_ME values in $config first."; fi
    required=(ConnectionStrings__MySql Kestrel__Endpoints__Https__Url Kestrel__Certificates__Default__Path)
    if [[ "$role" == control ]]; then required+=(ConnectionStrings__Redis DataProtection__KeyDirectory); else required+=(Rpc__Token); fi
    for key in "${required[@]}"; do
        value=$(config_value "$config" "$key") || die "Invalid $key in $config"
        [[ -n "$value" ]] || die "Missing or empty $key in $config (KEY=value systemd syntax, not export)."
    done
    unit="kvmcontrol-$role.service"
    unit_path="/etc/systemd/system/$unit"
    [[ ! -L "$unit_path" ]] || die "Refusing symbolic-link unit: $unit_path"
    if [[ -e "$unit_path" ]] && ! grep -Fxq "$MARKER" "$unit_path"; then die "Refusing to replace an unmarked service unit: $unit_path"; fi
    state=$(systemctl show "$unit" --property=LoadState --value) || die "Unable to inspect $unit"
    case "$state" in
        not-found) UNIT_PRESENT[$role]=false ;;
        loaded)
            fragment=$(systemctl show "$unit" --property=FragmentPath --value) || die "Unable to inspect the effective unit for $unit"
            [[ -n "$fragment" && -f "$fragment" ]] && grep -Fxq "$MARKER" "$fragment" || die "Refusing to override an unmarked effective service: $unit ($fragment)"
            UNIT_PRESENT[$role]=true ;;
        *) die "Service cannot be safely replaced: $unit (LoadState=$state)" ;;
    esac
done

assert_directory /opt/kvmcontrol
marker=/opt/kvmcontrol/.managed-by-kvmcontrol
if [[ -e "$marker" || -L "$marker" ]]; then
    assert_marker "$marker"
elif [[ -d /opt/kvmcontrol && -n $(find /opt/kvmcontrol -mindepth 1 -maxdepth 1 -print -quit) ]]; then
    die '/opt/kvmcontrol contains unmarked files. Inspect them rather than installing over them.'
fi
ensure_directory /opt/kvmcontrol
if [[ ! -e "$marker" ]]; then printf '%s\n' "$MARKER" > "$marker"; fi
if [[ "$ROLE" != cluster ]]; then
    if ! getent passwd kvmcontrol-control >/dev/null; then
        need useradd
        useradd --system --user-group --home-dir /var/lib/kvmcontrol --no-create-home --shell /usr/sbin/nologin kvmcontrol-control
    fi
    [[ $(id -u kvmcontrol-control) != 0 ]] || die 'The Control service account must not be root.'
    getent group kvmcontrol-control >/dev/null || die 'Missing kvmcontrol-control group.'
    ensure_directory /var/lib/kvmcontrol
    [[ ! -L /var/lib/kvmcontrol/control-keys ]] || die 'The default key directory must not be a symbolic link.'
    if [[ ! -e /var/lib/kvmcontrol/control-keys ]]; then
        install -d -m 0700 -o kvmcontrol-control -g kvmcontrol-control /var/lib/kvmcontrol/control-keys
    fi
    # Existing keys are deliberately not chmod/chowned or replaced.
fi

# Commit complete releases on their destination filesystems before any downtime.
STAGE=$(mktemp -d /etc/systemd/system/.kvmcontrol-install.XXXXXXXX)
for role in "${ROLES[@]}"; do
    assembly=$(project "$role")
    root="/opt/kvmcontrol/$role"
    ensure_directory "$root"
    ensure_directory "$root/releases"
    for link in current previous; do
        [[ ! -e "$root/$link" && ! -L "$root/$link" || -L "$root/$link" ]] || die "Not a managed release link: $root/$link"
        if [[ -L "$root/$link" ]]; then
            target=$(readlink -f -- "$root/$link") || die "Broken release link: $root/$link"
            [[ "$target" == "$root/releases/"* ]] || die "Unmanaged release target: $root/$link"
            assert_marker "$target/.managed-by-kvmcontrol"
        fi
    done
    destination="$root/releases/$RELEASE"
    if [[ -e "$destination" || -L "$destination" ]]; then
        assert_directory "$destination"
        assert_marker "$destination/.managed-by-kvmcontrol"
        diff -qr --no-dereference --exclude=.managed-by-kvmcontrol -- "$PACKAGE/$assembly" "$destination" >/dev/null || die "Installed release differs from this package: $destination"
        log "Reusing identical release: $destination"
    else
        role_stage=$(mktemp -d "$root/releases/.stage.XXXXXXXX")
        TEMP_DIRS+=("$role_stage")
        cp -a -- "$PACKAGE/$assembly/." "$role_stage/"
        chown -R root:root -- "$role_stage"
        chmod -R u=rwX,go=rX -- "$role_stage"
        printf '%s\n' "$MARKER" > "$role_stage/.managed-by-kvmcontrol"
        mv -T -- "$role_stage" "$destination"
    fi
    link_stage=$(mktemp -d "$root/.switch.XXXXXXXX")
    TEMP_DIRS+=("$link_stage")
    ln -s -- "$destination" "$link_stage/current"
    if [[ -L "$root/current" ]]; then
        current=$(readlink -f -- "$root/current")
        if [[ "$current" != "$destination" ]]; then ln -s -- "$current" "$link_stage/previous"; fi
    fi
    printf '%s\n' "$link_stage" > "$STAGE/links-$role"
    render_unit "$role" > "$STAGE/kvmcontrol-$role.service"
    chmod 0644 "$STAGE/kvmcontrol-$role.service"
    systemd-analyze verify "$STAGE/kvmcontrol-$role.service"
done
for role in "${ROLES[@]}"; do
    unit="kvmcontrol-$role.service"
    if [[ "${UNIT_PRESENT[$role]}" == true ]]; then
        if systemctl is-active --quiet "$unit"; then STOPPED_ACTIVE+=("$unit"); fi
        systemctl stop "$unit" || die "Unable to stop $unit; restoring previously active services."
    fi
done
ACTIVATING=true
for role in "${ROLES[@]}"; do
    root="/opt/kvmcontrol/$role"
    IFS= read -r link_stage < "$STAGE/links-$role"
    if [[ -L "$link_stage/previous" ]]; then mv -Tf -- "$link_stage/previous" "$root/previous"; fi
    mv -Tf -- "$link_stage/current" "$root/current"
    mv -Tf -- "$STAGE/kvmcontrol-$role.service" "/etc/systemd/system/kvmcontrol-$role.service"
done
systemctl daemon-reload
for role in "${ROLES[@]}"; do
    if [[ "$NO_START" == false ]]; then
        systemctl enable "kvmcontrol-$role.service"
        systemctl start "kvmcontrol-$role.service"
    fi
    log "Installed $role release $RELEASE. Config preserved: /etc/kvmcontrol/$role.env"
    log "Inspect: systemctl status kvmcontrol-$role; journalctl -u kvmcontrol-$role -n 100 --no-pager"
done
ACTIVATING=false
STOPPED_ACTIVE=()
log 'Service start is not an HTTP/libvirt readiness check. Verify HTTPS, database migrations and node access.'
log 'Old releases are retained. Binary rollback does NOT undo database migrations; there is no automatic task replay.'
