import * as React from "react";
import { Link, useLocation, useNavigate, useParams } from "react-router-dom";
import { ChevronLeftIcon, ChevronRightIcon, SendIcon } from "lucide-react";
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
import { assessmentApi } from "../assessment-api";
import { assessmentBack } from "../assessment-navigation";
import { QuestionAnswerRenderer } from "../components/question-answer-renderer";
import { QuestionNavigator } from "../components/question-navigator";
import { CountdownTimer } from "../components/countdown-timer";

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
  const [savedAnswers, setSavedAnswers] = React.useState<Record<string, { selectedOptionId: string; answeredAt: string }>>({});
  const [saving, setSaving] = React.useState(false);
  const [saveFailure, setSaveFailure] = React.useState<{ id: string; option: string; message: string; conflict: boolean } | null>(null);
  const [submitting, setSubmitting] = React.useState(false);
  const [submitError, setSubmitError] = React.useState<string | null>(null);
  const [checkingDeadline, setCheckingDeadline] = React.useState(false);
  const processing = React.useRef(false);
  const mounted = React.useRef(false);

  React.useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);
  React.useEffect(() => {
    if (!attemptState.loading && !attemptState.error && attempt && attempt.status !== "InProgress")
      navigate(resultUrl, { replace: true, state: location.state });
  }, [attempt, attemptState.loading, attemptState.error, navigate, resultUrl, location.state]);
  React.useEffect(() => {
    if (attempt && !attemptState.loading) setCheckingDeadline(false);
  }, [attempt, attemptState.loading]);

  const checkDeadline = React.useCallback(() => {
    setCheckingDeadline(true);
    reloadAttempt();
  }, [reloadAttempt]);

  const save = async (id: string, option: string) => {
    if (processing.current || checkingDeadline) return;
    processing.current = true;
    setSaving(true);
    setSaveFailure(null);
    try {
      const expected = savedAnswers[id]?.answeredAt ?? attempt?.questions.find(q => q.attemptQuestionSqid === id)?.answeredAt ?? null;
      const saved = await assessmentApi.saveAttemptAnswer(activityId, attemptId, id, option, expected);
      setSavedAnswers((answers) => ({ ...answers, [id]: saved }));
    } catch (error) {
      const code = error instanceof ApiError && typeof error.body === "object" && error.body && "code" in error.body
        ? error.body.code : null;
      if (code === "attempt.expired" || code === "attempt.not_active") checkDeadline();
      else setSaveFailure({ id, option, conflict: code === "answer.conflict",
        message: error instanceof Error ? error.message : "Unable to save the answer." });
    } finally {
      processing.current = false;
      setSaving(false);
    }
  };

  const submit = async () => {
    if (processing.current || saveFailure || checkingDeadline) return;
    processing.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      await assessmentApi.submitAttempt(activityId, attemptId);
      if (mounted.current) navigate(resultUrl, { replace: true, state: location.state });
    } catch (error) {
      setSubmitError(error instanceof Error ? error.message : "Unable to submit the assessment.");
    } finally {
      processing.current = false;
      setSubmitting(false);
    }
  };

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
  const answerFor = (question: typeof current) =>
    savedAnswers[question.attemptQuestionSqid]?.selectedOptionId ?? assessmentApi.mapAttemptAnswer(question);
  const states = attempt.questions.map((question) => ({
    questionId: question.attemptQuestionSqid,
    answered: !!answerFor(question),
    flagged: false,
  }));
  const answered = states.filter((state) => state.answered).length;
  const busy = saving || submitting || checkingDeadline;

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
            <AlertDialogTrigger asChild><Button disabled={busy || !!saveFailure}><SendIcon className="size-4" />{submitting ? "Submitting..." : "Submit"}</Button></AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader>
                <AlertDialogTitle>Submit assessment?</AlertDialogTitle>
                <AlertDialogDescription>You saved {answered} of {states.length} answers. Unanswered questions receive zero points.</AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter>
                <AlertDialogCancel>Keep working</AlertDialogCancel>
                <AlertDialogAction disabled={busy || !!saveFailure} onClick={() => void submit()}>Submit assessment</AlertDialogAction>
              </AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </div>
      </div>
      {submitError && <p role="alert" className="text-sm text-destructive">{submitError}</p>}
      <div className="grid gap-4 lg:grid-cols-[minmax(0,1fr)_16rem]">
        <div className="space-y-4">
          <Badge variant="outline">Question {questionIndex + 1} of {states.length}</Badge>
          <Card><CardContent className="space-y-3 mt-4">
            <QuestionAnswerRenderer question={assessmentApi.mapAttemptQuestion(current)} value={answerFor(current) ?? ""}
              onChange={(option) => { if (typeof option === "string") void save(current.attemptQuestionSqid, option); }}
              disabled={busy || !!saveFailure} />
            {saving && <p role="status" className="text-sm text-muted-foreground">Saving answer...</p>}
            {saveFailure && <div className="space-y-2">
              <p role="alert" className="text-sm text-destructive">Answer save could not be confirmed. {saveFailure.message}</p>
              {!saveFailure.conflict && <Button variant="outline" size="sm" onClick={() => void save(saveFailure.id, saveFailure.option)}>Retry save</Button>}
              <Button variant="ghost" size="sm" onClick={() => {
                setSaveFailure(null);
                setSavedAnswers({});
                reloadAttempt();
              }}>Reload saved answers</Button>
            </div>}
          </CardContent></Card>
          <div className="flex items-center justify-between gap-3">
            <Button variant="outline" disabled={questionIndex === 0} onClick={() => setQuestionIndex(questionIndex - 1)}><ChevronLeftIcon className="size-4" />Previous</Button>
            <span className="text-sm text-muted-foreground">{answered}/{states.length} saved</span>
            <Button variant="outline" disabled={questionIndex + 1 === states.length} onClick={() => setQuestionIndex(questionIndex + 1)}>Next<ChevronRightIcon className="size-4" /></Button>
          </div>
        </div>
        <div className="space-y-3 rounded-lg border bg-card p-4">
          <h2 className="text-sm font-medium">Questions</h2>
          <QuestionNavigator states={states} currentIndex={questionIndex} onJump={setQuestionIndex} />
        </div>
      </div>
    </div>
  );
}
