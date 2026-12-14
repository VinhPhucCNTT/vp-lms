import { lazy, Suspense, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type ReactNode } from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router-dom";
import { ChevronLeftIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { ScrollArea } from "@/components/ui/scroll-area";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import type { AssessmentReturn } from "@/features/assessments/assessment-navigation";
import { useAuth } from "@/features/auth/auth-context";
import { isPendingStatus, judgeApi, type StudentCodingProblem, type SubmissionReceipt } from "@/features/courses/api/judge-api";
import { beginSubmission, endSubmission, isSubmitting, readReceipt, receiptScope, rememberReceipt, subscribeToReceipts } from "@/features/courses/api/submission-receipt";
import { SubmissionResults } from "@/features/courses/components/submission-results";
import { useSubmissionResult } from "@/features/courses/components/use-submission-result";
import { ApiError, getStoredUser, getToken } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { MarkdownContent } from "@/shared/components/markdown-content";

const CodingEditor = lazy(() => import("@/features/courses/components/coding-editor"));
const MAX_SOURCE_BYTES = 65_536;

function subscribeToSession(listener: () => void) {
  window.addEventListener("storage", listener);
  return () => window.removeEventListener("storage", listener);
}

export function ProblemSolution() {
  const { courseId, activityId } = useParams<{ courseId: string; activityId: string }>();
  const { state } = useLocation();
  const { user } = useAuth();
  const token = useSyncExternalStore(subscribeToSession, getToken);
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
      {user && courseId && activityId && token && getStoredUser()?.id === user.id ? (
        <ProblemDetail
          key={JSON.stringify([user.id, courseId, activityId])}
          courseId={courseId}
          activityId={activityId}
          token={token}
          scope={receiptScope(user.id, activityId)}
        />
      ) : (
        <EmptyState message="Coding problem content is unavailable." />
      )}
    </div>
  );
}

function ProblemDetail({ courseId, activityId, token, scope }: {
  courseId: string;
  activityId: string;
  token: string;
  scope: string;
}) {
  // The route and account key resets the editor and discards stale detail responses.
  const { data, loading, error, reload } = useApi(async () => {
    try {
      const problem = await judgeApi.getProblem(activityId);
      return problem?.activityId === activityId && problem.courseId === courseId ? problem : null;
    } catch (error) {
      if (error instanceof ApiError && (error.status === 403 || error.status === 404)) return null;
      throw error;
    }
  });

  if (getToken() !== token) return <EmptyState message="Sign in again to access this coding problem." />;
  if (!data) {
    if (loading) return <LoadingState label="Loading coding problem..." />;
    if (error) return <ErrorState message={error} onRetry={reload} />;
    return <EmptyState message="Coding problem content is unavailable." />;
  }

  return (
    <>
      {error && <ErrorState message={error} onRetry={reload} />}
      <CodingWorkspace problem={data} scope={scope} token={token} refreshing={loading} refreshProblem={reload} />
    </>
  );
}

