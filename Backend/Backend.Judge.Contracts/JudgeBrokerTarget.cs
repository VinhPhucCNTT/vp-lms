using RabbitMQ.AMQP.Client;

namespace Backend.Judge.Contracts;

// The opt-in pipeline is scoped to the operator's disposable verification deployment.
public sealed class JudgeBrokerTarget
{
    public const string Queue = "judge.submissions";
    public const string Vhost = "vp_lms_8a2";
    public const string Database = "vp_lms_judge_verify";
    private readonly Uri uri;

    private JudgeBrokerTarget(Uri uri) => this.uri = uri;

    public static JudgeBrokerTarget Validate(string? address, string? queue, string? database, string? dbUser, bool worker)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("amqp" or "amqps") || uri.Host.Length == 0 ||
            uri.AbsolutePath != "/" + Vhost || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            queue != Queue || database != Database || dbUser != (worker ? "vp8_worker" : "vp8_owner"))
            throw new InvalidOperationException("Invalid judge verification target.");

        var parts = uri.UserInfo.Split(':', 2);
        if (parts.Length != 2 || parts[0] != (worker ? "vp8_worker" : "vp8_api") || parts[1].Length == 0)
            throw new InvalidOperationException("Invalid judge broker identity.");
        return new JudgeBrokerTarget(uri);
    }

    public ConnectionSettings Settings()
    {
        var parts = uri.UserInfo.Split(':', 2);
        return ConnectionSettingsBuilder.Create()
            .Host(uri.Host).Port(uri.Port > 0 ? uri.Port : uri.Scheme == "amqps" ? 5671 : 5672)
            .Scheme(uri.Scheme).VirtualHost(Vhost).User(parts[0]).Password(Uri.UnescapeDataString(parts[1]))
            .SaslMechanism(SaslMechanism.Plain).Build();
    }
}
