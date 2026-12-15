using Backend.Api.Services.Judge;
using Backend.Judge.Contracts;
using Npgsql;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Backend.Api.Core.Authorization;
using Backend.Api.Core.Automapper;
using Backend.Api.Core.Common;
using Backend.Api.Core.Helpers;
using Backend.Api.Endpoints;
using Backend.Api.Endpoints.Assessment;
using Backend.Api.Endpoints.Assignment;
using Backend.Api.Endpoints.Course;
using Backend.Api.Services.Assessments;
using Backend.Api.Services.Assessments.Graders;
using Backend.Api.Services.Assessments.Validators;
using Backend.Api.Services.Common;
using Backend.Api.Services.Development;
using Backend.Api.Services.Users;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Users;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using Sqids;

var convertAssessmentPasswords = args is ["--convert-assessment-passwords"];
var provisionAdmin = args.Contains("--provision-initial-admin", StringComparer.OrdinalIgnoreCase);
if (provisionAdmin && args.Length != 1)
{
    Console.Error.WriteLine("Use --provision-initial-admin without additional application arguments.");
    Environment.ExitCode = 2;
    return;
}

var maintenance = convertAssessmentPasswords || provisionAdmin;
var builder = WebApplication.CreateBuilder(maintenance ? [] : args);

builder.Logging.ClearProviders();
builder.Services.AddDbContextFactory<AppDbContext>(options =>
{
    options
        .UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
        .UseSnakeCaseNamingConvention();
});

if (maintenance)
{
    await using var maintenanceHost = builder.Build();
    var factory = maintenanceHost.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
    if (provisionAdmin)
        Environment.ExitCode = await InitialAdminCommand.RunAsync(builder.Configuration, factory);
    else
        Console.WriteLine($"Processed {await AssessmentPassword.ConvertLegacyAsync(factory)} legacy assessment password record(s).");
    return;
}

builder.Logging.AddConsole();

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// Automatically register validators
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

builder.Services.AddProblemDetails();

builder.Services.AddCors(options =>
{
    options.AddPolicy(name: "allowFrontend",
        policy =>
        {
            policy.WithOrigins("http://localhost:5173")
                   .AllowAnyHeader()
                   .AllowAnyMethod()
                   .AllowCredentials();
        });
});

builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("judge-submit", context =>
    {
        var student = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
        if (student is null || context.RequestServices.GetService<IJudgePublisher>() is null)
            return RateLimitPartition.GetNoLimiter("");
        return RateLimitPartition.GetFixedWindowLimiter(student, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 6, Window = TimeSpan.FromMinutes(1), QueueLimit = 0
        });
    });
    options.AddPolicy(AssessmentPassword.RateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(JwtRegisteredClaimNames.Sub) ??
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());

// Authorization
builder.Services.AddAuthorization();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("IsAdmin", options => options.RequireAuthenticatedUser().RequireRole(nameof(UserRoles.Admin)))
    .AddPolicy("IsStudent", options =>
    {
        options.RequireAuthenticatedUser();
        options.RequireRole(nameof(UserRoles.Student), nameof(UserRoles.Admin));
    })
    .AddPolicy("IsInstructor", options =>
    {
        options.RequireAuthenticatedUser();
        options.RequireRole(nameof(UserRoles.Instructor), nameof(UserRoles.Admin));
    });

builder.Services.Configure<Backend.Api.Core.Common.FileOptions>(
    builder.Configuration.GetSection("FileStorage"));

var sqidsSettings = builder.Configuration.GetSection("Sqids").Get<Backend.Api.Core.Common.SqidsOptions>();
builder.Services.AddSingleton(_ =>
    new SqidsEncoder<long>(new()
    {
        Alphabet = sqidsSettings?.Alphabet!,
        MinLength = sqidsSettings?.MinLength ?? 0
    })
);

// [[ AUTHENTICATION ]]

builder.Services.AddSingleton(sp => JwtSigningKey.FromConfiguration(sp.GetRequiredService<IConfiguration>()));
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<SymmetricSecurityKey>((options, key) =>
    {
        var jwtSettings = builder.Configuration.GetSection("Jwt");
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,

            ValidIssuer = jwtSettings["Issuer"],
            ValidAudience = jwtSettings["Audience"],
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            IssuerSigningKey = key,

            RoleClaimType = ClaimTypes.Role,
            NameClaimType = JwtRegisteredClaimNames.Sub
        };
    });

