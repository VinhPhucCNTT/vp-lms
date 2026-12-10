import * as React from "react";
import { CheckCircle2Icon, ClockIcon, FileTextIcon, PaperclipIcon, SendIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader } from "@/components/ui/card";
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
  type FileResponseDto,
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
  const [draftText, setDraftText] = React.useState<string | null>(null);
  const [uploading, setUploading] = React.useState(false);
  const [uploadError, setUploadError] = React.useState<string | null>(null);
  const [refreshError, setRefreshError] = React.useState(false);
  const [downloading, setDownloading] = React.useState<string | null>(null);
  const [downloadError, setDownloadError] = React.useState<string | null>(null);
  const [submitError, setSubmitError] = React.useState<string | null>(null);
  const [submitting, setSubmitting] = React.useState(false);
  const mutationPending = React.useRef(false);
  const fileInputRef = React.useRef<HTMLInputElement>(null);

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
  const submissionText = (alreadySubmitted ? submission.submissionText : draftText ?? submission.submissionText) ?? "";
  const maxFilesReached = info.maxFileCount !== null && submission.files.length >= info.maxFileCount;
  const canUpload = canSubmit && acceptsFiles(info) && !uploading && !submitting && !maxFilesReached;

  const refreshAttachments = async () => {
    try {
      setSavedSubmission(await assignmentApi.getOwnSubmission(activityId));
      setRefreshError(false);
    } catch {
      setRefreshError(true);
    }
  };

  const handleFiles = async (files: File[]) => {
    if (files.length === 0 || !canUpload || mutationPending.current) return;

    mutationPending.current = true;
    setUploadError(null);
    setUploading(true);
    try {
      for (const file of files) {
        try {
          const uploaded = await assignmentApi.uploadAssignmentFile(activityId, file);
          setSavedSubmission((current) => {
            const latest = current ?? submission;
            return { ...latest, files: [...latest.files, uploaded] };
          });
        } catch (error) {
          const message = error instanceof Error ? error.message : "Unable to upload this file.";
          setUploadError(`${file.name}: ${message}`);
          break;
        }
      }
      await refreshAttachments();
    } finally {
      mutationPending.current = false;
      setUploading(false);
    }
  };

  const retryRefresh = async () => {
    if (mutationPending.current) return;
    mutationPending.current = true;
    setUploading(true);
    try {
      await refreshAttachments();
    } finally {
      mutationPending.current = false;
      setUploading(false);
    }
  };

  const handleSubmit = async () => {
    if (!canSubmit || mutationPending.current) return;
    mutationPending.current = true;
    setSubmitting(true);
    setSubmitError(null);
    try {
      const result = await assignmentApi.submitAssignment(
        activityId,
        acceptsText(info) ? submissionText : null,
      );
      setSavedSubmission(result);
      setDraftText(null);
      setRefreshError(false);
    } catch (error) {
      setSubmitError(error instanceof Error ? error.message : "Unable to submit this assignment.");
    } finally {
      mutationPending.current = false;
      setSubmitting(false);
    }
  };

  const handleDownload = async (file: FileResponseDto) => {
    setDownloading(file.id);
    setDownloadError(null);
    try {
      const bytes = await assignmentApi.downloadAssignmentFile(file.id);
      const url = URL.createObjectURL(bytes);
      const link = document.createElement("a");
      link.href = url;
      link.download = file.originalFileName;
      document.body.append(link);
      link.click();
      link.remove();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (error) {
      setDownloadError(error instanceof Error ? error.message : "Unable to download this file.");
    } finally {
      setDownloading(null);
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
          {!inWorkspace && <h1 className="text-2xl font-semibold tracking-tight">{assignment.activityInfo.title}</h1>}
          <CardDescription className="flex flex-wrap gap-4">
            <span className="flex items-center gap-1.5"><ClockIcon className="size-4" />{closed ? "Closed" : `Due ${formatDate(info.closeDate)}`}</span>
            <span>{submissionTypeLabel(info)}</span>
            {info.maxFileCount !== null && <span>Up to {info.maxFileCount} files</span>}
            {acceptsFiles(info) && <span>Max {info.maxFileSizeKb} KB each</span>}
          </CardDescription>
        </CardHeader>
        <CardContent className="space-y-6">
          {upcoming && <p className="rounded-md border border-warning/40 bg-warning/10 p-3 text-sm">This assignment opens {formatDate(info.openDate)}.</p>}
          {closed && <p className="rounded-md border border-destructive/40 bg-destructive/10 p-3 text-sm text-destructive">This assignment is closed for submissions.</p>}

          <div className="rounded-lg border bg-muted/30 p-4">
            {info.instructionsMD.trim()
              ? <MarkdownContent markdown={info.instructionsMD} omitLeadingHeading={assignment.activityInfo.title} />
              : <p className="text-sm text-muted-foreground">No written instructions.</p>}
          </div>

          <div className="space-y-4">
            <div>
              <h2 className="font-semibold">Your submission</h2>
              {alreadySubmitted && <p className="text-sm text-muted-foreground">Submitted {formatDate(submission.submittedOn)}</p>}
            </div>

            {(acceptsFiles(info) || submission.files.length > 0) && (
              <div className="space-y-3">
                {acceptsFiles(info) && <div
                  className="rounded-lg border border-dashed p-6 text-center space-y-3"
                  onDragOver={(event) => {
                    event.preventDefault();
                    event.dataTransfer.dropEffect = canUpload ? "copy" : "none";
                  }}
                  onDrop={(event) => {
                    event.preventDefault();
                    void handleFiles(Array.from(event.dataTransfer.files));
                  }}
                >
                  <PaperclipIcon className="size-8 text-muted-foreground mx-auto" />
                  <div>
                    <p className="font-medium text-sm">Attach your work</p>
                    {canUpload && <p className="text-xs text-muted-foreground">Choose files or drop them here.</p>}
                    <p className="text-xs text-muted-foreground mt-1">
                      {info.allowedExtensions === null ? "Any file extension" : info.allowedExtensions.join(", ") || "No file extensions allowed"}
                    </p>
                  </div>
                  <Input ref={fileInputRef} type="file" multiple={info.maxFileCount !== 1} onChange={(event) => {
                    const files = Array.from(event.currentTarget.files ?? []);
                    event.currentTarget.value = "";
                    void handleFiles(files);
                  }} className="hidden" disabled={!canUpload} />
                  <Button variant="outline" size="sm" onClick={() => fileInputRef.current?.click()} disabled={!canUpload}>
                    {uploading ? "Uploading..." : maxFilesReached ? "File limit reached" : "Choose files"}
                  </Button>
                </div>}
                {uploadError && <p role="alert" className="text-sm text-destructive">{uploadError}</p>}
                {refreshError && <div>
                  <p role="alert" className="text-sm text-destructive">Could not refresh the saved attachments.</p>
                  <Button variant="link" size="sm" onClick={() => void retryRefresh()} disabled={uploading || submitting}>
                    Refresh attachments
                  </Button>
                </div>}
                {downloadError && <p role="alert" className="text-sm text-destructive">{downloadError}</p>}
                {submission.files.length > 0 && (
                  <div className="space-y-2">
                    {submission.files.map((file) => (
                      <button key={file.id} type="button" disabled={downloading !== null} onClick={() => void handleDownload(file)} className="flex w-full items-center gap-2 rounded-md border p-3 text-left text-sm hover:bg-muted/50">
                        <FileTextIcon className="size-4 text-muted-foreground" />
                        <span className="flex-1 truncate">{file.originalFileName}</span>
                        <span className="text-xs text-muted-foreground">{downloading === file.id ? "Downloading..." : `${Math.ceil(file.sizeInBytes / 1024)} KB`}</span>
                      </button>
                    ))}
                  </div>
                )}
              </div>
            )}

            {acceptsText(info) && (
              <div className="space-y-2">
                <label htmlFor="submission-text" className="text-sm font-medium">Text response</label>
                <Textarea id="submission-text" value={submissionText} onChange={(event) => setDraftText(event.target.value)} disabled={!canSubmit || submitting} placeholder="Write your response here..." />
                <p className="text-xs text-muted-foreground">
                  {submissionText.length} characters{info.minTextLength !== null ? ` · minimum ${info.minTextLength}` : ""}{info.maxTextLength !== null ? ` · maximum ${info.maxTextLength}` : ""}
                </p>
              </div>
            )}

            {(submission.score !== null || submission.feedbackText) && (
              <div className="rounded-lg border border-success/30 bg-success/5 p-4 space-y-1">
                {submission.score !== null && <p className="font-medium">Grade {submission.score} / 100</p>}
                {submission.feedbackText && <p className="text-sm whitespace-pre-wrap">{submission.feedbackText}</p>}
              </div>
            )}

            {submitError && <p className="text-sm text-destructive">{submitError}</p>}
            {!alreadySubmitted && (
              <Button onClick={() => void handleSubmit()} disabled={!canSubmit || submitting || uploading} className="gap-2">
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
