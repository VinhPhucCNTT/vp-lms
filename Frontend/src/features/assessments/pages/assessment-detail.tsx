import * as React from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { ArrowLeftIcon, CalendarIcon, ClockIcon, ZapIcon } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { LoadingState, ErrorState, EmptyState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { ApiError } from "@/lib/api-client";
import { assessmentApi } from "../assessment-api";
import type { AssessmentReturn } from "../assessment-navigation";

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
  const isMounted = React.useRef(false);
  React.useEffect(() => {
    isMounted.current = true;
    return () => { isMounted.current = false; };
  }, []);

  if (loading) return <LoadingState label="Loading assessment..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="This assessment is unavailable." />;

  const { info, latestAttemptSqid } = data;
  const active = data.latestAttemptStatus === "InProgress";
  const now = Date.now();
  const upcoming = info.availableFrom && now < Date.parse(info.availableFrom);
  const closed = info.availableUntil && now >= Date.parse(info.availableUntil);
  const unavailable = active ? data.participationUnavailableReason : data.participationUnavailableReason ??
    (upcoming ? "This assessment has not opened yet." : closed ? "The start window has closed." :
      data.attemptsUsed >= info.maxAttempts ? "The attempt limit has been reached." : null);
  const state = assessmentReturn ? { assessmentReturn } : undefined;
  const base = `/student/assessments/${activityId}`;

  const start = async () => {
    if (pending.current) return;
    pending.current = true;
    setStarting(true);
    setStartError(null);
    try {
      const attempt = await assessmentApi.startAssessment(activityId);
      if (isMounted.current)
        navigate(`${base}/${attempt.status === "InProgress" ? "attempts" : "results"}/${attempt.assessmentAttemptSqid}`, { state });
    } catch (error) {
      setStartError(error instanceof Error ? error.message : "Unable to start assessment.");
    } finally {
      pending.current = false;
      setStarting(false);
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
          {info.availableUntil && <span className="flex items-center gap-1.5"><CalendarIcon className="size-4" />Start by {new Date(info.availableUntil).toLocaleString()}</span>}
        </div>
        {unavailable && <p className="text-sm text-muted-foreground">{unavailable}</p>}
        {upcoming && info.availableFrom && <p className="text-sm text-muted-foreground">Opens {new Date(info.availableFrom).toLocaleString()}.</p>}
        {startError && <p role="alert" className="text-sm text-destructive">{startError}</p>}
        <div className="flex flex-wrap gap-2">
          {active && latestAttemptSqid && !unavailable ? (
            <Button asChild><Link to={`${base}/attempts/${latestAttemptSqid}`} state={state}>Resume assessment</Link></Button>
          ) : !unavailable && <Button onClick={() => void start()} disabled={starting}>{starting ? "Starting..." : "Start assessment"}</Button>}
          {!active && latestAttemptSqid && <Button variant="outline" asChild><Link to={`${base}/results/${latestAttemptSqid}`} state={state}>View completed attempt</Link></Button>}
        </div>
      </CardContent>
    </Card>
  );
}
