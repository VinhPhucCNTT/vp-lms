using Backend.Api.Core.Types;
using Backend.Persistence.Entities.Judge;
using Backend.Persistence.Judge;
using System.Text.Json;
using Backend.Persistence.Data;
using Backend.Persistence.Entities.Assessments;
using Backend.Api.Services.Assessments;
using Backend.Persistence.Entities.Content;
using Backend.Persistence.Entities.Courses;
using Backend.Persistence.Entities.Users;
using Isopoh.Cryptography.Argon2;
using Microsoft.EntityFrameworkCore;

namespace Backend.Api.Services.Development;

public static class DevelopmentDataSeeder
{
    public const string OtherInstructorEmail = "dev.instructor2@vp-lms.local";
    public const string OtherInstructorPassword = "Instructor123!";

    public const string InstructorEmail = "dev.instructor@vp-lms.local";
    public const string InstructorPassword = "Instructor123!";

    public const string OtherStudentEmail = "dev.student2@vp-lms.local";
    public const string OtherStudentPassword = "Student123!";

    public const string StudentEmail = "dev.student@vp-lms.local";
    public const string StudentPassword = "Student123!";

    internal static bool IsFixtureEmail(string email) =>
        email.Equals(InstructorEmail, StringComparison.OrdinalIgnoreCase) ||
        email.Equals(OtherInstructorEmail, StringComparison.OrdinalIgnoreCase) ||
        email.Equals(StudentEmail, StringComparison.OrdinalIgnoreCase) ||
        email.Equals(OtherStudentEmail, StringComparison.OrdinalIgnoreCase);

    private const string ProgrammingCourseTitle = "Introduction to Programming";
    private const string ProtectedAssessmentTitle = "Password-Protected Programming Check";
    private const string GroupedAssessmentTitle = "Grouped Programming Check";
    private const string TrueFalseAssessmentTitle = "Programming True/False Check";
    private const string DevelopmentAssessmentPassword = "CodeLab-7C1!";
    private const string LegacyWelcomeLesson =
        "# Welcome to VP-LMS\n\nThis is the first lesson in the development course.";
    private const string LegacyWelcomeFileInstructions =
        "# Welcome Assignment\n\nUpload a short text or PDF file describing what you learned in the welcome lesson.";
    private const string LegacyWelcomeBothInstructions =
        "# Welcome Assignment\n\nWrite a short response, upload a text or PDF file, or do both to describe what you learned in the welcome lesson.";

