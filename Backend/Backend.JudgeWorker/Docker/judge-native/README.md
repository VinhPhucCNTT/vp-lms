# Milestone 16A controlled Docker verification

Run only after the operator authorizes the runner checkpoint. Use the dedicated native Linux x86-64 Docker host, the existing protected local socket and workspace, and the same installation ID and host-lock inode as the accepted Python judge. Start with the worker, API, and broker consumer stopped. These runner tests use reviewed source in the test assembly and need no application, database or AMQP connections.

From the repository root on the controlled host, check the source revision or staged 16A working tree and the setup in the [Python runner instructions](../judge-python/README.md). Confirm the existing installation inventory is empty and resolve any unconfirmed intent markers before the build. Preserve the accepted image and its tag. Export only the existing non-secret workspace and installation settings.

For the corrective retest, transfer the **complete corrected 16A patch**. From the Windows repository root, include new files with intent-to-add, export with Git, and record its SHA-256. Review `git status --short` before exporting so the patch contains only intended changes.

```powershell
git add -N -- Backend/Backend.JudgeWorker/Docker/judge-native/test_native_entry.py
git diff --binary --output=D:/temp/vp-lms-16a-corrected.patch 03bd455a335fa2e9a42a7de62b180394c9d9da77 --
Get-FileHash D:/temp/vp-lms-16a-corrected.patch -Algorithm SHA256
```

On Ubuntu, compare `sha256sum` with the recorded hash. Use a separate clean checkout at `03bd455a335fa2e9a42a7de62b180394c9d9da77` and run `git apply --check /path/to/vp-lms-16a-corrected.patch` followed by `git apply /path/to/vp-lms-16a-corrected.patch`. Preserve the earlier native image tags and IDs as evidence. The shared launcher changed, so build both targets under v3 tags and record their new immutable IDs and the `restricted-gcc-v3` and `restricted-native-v3` recipe labels separately.

