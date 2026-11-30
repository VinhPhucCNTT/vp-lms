import * as React from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router-dom";
import { ChevronLeftIcon, ChevronRightIcon, FlagIcon, SendIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api-client";
import { assessmentApi, type AttemptAnswerValue } from "../assessment-api";
import { assessmentBack } from "../assessment-navigation";
import { QuestionAnswerRenderer } from "../components/question-answer-renderer";
import { QuestionNavigator } from "../components/question-navigator";
import { CountdownTimer } from "../components/countdown-timer";
import { attemptErrorCode, useQuestionWrites } from "../use-question-writes";

const textSaveDelay = 450;
const leaveMessage = "There are unconfirmed changes in this attempt. Leave anyway?";

export function AssessmentAttemptWorkspace() {
  const { activityId, attemptId } = useParams<{ activityId: string; attemptId: string }>();
  return <AssessmentAttempt key={`${activityId}:${attemptId}`} activityId={activityId ?? ""} attemptId={attemptId ?? ""} />;
}

function AssessmentAttempt({ activityId, attemptId }: { activityId: string; attemptId: string }) {
  const navigate = useNavigate();
  const location = useLocation();
  const back = assessmentBack(location.state);
  const resultUrl = `/student/assessments/${activityId}/results/${attemptId}`;
  const overview = useApi(() => assessmentApi.getAssessmentDetail(activityId));
  const attemptState = useApi(async () => {
    try {
      const response = await assessmentApi.getAttempt(activityId, attemptId);
      return { ...response, receivedAt: performance.now() };
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  });
  const attempt = attemptState.data;
  const reloadAttempt = attemptState.reload;
  const [questionIndex, setQuestionIndex] = React.useState(0);
  const [reviewing, setReviewing] = React.useState<string | null>(null);
  const [reviewErrors, setReviewErrors] = React.useState<Record<string, string | undefined>>({});
  const [submitting, setSubmitting] = React.useState(false);
  const [submitError, setSubmitError] = React.useState<string | null>(null);
  const [checkingDeadline, setCheckingDeadline] = React.useState(false);
  const deadlineCheck = React.useRef(false);
  const submitInProgress = React.useRef(false);
  const mounted = React.useRef(false);
  const latestAttempt = React.useRef(attempt);
  latestAttempt.current = attempt;

  const checkDeadline = React.useCallback(() => {
    if (deadlineCheck.current) return;
    deadlineCheck.current = true;
    setCheckingDeadline(true);
    reloadAttempt();
  }, [reloadAttempt]);

  function canSend() {
    const current = latestAttempt.current;
    if (!current || current.status !== "InProgress" || deadlineCheck.current) return false;
    if (current.expiresAt && performance.now() - current.receivedAt >=
      Date.parse(current.expiresAt) - Date.parse(current.serverNow)) {
      checkDeadline();
      return false;
    }
    return true;
  }

  const answers = useQuestionWrites({
    send: (id, value: AttemptAnswerValue, saved: ReturnType<typeof assessmentApi.mapAttemptAnswer>) => {
      const question = latestAttempt.current?.questions.find((q) => q.attemptQuestionSqid === id);
      if (!question) return Promise.reject(new Error("This question is unavailable."));
      return assessmentApi.saveAttemptAnswer(activityId, attemptId, question, value, saved.answeredAt);
    },
    valueOf: (saved) => saved.value,
    canSend,
    onClosed: checkDeadline,
  });
  const flags = useQuestionWrites({
    send: async (id, value: boolean) =>
      (await assessmentApi.setAttemptQuestionFlag(activityId, attemptId, id, value)).isFlagged,
    valueOf: (saved) => saved,
    canSend,
    onClosed: checkDeadline,
  });
  const unconfirmedAnswers = Object.values(answers.states).filter((entry) => entry.phase !== "saved").length;
  const unconfirmedFlags = Object.values(flags.states).filter((entry) => entry.phase !== "saved").length;

  React.useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);
  React.useEffect(() => {
    if (!attemptState.loading && !attemptState.error && attempt && attempt.status !== "InProgress") {
      navigate(resultUrl, {
        replace: true,
        state: {
          ...location.state,
          unconfirmedAssessmentAnswers: unconfirmedAnswers > 0,
          unconfirmedAssessmentFlags: unconfirmedFlags > 0,
        },
      });
    }
  }, [attempt, attemptState.loading, attemptState.error, navigate, resultUrl, location.state, unconfirmedAnswers, unconfirmedFlags]);
  React.useEffect(() => {
    if (attempt && !attemptState.loading && !attemptState.error && deadlineCheck.current) {
      deadlineCheck.current = false;
      setCheckingDeadline(false);
      if (attempt.status === "InProgress") {
        void answers.flush();
        void flags.flush();
      }
    }
    // A fresh attempt snapshot can resume writes if the server still reports an active attempt.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [attempt, attemptState.loading, attemptState.error]);

  React.useEffect(() => {
    if ((!unconfirmedAnswers && !unconfirmedFlags) || attempt?.status !== "InProgress") return;
    const warnOnUnload = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      event.returnValue = "";
    };
    const warnOnLink = (event: MouseEvent) => {
      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
      const link = event.target instanceof Element ? event.target.closest("a[href]") : null;
      if (!(link instanceof HTMLAnchorElement) || link.target || link.origin !== window.location.origin ||
        link.pathname === window.location.pathname || window.confirm(leaveMessage)) return;
      event.preventDefault();
      event.stopPropagation();
    };
    window.addEventListener("beforeunload", warnOnUnload);
    document.addEventListener("click", warnOnLink, true);
    return () => {
      window.removeEventListener("beforeunload", warnOnUnload);
      document.removeEventListener("click", warnOnLink, true);
    };
  }, [attempt?.status, unconfirmedAnswers, unconfirmedFlags]);

  async function reconcile(id: string) {
    if (reviewing || !canSend()) return;
    setReviewing(id);
    setReviewErrors((errors) => ({ ...errors, [id]: undefined }));
    try {
      const refreshed = await assessmentApi.getAttempt(activityId, attemptId);
      if (!mounted.current) return;
      if (refreshed.status !== "InProgress") {
        checkDeadline();
        return;
      }
      const question = refreshed.questions.find((q) => q.attemptQuestionSqid === id);
      if (!question) throw new Error("This question is unavailable.");
      answers.review(id, assessmentApi.mapAttemptAnswer(question));
    } catch (error) {
      if (mounted.current) setReviewErrors((errors) => ({
        ...errors, [id]: error instanceof Error ? error.message : "Unable to check the saved answer.",
      }));
    } finally {
      if (mounted.current) setReviewing(null);
    }
  }

  async function submit() {
    if (submitInProgress.current || !canSend()) return;
    submitInProgress.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      await answers.flush();
      if (!mounted.current || !canSend()) return;
      if (answers.hasUnresolved()) {
        setSubmitError("Resolve the unconfirmed answers before submitting.");
        return;
      }
      await assessmentApi.submitAttempt(activityId, attemptId);
      if (mounted.current) navigate(resultUrl, {
        replace: true, state: { ...location.state, unconfirmedAssessmentFlags: flags.hasUnresolved() },
      });
    } catch (error) {
      if (mounted.current) {
        const code = attemptErrorCode(error);
        if (code === "attempt.expired" || code === "attempt.not_active") checkDeadline();
        else setSubmitError(error instanceof Error ? error.message : "Unable to submit the assessment.");
      }
    } finally {
      submitInProgress.current = false;
      if (mounted.current) setSubmitting(false);
    }
  }

  const backLink = <Button variant="ghost" asChild><Link to={back.to} state={back.state}>{back.label}</Link></Button>;
  if (overview.loading || attemptState.loading)
    return <div className="space-y-3">{backLink}<LoadingState label={checkingDeadline ? "Checking the attempt deadline..." : "Loading assessment attempt..."} /></div>;
  if (!attempt && !attemptState.error)
    return <div className="space-y-3">{backLink}<EmptyState message="This attempt is unavailable." /></div>;
  if (attemptState.error || overview.error)
    return <div className="space-y-3">{backLink}<ErrorState message={attemptState.error ?? overview.error ?? ""} onRetry={attemptState.error ? reloadAttempt : overview.reload} /></div>;
  if (!attempt || attempt.status !== "InProgress")
    return <LoadingState label="Opening assessment result..." />;

  const current = attempt.questions[questionIndex];
  if (!current) return <div className="space-y-3">{backLink}<EmptyState message="This attempt has no available questions." /></div>;
  const id = current.attemptQuestionSqid;
  const answer = answers.states[id];
  const saved = answer?.saved ?? assessmentApi.mapAttemptAnswer(current);
  const flag = flags.states[id];
  const flagged = flag?.draft ?? current.isFlagged;
  const states = attempt.questions.map((question) => {
    const questionId = question.attemptQuestionSqid;
    const entry = answers.states[questionId];
    const saved = entry?.saved ?? assessmentApi.mapAttemptAnswer(question);
    const phase = entry?.phase;
    const questionFlag = flags.states[questionId];
    return {
      questionId,
      answered: isAnswered(saved.value),
      flagged: questionFlag?.saved ?? question.isFlagged,
      answerStatus: phase === "failed" || phase === "conflict" || phase === "review"
        ? "needs-attention" as const : phase === "queued" || phase === "saving" ? "pending" as const : undefined,
      flagStatus: questionFlag?.phase === "failed" ? "needs-attention" as const :
        questionFlag?.phase === "queued" || questionFlag?.phase === "saving" ? "pending" as const : undefined,
    };
  });
  const answered = states.filter((state) => state.answered).length;
  const busy = submitting || checkingDeadline;
  const needsReview = answer?.phase === "failed" || answer?.phase === "conflict" || answer?.phase === "review";

  function jump(index: number) {
    void answers.flush(id);
    setQuestionIndex(index);
  }

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b pb-3">
        <div className="flex items-center gap-3">
          {backLink}
          <div><h1 className="font-semibold">{overview.data?.activityInfo.title}</h1><p className="text-sm text-muted-foreground">Attempt #{attempt.attemptNumber}</p></div>
        </div>
        <div className="flex items-center gap-2">
          {attempt.expiresAt && <CountdownTimer key={attempt.serverNow} expiresAt={attempt.expiresAt}
            serverNow={attempt.serverNow} receivedAt={attempt.receivedAt} onExpire={checkDeadline} />}
          <AlertDialog>
            <AlertDialogTrigger asChild><Button disabled={busy}><SendIcon className="size-4" />{submitting ? "Submitting..." : "Submit"}</Button></AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>Submit assessment?</AlertDialogTitle>
                <AlertDialogDescription>
                  You saved {answered} of {states.length} answers. Pending answers will be saved before submission. Unanswered questions receive zero points.
                </AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>Keep working</AlertDialogCancel>
                <AlertDialogAction disabled={busy} onClick={() => void submit()}>Submit assessment</AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </div>
      </div>
      {submitError && <p role="alert" className="text-sm text-destructive">{submitError}</p>}
      <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_16rem]">
        <div className="space-y-4">
          <div className="flex flex-wrap items-center gap-3">
            <Badge variant="outline">Question {questionIndex + 1} of {states.length}</Badge>
            <Button variant="outline" size="sm" aria-pressed={flagged} disabled={busy}
              onClick={() => {
                if (!canSend() || submitInProgress.current) return;
                const next = !flagged;
                flags.edit(id, next, current.isFlagged);
                if (flag?.phase === "failed") flags.retry(id);
              }}>
              <FlagIcon className="size-4" />{flagged ? "Unflag question" : "Flag question"}
            </Button>
            {(flag?.phase === "queued" || flag?.phase === "saving") && <span role="status" className="text-sm text-muted-foreground">Saving flag...</span>}
            {flag?.phase === "failed" && <div className="flex items-center gap-2">
              <span role="alert" className="text-sm text-destructive">Flag change could not be confirmed. {flag.message}</span>
              <Button variant="outline" size="sm" disabled={busy} onClick={() => flags.retry(id)}>Retry flag</Button>
            </div>}
          </div>
          <Card><CardContent className="space-y-3 mt-4">
            <QuestionAnswerRenderer question={assessmentApi.mapAttemptQuestion(current)} value={answer?.draft ?? saved.value}
              onChange={(value) => {
                if (canSend() && !submitInProgress.current)
                  answers.edit(id, value, saved, current.questionType === "ShortAnswer" ? textSaveDelay : 0);
              }}
              onBlur={() => void answers.flush(id)} disabled={busy} />
            {answer?.phase === "queued" && <p role="status" className="text-sm text-muted-foreground">Unsaved changes</p>}
            {answer?.phase === "saving" && <p role="status" className="text-sm text-muted-foreground">Saving answer...</p>}
            {needsReview && <div className="space-y-2">
              {answer.phase === "review" ? (
                <p className="text-sm">Server answer: <span className="whitespace-pre-wrap break-words">{describeAnswer(saved.value, current.questionData.options)}</span></p>
              ) : (
                <p role="alert" className="text-sm text-destructive">Answer save could not be confirmed. {answer.message}</p>
              )}
              {answer.phase !== "conflict" && <Button variant="outline" size="sm" disabled={busy || reviewing === id}
                onClick={() => answers.retry(id)}>{answer.phase === "review" ? "Save my edit" : "Retry save"}</Button>}
              {answer.phase === "review" ? <Button variant="ghost" size="sm" disabled={busy}
                onClick={() => answers.useSaved(id)}>Use server answer</Button> : (
                <Button variant="ghost" size="sm" disabled={busy || !!reviewing} onClick={() => void reconcile(id)}>
                  {reviewing === id ? "Checking saved answer..." : "Check saved answer"}
                </Button>
              )}
              {reviewErrors[id] && <p role="alert" className="text-sm text-destructive">{reviewErrors[id]}</p>}
            </div>}
          </CardContent></Card>
          <div className="flex items-center justify-between gap-3">
            <Button variant="outline" disabled={questionIndex === 0} onClick={() => jump(questionIndex - 1)}><ChevronLeftIcon className="size-4" />Previous</Button>
            <span className="text-sm text-muted-foreground">{answered}/{states.length} saved</span>
            <Button variant="outline" disabled={questionIndex + 1 === states.length} onClick={() => jump(questionIndex + 1)}>Next<ChevronRightIcon className="size-4" /></Button>
          </div>
        </div>
        <div className="space-y-3 rounded-lg border bg-card p-4">
          <h2 className="text-sm font-medium">Questions</h2>
          <QuestionNavigator states={states} currentIndex={questionIndex} onJump={jump} />
          {unconfirmedAnswers > 0 && <p className="text-sm text-muted-foreground">{unconfirmedAnswers} unconfirmed {unconfirmedAnswers === 1 ? "answer" : "answers"}</p>}
          {unconfirmedFlags > 0 && <p className="text-sm text-muted-foreground">{unconfirmedFlags} unconfirmed {unconfirmedFlags === 1 ? "flag change" : "flag changes"}</p>}
        </div>
      </div>
    </div>
  );
}

function isAnswered(value: AttemptAnswerValue) {
  return value.length > 0;
}

function describeAnswer(value: AttemptAnswerValue, options?: { id: string; text: string }[]) {
  if (!isAnswered(value)) return "Unanswered";
  const label = (id: string) => options?.find((option) => option.id === id)?.text ?? id;
  return Array.isArray(value) ? value.map(label).join(", ") : label(value);
}
