# Controlled Python judge verification

Use a dedicated Linux host or VM with the Docker CLI at `/usr/bin/docker` and a local Docker socket at `/var/run/docker.sock`. The daemon must advertise AppArmor, built-in seccomp, cgroup v2, and CPU quota, memory, swap, and PID controls. The image launcher checks the effective AppArmor profile, read-only mounts, UID/GID, capabilities, and cgroup limits before invoking the source program.

From the repository root on that host, build the pinned image and select its immutable local ID.

```sh
docker info --format '{{.OSType}} {{json .SecurityOptions}} {{.CgroupVersion}}'
docker build -t judge-python:8a2 Backend/Backend.JudgeWorker/Docker/judge-python
docker image inspect judge-python:8a2 --format '{{.Id}} {{.Config.User}}'
```

Provision a private workspace directory for the verification account. Provision the fixed host lock at `/run/lock/vp-lms-python-judge/host.lock` with a protected parent directory and owner-only write access for that account. Use the same lock inode for every judge process on the host. The first use binds it to the installation ID and absolute installation directory. Preserve that pairing across process restarts and reprovision the same pairing if the host uses a volatile `/run` filesystem. Replacing the lock to transfer ownership requires all workers to be stopped and old resources to be independently reconciled.

```sh
export VP_LMS_DOCKER_SMOKE=1
export VP_LMS_DOCKER_SMOKE_ROOT=/absolute/path/to/the/private-workspace
export VP_LMS_DOCKER_SMOKE_IMAGE_ID="$(docker image inspect judge-python:8a2 --format '{{.Id}}')"
export VP_LMS_DOCKER_SMOKE_INSTALLATION_ID='REPLACE-WITH-STABLE-TEST-INSTALLATION-GUID'
dotnet test Backend/Backend.Api.Tests/Backend.Api.Tests.csproj -c Release --filter 'Category=ControlledDocker' --logger 'console;verbosity=normal'
```

Replace the installation GUID placeholder before running the commands. The test uses only the reviewed source embedded in the test assembly. It opens no API, broker, or database connection.

After launcher changes, rebuild the image and export its new immutable ID. If the test fails, retain its xUnit output with the failure stage, safe reason, and completed case count. If the host lock is missing after a reboot, reprovision it with the same installation GUID and workspace after confirming that no runner is active and reviewing the installation's container inventory. Preserve existing lock files and reconciliation markers.

If an operation is quarantined, record the installation ID and keep execution stopped. With the judge stopped, inspect `docker ps --all --no-trunc --filter label=org.vp-lms.python-judge.installation=<guid-without-dashes>`. Remove only positively identified judge-owned containers by full ID. An intent marker left after an unconfirmed create requires independent confirmation that the daemon has settled the request and no container can still appear. Clear that marker only after verification. The runner checks its own inventory and workspace again before execution.
