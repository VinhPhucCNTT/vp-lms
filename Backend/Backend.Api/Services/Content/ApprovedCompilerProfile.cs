using Backend.Persistence.Data;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Content;

internal static class ApprovedCompilerProfile
{
    internal static async Task<CompilerProfile?> ProvisionAsync(AppDbContext db, CancellationToken ct,
        ProgrammingLanguage language = ProgrammingLanguage.Python)
    {
        var (compilerName, profileName, sourceFile, executable, version, compile, run) = language switch
        {
            ProgrammingLanguage.Python => (TrustedCompilerProfiles.PythonCompilerName, TrustedCompilerProfiles.PythonProfileName,
                TrustedCompilerProfiles.PythonSourceFile, TrustedCompilerProfiles.PythonExecutable, "3", "", TrustedCompilerProfiles.PythonRunCommand),
            ProgrammingLanguage.C => (TrustedCompilerProfiles.CCompilerName, TrustedCompilerProfiles.CProfileName,
                TrustedCompilerProfiles.CSourceFile, TrustedCompilerProfiles.CExecutable, TrustedCompilerProfiles.ToolchainVersion,
                TrustedCompilerProfiles.CCompileCommand, TrustedCompilerProfiles.CompiledRunCommand),
            ProgrammingLanguage.Cpp => (TrustedCompilerProfiles.CppCompilerName, TrustedCompilerProfiles.CppProfileName,
                TrustedCompilerProfiles.CppSourceFile, TrustedCompilerProfiles.CppExecutable, TrustedCompilerProfiles.ToolchainVersion,
                TrustedCompilerProfiles.CppCompileCommand, TrustedCompilerProfiles.CompiledRunCommand),
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO compilers (name, language, source_file_name, application_name, version, created_at, updated_at)
            VALUES ({compilerName}, {(int)language}, {sourceFile}, {executable}, {version},
                clock_timestamp(), clock_timestamp())
            ON CONFLICT (name) DO NOTHING
            """, ct);

        var compiler = await db.Compilers.AsNoTracking()
            .SingleAsync(row => row.Name == compilerName, ct);
        if (compiler.Language != language || compiler.Version != version ||
            compiler.SourceFileName != sourceFile || compiler.ApplicationName != executable)
            return null;

        return new CompilerProfile
        {
            CompilerId = compiler.Id,
            Name = profileName,
            CompileCmd = compile,
            RunCmd = run,
            IsTrusted = true
        };
    }
}
