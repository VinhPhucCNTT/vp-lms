using Backend.Persistence.Common;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Judge;

namespace Backend.Persistence.Entities.Content;

public class CodingProblem : BaseEntity, ISoftDeletable
{
    public long ActivityId { get; set; }

    public required string ProblemStatementMarkdown { get; set; }
    public string? ConstraintsMarkdown { get; set; }

    public required string FunctionSignature { get; set; }
    public int TimeLimitMs { get; set; } = 1000;
    public int MemoryLimitMb { get; set; } = 256;

    public bool IsPractice { get; set; } = false; // TODO: ???
    public ProblemDifficulty Difficulty { get; set; }
    public DateTime? AvailableFrom { get; set; }
    public DateTime? AvailableUntil { get; set; }

    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }

    // Navigation properties
    public CourseActivity Activity { get; set; } = default!;
    public ICollection<ProblemTestCase> TestCases { get; set; } = [];
    public ICollection<ProblemSubmission> Submissions { get; set; } = [];
    public ICollection<CompilerProfile> Profiles { get; set; } = [];
}

public enum ProblemDifficulty
{
    Unspecified = 0,
    Easy = 1,
    Medium = 2,
    Hard = 3,
};
