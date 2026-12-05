using Backend.JudgeWorker.Configuration;
using Backend.Judge.Contracts;
using Npgsql;
using Backend.JudgeWorker.Services;
using Backend.Persistence.Data;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;

namespace Backend.JudgeWorker;

internal static class Program
{
    private static async Task Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.Configure<JudgeOptions>(builder.Configuration.GetSection("JudgeOptions"));
        builder.Services.Configure<JudgeLifecycleLimits>(builder.Configuration.GetSection("JudgeLifecycle"));
        builder.Services.AddDbContextFactory<AppDbContext>(options => options
            .UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddScoped<ISubmissionProcessor, SubmissionProcessor>();
        builder.Services.AddScoped<IJudgeService, JudgeService>();
        builder.Services.AddSingleton<DockerRunner>();
        builder.Services.AddSingleton<IDockerRunner>(services => services.GetRequiredService<DockerRunner>());

        if (builder.Configuration.GetValue<bool>("JudgeIntegration:Enabled"))
        {
            var database = new NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("DefaultConnection"));
            var target = JudgeBrokerTarget.Validate(builder.Configuration["RabbitMq:BrokerUri"],
                builder.Configuration["RabbitMq:QueueName"], database.Database, database.Username, worker: true);
            if (!OperatingSystem.IsLinux() || builder.Configuration.GetSection("JudgeOptions").Get<JudgeOptions>()?.ValidHostConfiguration != true ||
                builder.Configuration.GetValue<int>("RabbitMq:PrefetchCount") != 1)
                throw new InvalidOperationException("Invalid restricted worker configuration.");
            builder.Services.AddSingleton(target);
            builder.Services.AddHostedService<RabbitMqConsumer>();
        }
        var host = builder.Build();
        await host.RunAsync();
    }
}
