import json
import os
import re
import resource
import signal
import stat
import struct
import subprocess
import sys


READY = b"VP_LMS_PYTHON_READY_V1\n"  # Shared Docker attach handshake.
NATIVE_READY = b"VP_LMS_NATIVE_READY_V1\n"
NATIVE_STARTED = b"VP_LMS_NATIVE_STARTED_V1\n"
ARTIFACT_LIMIT = 4 * 1024 * 1024
DIAGNOSTIC_LIMIT = 16 * 1024
EXECUTABLE = "/submission/program"
OUTPUT = "/tmp/program"
TOOLCHAINS = {"main.c": ("/usr/bin/gcc", "-std=c17"), "main.cpp": ("/usr/bin/g++", "-std=c++17")}
ENV = {"PATH": "/usr/bin:/bin", "HOME": "/tmp", "LANG": "C", "LC_ALL": "C", "TMPDIR": "/tmp"}


def read(path):
    with open(path, encoding="ascii") as handle:
        return handle.read().strip().rstrip("\x00")


def write_all(fd, data):
    remaining = memoryview(data)
    while remaining:
        remaining = remaining[os.write(fd, remaining):]


def verify(expected_memory, mounted_file, compiling):
    if os.getuid() != 10001 or os.getgid() != 10001:
        return False
    if read("/proc/self/attr/current") != "docker-default (enforce)":
        return False
    status = dict(line.split(":", 1) for line in read("/proc/self/status").splitlines() if ":" in line)
    if (status["Seccomp"].strip() != "2" or status["NoNewPrivs"].strip() != "1" or
            any(int(status[name], 16) for name in ("CapEff", "CapPrm", "CapBnd", "CapInh", "CapAmb"))):
        return False
    mount = os.statvfs(mounted_file)
    if not (os.statvfs("/").f_flag & os.ST_RDONLY and mount.f_flag & os.ST_RDONLY):
        return False
    if not compiling and mount.f_flag & os.ST_NOEXEC:
        return False
    devices = {line.split(":", 1)[0].strip() for line in read("/proc/net/dev").splitlines() if ":" in line}
    if devices != {"lo"} or os.path.lexists("/var/run/docker.sock"):
        return False
    quota, period = map(int, read("/sys/fs/cgroup/cpu.max").split())
    if not 0 < quota == period:
        return False
    for field, expected in (("memory.swap.max", "0"), ("pids.max", "32"), ("memory.max", expected_memory)):
        if read("/sys/fs/cgroup/" + field) != expected:
            return False
    scratch = os.statvfs("/tmp")
    flags = os.ST_NOEXEC | os.ST_NOSUID | os.ST_NODEV
    return scratch.f_blocks * scratch.f_frsize == 16 * 1024 * 1024 and scratch.f_flag & flags == flags


def source_feedback(diagnostic):
    # GCC emits one JSON array per frontend invocation. Inspect kind
    # and location metadata only. Message and filename text are student-controlled.
    feedback = []
    try:
        text = diagnostic.decode("utf-8")
    except UnicodeDecodeError:
        return None
    decoder = json.JSONDecoder()
    offset = 0
    while offset < len(text):
        while offset < len(text) and text[offset] in " \t\r\n":
            offset += 1
        if offset == len(text):
            break
        if text[offset] == "[":
            try:
                entries, end = decoder.raw_decode(text, offset)
            except (ValueError, RecursionError):
                return None
            next_line = text.find("\n", end)
            if next_line == -1:
                next_line = len(text)
            if text[end:next_line].strip():
                return None
            offset = next_line + 1
            for entry in entries:
                if not isinstance(entry, dict) or entry.get("kind") == "internal compiler error":
                    return None
                if (entry.get("kind") in ("error", "fatal error") and entry.get("locations") and
                        isinstance(entry.get("message"), str)):
                    feedback.append(entry["message"])
        else:
            end = text.find("\n", offset)
            if end == -1:
                end = len(text)
            line = text[offset:end]
            if re.match(r"^(?:[^\s:]+/)?ld(?:\.bfd)?: .*: (?:undefined reference to |multiple definition of )", line):
                feedback.append(line)
            offset = end + 1
    return "\n".join(feedback).encode("utf-8", errors="replace")[:DIAGNOSTIC_LIMIT] if feedback else None


def compile_program(name, source):
    compiler, standard = TOOLCHAINS[name]
    os.write(1, READY)
    command = [compiler, standard, "-O0", "-static", "-no-pie", "-pipe", "-pthread",
               "-fdiagnostics-color=never", "-fdiagnostics-format=json", "-fno-diagnostics-json-formatting",
               "-pass-exit-codes", source, "-lm", "-o", OUTPUT]
    process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                               stderr=subprocess.PIPE, env=ENV)
    with process.stderr:
        diagnostic = process.stderr.read(DIAGNOSTIC_LIMIT + 1)
    if len(diagnostic) > DIAGNOSTIC_LIMIT:
        # The worker independently enforces the same pipe limit and removes the container.
        write_all(2, diagnostic)
        return 43
    code = process.wait()
    if code != 0:
        memory_events = dict(line.split() for line in read("/sys/fs/cgroup/memory.events").splitlines())
        if int(memory_events["oom_kill"]) > 0:
            return 44
        if code == -signal.SIGXFSZ:
            return 41
        feedback = source_feedback(diagnostic) if code == 1 else None
        if feedback is not None:
            write_all(2, feedback)
            return 40
        return 42

    fd = os.open(OUTPUT, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
    with os.fdopen(fd, "rb") as artifact:
        info = os.fstat(artifact.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or not 0 < info.st_size <= ARTIFACT_LIMIT:
            return 42
        data = artifact.read(info.st_size + 1)
    if len(data) != info.st_size:
        return 42
    write_all(1, struct.pack(">I", len(data)))
    write_all(1, data)
    return 0


def run_program():
    # The worker arms the runtime clock before releasing this gate.
    os.write(1, NATIVE_READY)
    if os.read(0, 1) != b"G":
        return 42
    # Popen confirms exec succeeded. The student cannot write the started frame.
    process = subprocess.Popen([EXECUTABLE], stdout=subprocess.PIPE, env=ENV)
    os.write(1, NATIVE_STARTED)
    with process.stdout:
        while chunk := process.stdout.read1(8192):
            write_all(1, chunk)
    code = process.wait()
    return code if code >= 0 else 128 - code


def main():
    if len(sys.argv) != 3:
        return 42
    memory, mode = sys.argv[1:]
    compiling = mode in TOOLCHAINS
    mounted = "/submission/" + mode if compiling else EXECUTABLE
    if ((not compiling and mode != "run") or not memory.isascii() or not memory.isdecimal() or
            not verify(memory, mounted, compiling)):
        return 42
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    resource.setrlimit(resource.RLIMIT_FSIZE, (ARTIFACT_LIMIT, ARTIFACT_LIMIT))
    return compile_program(mode, mounted) if compiling else run_program()


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError):
        sys.exit(42)
