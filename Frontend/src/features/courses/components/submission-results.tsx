import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { isSubmissionId, type StudentCodingProblem, type SubmissionReceipt } from "@/features/courses/api/judge-api";
import type { useSubmissionResult } from "./use-submission-result";

const labels: Record<SubmissionReceipt["status"], string> = {
  Queued: "Queued",
  Running: "Running",
  Accepted: "Accepted",
  Failed: "Failed",
  SystemError: "System error",
  CompilationError: "Compilation error",
  Unknown: "Status pending confirmation",
};

export function SubmissionResults({ read, receipt, examples }: {
  read: ReturnType<typeof useSubmissionResult>;
  receipt: SubmissionReceipt | null;
  examples: StudentCodingProblem["examples"];
}) {
  if (read.submissionId === null) return null;

  const { result, phase } = read;
  const status = result?.status ?? (phase !== "unavailable" && phase !== "unauthorized" ? receipt?.status : undefined);
  const canCheck = isSubmissionId(read.submissionId) &&
    (phase === "paused" || phase === "retrying" || phase === "failed" || phase === "unavailable");
  const showCaseResults = result && (result.visibleResults.length > 0 || result.hiddenResults.length > 0);
  const exampleNumbers = new Map(examples.map((example, index) => [example.id, index + 1]));

  return (
    <section id="coding-submission-result" aria-label="Submission result" className="min-w-0 space-y-3 rounded-lg border p-4 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="min-w-0 space-y-1">
          <h2 className="font-semibold">Submission result</h2>
          {result?.compilerProfile && <p className="text-xs text-muted-foreground">{result.compilerProfile.name}</p>}
          {read.submissionId && <p className="break-all text-xs text-muted-foreground">Submission {read.submissionId} · Results apply to submitted source.</p>}
        </div>
        {canCheck && <Button type="button" variant="outline" size="sm" onClick={read.checkResult}>Check result</Button>}
      </div>
      <div className="space-y-2" role="status">
        {status && <Badge variant={status === "Accepted" ? "success" : "secondary"}>{labels[status]}</Badge>}
        {phase === "checking" && !result && <p>Checking submission result…</p>}
        {phase === "retrying" && <p>Result refresh failed. Retrying…</p>}
        {phase === "paused" && <p>Automatic result checks paused. Use Check result to refresh.</p>}
        {phase === "failed" && <p>The submission result could not be refreshed. Use Check result to try again.</p>}
        {phase === "unauthorized" && <p>You cannot read this submission with the current session.</p>}
        {phase === "unavailable" && <p>This submission result is unavailable.</p>}
      </div>
      {result?.diagnostic && <p className="whitespace-pre-wrap break-words">{result.diagnostic}</p>}
      {result && !showCaseResults && <p className="text-muted-foreground">No test-case results are available.</p>}
      {showCaseResults && (
        <ul className="space-y-2">
          {result.visibleResults.map((test) => {
            const exampleNumber = exampleNumbers.get(test.testCaseId);
            return (
              <li key={test.testCaseId} className="space-y-2 rounded-md border p-3">
                <div className="flex flex-wrap items-center gap-2">
                  <span>{exampleNumber === undefined ? "Visible case" : `Visible case · Current example ${exampleNumber}`}</span>
                  <Badge variant="outline">{test.outcome}</Badge>
                </div>
                {test.stdout !== null && (
                  <div>
                    <p className="text-muted-foreground">Standard output</p>
                    <pre className="overflow-x-auto rounded bg-muted p-2">{test.stdout}</pre>
                  </div>
                )}
                {test.runtimeDiagnostic !== null && (
                  <div>
                    <p className="text-muted-foreground">Runtime diagnostic</p>
                    <pre className="overflow-x-auto rounded bg-muted p-2">{test.runtimeDiagnostic}</pre>
                  </div>
                )}
              </li>
            );
          })}
          {result.hiddenResults.map((test, index) => (
            <li key={`hidden-${index}`} className="flex flex-wrap items-center gap-2 rounded-md border p-3">
              <span>Hidden case</span>
              <Badge variant="outline">{test.outcome}</Badge>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
