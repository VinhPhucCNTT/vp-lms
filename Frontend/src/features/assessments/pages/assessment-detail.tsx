import * as React from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { ArrowLeftIcon, CalendarIcon, ClockIcon, ZapIcon } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { LoadingState, ErrorState, EmptyState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api-client";
import { assessmentApi } from "../assessment-api";
import type { AssessmentReturn } from "../assessment-navigation";
import { attemptErrorCode } from "../use-question-writes";

export function AssessmentDetailPage() {
  const { activityId } = useParams<{ activityId: string }>();
  return (
    <div className="max-w-3xl mx-auto space-y-4">
      <Button variant="ghost" size="sm" asChild>
        <Link to="/student/assessments"><ArrowLeftIcon className="size-4 mr-1" />Back to Assessments</Link>
      </Button>
      {activityId && <StudentAssessmentOverview key={activityId} activityId={activityId} />}
    </div>
  );
}

export function StudentAssessmentOverview({ activityId, assessmentReturn }: {
  activityId: string;
  assessmentReturn?: AssessmentReturn;
}) {
  const navigate = useNavigate();
  const { data, loading, error, reload } = useApi(async () => {
    try {
      return await assessmentApi.getAssessmentDetail(activityId);
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  });
  const [starting, setStarting] = React.useState(false);
  const pending = React.useRef(false);
  const [startError, setStartError] = React.useState<string | null>(null);
  const [password, setPassword] = React.useState("");
  const passwordInputId = React.useId();
  const isMounted = React.useRef(false);
  React.useEffect(() => {
    isMounted.current = true;
    return () => { isMounted.current = false; };
  }, []);

  const active = data?.latestAttemptStatus === "InProgress";
  const info = data?.info;
  const now = Date.now();
  const upcoming = info?.availableFrom && now < Date.parse(info.availableFrom);
  const closed = info?.availableUntil && now >= Date.parse(info.availableUntil);
  const unavailable = active ? data?.participationUnavailableReason : data?.participationUnavailableReason ??
    (upcoming ? "This assessment has not opened yet." : closed ? "The start window has closed." :
      data && data.attemptsUsed >= data.info.maxAttempts ? "The attempt limit has been reached." : null);
  const needsPassword = !!data?.passwordRequired && !active && !unavailable;
  React.useEffect(() => {
    if (!needsPassword) setPassword("");
  }, [needsPassword]);

  if (loading) return <LoadingState label="Loading assessment..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data || !info) return <EmptyState message="This assessment is unavailable." />;

  const { latestAttemptSqid, latestCompletedAttemptSqid } = data;
  const state = assessmentReturn ? { assessmentReturn } : undefined;
  const base = `/student/assessments/${activityId}`;

  const start = async (event: React.FormEvent) => {
    event.preventDefault();
    if (pending.current) return;
    if (needsPassword && password.length === 0) {
      setStartError("Enter the assessment password.");
      return;
    }
    pending.current = true;
    setStarting(true);
    setStartError(null);
    try {
      const attempt = await assessmentApi.startAssessment(activityId, {
        password: needsPassword ? password : undefined,
        previousAttemptSqid: latestCompletedAttemptSqid ?? undefined,
      });
      if (isMounted.current) {
        setPassword("");
        navigate(`${base}/${attempt.status === "InProgress" ? "attempts" : "results"}/${attempt.assessmentAttemptSqid}`, { state });
      }
    } catch (error) {
      if (!isMounted.current) return;
      const code = attemptErrorCode(error);
      if (code === "assessment.attempt_changed" || (code === "assessment.password_required" && !needsPassword)) reload();
      setStartError(error instanceof ApiError && error.status === 429 ? "Too many requests. Try again in a minute." :
        error instanceof Error ? error.message : "Unable to start assessment.");
    } finally {
      pending.current = false;
      if (isMounted.current) setStarting(false);
    }
  };

  return (
    <Card>
      {!assessmentReturn && <CardHeader><CardTitle>{data.activityInfo.title}</CardTitle></CardHeader>}
      <CardContent className="space-y-4 mt-4">
        {info.description && <p className="text-sm text-muted-foreground">{info.description}</p>}
        <div className="flex flex-wrap gap-4 text-sm text-muted-foreground">
          <span className="flex items-center gap-1.5"><ClockIcon className="size-4" />{info.timeLimitMinutes === null ? "Untimed" : `${info.timeLimitMinutes} min`}</span>
          <span className="flex items-center gap-1.5"><ZapIcon className="size-4" />{data.attemptsUsed}/{info.maxAttempts} attempts used</span>
          {data.questionCount > 0 && <span>{data.questionCount} {data.questionCount === 1 ? "question" : "questions"}</span>}
          {info.availableUntil && <span className="flex items-center gap-1.5"><CalendarIcon className="size-4" />Start by {new Date(info.availableUntil).toLocaleString()}</span>}
          {data.passwordRequired && <span>Password required for new attempts</span>}
        </div>
        {unavailable && <p className="text-sm text-muted-foreground">{unavailable}</p>}
        {upcoming && info.availableFrom && <p className="text-sm text-muted-foreground">Opens {new Date(info.availableFrom).toLocaleString()}.</p>}
        {startError && <p role="alert" className="text-sm text-destructive">{startError}</p>}
        {!active && !unavailable && (
          <form className="space-y-3" autoComplete="off" onSubmit={(event) => void start(event)}>
            {needsPassword && <div className="max-w-sm space-y-2">
              <Label htmlFor={passwordInputId}>Assessment password</Label>
              <Input id={passwordInputId} type="password" autoComplete="off" value={password} disabled={starting}
                onChange={(event) => setPassword(event.target.value)} />
            </div>}
            <Button type="submit" disabled={starting}>{starting ? "Starting..." :
              latestCompletedAttemptSqid ? "Start another attempt" : "Start assessment"}</Button>
          </form>
        )}
        <div className="flex flex-wrap gap-2">
          {active && latestAttemptSqid && !unavailable && (
            <Button asChild><Link to={`${base}/attempts/${latestAttemptSqid}`} state={state}>Resume assessment</Link></Button>
          )}
          {latestCompletedAttemptSqid && <Button variant="outline" asChild>
            <Link to={`${base}/results/${latestCompletedAttemptSqid}`} state={state}>View previous result</Link>
          </Button>}
        </div>
      </CardContent>
    </Card>
  );
}
