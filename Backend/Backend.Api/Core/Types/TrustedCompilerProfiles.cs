using System.Linq.Expressions;
using Backend.Persistence.Entities.Judge;

namespace Backend.Api.Core.Types;

internal static class TrustedCompilerProfiles
{
    internal const string PythonCompilerName = "VP-LMS Judge Python 3";
    internal const string PythonProfileName = "Python 3";
    internal const string PythonSourceFile = "main.py";
    internal const string PythonExecutable = "python3";
    internal const string PythonRunCommand = PythonExecutable + " " + PythonSourceFile;

    internal static readonly Expression<Func<CompilerProfile, bool>> Eligible = profile =>
        !profile.IsDeleted && profile.IsTrusted && profile.Compiler.Language == ProgrammingLanguage.Python &&
        profile.Compiler.SourceFileName == PythonSourceFile && profile.Compiler.ApplicationName == PythonExecutable &&
        profile.CompileCmd == "" && profile.RunCmd == PythonRunCommand;
}