```bash
set -eu
test "$(uname -m)" = x86_64
: "${JudgeOptions__InstallationId:?Use the existing installation ID}"
: "${JudgeOptions__WorkspaceRoot:?Use the existing private workspace}"
test -f /run/lock/vp-lms-python-judge/host.lock

export VP_LMS_DOCKER_SMOKE_INSTALLATION_ID="$JudgeOptions__InstallationId"
export VP_LMS_DOCKER_SMOKE_ROOT="$JudgeOptions__WorkspaceRoot"
export VP_LMS_DOCKER_SMOKE_IMAGE_ID=sha256:fd0c620fe03e642782b74bb700f84d7290a014207ba557893977bcd2c37a79c6
test "$(docker image inspect --format '{{.Config.User}}' "$VP_LMS_DOCKER_SMOKE_IMAGE_ID")" = '10001:10001'
docker info --format '{{.OSType}} {{json .SecurityOptions}} {{.CgroupVersion}}'

installation=$(printf '%s' "$VP_LMS_DOCKER_SMOKE_INSTALLATION_ID" | tr -d '-' | tr 'A-F' 'a-f')
inventory=$(docker ps -aq --no-trunc --filter "label=org.vp-lms.python-judge.installation=$installation")
test -z "$inventory"
root="$VP_LMS_DOCKER_SMOKE_ROOT/vp-lms-python-$installation"
if test -d "$root"; then
    leftovers=$(find "$root" -mindepth 1 -print)
    test -z "$leftovers"
fi

recipe=Backend/Backend.JudgeWorker/Docker/judge-native
docker build --platform linux/amd64 --target compiler -t vp-lms-native-compile:16a-v3 "$recipe"
docker build --platform linux/amd64 --target runtime -t vp-lms-native-runtime:16a-v3 "$recipe"
VP_LMS_NATIVE_COMPILE_IMAGE_ID=$(docker image inspect --format '{{.Id}}' vp-lms-native-compile:16a-v3)
VP_LMS_NATIVE_RUNTIME_IMAGE_ID=$(docker image inspect --format '{{.Id}}' vp-lms-native-runtime:16a-v3)
export VP_LMS_NATIVE_COMPILE_IMAGE_ID VP_LMS_NATIVE_RUNTIME_IMAGE_ID
docker image inspect --format '{{.Id}} {{.Architecture}} {{.Config.User}} {{json .Config.Labels}}' \
    "$VP_LMS_NATIVE_COMPILE_IMAGE_ID" "$VP_LMS_NATIVE_RUNTIME_IMAGE_ID"

export VP_LMS_NATIVE_DOCKER_SMOKE=1
python3 -B Backend/Backend.JudgeWorker/Docker/judge-native/test_native_entry.py
dotnet test Backend/Backend.Api.Tests/Backend.Api.Tests.csproj -c Release \
    --filter 'FullyQualifiedName~ControlledNativeDockerTests.DistinguishesSourceDiagnosticsCompileLimitsAndCaseLimits' \
    --logger 'console;verbosity=detailed'

# Verify the rebuilt pair after the previously failed scenario passes.
dotnet test Backend/Backend.Api.Tests/Backend.Api.Tests.csproj -c Release \
    --filter 'FullyQualifiedName~ControlledNativeDockerTests&FullyQualifiedName!~DistinguishesSourceDiagnosticsCompileLimitsAndCaseLimits' \
    --logger 'console;verbosity=detailed'

export VP_LMS_DOCKER_SMOKE=1
dotnet test Backend/Backend.Api.Tests/Backend.Api.Tests.csproj -c Release \
    --filter 'FullyQualifiedName~ControlledPythonDockerTests.DiagnoseReviewedLauncherHandshake' \
    --logger 'console;verbosity=detailed'

# Run this block even after a failed test. It is safe to paste into a fresh shell.
(
    set -eu
    : "${JudgeOptions__InstallationId:?Use the existing installation ID}"
    : "${JudgeOptions__WorkspaceRoot:?Use the existing private workspace}"
    installation=$(printf '%s' "$JudgeOptions__InstallationId" | tr -d '-' | tr 'A-F' 'a-f')
    printf '%s\n' "$installation" | grep -Eq '^[0-9a-f]{32}$' || exit 1
    root="$JudgeOptions__WorkspaceRoot/vp-lms-python-$installation"
    test -d "$root" || exit 1
    inventory=$(docker ps -aq --no-trunc --filter "label=org.vp-lms.python-judge.installation=$installation") || exit 1
    leftovers=$(find "$root" -mindepth 1 -print) || exit 1
    test -z "$inventory" && test -z "$leftovers" || exit 1
    printf '%s\n' 'PASS: Installation inventory and workspace are empty.'
)
```

Record the code revision or patch identity, image IDs, test counts, artifact sizes, measured C++ compilation plus eight cases and cleanup, and final inventory. The timeout probe uses a shortened compile-only clock to exercise cancellation deterministically. The isolation probe tightens only the selected container's memory after inspection. The interruption probe drops the attach after readiness, blocks removal for that container, and checks quarantine followed by reconciliation with a fresh runner.

The corrected native tests also exercise a remapped diagnostic containing infrastructure-like wording, immediate stderr overflow without reading stdin, an executable-load failure, and student exit code 42. The worker starts the runtime clock after native READY and before releasing the executable with one control byte. A second trusted frame confirms successful load. Python still uses its original handshake and image.

If a pin is unavailable, an image fails preflight, the largest reviewed job exhausts its budget, or cleanup remains unconfirmed, keep execution stopped and retain the safe stage, measurement and markers for diagnosis. Apply the existing [reconciliation procedure](../judge-python/README.md) for unresolved Docker mutations.

The production worker configuration uses the two verified immutable IDs as `JudgeOptions__CompileImageId` and `JudgeOptions__NativeRuntimeImageId`. Both are empty by default and must be configured together. The 16A API continues to offer and admit only Python profiles. A later checkpoint can add a default-off compiled-language API setting after the matched worker and both images pass verification.

## Checkpoint 16C controlled application acceptance

Run this checkpoint only after operator authorization. Use the disposable Gate C database `vp_lms_judge_verify`, the `vp_lms_8a2` broker vhost, existing restricted roles, and a dedicated frontend pointing to the disposable API. Follow the target checks in [Gate C](../judge-python/GATE-C.md). Preserve the installation lock, workspace, prior evidence and historical submissions.

