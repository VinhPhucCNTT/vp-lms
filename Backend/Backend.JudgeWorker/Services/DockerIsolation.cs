using System.Text.Json;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;

namespace Backend.JudgeWorker.Services;

internal static class DockerIsolation
{
    internal const string User = "10001:10001";
    internal const string Label = "org.vp-lms.python-judge.installation";
    internal const string RecipeLabel = "org.vp-lms.python-judge.recipe";
    internal const string Recipe = "restricted-python-v2";
    internal const string Source = "/submission/main.py";
    internal const string Scratch = "rw,noexec,nosuid,nodev,size=16m,mode=1777";
    internal const string DockerProfile = "docker-default";
    internal const string Interpreter = "/usr/local/bin/python3";
    private static readonly string[] InterpreterArguments = ["-I", "-B", "-u", "/usr/local/libexec/vp-lms-judge.py"];

    internal static string[] CreateArguments(JudgeOptions options, string name, string sourceFile, int memoryMb) =>
    [
        "create", "--pull=never", "--interactive", "--name", name, "--label", $"{Label}={options.InstallationId:N}",
        "--platform=linux", "--user", User, "--network=none", "--read-only", "--cap-drop=ALL",
        "--security-opt", "no-new-privileges=true", "--security-opt", $"apparmor={DockerProfile}",
        "--cpus=1", "--pids-limit=32", "--memory", $"{memoryMb}m", "--memory-swap", $"{memoryMb}m",
        "--ipc=none", "--cgroupns=private", "--log-driver=none", "--no-healthcheck",
        "--tmpfs", $"/tmp:{Scratch}", "--workdir=/tmp",
        "--mount", $"type=bind,source={sourceFile},target={Source},readonly",
        "--entrypoint", Interpreter, options.PythonImageId, ..InterpreterArguments
    ];

    internal static void VerifyHost(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var host = doc.RootElement;
        var security = host.GetProperty("SecurityOptions").EnumerateArray().Select(option => option.GetString()).ToArray();
        Need(host.GetProperty("OSType").GetString() == "linux" && host.GetProperty("CgroupVersion").GetString() == "2",
            "Docker must report Linux and cgroup v2.");
        Need(security.Any(option => option is "name=apparmor" or "name=apparmor,profile=default"),
            "Docker did not advertise the default AppArmor profile.");
        Need(security.Contains("name=seccomp,profile=builtin"), "Docker did not advertise built-in seccomp.");
        Need(
            host.GetProperty("MemoryLimit").GetBoolean() && host.GetProperty("SwapLimit").GetBoolean() &&
            host.GetProperty("PidsLimit").GetBoolean() && host.GetProperty("CPUCfsQuota").GetBoolean(),
            "Docker did not advertise all required cgroup limits.");
    }

    internal static void VerifyImage(string json, string expectedId)
    {
        using var doc = JsonDocument.Parse(json);
        var image = doc.RootElement;
        var config = image.GetProperty("Config");
        Need(image.GetProperty("Id").GetString() == expectedId && image.GetProperty("Os").GetString() == "linux" &&
            config.GetProperty("User").GetString() == User &&
            config.GetProperty("Labels").GetProperty(RecipeLabel).GetString() == Recipe &&
            (!config.TryGetProperty("Volumes", out var volumes) || volumes.ValueKind == JsonValueKind.Null ||
                (volumes.ValueKind == JsonValueKind.Object && !volumes.EnumerateObject().Any())),
            "The pinned image does not match the restricted Python recipe.");
    }

    internal static void VerifyContainer(string json, JudgeOptions options, string name, string sourceFile, int memoryMb)
    {
        using var doc = JsonDocument.Parse(json);
        var container = doc.RootElement;
        var host = container.GetProperty("HostConfig");
        var config = container.GetProperty("Config");
        var security = host.GetProperty("SecurityOpt").EnumerateArray().Select(option => option.GetString()).ToArray();
        var caps = host.GetProperty("CapDrop").EnumerateArray().Select(cap => cap.GetString()).ToArray();
        var memoryBytes = memoryMb * 1024L * 1024;
        var mounts = host.GetProperty("Mounts");
        var scratch = host.GetProperty("Tmpfs").EnumerateObject().ToArray();
        Need(container.GetProperty("Name").GetString() == "/" + name &&
            container.GetProperty("Image").GetString() == options.PythonImageId &&
            container.GetProperty("AppArmorProfile").GetString() == DockerProfile &&
            config.GetProperty("User").GetString() == User &&
            config.GetProperty("Entrypoint").EnumerateArray().Select(value => value.GetString()).SequenceEqual([Interpreter]) &&
            config.GetProperty("Cmd").EnumerateArray().Select(value => value.GetString()).SequenceEqual(InterpreterArguments) &&
            config.GetProperty("Labels").GetProperty(Label).GetString() == options.InstallationId.ToString("N") &&
            config.GetProperty("OpenStdin").GetBoolean() && config.GetProperty("StdinOnce").GetBoolean() &&
            !config.GetProperty("Tty").GetBoolean() &&
            !host.GetProperty("Privileged").GetBoolean() && host.GetProperty("ReadonlyRootfs").GetBoolean() &&
            host.GetProperty("NetworkMode").GetString() == "none" &&
            host.GetProperty("IpcMode").GetString() == "none" && host.GetProperty("CgroupnsMode").GetString() == "private" &&
            host.GetProperty("NanoCpus").GetInt64() == 1_000_000_000 && host.GetProperty("PidsLimit").GetInt64() == 32 &&
            host.GetProperty("Memory").GetInt64() == memoryBytes && host.GetProperty("MemorySwap").GetInt64() == memoryBytes &&
            security.Contains("no-new-privileges=true") && security.Contains($"apparmor={DockerProfile}") &&
            caps.Length == 1 && caps[0] == "ALL" && host.GetProperty("LogConfig").GetProperty("Type").GetString() == "none" &&
            Empty(host.GetProperty("Binds")) && Empty(host.GetProperty("VolumesFrom")) && Empty(host.GetProperty("Devices")) &&
            mounts.GetArrayLength() == 1 &&
            mounts[0].GetProperty("Type").GetString() == "bind" && mounts[0].GetProperty("Source").GetString() == sourceFile &&
            mounts[0].GetProperty("Target").GetString() == Source && mounts[0].GetProperty("ReadOnly").GetBoolean() &&
            scratch.Length == 1 && scratch[0].Name == "/tmp" && scratch[0].Value.GetString() == Scratch,
            "Docker reported a configuration that differs from the restricted execution contract.");
    }

    private static bool Empty(JsonElement array) => array.ValueKind == JsonValueKind.Null || array.GetArrayLength() == 0;

    private static void Need(bool valid, string reason)
    {
        if (!valid)
            throw new JudgeInfrastructureException(reason);
    }
}
