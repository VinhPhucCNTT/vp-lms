using System.Linq.Expressions;
using Backend.Persistence.Entities.Judge;

namespace Backend.Persistence.Judge;

public static class TrustedCompilerProfiles
{
    public const string PythonCompilerName = "VP-LMS Judge Python 3";
    public const string PythonProfileName = "Python 3";
    public const string PythonSourceFile = "main.py";
    public const string PythonExecutable = "python3";
    public const string PythonRunCommand = PythonExecutable + " " + PythonSourceFile;

    public static readonly Expression<Func<CompilerProfile, bool>> Eligible = profile =>
        !profile.IsDeleted && profile.IsTrusted && profile.Compiler.Language == ProgrammingLanguage.Python &&
        profile.Compiler.SourceFileName == PythonSourceFile && profile.Compiler.ApplicationName == PythonExecutable &&
        profile.CompileCmd == "" && profile.RunCmd == PythonRunCommand;
}
