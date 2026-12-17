#!/usr/bin/env bash
set -Eeuo pipefail

# Explicitly root-only and mount-isolated: no host services are started or modified.
if [[ ${1:-} != --inside ]]; then
    [[ $(uname -s) == Linux && $EUID == 0 ]] || { printf '%s\n' 'Run with sudo on Linux; requires unshare/mount.' >&2; exit 1; }
    export KVM_DEPLOY_TEST_PARENT_NS
    KVM_DEPLOY_TEST_PARENT_NS=$(readlink /proc/self/ns/mnt)
    exec unshare --mount --fork -- bash "$0" --inside
fi
[[ $EUID == 0 && -n ${KVM_DEPLOY_TEST_PARENT_NS:-} && $(readlink /proc/self/ns/mnt) != "$KVM_DEPLOY_TEST_PARENT_NS" ]] || {
    printf '%s\n' 'Refusing to test without a new private mount namespace.' >&2
    exit 1
}
mount --make-rprivate /
REPO=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
TEST=$(mktemp -d /tmp/kvm-deploy-test.XXXXXXXX)
cleanup_test() {
    local status=$?
    set +e
    if mountpoint -q /opt/kvmcontrol/cluster/releases; then umount /opt/kvmcontrol/cluster/releases; fi
    for target in /run/lock /var/lib /opt /etc; do umount "$target"; done
    rm -rf -- "$TEST"
    return "$status"
}
trap cleanup_test EXIT
mkdir -p "$TEST/etc" "$TEST/opt" "$TEST/varlib" "$TEST/lock" "$TEST/bin" "$TEST/package/config"
cp -a /etc/. "$TEST/etc/"
# Give the test-only service account a known uid without running useradd on the host.
printf 'kvmcontrol-control:x:65534:65534::/var/lib/kvmcontrol:/sbin/nologin\n' >> "$TEST/etc/passwd"
printf 'kvmcontrol-control:x:65534:\n' >> "$TEST/etc/group"
mount --bind "$TEST/etc" /etc
mount --bind "$TEST/opt" /opt
mount --bind "$TEST/varlib" /var/lib
mount --bind "$TEST/lock" /run/lock
export KVM_DEPLOY_TEST_LOG="$TEST/systemctl.log"
cat > "$TEST/bin/systemctl" <<'MOCK'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "$KVM_DEPLOY_TEST_LOG"
case "$1" in
    show)
        fragment="/etc/systemd/system/$2"
        if [[ -n ${KVM_DEPLOY_FOREIGN_UNIT:-} ]]; then fragment=$KVM_DEPLOY_FOREIGN_UNIT; fi
        if [[ "$3" == --property=LoadState ]]; then
            if [[ -f "$fragment" ]]; then printf 'loaded\n'; else printf 'not-found\n'; fi
        else
            [[ ! -f "$fragment" ]] || printf '%s\n' "$fragment"
        fi ;;
    stop) [[ ${KVM_DEPLOY_FAIL_STOP:-} != "$2" ]] || exit 1 ;;
    enable) [[ ${KVM_DEPLOY_FAIL_ENABLE:-false} == false ]] || exit 1 ;;
    is-active) exit 0 ;;
esac
exit 0
MOCK
chmod +x "$TEST/bin/systemctl"
export PATH="$TEST/bin:$PATH"
SCRIPT="$REPO/scripts/deploy-linux.sh"
cp "$REPO/deploy/"*.env.example "$TEST/package/config/"
cp "$SCRIPT" "$TEST/package/deploy-linux.sh"
for assembly in Control Cluster; do
    mkdir -p "$TEST/package/$assembly"
    printf '%s\n' 'isolated fixture DLL' > "$TEST/package/$assembly/$assembly.dll"