function CodingWorkspace({ problem, scope, token, refreshing, refreshProblem }: {
  problem: StudentCodingProblem;
  scope: string;
  token: string;
  refreshing: boolean;
  refreshProblem: () => void;
}) {
  const location = useLocation();
  const navigate = useNavigate();
  const [draft, setDraft] = useState<string | null>(null);
  const [selectedProfileId, setSelectedProfileId] = useState<string | null>();
  const [restoredLanguage, setRestoredLanguage] = useState<string | null>(null);
  const [rejectedProfileProblem, setRejectedProfileProblem] = useState<StudentCodingProblem | null>(null);
  const [receipt, setReceipt] = useState<SubmissionReceipt | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [uncertain, setUncertain] = useState(false);
  const activeView = useRef<object | null>(null);
  const acceptingReceipt = useRef(false);
  const initializedFromResult = useRef(false);
  const workspaceTouched = useRef(false);

  useLayoutEffect(() => {
    activeView.current = {};
    acceptingReceipt.current = false;
    return () => { activeView.current = null; };
  }, [location.key]);

  const posting = useSyncExternalStore(subscribeToReceipts, () => isSubmitting(scope));
  const storedId = useSyncExternalStore(subscribeToReceipts, () => readReceipt(scope));
  const submissionId = new URLSearchParams(location.search).get("submission") ?? storedId;
  const resultRead = useSubmissionResult(problem.activityId, submissionId, token);
  const shownReceipt = receipt?.submissionId === submissionId ? receipt : null;
  const profiles = problem.compilerProfiles.filter((profile) => profile.language === "Python" ||
    profile.language === "C" || profile.language === "Cpp");
  const selectedProfile = selectedProfileId === undefined ? (profiles.length === 1 ? profiles[0] : undefined)
    : profiles.find((profile) => profile.id === selectedProfileId);
  const profileId = selectedProfile?.id ?? "";
  const language = selectedProfile?.language ?? restoredLanguage;
  const editorLanguage = language === "Python" ? "python" : language === "C" ? "c" :
    language === "Cpp" ? "cpp" : "plaintext";
  const profilesNeedRefresh = rejectedProfileProblem === problem;

  useEffect(() => {
    const restored = resultRead.result;
    if (!restored || initializedFromResult.current) return;
    initializedFromResult.current = true;
    if (workspaceTouched.current) return;
    setDraft(restored.sourceCode);
    setSelectedProfileId(restored.compilerProfile?.id ?? null);
    setRestoredLanguage(restored.compilerProfile?.language ?? null);
  }, [resultRead.result]);

  const knownStatus = resultRead.result?.status ?? shownReceipt?.status;
  const waitingForVerdict = knownStatus === undefined
    ? submissionId !== null && resultRead.phase !== "unavailable"
    : isPendingStatus(knownStatus);
  const submissionBlocked = refreshing || posting || profilesNeedRefresh ||
    waitingForVerdict || resultRead.phase === "unauthorized";

  async function handleSubmit() {
    if (submissionBlocked || acceptingReceipt.current || getToken() !== token) return;
    if (!profileId) {
      setMessage("Select an eligible compiler profile.");
      return;
    }
    const sourceCode = draft ?? "";
    const sourceError = validateSource(sourceCode);
    if (sourceError) {
      setMessage(sourceError);
      return;
    }
    const previousId = readReceipt(scope);
    const originatingView = activeView.current;
    if (!beginSubmission(scope)) return;

    setMessage(null);
    setUncertain(false);
    try {
      const response = await judgeApi.submit(problem.activityId, { profileId, sourceCode });
      if (response.kind === "receipt") {
        rememberReceipt(scope, response.receipt.submissionId, previousId);
      }
      const currentToken = getToken();
      if (!originatingView || activeView.current !== originatingView || (currentToken !== token && currentToken !== null)) return;

      if (response.kind === "receipt") {
        if (currentToken !== token) return;
        setReceipt(response.receipt);
        if (response.dispatchFailed) setMessage("The judge could not dispatch this submission. Its result is available below.");
        const params = new URLSearchParams(location.search);
        params.set("submission", response.receipt.submissionId);
        acceptingReceipt.current = true;
        void navigate({ search: `?${params}`, hash: location.hash }, { replace: true, state: location.state });
      } else if (response.kind === "rejected") {
        setMessage(response.message);
        if (response.refreshProfiles) setRejectedProfileProblem(problem);
      } else {
        setUncertain(true);
      }
    } finally {
      endSubmission(scope);
    }
  }

  return (
    <div className="space-y-3">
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
                  <Select value={profileId} onValueChange={(id) => {
                    workspaceTouched.current = true;
                    setSelectedProfileId(id);
                    setRestoredLanguage(null);
                  }}>
                    <SelectTrigger id="coding-compiler-profile" className="min-w-40">
                      <SelectValue placeholder="Select a compiler profile" />
                    </SelectTrigger>
                    <SelectContent>
                      {profiles.map((profile) => (
                        <SelectItem key={profile.id} value={profile.id}>{profile.name}</SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                  <Button type="button" size="sm" onClick={handleSubmit} disabled={submissionBlocked}>
                    {posting ? "Submitting…" : uncertain ? "Submit again" : "Submit"}
                  </Button>
                  {submissionId && (
                    <a href="#coding-submission-result" className="text-sm text-muted-foreground underline">View result</a>
                  )}
                </>
              ) : (
                <p className="text-sm text-muted-foreground">This problem has no eligible compiler profile.</p>
              )}
            </div>
            {((problem.executionEnabled === false) ||
              (selectedProfile && selectedProfile.language !== "Python" && problem.nativeExecutionEnabled === false)) &&
              <p className="px-4 text-sm text-muted-foreground">Judging is temporarily unavailable for this selection.</p>}
            {uncertain && (
              <p className="px-4 py-2 text-sm text-destructive" role="alert">
                Submission could not be confirmed. It may already have been recorded. Submitting again may create another submission.
              </p>
            )}
            {message && <p className="px-4 py-2 text-sm text-destructive" role="alert">{message}</p>}
            {profilesNeedRefresh && (
              <div className="px-4 pb-2">
                <Button type="button" size="sm" variant="outline" disabled={refreshing} onClick={refreshProblem}>
                  {refreshing ? "Refreshing…" : "Refresh compiler profiles"}
                </Button>
              </div>
            )}
            <div className="min-h-0 flex-1">
              <Suspense fallback={<LoadingState label="Loading code editor..." />}>
                <CodingEditor language={editorLanguage} value={draft ?? ""} onChange={(source) => {
                  workspaceTouched.current = true;
                  if (selectedProfileId === undefined) setSelectedProfileId(selectedProfile?.id ?? null);
                  setDraft(source);
                }} />
              </Suspense>
            </div>
          </div>
        </div>
      </section>
      <SubmissionResults read={resultRead} receipt={shownReceipt} examples={problem.examples} />
    </div>
  );
}

function validateSource(sourceCode: string) {
  if (!/[^\p{White_Space}]/u.test(sourceCode)) return "Enter a complete source program.";
  if (/[\0\uD800-\uDFFF]/u.test(sourceCode)) return "Source must be valid UTF-8 text without null characters.";
  if (new TextEncoder().encode(sourceCode).length > MAX_SOURCE_BYTES) {
    return "Source code must be at most 65,536 UTF-8 bytes.";
  }
  return null;
}

function ExampleValue({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="space-y-1">
      <p className="text-xs font-medium text-muted-foreground">{label}</p>
      <pre className="min-h-5 overflow-x-auto text-sm">{children}</pre>
    </div>
  );
}
