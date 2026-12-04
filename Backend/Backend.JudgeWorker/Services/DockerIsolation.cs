using System.Text.Json;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;

namespace Backend.JudgeWorker.Services;

internal static class DockerIsolation
{
    internal const string User = "10001:10001";
    internal const string Label = "org.vp-lms.python-judge.installation";
    internal const string RecipeLabel = "org.vp-lms.python-judge.recipe";
    internal const string Recipe = "restricted-python-v3";
    internal const string Source = "/submission/main.py";
    internal const string Scratch = "rw,noexec,nosuid,nodev,size=16m,mode=1777";
    internal const string DockerProfile = "docker-default";
    internal const string Interpreter = "/usr/local/bin/python3";
    private static string[] InterpreterArguments(int memoryMb) => ["-I", "-B", "-u", "/usr/local/libexec/vp-lms-judge.py",
        (memoryMb * 1024L * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture)];

    internal static string[] CreateArguments(JudgeOptions options, string name, string sourceFile, int memoryMb) =>
    [
        "create", "--pull=never", "--interactive", "--name", name, "--label", $"{Label}={options.InstallationId:N}",
        "--platform=linux", "--user", User, "--network=none", "--read-only", "--cap-drop=ALL",
        "--security-opt", "no-new-privileges=true", "--security-opt", $"apparmor={DockerProfile}",
        "--cpus=1", "--pids-limit=32", "--memory", $"{memoryMb}m", "--memory-swap", $"{memoryMb}m",
        "--ipc=none", "--cgroupns=private", "--log-driver=none", "--no-healthcheck",
        "--tmpfs", $"/tmp:{Scratch}", "--workdir=/tmp",
        "--mount", $"type=bind,source={sourceFile},target={Source},readonly",
        "--entrypoint", Interpreter, options.PythonImageId, ..InterpreterArguments(memoryMb)
    ];

    internal static void VerifyHost(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var host = doc.RootElement;
        Need(Required(host, "OSType", JsonValueKind.String).GetString() == "linux", "Docker OSType must be linux.");
        Need(Required(host, "CgroupVersion", JsonValueKind.String).GetString() == "2", "Docker CgroupVersion must be 2.");
        var security = Required(host, "SecurityOptions", JsonValueKind.Array).EnumerateArray().ToArray();
        Need(security.All(option => option.ValueKind == JsonValueKind.String), "Docker SecurityOptions must contain strings.");
        Need(security.Any(option => option.GetString() is "name=apparmor" or "name=apparmor,profile=default"),
            "Docker SecurityOptions must advertise the default AppArmor profile.");
        Need(security.Any(option => option.GetString() == "name=seccomp,profile=builtin"),
            "Docker SecurityOptions must advertise built-in seccomp.");
        Required(host, "MemoryLimit", JsonValueKind.True);
        Required(host, "SwapLimit", JsonValueKind.True);
        Required(host, "PidsLimit", JsonValueKind.True);
        // Accept either known spelling. If both are present, both must affirm enforcement.
        if (host.TryGetProperty("CPUCfsQuota", out var legacyQuota))
            Need(legacyQuota.ValueKind == JsonValueKind.True, "Docker CPUCfsQuota must be true.");
        if (legacyQuota.ValueKind == JsonValueKind.Undefined || host.TryGetProperty("CpuCfsQuota", out _))
            Required(host, "CpuCfsQuota", JsonValueKind.True);
    }

    private static JsonElement Required(JsonElement parent, string field, JsonValueKind kind)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(field, out var value) || value.ValueKind != kind)
            throw new JudgeInfrastructureException($"Docker metadata requires {field} ({kind}).");
        return value;
    }

    internal static void VerifyImage(string json, string expectedId)
    {
        using var doc = JsonDocument.Parse(json);
        var image = doc.RootElement;
        var config = Required(image, "Config", JsonValueKind.Object);
        Need(Required(image, "Id", JsonValueKind.String).GetString() == expectedId &&
            Required(image, "Os", JsonValueKind.String).GetString() == "linux" &&
            Required(config, "User", JsonValueKind.String).GetString() == User &&
            Required(Required(config, "Labels", JsonValueKind.Object), RecipeLabel, JsonValueKind.String).GetString() == Recipe &&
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
            config.GetProperty("Cmd").EnumerateArray().Select(value => value.GetString()).SequenceEqual(InterpreterArguments(memoryMb)) &&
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
