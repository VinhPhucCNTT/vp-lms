using System.Text.Json;
using Backend.JudgeWorker.Configuration;
using Backend.JudgeWorker.Types;
using Backend.Persistence.Judge;

namespace Backend.JudgeWorker.Services;

internal sealed record CompiledContainer(JudgeExecutionKind Kind, bool Compile)
{
    internal const string RecipeLabel = "org.vp-lms.native-judge.recipe";
    internal static string SourceName(JudgeExecutionKind kind) => kind switch
    {
        JudgeExecutionKind.C17 => TrustedCompilerProfiles.CSourceFile,
        JudgeExecutionKind.Cpp17 => TrustedCompilerProfiles.CppSourceFile,
        _ => throw new JudgeInfrastructureException("Unsupported compiled execution kind.")
    };
    internal string Mount => Compile ? $"/submission/{SourceName(Kind)}" : TrustedCompilerProfiles.CompiledRunCommand;
    internal string Recipe => Compile ? "restricted-gcc-v3" : "restricted-native-v3";
    internal string Image(JudgeOptions options) => Compile ? options.CompileImageId : options.NativeRuntimeImageId;
    internal string[] Arguments(string memoryBytes) =>
        ["-I", "-B", "-u", "/usr/local/libexec/vp-lms-native.py", memoryBytes, Compile ? SourceName(Kind) : "run"];
}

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
    private static string[] InterpreterArguments(int memoryMb, CompiledContainer? compiled)
    {
        var bytes = (memoryMb * 1024L * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return compiled?.Arguments(bytes) ?? ["-I", "-B", "-u", "/usr/local/libexec/vp-lms-judge.py", bytes];
    }

    internal static string[] CreateArguments(JudgeOptions options, string name, string sourceFile, int memoryMb,
        CompiledContainer? compiled = null) =>
    [
        "create", "--pull=never", "--interactive", "--name", name, "--label", $"{Label}={options.InstallationId:N}",
        compiled is null ? "--platform=linux" : "--platform=linux/amd64",
        "--user", User, "--network=none", "--read-only", "--cap-drop=ALL",
        "--security-opt", "no-new-privileges=true", "--security-opt", $"apparmor={DockerProfile}",
        "--cpus=1", "--pids-limit=32", "--memory", $"{memoryMb}m", "--memory-swap", $"{memoryMb}m",
        "--ipc=none", "--cgroupns=private", "--log-driver=none", "--no-healthcheck",
        "--tmpfs", $"/tmp:{Scratch}", "--workdir=/tmp",
        ..(compiled is null ? Array.Empty<string>() : ["--restart=no"]),
        "--mount", $"type=bind,source={sourceFile},target={compiled?.Mount ?? Source},readonly",
        "--entrypoint", Interpreter, compiled?.Image(options) ?? options.PythonImageId,
        ..InterpreterArguments(memoryMb, compiled)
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

    internal static void VerifyImage(string json, string expectedId, CompiledContainer? compiled = null)
    {
        using var doc = JsonDocument.Parse(json);
        var image = doc.RootElement;
        var config = Required(image, "Config", JsonValueKind.Object);
        Need(Required(image, "Id", JsonValueKind.String).GetString() == expectedId &&
            Required(image, "Os", JsonValueKind.String).GetString() == "linux" &&
            Required(config, "User", JsonValueKind.String).GetString() == User &&
            (compiled is null || Required(image, "Architecture", JsonValueKind.String).GetString() == "amd64") &&
            Required(Required(config, "Labels", JsonValueKind.Object),
                compiled is null ? RecipeLabel : CompiledContainer.RecipeLabel, JsonValueKind.String).GetString() ==
                (compiled?.Recipe ?? Recipe) &&
            (!config.TryGetProperty("Volumes", out var volumes) || volumes.ValueKind == JsonValueKind.Null ||
                (volumes.ValueKind == JsonValueKind.Object && !volumes.EnumerateObject().Any())),
            "The pinned image does not match the restricted recipe.");
    }

    internal static void VerifyContainer(string json, JudgeOptions options, string name, string sourceFile, int memoryMb,
        CompiledContainer? compiled = null)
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
            container.GetProperty("Image").GetString() == (compiled?.Image(options) ?? options.PythonImageId) &&
            container.GetProperty("AppArmorProfile").GetString() == DockerProfile &&
            config.GetProperty("User").GetString() == User &&
            config.GetProperty("Entrypoint").EnumerateArray().Select(value => value.GetString()).SequenceEqual([Interpreter]) &&
            config.GetProperty("Cmd").EnumerateArray().Select(value => value.GetString())
                .SequenceEqual(InterpreterArguments(memoryMb, compiled)) &&
            config.GetProperty("Labels").GetProperty(Label).GetString() == options.InstallationId.ToString("N") &&
            config.GetProperty("OpenStdin").GetBoolean() && config.GetProperty("StdinOnce").GetBoolean() &&
            !config.GetProperty("Tty").GetBoolean() &&
            !host.GetProperty("Privileged").GetBoolean() && host.GetProperty("ReadonlyRootfs").GetBoolean() &&
            host.GetProperty("NetworkMode").GetString() == "none" &&
            host.GetProperty("IpcMode").GetString() == "none" && host.GetProperty("CgroupnsMode").GetString() == "private" &&
            host.GetProperty("NanoCpus").GetInt64() == 1_000_000_000 && host.GetProperty("PidsLimit").GetInt64() == 32 &&
            host.GetProperty("Memory").GetInt64() == memoryBytes && host.GetProperty("MemorySwap").GetInt64() == memoryBytes &&
            security.Contains("no-new-privileges=true") && security.Contains($"apparmor={DockerProfile}") &&
            (compiled is null || (security.Length == 2 && Empty(host.GetProperty("CapAdd")) &&
                Empty(host.GetProperty("DeviceRequests")) && Empty(host.GetProperty("DeviceCgroupRules")) &&
                host.GetProperty("PidMode").GetString() == "" && host.GetProperty("RestartPolicy").GetProperty("Name").GetString() == "no")) &&
            caps.Length == 1 && caps[0] == "ALL" && host.GetProperty("LogConfig").GetProperty("Type").GetString() == "none" &&
            Empty(host.GetProperty("Binds")) && Empty(host.GetProperty("VolumesFrom")) && Empty(host.GetProperty("Devices")) &&
            mounts.GetArrayLength() == 1 &&
            mounts[0].GetProperty("Type").GetString() == "bind" && mounts[0].GetProperty("Source").GetString() == sourceFile &&
            mounts[0].GetProperty("Target").GetString() == (compiled?.Mount ?? Source) &&
            mounts[0].GetProperty("ReadOnly").GetBoolean() &&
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
