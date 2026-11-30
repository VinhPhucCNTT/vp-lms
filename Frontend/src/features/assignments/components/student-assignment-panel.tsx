import * as React from "react";
import { CheckCircle2Icon, ClockIcon, FileTextIcon, PaperclipIcon, SendIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { ApiError } from "@/lib/api-client";
import { EmptyState, LoadingState, ErrorState } from "@/shared/components/api-states";
import { useApi } from "@/lib/use-api";
import { MarkdownContent } from "@/shared/components/markdown-content";
import {
  assignmentApi,
  type AssignmentInfoDto,
  type AssignmentResponseDto,
  type SubmissionDetailDto,
} from "@/features/assignments/api/assignment-api";

function submissionTypeLabel(info: AssignmentInfoDto): string {
  if (info.submissionType === 0 || info.submissionType === "File") return "File submission";
  if (info.submissionType === 1 || info.submissionType === "Text") return "Text submission";
  return "File or text submission";
}

function acceptsFiles(info: AssignmentInfoDto): boolean {
  return info.submissionType === 0 || info.submissionType === 2 || info.submissionType === "File" || info.submissionType === "Both";
}

function acceptsText(info: AssignmentInfoDto): boolean {
  return info.submissionType === 1 || info.submissionType === 2 || info.submissionType === "Text" || info.submissionType === "Both";
}

function formatDate(value: string | null): string {
  return value ? new Date(value).toLocaleString() : "No date set";
}

async function readAssignmentResource<T>(request: Promise<T>): Promise<T | null> {
  try {
    return await request;
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

export function StudentAssignmentPanel({ activityId, inWorkspace = false }: {
  activityId: string;
  inWorkspace?: boolean;
}) {
  const assignmentState = useApi(() =>
    readAssignmentResource<AssignmentResponseDto>(assignmentApi.getAssignment(activityId)));
  const submissionState = useApi(() =>
    readAssignmentResource(assignmentApi.getOwnSubmission(activityId)));
  const [savedSubmission, setSavedSubmission] = React.useState<SubmissionDetailDto | null>(null);
  const [submissionText, setSubmissionText] = React.useState("");
  const [uploading, setUploading] = React.useState(false);
  const [uploadError, setUploadError] = React.useState<string | null>(null);
  const [submitError, setSubmitError] = React.useState<string | null>(null);
  const [submitting, setSubmitting] = React.useState(false);
  const submitPending = React.useRef(false);
  const fileInputRef = React.useRef<HTMLInputElement>(null);

  React.useEffect(() => {
    setSubmissionText(submissionState.data?.submissionText ?? "");
  }, [submissionState.data?.submissionText]);

  if (assignmentState.loading || submissionState.loading) {
    return <LoadingState label="Loading assignment..." />;
  }
  if (assignmentState.error) {
    return <ErrorState message={assignmentState.error} onRetry={assignmentState.reload} />;
  }
  if (submissionState.error) {
    return <ErrorState message={submissionState.error} onRetry={submissionState.reload} />;
  }
  if (!assignmentState.data || !submissionState.data) {
    return <EmptyState message="This assignment is unavailable." />;
  }

  const assignment = assignmentState.data;
  const info = assignment.info;
  const submission = savedSubmission ?? submissionState.data;
  const now = Date.now();
  const upcoming = !!info.openDate && now < new Date(info.openDate).getTime();
  const closed = !!info.closeDate && now >= new Date(info.closeDate).getTime();
  const alreadySubmitted = submission.status === "submitted" || submission.status === "graded";
  const canSubmit = !upcoming && !closed && !alreadySubmitted;
  const hasDraftAttachments = !alreadySubmitted && submission.files.length > 0;
  const canSend = canSubmit && (!inWorkspace ||
    (acceptsText(info) && !hasDraftAttachments && !!submissionText.trim()));
  const maxFilesReached = info.maxFileCount !== null && submission.files.length >= info.maxFileCount;

  const handleFiles = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(event.target.files ?? []);
    event.target.value = "";
    if (files.length === 0 || !canSubmit || submitPending.current || uploading) return;

    setUploadError(null);
    setUploading(true);
    try {
      for (const file of files) {
        await assignmentApi.uploadAssignmentFile(activityId, file);
      }
      submissionState.reload();
    } catch (error) {
      setUploadError(error instanceof Error ? error.message : "Unable to upload this file.");
    } finally {
      setUploading(false);
    }
  };

  const handleSubmit = async () => {
    if (!canSend || uploading || submitPending.current) return;
    submitPending.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      const result = await assignmentApi.submitAssignment(
        activityId,
        acceptsText(info) ? submissionText : null,
      );
      setSavedSubmission(result);
      setSubmissionText(result.submissionText ?? "");
    } catch (error) {
      setSubmitError(error instanceof Error ? error.message : "Unable to submit this assignment.");
    } finally {
      submitPending.current = false;
      setSubmitting(false);
    }
  };

  return (
    <div className="space-y-4">
      <div>
        <Badge variant={submission.status === "graded" ? "success" : alreadySubmitted ? "info" : closed ? "destructive" : "warning"}>
          {submission.status === "not-submitted" ? (closed ? "Closed" : upcoming ? "Upcoming" : "Not submitted") : submission.status}
        </Badge>
      </div>

      <Card>
        <CardHeader>
          {!inWorkspace && <CardTitle className="text-2xl">{assignment.activityInfo.title}</CardTitle>}
          <CardDescription className="flex flex-wrap gap-4">
            <span className="flex items-center gap-1.5"><ClockIcon className="size-4" />{closed ? "Closed" : `Due ${formatDate(info.closeDate)}`}</span>
            <span>{submissionTypeLabel(info)}</span>
            {info.maxFileCount !== null && <span>Up to {info.maxFileCount} files</span>}
            {acceptsFiles(info) && <span>Max {info.maxFileSizeKb} KB each</span>}
            {inWorkspace && acceptsFiles(info) && info.allowedExtensions && (
              <span>Allowed types: {info.allowedExtensions.join(", ") || "None"}</span>
            )}
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-6">
          {upcoming && <p className="rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">This assignment opens {formatDate(info.openDate)}.</p>}
          {closed && <p className="rounded-md border border-destructive/40 bg-destructive/10 p-3 text-sm text-destructive">This assignment is closed for submissions.</p>}

          <div className="rounded-lg border bg-muted/30 p-4">
            {info.instructionsMD.trim()
              ? <MarkdownContent markdown={info.instructionsMD} />
              : <p className="text-sm text-muted-foreground">No written instructions.</p>}
          </div>

          <div className="space-y-4">
            <div>
              <h2 className="font-semibold">Your submission</h2>
              {alreadySubmitted && <p className="text-sm text-muted-foreground">Submitted {formatDate(submission.submittedOn)}</p>}
            </div>

            {inWorkspace && (acceptsFiles(info) || hasDraftAttachments) && (
              <p className="text-sm text-muted-foreground">
                {hasDraftAttachments
                  ? "This draft has attachments. Finish it on the Assignments page."
                  : "Use the Assignments page to work with attachments."}
              </p>
            )}
            {!inWorkspace && acceptsFiles(info) && (
              <div className="space-y-3">
                <div className="rounded-lg border border-dashed p-6 text-center space-y-3">
                  <PaperclipIcon className="size-8 text-muted-foreground mx-auto" />
                  <div>
                    <p className="font-medium text-sm">Attach your work</p>
                    <p className="text-xs text-muted-foreground mt-1">
                      {info.allowedExtensions?.join(", ") || "Allowed file types set by the instructor"}
                    </p>
                  </div>
                  <Input ref={fileInputRef} type="file" multiple={info.maxFileCount !== 1} onChange={handleFiles} className="hidden" disabled={!canSubmit || submitting || uploading || maxFilesReached} />
                  <Button variant="outline" size="sm" onClick={() => fileInputRef.current?.click()} disabled={!canSubmit || submitting || uploading || maxFilesReached}>
                    {uploading ? "Uploading..." : maxFilesReached ? "File limit reached" : "Choose files"}
                  </Button>
                </div>
                {uploadError && <p className="text-sm text-destructive">{uploadError}</p>}
                {submission.files.length > 0 && (
                  <div className="space-y-2">
                    {submission.files.map((file) => (
                      <a key={file.id} href={assignmentApi.getFileUrl(file.id)} target="_blank" rel="noreferrer" className="flex items-center gap-2 rounded-md border p-3 text-sm hover:bg-muted/50">
                        <FileTextIcon className="size-4 text-muted-foreground" />
                        <span className="flex-1 truncate">{file.originalFileName}</span>
                        <span className="text-xs text-muted-foreground">{Math.ceil(file.sizeInBytes / 1024)} KB</span>
                      </a>
                    ))}
                  </div>
                )}
              </div>
            )}

            {acceptsText(info) && (
              <div className="space-y-2">
                <label htmlFor="submission-text" className="text-sm font-medium">Text response</label>
                <Textarea id="submission-text" value={submissionText} onChange={(event) => setSubmissionText(event.target.value)} disabled={!canSubmit || submitting} placeholder="Write your response here..." />
                <p className="text-xs text-muted-foreground">
                  {submissionText.length} characters{info.minTextLength !== null ? ` · minimum ${info.minTextLength}` : ""}{info.maxTextLength !== null ? ` · maximum ${info.maxTextLength}` : ""}
                </p>
              </div>
            )}

            {(submission.score !== null || submission.feedbackText) && (
              <div className="rounded-lg border border-success/30 bg-success/5 p-4 space-y-1">
                {submission.score !== null && <p className="font-medium">Grade: {submission.score}</p>}
                {submission.feedbackText && <p className="text-sm whitespace-pre-wrap">{submission.feedbackText}</p>}
              </div>
            )}

            {submitError && <p className="text-sm text-destructive">{submitError}</p>}
            {!alreadySubmitted && (!inWorkspace || acceptsText(info)) && (
              <Button onClick={() => void handleSubmit()} disabled={!canSend || submitting || uploading} className="gap-2">
                <SendIcon className="size-4" />
                {submitting ? "Submitting..." : "Submit assignment"}
              </Button>
            )}
            {alreadySubmitted && (
              <div className="flex items-center gap-2 text-sm text-success"><CheckCircle2Icon className="size-4" />Submission saved</div>
            )}
          </div>
        </CardContent>
      </Card>
    </div>
  );
}