done
printf '%s\n' linux-x64 > "$TEST/package/RUNTIME"
repack() {
    printf '%s\n' "$1" > "$TEST/package/RELEASE"
    (cd "$TEST/package"; find . -type f ! -path ./SHA256SUMS -print0 | LC_ALL=C sort -z | xargs -0 sha256sum > SHA256SUMS)
}
expect_failure() {
    if "$@" > "$TEST/failure.log" 2>&1; then printf 'Expected failure: %s\n' "$*" >&2; exit 1; fi
}
bash "$SCRIPT" init-config --role all
[[ $(stat -c %a /etc/kvmcontrol/control.env) == 600 ]]
chmod 0700 /etc/kvmcontrol/certs
bash "$SCRIPT" init-config --role all
[[ $(stat -c %a /etc/kvmcontrol/certs) == 700 ]]
! grep -Eq '^Provisioning__AllowExistingVirtualMachineAdoption=' /etc/kvmcontrol/cluster.env
cluster_before=$(sha256sum /etc/kvmcontrol/cluster.env)
bash "$SCRIPT" init-config --role cluster --existing-vms manual
[[ "$cluster_before" == "$(sha256sum /etc/kvmcontrol/cluster.env)" ]]
cp /etc/kvmcontrol/cluster.env "$TEST/original-cluster.env"
rm /etc/kvmcontrol/cluster.env
bash "$SCRIPT" init-config --role cluster --existing-vms manual
grep -Fxq 'Provisioning__AllowExistingVirtualMachineAdoption=true' /etc/kvmcontrol/cluster.env
cp "$TEST/original-cluster.env" /etc/kvmcontrol/cluster.env
expect_failure bash "$SCRIPT" init-config --role control --existing-vms manual
expect_failure bash "$SCRIPT" init-config --role cluster --existing-vms all
repack test-release-1
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ ! -s "$KVM_DEPLOY_TEST_LOG" ]]
# Deliberately no shell eval: these are plain fixture values, not real database credentials.
python3 - <<'PY'
from pathlib import Path
for role in ('control', 'cluster'):
    p = Path('/etc/kvmcontrol') / (role + '.env')
    p.write_text(p.read_text().replace('CHANGE_ME', 'isolated-value'))
PY
before=$(sha256sum /etc/kvmcontrol/control.env)
# Validate the MySQL connection setting without executing EnvironmentFile content.
bash "$SCRIPT" install --package "$TEST/package" --role control --no-start
# Reject malformed/multiline values and duplicate keys before inspecting/stopping services.
KVM_DEPLOY_TEST_SCRIPT="$SCRIPT" KVM_DEPLOY_TEST_PACKAGE="$TEST/package" python3 - <<'PY'
import os
from pathlib import Path
import subprocess

config = Path('/etc/kvmcontrol/control.env')
original = config.read_text()
installer = Path(os.environ['KVM_DEPLOY_TEST_SCRIPT'])
package = Path(os.environ['KVM_DEPLOY_TEST_PACKAGE'])
log = Path(os.environ['KVM_DEPLOY_TEST_LOG'])
key = 'ConnectionStrings__MySql'
assignment = next(line for line in original.splitlines() if line.startswith(key + '='))
value = 'Server=isolated-host;Database=kvm_control;'
invalid = {
    'unterminated double quote': f'{key}="{value}',
    'unterminated single quote': f"{key}='{value}",
    'mismatched quotes': f'{key}="{value}\'',
    'multiline quoted connection string': f'{key}="{value}\nDatabase=other;"',
    'multiline unquoted connection string': f'{key}={value}' + '\\' + '\nDatabase=other;',
    'duplicate connection string': f'{key}="{value}"\n{key}="{value}"',
    'indented duplicate connection string': f'{key}="{value}"\n  {key.lower()} = "{value}"',
    'escaped closing quote': f'{key}="{value}' + '\\' + '"',
    'missing connection string': '',
    'empty connection string': f'{key}=""',
}
try:
    for name, replacement in invalid.items():
        config.write_text(original.replace(assignment, replacement))
        before = log.read_bytes() if log.exists() else b''
        result = subprocess.run(['bash', str(installer), 'install', '--package', str(package), '--role', 'control', '--no-start'], capture_output=True, text=True)
        if result.returncode == 0 or (log.read_bytes() if log.exists() else b'') != before:
            raise SystemExit(f'Malformed configuration reached service inspection: {name}: {result.stdout}{result.stderr}')
finally:
    config.write_text(original)
