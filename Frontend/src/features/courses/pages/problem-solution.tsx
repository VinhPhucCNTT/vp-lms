import { lazy, Suspense, useState, type ReactNode } from "react";
import { Link, useLocation, useParams } from "react-router-dom";
import { ChevronLeftIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { AssessmentReturn } from "@/features/assessments/assessment-navigation";
import { useAuth } from "@/features/auth/auth-context";
import { judgeApi, type StudentCodingProblem } from "@/features/courses/api/judge-api";
import { ApiError } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { MarkdownContent } from "@/shared/components/markdown-content";

const CodingEditor = lazy(() => import("@/features/courses/components/coding-editor"));

export function ProblemSolution() {
  const { courseId, activityId } = useParams<{ courseId: string; activityId: string }>();
  const { state } = useLocation();
  const { user } = useAuth();
  const origin = (state as { assessmentReturn?: AssessmentReturn } | null)?.assessmentReturn;
  // CourseWorkspace already reads this history state to restore the activity list.
  const hasOrigin = origin?.courseId === courseId && !!origin?.module?.id &&
    Number.isInteger(origin.modulePage) && origin.modulePage > 0 &&
    Number.isInteger(origin.activityPage) && origin.activityPage > 0;
  const backTo = courseId ? `/student/courses/${encodeURIComponent(courseId)}` : "/student/courses";

  return (
    <div className="flex min-w-0 flex-col gap-3">
      <Link
        to={backTo}
        state={hasOrigin ? { assessmentReturn: origin } : undefined}
        className="inline-flex w-fit items-center gap-1 text-sm text-muted-foreground hover:text-foreground"
      >
        <ChevronLeftIcon className="size-4" />
        {hasOrigin ? "Back to activities" : courseId ? "Back to course" : "Back to My Courses"}
      </Link>
      {user && courseId && activityId ? (
        <ProblemDetail key={JSON.stringify([user.id, courseId, activityId])} courseId={courseId} activityId={activityId} />
      ) : (
        <EmptyState message="Coding problem content is unavailable." />
      )}
    </div>
  );
}

function ProblemDetail({ courseId, activityId }: { courseId: string; activityId: string }) {
  // The route and account key resets the editor and discards stale detail responses.
  const { data, loading, error, reload } = useApi(async () => {
    try {
      const problem = await judgeApi.getProblem(activityId);
      return problem?.activityId === activityId && problem.courseId === courseId ? problem : null;
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  });

  if (loading) return <LoadingState label="Loading coding problem..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="Coding problem content is unavailable." />;

  return <CodingWorkspace problem={data} />;
}

function CodingWorkspace({ problem }: { problem: StudentCodingProblem }) {
  const [code, setCode] = useState("");
  const [selectedProfileId, setSelectedProfileId] = useState("");
  const profiles = problem.compilerProfiles.filter((profile) => profile.language === "Python");
  const profileId = profiles.length === 1 ? profiles[0].id : selectedProfileId;

  return (
    <section className="flex min-w-0 flex-col rounded-lg border lg:h-[calc(100vh-9rem)] lg:min-h-[30rem]">
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2 border-b bg-card px-4 py-3">
        <h1 className="text-lg font-bold">{problem.title}</h1>
        <Badge variant="secondary">{problem.difficulty}</Badge>
        <span className="text-sm text-muted-foreground">Time limit {problem.timeLimitMs} ms</span>
        <span className="text-sm text-muted-foreground">Memory limit {problem.memoryLimitMb} MiB</span>
      </div>

      <div className="grid min-h-0 flex-1 lg:grid-cols-2">
        <ScrollArea className="min-w-0 border-b lg:border-b-0 lg:border-r">
          <div className="space-y-5 p-4">
            <section className="space-y-2">
              <h2 className="font-semibold">Problem statement</h2>
              {problem.problemStatementMarkdown?.trim() ? (
                <MarkdownContent markdown={problem.problemStatementMarkdown} />
              ) : (
                <p className="text-sm text-muted-foreground">No problem statement is available.</p>
              )}
            </section>
            {problem.constraintsMarkdown?.trim() && (
              <section className="space-y-2">
                <h2 className="font-semibold">Constraints</h2>
                <MarkdownContent markdown={problem.constraintsMarkdown} />
              </section>
            )}
            <section className="space-y-2">
              <h2 className="font-semibold">Examples</h2>
              {problem.examples.length === 0 && (
                <p className="text-sm text-muted-foreground">No visible examples are available.</p>
              )}
              {problem.examples.map((example) => (
                <div key={example.id} className="space-y-3 rounded-lg bg-muted p-4">
                  <ExampleValue label="Input">{example.input}</ExampleValue>
                  <ExampleValue label="Expected output">{example.expectedOutput}</ExampleValue>
                </div>
              ))}
            </section>
          </div>
        </ScrollArea>

        <div className="flex h-96 min-w-0 flex-col lg:h-auto lg:min-h-0">
          <div className="flex flex-wrap items-center gap-x-3 gap-y-2 border-b px-4 py-2">
            {profiles.length > 0 ? (
              <>
                <label htmlFor="coding-compiler-profile" className="text-sm font-medium">Compiler profile</label>
                <Select value={profileId} onValueChange={setSelectedProfileId}>
                  <SelectTrigger id="coding-compiler-profile" className="min-w-40">
                    <SelectValue placeholder="Select a Python profile" />
                  </SelectTrigger>
                  <SelectContent>
                    {profiles.map((profile) => (
                      <SelectItem key={profile.id} value={profile.id}>{profile.name}</SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                <p className="text-sm text-muted-foreground">Code submission is unavailable.</p>
              </>
            ) : (
              <p className="text-sm text-muted-foreground">Submission is unavailable because this problem has no eligible Python compiler profile.</p>
            )}
          </div>
          <div className="min-h-0 flex-1">
            <Suspense fallback={<LoadingState label="Loading Python editor..." />}>
              <CodingEditor value={code} onChange={setCode} />
            </Suspense>
          </div>
        </div>
      </div>
    </section>
  );
}

function ExampleValue({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="space-y-1">
      <p className="text-xs font-medium text-muted-foreground">{label}</p>
      <pre className="min-h-5 overflow-x-auto text-sm">{children}</pre>
    </div>
  );
}
