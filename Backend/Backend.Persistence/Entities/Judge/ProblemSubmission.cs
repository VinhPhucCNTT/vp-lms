using Backend.Persistence.Common;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Users;

namespace Backend.Persistence.Entities.Judge;

public class ProblemSubmission : BaseEntity, ISoftDeletable
{
    public long ProblemId { get; set; }
    public long UserId { get; set; }
    public long ProfileId { get; set; }

    public int OrderIndex { get; set; }
    public required string SubmittedCode { get; set; }
    public SubmissionStatus Status { get; set; } = SubmissionStatus.Queued;
    public string? CompileError { get; set; }
    public Guid? DispatchToken { get; set; }
    public DateTime? WorkExpiresAt { get; set; }

    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation properties
    public CodingProblem Problem { get; set; } = default!;
    public User User { get; set; } = default!;
    public CompilerProfile Profile { get; set; } = default!;
    public ICollection<ProblemTestResult> TestResults { get; set; } = [];
}

public enum SubmissionStatus
{
    Queued,
    Running,
    Accepted,

    WrongAnswer,
    CompilationError,
    RuntimeError,
    TimeLimitExceeded,
    SystemError
}

public enum ProgrammingLanguage
{
    C,
    Cpp,
    Python,
    Java,
    TypeScript,
    CSharp
}