    public static async Task SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider
            .GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await SeedAsync(db, Directory.GetCurrentDirectory());
    }

    internal static async Task SeedAsync(AppDbContext db, string contentRoot)
    {
        // USERS

        var instructor = await EnsureUserAsync(
            db,
            InstructorEmail,
            "John",
            "Doe (Devel)",
            InstructorPassword,
            UserRoles.Instructor);

        await EnsureUserAsync(
            db,
            OtherInstructorEmail,
            "Kane",
            "Smith (Devel)",
            OtherInstructorPassword,
            UserRoles.Instructor);

        var student = await EnsureUserAsync(
            db,
            StudentEmail,
            "Jane",
            "Doe (Devel)",
            StudentPassword,
            UserRoles.Student);

        await EnsureUserAsync(
            db,
            OtherStudentEmail,
            "Jack",
            "King (Devel)",
            OtherStudentPassword,
            UserRoles.Student);

        // COURSES

        var course = await db.Courses
            .IgnoreQueryFilters()
            .Where(x => x.InstructorId == instructor.Id && x.Title == "Introduction to VP-LMS")
            .OrderBy(x => x.IsDeleted).ThenBy(x => x.Id)
            .FirstOrDefaultAsync();

        if (course is null)
        {
            course = new Course
            {
                InstructorId = instructor.Id,
                Title = "Introduction to VP-LMS",
                Description = "Development course for testing the authenticated student flow.",
                IsPublished = true,
                EnrollmentOpen = true
            };

            db.Courses.Add(course);
            await db.SaveChangesAsync();
        }

        // DEPARTMENTS

        List<Department> departments = [
            new Department { Name = "Department A" },
            new Department { Name = "Department B" },
            new Department { Name = "Department C" },
        ];
        List<long> departmentIds = [];

        foreach (var department in departments)
        {
            var existing = await db.Departments.FirstOrDefaultAsync(d => d.Name.Equals(department.Name));
            if (existing is null)
            {
                db.Departments.Add(department);
                await db.SaveChangesAsync();
                departmentIds.Add(department.Id);
            }
            else
            {
                departmentIds.Add(existing.Id);
            }
        }

        // TEST COURSES
        await EnsureTestCoursesAsync(db, instructor.Id, departmentIds);
        await EnsureSampleCoursesAsync(db, instructor.Id, [.. departmentIds.Take(3)]);
        var now = DateTime.UtcNow;
        await EnsureSampleCourseContentAsync(db, instructor.Id, student.Id, now);
        if (course.IsDeleted)
            return;
        await EnsureStudentEnrollmentAsync(db, course.Id, student.Id);

        var module = await db.CourseModules
            .IgnoreQueryFilters()
            .Where(x => x.CourseId == course.Id && x.OrderIndex == 0)
            .OrderBy(x => x.IsDeleted).ThenBy(x => x.Id)
            .FirstOrDefaultAsync();

        if (module?.IsDeleted == true)
        {
            await db.SaveChangesAsync();
            return;
        }

        if (module is null)
        {
            module = new CourseModule
            {
                CourseId = course.Id,
                Title = "Welcome to the Course",
                Description = "A starter module for the development vertical slice.",
                OrderIndex = 0,
                IsPublished = true
            };
            db.CourseModules.Add(module);
            await db.SaveChangesAsync();
        }

        var activity = await FindOrCreateWelcomeActivityAsync(db, module.Id, ActivityType.Lesson, 0, "Welcome Lesson");
        if (activity is { IsDeleted: false, Title: "Welcome Lesson" })
        {
            var lesson = await FindLessonFixtureAsync(db, activity.Id);
            if (lesson is null)
                db.Lessons.Add(new Lesson { ActivityId = activity.Id, ContentMarkdown = File.ReadAllText(Path.Combine(contentRoot, "markdown-sample-data.md")) });
            else if (!lesson.IsDeleted && lesson.ContentMarkdown == LegacyWelcomeLesson)
                lesson.ContentMarkdown = File.ReadAllText(Path.Combine(contentRoot, "markdown-sample-data.md"));
        }

        var assignmentActivity = await FindOrCreateWelcomeActivityAsync(db, module.Id, ActivityType.Assignment, 2, "Welcome Assignment");
        if (assignmentActivity is { Title: "Welcome Assignment" })
        {
            await EnsureAssignmentFixtureAsync(db, assignmentActivity, SubmissionType.Both, 0, 240, now, """
                ## Welcome Assignment

                **Reflect** on your welcome lesson.

                - Name one thing you learned.
                - Explain how you would use `My Courses` to find it again.

                ```text
                My Courses → Welcome to the Course → Welcome Lesson
                ```

                Submit text, an attachment, or both.
                """, LegacyWelcomeFileInstructions, LegacyWelcomeBothInstructions);
        }

        var assessmentActivity = await FindOrCreateWelcomeActivityAsync(db, module.Id, ActivityType.Assessment, 1, "Welcome Quiz");
        if (assessmentActivity is not null)
            await EnsureWelcomeQuizAsync(db, assessmentActivity);

        await EnsureCodingProblemFixtureAsync(db, module.Id);
        await db.SaveChangesAsync();
    }

    private static async Task<CourseActivity?> FindOrCreateWelcomeActivityAsync(AppDbContext db, long moduleId,
        ActivityType type, int order, string title)
    {
        var slot = await db.CourseActivities.IgnoreQueryFilters()
            .Where(a => a.ModuleId == moduleId && a.OrderIndex == order)
            .OrderBy(a => a.IsDeleted).ThenBy(a => a.Id).ToListAsync();
        var fixture = slot.FirstOrDefault(a => a.Type == type);
        if (fixture is not null || slot.Any(a => !a.IsDeleted))
            return fixture;

        fixture = new CourseActivity { ModuleId = moduleId, Type = type, OrderIndex = order, Title = title, IsPublished = true };
        db.CourseActivities.Add(fixture);
        await db.SaveChangesAsync();
        return fixture;
    }

    private static async Task EnsureWelcomeQuizAsync(AppDbContext db, CourseActivity assessmentActivity)
    {
        if (assessmentActivity.IsDeleted || await db.Assessments.IgnoreQueryFilters()
            .AnyAsync(x => x.ActivityId == assessmentActivity.Id))
            return;

        db.Assessments.Add(new Assessment
        {
            ActivityId = assessmentActivity.Id,
            Description = "A short development assessment used to verify the assessment start flow.",
            TimeLimitMinutes = 10,
            MaxAttempts = 1,
            ShowResults = true,
            Questions =
            [
                new AssessmentQuestion
                {
                    QuestionType = QuestionType.TrueFalse,
                    Text = "VP-LMS development assessments are backed by the shared PostgreSQL database.",
                    QuestionData = JsonDocument.Parse("{\"correctAnswer\":true}"),
                    OrderIndex = 0,
                    Points = 1
                }
            ]
        });
    }

    private static async Task EnsureCodingProblemFixtureAsync(AppDbContext db, long moduleId)
    {
        const string title = "Add Two Numbers";
        const int activityOrder = 3;
        var activities = db.CourseActivities.IgnoreQueryFilters().Where(activity => activity.ModuleId == moduleId);
        var activity = await activities.Where(activity => activity.Type == ActivityType.Problem && activity.Title == title)
            .OrderBy(activity => activity.IsDeleted).ThenBy(activity => activity.Id).FirstOrDefaultAsync();
        if (activity?.IsDeleted == true)
            return;

        if (activity is null)
        {
            // A renamed or replaced activity owns its existing slot.
            if (await activities.AnyAsync(activity => activity.OrderIndex == activityOrder))
                return;

            activity = new CourseActivity
            {
                ModuleId = moduleId,
                Type = ActivityType.Problem,
                Title = title,
                OrderIndex = activityOrder,
                IsPublished = true
            };
            db.CourseActivities.Add(activity);
        }

        CodingProblem? problem = activity.Id == 0 ? null : await db.CodingProblems.IgnoreQueryFilters()
            .SingleOrDefaultAsync(problem => problem.ActivityId == activity.Id);
        if (problem?.IsDeleted == true)
            return;

        if (problem is null)
        {
            problem = new CodingProblem
            {
                Activity = activity,
                ProblemStatementMarkdown = "# Add Two Numbers\n\nRead two integers from standard input and print their sum.",
                ConstraintsMarkdown = "- The input contains two integers separated by whitespace.\n- The absolute value of each integer is at most 1,000,000.",
                FunctionSignature = "Read from stdin and write to stdout",
                TimeLimitMs = 1000,
                MemoryLimitMb = 128,
                IsPractice = true,
                Difficulty = ProblemDifficulty.Easy
            };
            db.CodingProblems.Add(problem);
        }

        var provisioned = await EnsurePythonProfileAsync(db, problem);
        List<ProblemTestCase> cases = problem.Id == 0 ? [] : await db.ProblemTestCases.IgnoreQueryFilters()
            .Where(test => test.ProblemId == problem.Id).ToListAsync();
        EnsureCase(0, "2 3", "5", visible: true);
        EnsureCase(1, "-10 7", "-3", visible: false);

        void EnsureCase(int order, string input, string expectedOutput, bool visible)
        {
            // Compare the original fixture data as well as the slot before exposing a legacy case.
            var exact = cases.FirstOrDefault(test => test.OrderIndex == order && test.Input == input &&
                test.ExpectedOutput == expectedOutput && !test.IsDeleted);
            if (exact is not null)
            {
                if (visible && provisioned)
                    exact.IsVisible = true;
                return;
            }

            if (cases.Any(test => test.OrderIndex == order || (test.Input == input && test.ExpectedOutput == expectedOutput)))
                return;

            db.ProblemTestCases.Add(new ProblemTestCase
            {
                Problem = problem,
                OrderIndex = order,
                Input = input,
                ExpectedOutput = expectedOutput,
                IsVisible = visible
            });
        }
    }

    private static async Task<bool> EnsurePythonProfileAsync(AppDbContext db, CodingProblem problem)
    {
        var compiler = await db.Compilers.SingleOrDefaultAsync(compiler => compiler.Name == TrustedCompilerProfiles.PythonCompilerName);
        if (compiler is null)
        {
            compiler = new Compiler
            {
                Name = TrustedCompilerProfiles.PythonCompilerName,
                Language = ProgrammingLanguage.Python,
                SourceFileName = TrustedCompilerProfiles.PythonSourceFile,
                ApplicationName = TrustedCompilerProfiles.PythonExecutable,
                Version = "3"
            };
        }
        else if (compiler.Language != ProgrammingLanguage.Python ||
            compiler.SourceFileName != TrustedCompilerProfiles.PythonSourceFile ||
            compiler.ApplicationName != TrustedCompilerProfiles.PythonExecutable)
        {
            return false;
        }

        if (problem.Id != 0 && compiler.Id != 0 && await db.CompilerProfiles.IgnoreQueryFilters()
            .AnyAsync(profile => profile.ProblemId == problem.Id && profile.CompilerId == compiler.Id))
            return false;

        db.CompilerProfiles.Add(new CompilerProfile
        {
            Problem = problem,
            Compiler = compiler,
            Name = TrustedCompilerProfiles.PythonProfileName,
            CompileCmd = "",
            RunCmd = TrustedCompilerProfiles.PythonRunCommand,
            IsTrusted = true
        });
        return true;
    }

    private static async Task<User> EnsureUserAsync(
        AppDbContext db,
        string email,
        string firstname,
        string lastname,
        string password,
        UserRoles role)
    {
        var user = await db.Users
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(x => x.Email == email);

        if (user is not null)
        {
            if (user.Role == UserRoles.Admin)
                throw new InvalidOperationException("A reserved development fixture identity belongs to an administrator.");

            user.Role = role;
            user.FirstName = firstname;
            user.LastName = lastname;
            user.IsActive = true;
            user.IsDeleted = false;
            user.DeletedAt = null;
            return user;
        }

        user = new User
        {
            Email = email,
            PasswordHash = Argon2.Hash(password),
            FirstName = firstname,
            LastName = lastname,
            Role = role,
            IsActive = true
        };

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task EnsureTestCoursesAsync(AppDbContext db, long instructorId, List<long> departmentIds)
    {
        List<Course> courses =
        [
            new Course {
                InstructorId = instructorId,
                Title = "Test course 1",
                Description = "Test empty course for development purposes, this one is published and open",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new Course {
                InstructorId = instructorId,
                Title = "Test course 2",
                Description = "Test empty course for development purposes, this one is published and closed",
                IsPublished = true,
                EnrollmentOpen = false
            },
            new Course{
                InstructorId = instructorId,
                Title = "Test course 3",
                Description = "Test empty course for development purposes, this one is unpublished and open",
                IsPublished = false,
                EnrollmentOpen = true
            }
        ];

        foreach (var course in courses.Select((x, i) => new { Value = x, Index = i }))
        {
            var departmentId = departmentIds.Skip(course.Index).FirstOrDefault();

            var existingCourse = await db.Courses.FirstOrDefaultAsync(c => c.Title == course.Value.Title);
            if (existingCourse is not null)
            {
                existingCourse.DepartmentId = departmentId;
                existingCourse.Description = course.Value.Description;
                existingCourse.IsPublished = course.Value.IsPublished;
                existingCourse.EnrollmentOpen = course.Value.EnrollmentOpen;

                db.Courses.Update(existingCourse);
            }
            else
            {
                course.Value.DepartmentId = departmentId;

                db.Courses.Add(course.Value);
            }
        }

        await db.SaveChangesAsync();
    }

    // NOTE: Should be ran after ensuring departments
    private static async Task EnsureSampleCoursesAsync(AppDbContext db, long instructorId, long[] departmentIds)
    {
        System.Diagnostics.Debug.Assert(departmentIds.Length == 3);

        var courses = new List<Course>
        {
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = ProgrammingCourseTitle,
                Description = "Learn programming fundamentals, including variables, loops, conditionals, and functions.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Data Structures and Algorithms",
                Description = "Explore arrays, linked lists, stacks, queues, trees, graphs, and common algorithms.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Object-Oriented Programming",
                Description = "Understand classes, objects, inheritance, polymorphism, abstraction, and encapsulation.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Database Management Systems",
                Description = "Learn relational databases, SQL queries, normalization, indexing, and transactions.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Web Development Fundamentals",
                Description = "Build responsive websites using HTML, CSS, JavaScript, and modern web technologies.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Backend Development with ASP.NET Core",
                Description = "Develop RESTful APIs using C#, ASP.NET Core, Entity Framework Core, and PostgreSQL.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Introduction to Computer Networks",
                Description = "Study network protocols, TCP/IP, routing, switching, and network security fundamentals.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Operating Systems",
                Description = "Explore processes, threads, memory management, file systems, and concurrency.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Software Engineering Principles",
                Description = "Learn software design, requirements analysis, testing, version control, and Agile practices.",
                IsPublished = true,
                EnrollmentOpen = false
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Introduction to Artificial Intelligence",
                Description = "Discover AI concepts, search algorithms, knowledge representation, and intelligent agents.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Cloud Computing Fundamentals",
                Description = "Understand cloud architecture, virtualization, containers, deployment, and cloud services.",
                IsPublished = false,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Cybersecurity Essentials",
                Description = "Learn security principles, cryptography, authentication, common vulnerabilities, and defenses.",
                IsPublished = false,
                EnrollmentOpen = false
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Advanced C# Programming",
                Description = "Explore generics, delegates, LINQ, asynchronous programming, and advanced C# features.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Frontend Development with React",
                Description = "Build interactive web applications using React, TypeScript, hooks, and component-based architecture.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "RESTful API Design",
                Description = "Learn API architecture, HTTP methods, authentication, validation, and REST best practices.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Algorithm Design and Analysis",
                Description = "Study algorithm complexity, divide-and-conquer, greedy algorithms, and dynamic programming.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Linux System Administration",
                Description = "Learn Linux commands, shell scripting, process management, permissions, and server administration.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Introduction to DevOps",
                Description = "Explore CI/CD pipelines, Docker, infrastructure automation, and deployment workflows.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Machine Learning Fundamentals",
                Description = "Understand supervised learning, regression, classification, model evaluation, and feature engineering.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[2],
                Title = "Distributed Systems",
                Description = "Study distributed architectures, consistency, replication, fault tolerance, and messaging systems.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[1],
                Title = "Software Testing and Quality Assurance",
                Description = "Learn unit testing, integration testing, test automation, mocking, and software quality practices.",
                IsPublished = true,
                EnrollmentOpen = true
            },
            new()
            {
                InstructorId = instructorId,
                DepartmentId = departmentIds[0],
                Title = "Introduction to Data Science",
                Description = "Explore data cleaning, exploratory analysis, visualization, statistics, and data-driven decision making.",
                IsPublished = true,
                EnrollmentOpen = true
            }
        };

        foreach (var course in courses)
        {
            var existing = await db.Courses.IgnoreQueryFilters()
                .Where(c => c.InstructorId == instructorId && c.Title == course.Title)
                .OrderBy(c => c.IsDeleted).ThenBy(c => c.Id)
                .FirstOrDefaultAsync();
            if (existing is not null)
            {
                if (existing.IsDeleted)
                    continue;

                existing.DepartmentId = course.DepartmentId;
                existing.Description = course.Description;
                existing.IsPublished = course.IsPublished;
                existing.EnrollmentOpen = course.EnrollmentOpen;

                db.Courses.Update(existing);
            }
            else
            {
                db.Courses.Add(course);
            }
        }
        await db.SaveChangesAsync();
    }

    private static async Task EnsureSampleCourseContentAsync(AppDbContext db, long instructorId, long studentId, DateTime now)
    {
        var course = await db.Courses.SingleOrDefaultAsync(
            c => c.InstructorId == instructorId && c.Title == ProgrammingCourseTitle);
        if (course is null)
            return;
        await EnsureStudentEnrollmentAsync(db, course.Id, studentId);

        var moduleData = new (string Title, string Description)[]
        {
        (
            "Getting Started with Programming",
            "Understand what programming is and set up your development environment."
        ),
        (
            "Variables and Data Types",
            "Learn how to declare variables and work with primitive data types."
        ),
        (
            "Operators and Expressions",
            "Explore arithmetic, comparison, logical, and assignment operators."
        ),
        (
            "Input and Output",
            "Learn how to receive user input and display program output."
        ),
        (
            "Conditional Statements",
            "Control program execution using if, else, and switch statements."
        ),
        (
            "Loops and Iteration",
            "Repeat operations using for, while, and do-while loops."
        ),
        (
            "Arrays and Collections",
            "Store and manipulate groups of related values."
        ),
        (
            "Strings and String Manipulation",
            "Work with text, string operations, and formatting."
        ),
        (
            "Functions and Methods",
            "Organize reusable code using functions, parameters, and return values."
        ),
        (
            "Error Handling and Debugging",
            "Identify programming errors and handle exceptions."
        ),
        (
            "Introduction to Recursion",
            "Understand recursive functions, base cases, and recursive problem solving."
        ),
        (
            "Final Programming Project",
            "Apply programming fundamentals to build a complete application."
        )
        };

        var firstModuleActivities = new (string Title, ActivityType Type)[]
        {
        ("What Is Programming?", ActivityType.Lesson),
        ("How Computers Execute Programs", ActivityType.Lesson),
        ("Introduction to Programming Languages", ActivityType.Lesson),
        ("Setting Up Your Development Environment", ActivityType.Lesson),
        ("Writing Your First Program", ActivityType.Lesson),
        ("Understanding Program Structure", ActivityType.Lesson),
        ("Comments and Code Readability", ActivityType.Lesson),
        ("Programming Fundamentals Quiz", ActivityType.Assessment),
        ("Hello World", ActivityType.Problem),
        ("Print Your Name", ActivityType.Problem),
        ("Print Multiple Lines", ActivityType.Problem),
        ("Your First Programming Assignment", ActivityType.Assignment),
        ("Explain a Program", ActivityType.Assignment),
        ("Programming Reflection", ActivityType.Assignment),
        ("Attach a Program Note", ActivityType.Assignment),
        ("Submit Program Output", ActivityType.Assignment),
        ("Combine Code and Notes", ActivityType.Assignment),
        ("Share a Run Log", ActivityType.Assignment),
        ("Quick Programming Check", ActivityType.Assessment),
        ("Programming Check with Hidden Results", ActivityType.Assessment),
        ("Programming Mixed Questions", ActivityType.Assessment),
        ("Timed Mixed Questions with Hidden Results", ActivityType.Assessment),
        (ProtectedAssessmentTitle, ActivityType.Assessment),
        (GroupedAssessmentTitle, ActivityType.Assessment),
        (TrueFalseAssessmentTitle, ActivityType.Assessment)
        };

        for (int i = 0; i < moduleData.Length; i++)
        {
            var data = moduleData[i];

            var module = await db.CourseModules.IgnoreQueryFilters()
                .Where(m => m.CourseId == course.Id && m.Title == data.Title)
                .OrderBy(m => m.IsDeleted).ThenBy(m => m.Id)
                .FirstOrDefaultAsync();

            if (module?.IsDeleted == true)
                continue;

            // Assessment fixture titles can be edited. Provision their activities and subtypes with
            // the new module in one transaction, and leave existing modules' assessment sets alone.
            var provisionAssessments = i == 0 && module is null;
            await using var assessmentProvisioning = provisionAssessments && db.Database.CurrentTransaction is null
                ? await db.Database.BeginTransactionAsync()
                : null;
            if (module is null)
            {
                var activeModules = db.CourseModules.Where(m => m.CourseId == course.Id);
                var order = await activeModules.AnyAsync(m => m.OrderIndex == i)
                    ? (await activeModules.MaxAsync(m => m.OrderIndex)) + 1
                    : i;
                module = new CourseModule
                {
                    CourseId = course.Id,
                    Title = data.Title,
                    Description = data.Description,
                    OrderIndex = order,
                    IsPublished = true
                };

                db.CourseModules.Add(module);
                await db.SaveChangesAsync();
            }

            var activities = i == 0
                ? firstModuleActivities
                : new (string Title, ActivityType Type)[]
                {
                ($"Introduction to {data.Title}", ActivityType.Lesson),
                ($"{data.Title} Practice", ActivityType.Problem)
                };

            var existingActivities = await db.CourseActivities.IgnoreQueryFilters()
                .Where(a => a.ModuleId == module.Id)
                .OrderBy(a => a.IsDeleted).ThenBy(a => a.Id)
                .ToListAsync();
            var usedOrders = existingActivities.Select(a => a.OrderIndex).ToHashSet();
            for (int j = 0; j < activities.Length; j++)
            {
                var activityData = activities[j];

                if (activityData.Type == ActivityType.Assessment && !provisionAssessments)
                    continue;
                if (existingActivities.Any(a => a.Title == activityData.Title))
                    continue;

                var order = usedOrders.Contains(j) ? usedOrders.Max() + 1 : j;
                var activity = new CourseActivity
                {
                    ModuleId = module.Id,
                    Title = activityData.Title,
                    Type = activityData.Type,
                    OrderIndex = order,
                    IsPublished = true
                };
                db.CourseActivities.Add(activity);
                existingActivities.Add(activity);
                usedOrders.Add(order);
            }

            await db.SaveChangesAsync();
            if (i == 0)
                await EnsureProgrammingFixturesAsync(db, existingActivities, now);
            if (provisionAssessments)
            {
                await EnsureAssessmentFixturesAsync(db, existingActivities, now);
                await db.SaveChangesAsync();
                if (assessmentProvisioning is not null)
                    await assessmentProvisioning.CommitAsync();
            }
        }
        await db.SaveChangesAsync();
    }

    private static async Task EnsureAssessmentFixturesAsync(AppDbContext db, List<CourseActivity> activities, DateTime now)
    {
        var greeting = Choice("What does Console.WriteLine(\"Hello\") display?", 2, "Hello", "WriteLine", "Nothing");
        var addition = Choice("What is the value of 2 + 3?", 3, "5", "23", "6");
        var loop = Choice("What does a loop let a program do?", 5, "Repeat instructions", "Rename a file", "Open a new window");
        (string Title, string Description, int Minutes, bool ShowResults, AssessmentQuestion[] Questions)[] fixtures =
        [
            ("Programming Fundamentals Quiz", "A timed check on output, expressions, and loops.", 10, true, [greeting, addition, loop]),
            ("Quick Programming Check", "A one-minute assessment for checking deadline behavior.", 1, true,
                [Choice("Which value represents true in C#?", 2, "true", "\"true\"", "false")]),
            ("Programming Check with Hidden Results", "Submit to see completion status. Scores are hidden.", 10, false,
                [Choice("Which operation adds two numbers in C#?", 3, "+", "-", "*")]),
            ("Programming Mixed Questions", "Practice choices, short responses, and question flags.", 10, true,
            [
                Choice("What does Console.WriteLine(\"Hi\") display?", 1, "Hi", "WriteLine", "Nothing"),
                MultiSelect("Select both loop keywords in C#.", 2, ("for", true), ("if", false), ("while", true)),
                ShortText("Enter the C# keyword for returning a value. Case matters.", 3, true, "return"),
                ShortText("Name the process of translating source code into executable instructions.", 4, false,
                    "compilation", "compiling")
            ]),
            ("Timed Mixed Questions with Hidden Results", "A one-minute assessment with hidden results.", 1, false,
            [
                MultiSelect("Select both Boolean literals in C#.", 2, ("true", true), ("false", true), ("yes", false)),
                ShortText("Name the C# type used to store true or false.", 3, false, "bool", "boolean")
            ]),
            (ProtectedAssessmentTitle, "A timed mixed assessment with two attempts.", 3, true,
            [
                Choice("Which symbol ends a C# statement?", 2, ";", ":", ","),
                MultiSelect("Select both C# loop keywords.", 3, ("while", true), ("else", false), ("for", true)),
                ShortText("Name the C# keyword that exits a loop immediately.", 5, true, "break")
            ]),
            (TrueFalseAssessmentTitle, "A short true/false programming check.", 3, true,
            [
                new AssessmentQuestion
                {
                    Text = "In C#, the Boolean type can store any integer.",
                    QuestionType = QuestionType.TrueFalse,
                    Points = 1,
                    QuestionData = JsonDocument.Parse("""{"correctAnswer":false}""")
                }
            ]),
            (GroupedAssessmentTitle, "Four questions drawn from two programming pools.", 10, true,
            [
                Choice("What is 2 + 3?", 1, "5", "6", "23"),
                ShortText("Name the C# Boolean type.", 1, false, "bool"),
                Choice("Which symbol ends a C# statement?", 1, ";", ":", ","),
                ShortText("Name the C# integer keyword.", 1, true, "int"),
                MultiSelect("Select both C# loop keywords.", 1, ("for", true), ("if", false), ("while", true)),
                ShortText("Name the C# keyword that exits a loop immediately.", 1, true, "break"),
                Choice("What is 3 * 4?", 1, "12", "7", "34"),
                MultiSelect("Select both C# Boolean literals.", 1, ("true", true), ("yes", false), ("false", true))
            ])
        ];

        foreach (var fixture in fixtures)
        {
            var activity = activities.FirstOrDefault(a => !a.IsDeleted && a.Type == ActivityType.Assessment && a.Title == fixture.Title);
            if (activity is null || await db.Assessments.IgnoreQueryFilters().AnyAsync(a => a.ActivityId == activity.Id))
                continue;

            var protectedFixture = fixture.Title == ProtectedAssessmentTitle;
            var groupedFixture = fixture.Title == GroupedAssessmentTitle;
            var assessment = new Assessment
            {
                ActivityId = activity.Id,
                Description = fixture.Description,
                TimeLimitMinutes = fixture.Minutes,
                MaxAttempts = protectedFixture || groupedFixture ? 2 : 1,
                AccessPasswordHash = protectedFixture ? AssessmentPassword.Hash(DevelopmentAssessmentPassword) : null,
                AvailableFrom = now.AddDays(-1),
                AvailableUntil = now.AddMonths(6),
                ShowResults = fixture.ShowResults
            };
            for (var i = 0; i < fixture.Questions.Length; i++)
            {
                fixture.Questions[i].OrderIndex = i;
                assessment.Questions.Add(fixture.Questions[i]);
            }
            if (groupedFixture)
            {
                for (var index = 0; index < 2; index++)
                {
                    assessment.QuestionGroups.Add(new AssessmentQuestionGroup
                    {
                        OrderIndex = index,
                        DrawCount = 2,
                        PointsPerQuestion = index + 2,
                        Questions = fixture.Questions.Skip(index * 4).Take(4).ToList()
                    });
                }
            }
            db.Assessments.Add(assessment);
        }
    }

    private static AssessmentQuestion Choice(string prompt, decimal points, params string[] choices) => new()
    {
        QuestionType = QuestionType.MultipleChoice,
        Text = prompt,
        Points = points,
        QuestionData = JsonSerializer.SerializeToDocument(new
        {
            options = choices.Select((text, i) => new { id = $"option-{i + 1}", text, isCorrect = i == 0 })
        })
    };

    private static AssessmentQuestion MultiSelect(string prompt, decimal points,
        params (string Text, bool IsCorrect)[] choices) => new()
    {
        QuestionType = QuestionType.MultipleSelect,
        Text = prompt,
        Points = points,
        QuestionData = JsonSerializer.SerializeToDocument(new
        {
            options = choices.Select((option, i) => new { id = $"option-{i + 1}", text = option.Text, isCorrect = option.IsCorrect })
        })
    };

    private static AssessmentQuestion ShortText(string prompt, decimal points, bool isCaseSensitive,
        params string[] acceptedAnswers) => new()
    {
        QuestionType = QuestionType.ShortAnswer,
        Text = prompt,
        Points = points,
        QuestionData = JsonSerializer.SerializeToDocument(new { acceptedAnswers, isCaseSensitive })
    };

    private static async Task EnsureStudentEnrollmentAsync(AppDbContext db, long courseId, long studentId)
    {
        var enrollment = await db.Enrollments.IgnoreQueryFilters()
            .Where(e => e.CourseId == courseId && e.UserId == studentId)
            .OrderBy(e => e.IsDeleted).ThenByDescending(e => e.Id)
            .FirstOrDefaultAsync();
        if (enrollment is null)
            db.Enrollments.Add(new Enrollment { CourseId = courseId, UserId = studentId, Role = EnrollmentRole.Student });
        else if (enrollment.IsDeleted)
        {
            enrollment.IsDeleted = false;
            enrollment.DeletedAt = null;
        }
    }

    private static async Task EnsureProgrammingFixturesAsync(AppDbContext db, List<CourseActivity> activities, DateTime now)
    {
        (string Title, string Markdown)[] lessonFixtures =
        [
            ("What Is Programming?", ""),
            ("How Computers Execute Programs", """
                ## From source code to output

                A **runtime** executes instructions. Predict what `Console.WriteLine` will show.

                ```csharp
                Console.WriteLine(2 + 3);
                ```
                """),
            ("Introduction to Programming Languages", """
                ## One idea, two languages

                Both C# and Python can print a message.

                1. Compare `Console.WriteLine` and `print`.
                2. Find the **string literal** in each example.

                ```python
                print("Hello from Python")
                ```
                """),
            ("Setting Up Your Development Environment", ""),
            ("Writing Your First Program", """
                ## Say hello from C#

                Change the **message**, run the program, and compare the output with your prediction.

                ```csharp
                var message = "Hello, programmer!";
                Console.WriteLine(message);
                ```
                """),
            ("Understanding Program Structure", ""),
            ("Comments and Code Readability", "")
        ];

        foreach (var (title, markdown) in lessonFixtures)
        {
            var activity = activities.FirstOrDefault(a => !a.IsDeleted && a.Type == ActivityType.Lesson && a.Title == title);
            if (activity is null)
                continue;

            var lesson = await FindLessonFixtureAsync(db, activity.Id);
            if (lesson is null)
                db.Lessons.Add(new Lesson { ActivityId = activity.Id, ContentMarkdown = markdown });
            else if (!lesson.IsDeleted && lesson.ContentMarkdown.Length == 0)
                lesson.ContentMarkdown = markdown;
        }

        (string Title, SubmissionType Type, int Min, int Max, string Markdown)[] assignmentFixtures =
        [
            ("Your First Programming Assignment", SubmissionType.Text, 12, 160, """
                ## Predict the greeting

                Write a **text response** explaining what this program prints.

                - Identify the value stored in `message`.
                - Describe what changes when you edit the string.

                ```csharp
                var message = "Hello, world!";
                Console.WriteLine(message);
                ```
                """),
            ("Explain a Program", SubmissionType.Text, 20, 180, """
                ## Trace a calculation

                Describe the calculation in **your own words**.

                1. Name the values used to compute `total`.
                2. State the program's output.

                ```csharp
                var total = 2 + 3;
                Console.WriteLine(total);
                ```
                """),
            ("Programming Reflection", SubmissionType.Both, 0, 200, """
                ## Reflect on your first program

                Share one **observation** using text, an attachment, or both.

                - Describe one change you made.
                - Mention how you checked the output of `Console.WriteLine`.

                ```csharp
                Console.WriteLine("My first program");
                ```
                """),
            ("Attach a Program Note", SubmissionType.Both, 0, 160, """
                ## Share a run note

                Make a **short record** of a program run.

                - Include the command you ran, such as `dotnet run`.
                - Record what appeared in the terminal.

                ```text
                dotnet run
                Hello, programmer!
                ```

                Submit your note as text, an attachment, or both.
                """),
            ("Submit Program Output", SubmissionType.File, 0, 0, """
                ## Submit a program output file

                **Save the output** of `dotnet run` in a text file and attach it.

                - Include the greeting printed by your program.
                - Use `run-output.txt` for the filename.

                ```text
                Hello, programmer!
                ```
                """),
            ("Combine Code and Notes", SubmissionType.Both, 0, 200, """
                ## Explain your code and show its output

                For the **combined submission exercise**, attach `output.txt` and write a short explanation.

                - Include the output you observed.
                - Describe which line printed the message.

                ```csharp
                Console.WriteLine("Ready");
                ```
                """),
            ("Share a Run Log", SubmissionType.Both, 0, 160, """
                ## Share your run log

                Record **what happened** when you ran your program.

                - Include the command, such as `dotnet run`.
                - Attach the log, write a summary, or use both.

                ```text
                dotnet run
                Ready
                ```
                """)
        ];

        foreach (var (title, type, min, max, markdown) in assignmentFixtures)
        {
            var activity = activities.FirstOrDefault(a => !a.IsDeleted && a.Type == ActivityType.Assignment && a.Title == title);
            if (activity is not null)
                await EnsureAssignmentFixtureAsync(db, activity, type, min, max, now, markdown);
        }
    }

    private static Task<Lesson?> FindLessonFixtureAsync(AppDbContext db, long activityId) =>
        db.Lessons.IgnoreQueryFilters()
            .Where(l => l.ActivityId == activityId)
            .OrderBy(l => l.IsDeleted).ThenBy(l => l.Id)
            .FirstOrDefaultAsync();

    private static async Task EnsureAssignmentFixtureAsync(AppDbContext db, CourseActivity activity,
        SubmissionType type, int min, int max, DateTime now, string markdown, params string[] legacyInstructions)
    {
        if (activity.IsDeleted)
            return;

        var assignment = await db.Assignments.IgnoreQueryFilters()
            .Where(a => a.ActivityId == activity.Id)
            .OrderBy(a => a.IsDeleted).ThenBy(a => a.Id)
            .FirstOrDefaultAsync();
        if (assignment is null)
        {
            var acceptsFiles = type is SubmissionType.File or SubmissionType.Both;
            db.Assignments.Add(new Assignment
            {
                ActivityId = activity.Id,
                InstructionsMD = markdown,
                SubmissionType = type,
                MinTextLength = min,
                MaxTextLength = max,
                AllowedExtensions = acceptsFiles ? [".txt", ".md", ".pdf"] : null,
                MaxFileSizeKb = acceptsFiles ? 1024 : 0,
                MaxFileCount = acceptsFiles ? 2 : null,
                OpenDate = now.AddDays(-1),
                CloseDate = now.AddMonths(6)
            });
            return;
        }
        if (assignment.IsDeleted)
            return;

        if (legacyInstructions.Contains(assignment.InstructionsMD))
        {
            assignment.InstructionsMD = markdown;
            assignment.SubmissionType = type;
            assignment.MinTextLength = min;
            assignment.MaxTextLength = max;
        }
        if (assignment.InstructionsMD != markdown)
            return;

        // Keep live windows stable. Refresh only missing or expired dates on known fixtures.
        assignment.OpenDate ??= now.AddDays(-1);
        if (assignment.CloseDate is null || assignment.CloseDate <= now)
            assignment.CloseDate = now.AddMonths(6);
    }
}