builder.Services.AddHttpContextAccessor();
// Automapper
builder.Services.AddTransient<SqidConverter>();
builder.Services.AddAutoMapper(_ => { },
        typeof(CourseProfile),
        typeof(EnrollmentProfile),
        typeof(ModuleProfile),
        typeof(ActivityProfile),
        typeof(UserProfile),
        typeof(AssignmentProfile),
        typeof(FileProfile));

builder.Services.Scan(scan => scan
    .FromAssembliesOf(typeof(Program))
    .AddClasses(classes => classes
        .InNamespaces(
            "Backend.Api.Services.Assessments",
            "Backend.Api.Services.Auth",
            "Backend.Api.Services.Content",
            "Backend.Api.Services.Courses",
            "Backend.Api.Services.Dashboard",
            "Backend.Api.Services.Submissions",
            "Backend.Api.Services.Users"
        )
    )
    // Register API contracts only. Records also implement framework interfaces such as IEquatable<T>.
    .AsImplementedInterfaces(serviceType => serviceType.Assembly == typeof(Program).Assembly)
    .WithScopedLifetime()

    .AddClasses(classes => classes
        .AssignableTo<IQuestionGrader>()
        .InNamespaces("Backend.Api.Services.Assessments.Graders"))
    .As<IQuestionGrader>()
    .WithScopedLifetime()

    .AddClasses(classes => classes
        .AssignableTo<IQuestionTypeValidator>()
        .InNamespaces("Backend.Api.Services.Assessments.Validators"))
    .As<IQuestionTypeValidator>()
    .WithScopedLifetime()
);

// Manual service registrations
builder.Services.AddScoped<CurrentUserService>();
builder.Services.AddScoped<IQuestionContentValidator, QuestionContentValidator>();
builder.Services.AddScoped<QuestionBankService>();
builder.Services.AddScoped<Backend.Api.Services.Content.CodingProblemManagementService>();

builder.Services.AddScoped<ICourseAuthorization, CourseAuthorization>();
// builder.Services.AddScoped<IAssessmentAuthorization, AssessmentAuthorization>();

if (builder.Configuration.GetValue<bool>("JudgeIntegration:Enabled"))
{
    var database = new NpgsqlConnectionStringBuilder(builder.Configuration.GetConnectionString("DefaultConnection"));
    var target = JudgeBrokerTarget.Validate(builder.Configuration["RabbitMq:BrokerUri"],
        builder.Configuration["RabbitMq:QueueName"], database.Database, database.Username, worker: false);
    var urls = builder.Configuration["urls"]?.Split(';');
    if (urls is not { Length: > 0 } || urls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out var endpoint) ||
        !endpoint.IsLoopback) || builder.Configuration.GetSection("Kestrel:Endpoints").GetChildren().Any())
        throw new InvalidOperationException("Judge verification requires explicit loopback-only API URLs.");
    builder.Services.AddSingleton(target);
    builder.Services.AddSingleton<IJudgePublisher, JudgePublisher>();
}

var app = builder.Build();
// Validate the effective configuration before seeding or accepting traffic.
_ = app.Services.GetRequiredService<SymmetricSecurityKey>();

if (!app.Environment.IsDevelopment())
    app.UseHttpsRedirection();

app.UseExceptionHandler();
app.UseCors("allowFrontend");

if (app.Environment.IsDevelopment())
{
    await DevelopmentDataSeeder.SeedAsync(app.Services);

    app.MapOpenApi();
    app.MapScalarApiReference();

    app.AddDevEndpoints();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

// Add endpoints
app.AddAuthEndpoints();
app.AddAntiforgeryEndpoints();
app.AddCourseEndpoints();
app.AddDepartmentEndpoints();
app.AddEnrollmentEndpoints();
app.AddModuleEndpoints();
app.AddLessonEndpoints();
app.AddAssignmentEndpoints();
app.AddAssignmentManagementEndpoints();
app.AddFileEndpoints();
app.AddAssessmentEndpoints();
app.AddAssessmentManagementEndpoints();
app.AddAssessmentQuestionManagementEndpoints();
app.AddQuestionBankEndpoints();
app.AddUserEndpoints();
app.AddCodingProblemEndpoints();
app.AddCodingProblemManagementEndpoints();
app.AddJudgeSubmissionEndpoints();
app.AddDashboardEndpoints();
app.AddSubmissionEndpoints();

app.Run();


// ASP0027
// public partial class Program { }
