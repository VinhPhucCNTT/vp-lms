import os


def check_isolation():
    if os.getuid() != 10001 or os.getgid() != 10001:
        raise RuntimeError("judge identity check failed")
    with open("/proc/self/attr/current", encoding="ascii") as profile:
        if profile.read().rstrip("\x00\n") != "docker-default (enforce)":
            raise RuntimeError("judge AppArmor check failed")
    with open("/proc/self/status", encoding="ascii") as status:
        fields = dict(line.split(":", 1) for line in status if ":" in line)
    if fields["Seccomp"].strip() != "2" or fields["NoNewPrivs"].strip() != "1":
        raise RuntimeError("judge security check failed")
    if any(int(fields[name].strip(), 16) for name in ("CapEff", "CapPrm", "CapBnd")):
        raise RuntimeError("judge capability check failed")
    for path in ("/", "/submission/main.py"):
        if not os.statvfs(path).f_flag & os.ST_RDONLY:
            raise RuntimeError("judge read-only mount check failed")
    with open("/proc/net/dev", encoding="ascii") as devices:
        interfaces = {line.split(":", 1)[0].strip() for line in devices if ":" in line}
    if interfaces != {"lo"} or os.path.exists("/var/run/docker.sock"):
        raise RuntimeError("judge network or mount check failed")
    with open("/sys/fs/cgroup/cpu.max", encoding="ascii") as limit:
        quota, period = map(int, limit.read().split())
        if quota != period:
            raise RuntimeError("judge CPU limit check failed")
    for field, expected in (("memory.swap.max", "0"), ("pids.max", "32")):
        with open("/sys/fs/cgroup/" + field, encoding="ascii") as limit:
            if limit.read().strip() != expected:
                raise RuntimeError("judge cgroup limit check failed")
    with open("/sys/fs/cgroup/memory.max", encoding="ascii") as limit:
        if not 0 < int(limit.read()) <= 1024 * 1024 * 1024:
            raise RuntimeError("judge memory limit check failed")
    scratch = os.statvfs("/tmp")
    if scratch.f_blocks * scratch.f_frsize != 16 * 1024 * 1024:
        raise RuntimeError("judge scratch size check failed")


check_isolation()
os.write(1, b"VP_LMS_PYTHON_READY_V1\n")
os.execve(
    "/usr/local/bin/python3",
    ["/usr/local/bin/python3", "-I", "-B", "-u", "/submission/main.py"],
    {"PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": "/tmp", "LANG": "C.UTF-8", "TMPDIR": "/tmp"},
)