1. Deploy the matched 16B API and frontend and the verified 16A v3 worker. Keep `JudgeIntegration__Enabled=false` and `JudgeIntegration__NativeEnabled=false` until rollout checks are complete. The second setting is API-only and does not enable judging by itself. Instructors can configure languages and students can see problem profiles with execution disabled.
2. Verify the worker's column permission on the controlled database. From the database owner session, confirm the target and run the following read. If false, apply the shown minimal grant in that database and repeat the read.

   ```sql
   SELECT current_database(),
          has_column_privilege('vp8_worker', 'public.problem_submissions', 'compile_error', 'UPDATE');
   -- Only if required on vp_lms_judge_verify:
   GRANT UPDATE (compile_error) ON TABLE public.problem_submissions TO vp8_worker;
   ```

3. Stop older consumers and inspect the queue and installation inventory. In a shell with `set -eu`, build from the intended matched checkout and record both assembly paths and hashes. Claim validation is in the adjacent persistence DLL.

   ```bash
   checkout=$(realpath -e "$HOME/vp-lms-16c")
   worker_root="$checkout/Backend/Backend.JudgeWorker"
   cd "$checkout"
   dotnet build "$worker_root/Backend.JudgeWorker.csproj" -c Release --no-incremental
   output="$worker_root/bin/Release/net10.0"
   worker_dll=$(realpath -e "$output/Backend.JudgeWorker.dll")
   persistence_dll=$(realpath -e "$output/Backend.Persistence.dll")
   test "$worker_dll" = "$output/Backend.JudgeWorker.dll"
   test "$persistence_dll" = "$output/Backend.Persistence.dll"
   sha256sum "$worker_dll" "$persistence_dll"
   ```

   Reuse the restricted connection and broker settings from Gate C while staying in the matched checkout. Set the three image IDs below, then launch with `cd "$worker_root"` and `exec dotnet "$worker_dll"`. From another terminal, verify the running worker PID's command arguments include that exact absolute path, its working directory and logged content root match `$worker_root`, and it attached to the intended queue. Enable both judge settings on the matched API only after these checks and worker preflight pass.

   ```text
   JudgeOptions__PythonImageId=sha256:fd0c620fe03e642782b74bb700f84d7290a014207ba557893977bcd2c37a79c6
   JudgeOptions__CompileImageId=sha256:77f9a35a99b2a36519c431f27bb80f41d9fa9b1ee2b1b81669f67c559fbd4b62
   JudgeOptions__NativeRuntimeImageId=sha256:c1b77c1394003a911ff4a37e053401c3669ca2cd6f9d4660bc0f1cd4459fe82a
   ```

4. Create and publish a new instructor-authored problem with Python 3, C17 and C++17 and reviewed visible and hidden cases. From an enrolled student account, submit reviewed C and C++ programs that should pass. Cover compilation failure, wrong output, runtime failure or timeout, and a hidden-only failure across the native profiles. Verify receipt reload restores the submitted source, profile and persisted verdict. Verify a compilation failure leaves cases Unevaluated and that hidden cases expose outcomes only. Run a representative Python submission and reload its result. Confirm a retained submission freezes changes to the approved language set even after withdrawal.
5. Record authorized reads, persisted results and cleanup separately from 16B browser simulations. Stop the controlled verification processes and confirm the queue and installation inventory. For rollback, close native admission on all API instances first and keep the matched worker available for outstanding native deliveries. Verify they have reached terminal states or recovered under the existing lease policy and the corresponding deliveries have settled before restoring any Python-only consumer.

## Diagnose the v2 C17 source error

Run only with operator authorization, on the same preflighted Ubuntu x86-64 host, with all judge processes stopped and no concurrent runner verification. This probe uses the existing v2 compiler image and the one reviewed failing fixture. It runs the image's own launcher, compiler command, effective isolation checks and resource limits. The operator wrapper reports the compiler exit status and escaped, bounded stderr directly to this terminal. It does not produce application logs. Keep the output with the private verification evidence.

