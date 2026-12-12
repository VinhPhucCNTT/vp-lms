using Backend.Api.Services.Assessments;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Backend.Api.Tests.Core;

public class ApiStartupTests
{
    [Fact]
    public async Task ValidatesServiceRegistrationsAndResolvesQuestionSelection()
    {
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            // Skip development data seeding while exercising development-style DI validation.
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Jwt:Key"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) }));
            builder.UseDefaultServiceProvider(options =>
            {
                options.ValidateOnBuild = true;
                options.ValidateScopes = true;
            });
        });

        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        Assert.IsType<QuestionSelectionService>(services.GetRequiredService<IQuestionSelectionService>());
        Assert.Null(services.GetService<IEquatable<QuestionPool>>());
        Assert.Null(services.GetService<IEquatable<QuestionSelectionPlan>>());
    }
}
