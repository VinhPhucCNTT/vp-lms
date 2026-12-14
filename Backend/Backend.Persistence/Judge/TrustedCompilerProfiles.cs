using System.Linq.Expressions;
using Backend.Persistence.Entities.Judge;

namespace Backend.Persistence.Judge;

public enum JudgeExecutionKind { Python, C17, Cpp17 }

public static class TrustedCompilerProfiles
{
    public const string PythonCompilerName = "VP-LMS Judge Python 3";
    public const string PythonProfileName = "Python 3";
    public const string PythonSourceFile = "main.py";
    public const string PythonExecutable = "python3";
    public const string PythonRunCommand = PythonExecutable + " " + PythonSourceFile;
    public const string CCompilerName = "VP-LMS Judge GCC 15";
    public const string CppCompilerName = "VP-LMS Judge G++ 15";
    public const string CProfileName = "C17 (GCC)";
    public const string CppProfileName = "C++17 (G++)";
    public const string CSourceFile = "main.c";
    public const string CppSourceFile = "main.cpp";
    public const string CExecutable = "/usr/bin/gcc";
    public const string CppExecutable = "/usr/bin/g++";
    public const string ToolchainVersion = "15.2.0-r2";
    public const string CStandard = "-std=c17";
    public const string CppStandard = "-std=c++17";
    public const string CompiledFlags = "-O0 -static -no-pie -pipe -pthread -fdiagnostics-color=never" +
        " -fdiagnostics-format=json -fno-diagnostics-json-formatting -pass-exit-codes";
    public const string CompiledRunCommand = "/submission/program";
    public const string CCompileCommand = CExecutable + " " + CStandard + " " + CompiledFlags +
        " /submission/" + CSourceFile + " -lm -o /tmp/program";
    public const string CppCompileCommand = CppExecutable + " " + CppStandard + " " + CompiledFlags +
        " /submission/" + CppSourceFile + " -lm -o /tmp/program";

    public static readonly Expression<Func<CompilerProfile, bool>> Eligible = profile =>
        !profile.IsDeleted && profile.IsTrusted &&
        ((profile.Compiler.Language == ProgrammingLanguage.Python &&
          profile.Compiler.SourceFileName == PythonSourceFile && profile.Compiler.ApplicationName == PythonExecutable &&
          profile.CompileCmd == "" && profile.RunCmd == PythonRunCommand) ||
         (profile.RunCmd == CompiledRunCommand && profile.Compiler.Version == ToolchainVersion &&
          ((profile.Compiler.Language == ProgrammingLanguage.C && profile.Compiler.Name == CCompilerName &&
            profile.Name == CProfileName &&
            profile.Compiler.SourceFileName == CSourceFile && profile.Compiler.ApplicationName == CExecutable &&
            profile.CompileCmd == CCompileCommand) ||
           (profile.Compiler.Language == ProgrammingLanguage.Cpp && profile.Compiler.Name == CppCompilerName &&
            profile.Name == CppProfileName &&
            profile.Compiler.SourceFileName == CppSourceFile && profile.Compiler.ApplicationName == CppExecutable &&
            profile.CompileCmd == CppCompileCommand))));
}
