import { Link, useLocation, useParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { LoadingState, ErrorState, EmptyState } from "@/shared/components/api-states";
import { ApiError } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { assessmentApi } from "../assessment-api";
import { assessmentBack } from "../assessment-navigation";

export function AssessmentResultPage() {
  const { activityId, attemptId } = useParams<{ activityId: string; attemptId: string }>();
  return <AssessmentResult key={`${activityId}:${attemptId}`} activityId={activityId ?? ""} attemptId={attemptId ?? ""} />;
}

function AssessmentResult({ activityId, attemptId }: { activityId: string; attemptId: string }) {
  const location = useLocation();
  const back = assessmentBack(location.state);
  const state = useApi(async () => {
    try {
      return await assessmentApi.getAttempt(activityId, attemptId);
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  });
  const attempt = state.data;

  return (
    <div className="max-w-3xl mx-auto space-y-4">
      <Button variant="ghost" asChild><Link to={back.to} state={back.state}>{back.label}</Link></Button>
      {state.loading ? <LoadingState label="Loading assessment result..." /> :
        state.error ? <ErrorState message={state.error} onRetry={state.reload} /> :
          !attempt ? <EmptyState message="This attempt is unavailable." /> : (
            <Card>
              <CardHeader>
                <CardTitle>Assessment result</CardTitle>
                <div><Badge variant="outline">{attempt.status === "InProgress" ? "In progress" : attempt.status}</Badge></div>
              </CardHeader>
              <CardContent className="space-y-3">
                <p className="text-sm">Attempt #{attempt.attemptNumber}</p>
                {attempt.status === "InProgress" ? (
                  <Button asChild><Link to={`/student/assessments/${activityId}/attempts/${attemptId}`} state={location.state}>Resume assessment</Link></Button>
                ) : <>
                  {location.state?.unconfirmedAssessmentAnswers && <p role="status" className="text-sm">
                    The attempt closed while some edits were unconfirmed. The result uses answers accepted before finalization.
                  </p>}
                  {location.state?.unconfirmedAssessmentFlags && <p role="status" className="text-sm">
                    Some flag changes could not be confirmed before the attempt closed.
                  </p>}
                  {attempt.submittedAt && <p className="text-sm">Finalized {new Date(attempt.submittedAt).toLocaleString()}</p>}
                  {attempt.result ? (
                    <dl className="grid gap-4 sm:grid-cols-3">
                      <div><dt className="text-sm text-muted-foreground">Correct answers</dt><dd>{attempt.result.correctCount}/{attempt.result.questionCount}</dd></div>
                      <div><dt className="text-sm text-muted-foreground">Points</dt><dd>{attempt.result.earnedPoints}/{attempt.result.availablePoints}</dd></div>
                      <div><dt className="text-sm text-muted-foreground">Score out of 10</dt><dd>{attempt.result.scoreOutOfTen}</dd></div>
                    </dl>
                  ) : <p className="text-sm">This assessment does not display results.</p>}
                </>}
              </CardContent>
            </Card>
          )}
    </div>
  );
}
