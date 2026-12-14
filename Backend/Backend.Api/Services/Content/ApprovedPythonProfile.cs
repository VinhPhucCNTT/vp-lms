using Backend.Persistence.Data;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Content;

internal static class ApprovedPythonProfile
{
    internal static async Task<CompilerProfile?> ProvisionAsync(AppDbContext db, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO compilers (name, language, source_file_name, application_name, version, created_at, updated_at)
            VALUES ({TrustedCompilerProfiles.PythonCompilerName}, {(int)ProgrammingLanguage.Python},
                {TrustedCompilerProfiles.PythonSourceFile}, {TrustedCompilerProfiles.PythonExecutable}, {"3"},
                clock_timestamp(), clock_timestamp())
            ON CONFLICT (name) DO NOTHING
            """, ct);

        var compiler = await db.Compilers.AsNoTracking()
            .SingleAsync(row => row.Name == TrustedCompilerProfiles.PythonCompilerName, ct);
        if (compiler.Language != ProgrammingLanguage.Python || compiler.Version != "3" ||
            compiler.SourceFileName != TrustedCompilerProfiles.PythonSourceFile ||
            compiler.ApplicationName != TrustedCompilerProfiles.PythonExecutable)
            return null;

        return new CompilerProfile
        {
            CompilerId = compiler.Id,
            Name = TrustedCompilerProfiles.PythonProfileName,
            CompileCmd = "",
            RunCmd = TrustedCompilerProfiles.PythonRunCommand,
            IsTrusted = true
        };
    }
}