PY
bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ -f /opt/kvmcontrol/control/current/Control.dll && -f /opt/kvmcontrol/cluster/current/Cluster.dll ]]
[[ "$before" == "$(sha256sum /etc/kvmcontrol/control.env)" ]]
! grep -Eq '^(start|enable) ' "$KVM_DEPLOY_TEST_LOG"
[[ $(stat -c %a /var/lib/kvmcontrol/control-keys) == 700 ]]
printf 'preserve-key\n' > /var/lib/kvmcontrol/control-keys/sentinel
bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ ! -L /opt/kvmcontrol/control/previous ]]
[[ "$before" == "$(sha256sum /etc/kvmcontrol/control.env)" ]]
repack test-release-2
bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ $(readlink /opt/kvmcontrol/control/current) == /opt/kvmcontrol/control/releases/test-release-2 ]]
[[ $(readlink /opt/kvmcontrol/control/previous) == /opt/kvmcontrol/control/releases/test-release-1 ]]
[[ -f /var/lib/kvmcontrol/control-keys/sentinel && "$before" == "$(sha256sum /etc/kvmcontrol/control.env)" ]]
before_log=$(wc -l < "$KVM_DEPLOY_TEST_LOG")
repack test-release-3
printf 'corrupt\n' >> "$TEST/package/Cluster/Cluster.dll"
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ "$before_log" == "$(wc -l < "$KVM_DEPLOY_TEST_LOG")" ]]
[[ $(readlink /opt/kvmcontrol/control/current) == /opt/kvmcontrol/control/releases/test-release-2 ]]
# Extra files must not silently enter a package after its manifest was generated.
repack test-release-3
printf 'unexpected\n' > "$TEST/package/Control/appsettings.Production.json"
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ "$before_log" == "$(wc -l < "$KVM_DEPLOY_TEST_LOG")" ]]
rm -- "$TEST/package/Control/appsettings.Production.json"
repack test-release-3

# A failure stopping the second service restores active services without changing current.
export KVM_DEPLOY_FAIL_STOP=kvmcontrol-cluster.service
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
unset KVM_DEPLOY_FAIL_STOP
grep -Fxq 'start kvmcontrol-control.service' "$KVM_DEPLOY_TEST_LOG"
[[ $(readlink /opt/kvmcontrol/control/current) == /opt/kvmcontrol/control/releases/test-release-2 ]]

# Resume an activation that stopped at enable, without destroying the previous pointer.
export KVM_DEPLOY_FAIL_ENABLE=true
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role all
unset KVM_DEPLOY_FAIL_ENABLE
[[ $(readlink /opt/kvmcontrol/control/current) == /opt/kvmcontrol/control/releases/test-release-3 ]]
bash "$SCRIPT" install --package "$TEST/package" --role all --no-start
[[ $(readlink /opt/kvmcontrol/control/previous) == /opt/kvmcontrol/control/releases/test-release-2 ]]

# Canonicalize an administrator's rollback chain before replacing previous.
ln -sfn previous /opt/kvmcontrol/control/current
repack test-release-4
bash "$SCRIPT" install --package "$TEST/package" --role control --no-start
[[ $(readlink /opt/kvmcontrol/control/previous) == /opt/kvmcontrol/control/releases/test-release-2 ]]

# Marker symlinks and foreign effective units are rejected before any stop.
mv /opt/kvmcontrol/.managed-by-kvmcontrol "$TEST/root-marker"
printf 'must remain unchanged\n' > "$TEST/sentinel"
ln -s "$TEST/sentinel" /opt/kvmcontrol/.managed-by-kvmcontrol
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role control --no-start
[[ $(< "$TEST/sentinel") == 'must remain unchanged' ]]
rm /opt/kvmcontrol/.managed-by-kvmcontrol
mv "$TEST/root-marker" /opt/kvmcontrol/.managed-by-kvmcontrol
printf '[Service]\nExecStart=/usr/bin/true\n' > "$TEST/foreign.service"
export KVM_DEPLOY_FOREIGN_UNIT="$TEST/foreign.service"
before_stops=$(grep -c '^stop ' "$KVM_DEPLOY_TEST_LOG")
expect_failure bash "$SCRIPT" install --package "$TEST/package" --role control --no-start
[[ "$before_stops" == "$(grep -c '^stop ' "$KVM_DEPLOY_TEST_LOG")" ]]
unset KVM_DEPLOY_FOREIGN_UNIT

# A separate mounted releases filesystem still receives a complete release before stopping.
mount -t tmpfs -o mode=0755 tmpfs /opt/kvmcontrol/cluster/releases
rm /opt/kvmcontrol/cluster/current /opt/kvmcontrol/cluster/previous
repack test-release-5
bash "$SCRIPT" install --package "$TEST/package" --role cluster --no-start
[[ -f /opt/kvmcontrol/cluster/current/Cluster.dll ]]
[[ $(stat -c %a /etc/kvmcontrol/certs) == 700 && -f /var/lib/kvmcontrol/control-keys/sentinel ]]
printf '%s\n' 'PASS isolated Linux installer: both roles, config/cert/key preservation, no-start, identical retries, upgrade and rollback links, corruption/extra-file refusal, stop-failure recovery, activation resume, marker/unit ownership, separate release filesystem.'