```bash
(
    set -eu
    image=sha256:e55a95129164088b66f1596d94ab6cc6c5dc38cf61800b32f405825b3dbd88d4
    test "$(docker image inspect --format '{{.Architecture}} {{.Config.User}} {{index .Config.Labels "org.vp-lms.native-judge.recipe"}}' "$image")" = 'amd64 10001:10001 restricted-gcc-v2'
    : "${JudgeOptions__InstallationId:?Use the existing installation ID}"
    : "${JudgeOptions__WorkspaceRoot:?Use the existing private workspace}"
    installation=$(printf '%s' "$JudgeOptions__InstallationId" | tr -d '-' | tr 'A-F' 'a-f')
    printf '%s\n' "$installation" | grep -Eq '^[0-9a-f]{32}$'
    name="vp-lms-python-$installation-$(tr -d '-' </proc/sys/kernel/random/uuid)"
    probe=$(mktemp -d "$JudgeOptions__WorkspaceRoot/v2-c17-probe.XXXXXXXX")
    cleanup() {
        docker rm -f "$name" >/dev/null 2>&1 || :
        remaining=$(docker ps -aq --no-trunc --filter "name=^/${name}$") || exit 1
        if [ -n "$remaining" ]; then
            printf '%s\n' "Probe removal unconfirmed. Preserve $probe for reconciliation." >&2
            exit 1
        fi
        rm -f -- "$probe/main.c"
        rmdir -- "$probe"
    }
    trap cleanup EXIT
    printf '%s' 'int main(void) { return unknown; }' >"$probe/main.c"
    chmod 0444 "$probe/main.c"

    docker create --pull=never --platform=linux/amd64 --interactive --name "$name" \
        --label "org.vp-lms.python-judge.installation=$installation" \
        --user 10001:10001 --network=none --read-only --cap-drop=ALL \
        --security-opt no-new-privileges=true --security-opt apparmor=docker-default \
        --cpus=1 --pids-limit=32 --memory=384m --memory-swap=384m \
        --ipc=none --cgroupns=private --log-driver=none --no-healthcheck --restart=no \
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=16m,mode=1777 --workdir=/tmp \
        --mount "type=bind,source=$probe/main.c,target=/submission/main.c,readonly" \
        --entrypoint /usr/local/bin/python3 "$image" -I -B -u -c '
import runpy, signal, subprocess, sys
popen = subprocess.Popen
class ProbeStderr:
    def __init__(self, stream):
        self.stream = stream
    def __enter__(self):
        return self
    def __exit__(self, *args):
        self.stream.close()
    def read(self, count):
        data = self.stream.read(count)
        print(f"gcc_stderr_bytes={len(data)} gcc_stderr_repr={data!r}", file=sys.stderr)
        return data
def observed_popen(*args, **kwargs):
    signal.alarm(5)
    try:
        process = popen(*args, **kwargs)
    except OSError as exc:
        print(f"gcc_spawn_errno={exc.errno}", file=sys.stderr)
        raise
    wait = process.wait
    def observed_wait(*args, **kwargs):
        code = wait(*args, **kwargs)
        print(f"gcc_exit={code}", file=sys.stderr)
        return code
    process.stderr = ProbeStderr(process.stderr)
    process.wait = observed_wait
    return process
launcher = runpy.run_path("/usr/local/libexec/vp-lms-native.py")
subprocess.Popen = observed_popen
sys.argv = ["native-entry.py", "402653184", "main.c"]
try:
    print(f"launcher_status={launcher["main"]()}", file=sys.stderr)
except (OSError, ValueError, KeyError) as exc:
    print(f"launcher_exception={type(exc).__name__}", file=sys.stderr)
' >/dev/null
    timeout --kill-after=2s 10s docker start --attach "$name"
)
```

Share `gcc_exit`, `gcc_stderr_bytes`, the escaped `gcc_stderr_repr`, and the launcher status or exception. If the probe times out, record the timeout and use the final inventory block above to confirm removal before retrying. Do not repeat the full native suite until the source-error classifier has been diagnosed.
