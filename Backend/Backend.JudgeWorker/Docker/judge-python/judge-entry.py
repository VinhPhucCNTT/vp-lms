import os
import sys


class IsolationFailure(Exception):
    pass


def verify_memory(arguments, effective):
    if len(arguments) != 1:
        raise IsolationFailure("memory-limit")
    expected = arguments[0]
    if not (1 <= len(expected) <= 10 and expected.isascii() and expected.isdecimal()):
        raise IsolationFailure("memory-limit")
    size = int(expected)
    if not (0 < size <= 1024**3 and size % (1024**2) == 0 and str(size) == expected == effective):
        raise IsolationFailure("memory-limit")


def check_isolation():
    if os.getuid() != 10001 or os.getgid() != 10001:
        raise IsolationFailure("identity")
    with open("/proc/self/attr/current", encoding="ascii") as profile:
        if profile.read().rstrip("\x00\n") != "docker-default (enforce)":
            raise IsolationFailure("apparmor")
    with open("/proc/self/status", encoding="ascii") as status:
        fields = dict(line.split(":", 1) for line in status if ":" in line)
    if fields["Seccomp"].strip() != "2" or fields["NoNewPrivs"].strip() != "1":
        raise IsolationFailure("seccomp-privileges")
    if any(int(fields[name].strip(), 16) for name in ("CapEff", "CapPrm", "CapBnd")):
        raise IsolationFailure("capabilities")
    for path in ("/", "/submission/main.py"):
        if not os.statvfs(path).f_flag & os.ST_RDONLY:
            raise IsolationFailure("read-only-mount")
    with open("/proc/net/dev", encoding="ascii") as devices:
        interfaces = {line.split(":", 1)[0].strip() for line in devices if ":" in line}
    if interfaces != {"lo"} or os.path.exists("/var/run/docker.sock"):
        raise IsolationFailure("network-or-socket")
    with open("/sys/fs/cgroup/cpu.max", encoding="ascii") as limit:
        quota, period = map(int, limit.read().split())
        if quota != period:
            raise IsolationFailure("cpu-limit")
    for field, expected in (("memory.swap.max", "0"), ("pids.max", "32")):
        with open("/sys/fs/cgroup/" + field, encoding="ascii") as limit:
            if limit.read().strip() != expected:
                raise IsolationFailure("swap-limit" if field == "memory.swap.max" else "pid-limit")
    with open("/sys/fs/cgroup/memory.max", encoding="ascii") as limit:
        verify_memory(sys.argv[1:], limit.read().rstrip("\n"))
    scratch = os.statvfs("/tmp")
    if scratch.f_blocks * scratch.f_frsize != 16 * 1024 * 1024:
        raise IsolationFailure("scratch-size")


if __name__ == "__main__":
    try:
        check_isolation()
    except IsolationFailure as failure:
        os.write(1, ("VP_LMS_PYTHON_FAIL_V1:" + str(failure) + "\n").encode("ascii"))
        sys.exit(1)
    except (OSError, ValueError, KeyError):
        os.write(1, b"VP_LMS_PYTHON_FAIL_V1:probe-error\n")
        sys.exit(1)
    os.write(1, b"VP_LMS_PYTHON_READY_V1\n")
    os.execve(
        "/usr/local/bin/python3",
        ["/usr/local/bin/python3", "-I", "-B", "-u", "/submission/main.py"],
        {"PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": "/tmp", "LANG": "C.UTF-8", "TMPDIR": "/tmp"},
    )
