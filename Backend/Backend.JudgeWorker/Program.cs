using Backend.JudgeWorker.Configuration;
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
        builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMq"));
        builder.Services.Configure<JudgeOptions>(builder.Configuration.GetSection("JudgeOptions"));
        builder.Services.Configure<JudgeLifecycleLimits>(builder.Configuration.GetSection("JudgeLifecycle"));
        builder.Services.AddDbContextFactory<AppDbContext>(options => options
            .UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
            .UseSnakeCaseNamingConvention());
        builder.Services.AddScoped<ISubmissionProcessor, SubmissionProcessor>();
        builder.Services.AddScoped<IJudgeService, JudgeService>();
        builder.Services.AddSingleton<IDockerRunner, DockerRunner>();

        // The consumer is disconnected until the Step 3 integration is reviewed.
        var host = builder.Build();
        await host.RunAsync();
    }
}
