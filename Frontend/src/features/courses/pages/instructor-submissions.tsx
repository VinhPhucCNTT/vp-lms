import { useLayoutEffect, useRef, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@/components/ui/tabs";
import {
  instructorApi,
  type InstructorSubmissionDetail,
  type InstructorSubmissionFilter,
  type InstructorSubmissionStatus,
} from "@/features/courses/api/instructor-api";
import { useInstructorReviewSession } from "@/features/courses/hooks/use-instructor-review-session";
import { ApiError, getToken } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { PageHeader } from "@/shared/components/page-header";

export function InstructorSubmissions() {
  const token = useInstructorReviewSession();
  return (
    <div className="space-y-6">
      <PageHeader title="Submissions" breadcrumbs={[{ label: "Dashboard", href: "/instructor" }, { label: "Submissions" }]} />
      {token ? <SubmissionQueue key={token} token={token} /> : <SessionUnavailable />}
    </div>
  );
}

function SubmissionQueue({ token }: { token: string }) {
  const [params, setParams] = useSearchParams();
  const selected = params.get("submission");
  const [status, setStatus] = useState<InstructorSubmissionFilter>("all");
  const [page, setPage] = useState(1);

  function selectSubmission(id: string | null) {
    const next = new URLSearchParams(params);
    if (id === null) next.delete("submission");
    else next.set("submission", id);
    setParams(next, { replace: id === null });
  }

  return (
    <>
      <Tabs value={status} onValueChange={(value) => {
        if (value !== "all" && value !== "submitted" && value !== "graded") return;
        setStatus(value);
        setPage(1);
      }}>
        <TabsList aria-label="Submission status">
          <TabsTrigger value="all">All</TabsTrigger>
          <TabsTrigger value="submitted">Awaiting grading</TabsTrigger>
          <TabsTrigger value="graded">Graded</TabsTrigger>
        </TabsList>
        <TabsContent value={status}>
          <SubmissionList key={[status, page].join(":")} token={token} status={status} page={page}
            onPageChange={setPage} onReview={selectSubmission} />
        </TabsContent>
      </Tabs>
      <Dialog open={selected !== null} onOpenChange={(open) => { if (!open) selectSubmission(null); }}>
        <DialogContent className="max-h-[85vh] overflow-y-auto sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>Review submission</DialogTitle>
            <DialogDescription>Finalized assignment work</DialogDescription>
          </DialogHeader>
          {selected !== null && <SubmissionReview key={selected} submissionId={selected} token={token} />}
        </DialogContent>
      </Dialog>
    </>
  );
}

function SessionUnavailable() {
  return <EmptyState message="Sign in again to review submissions." />;
}

function SubmissionStatus({ status }: { status: InstructorSubmissionStatus }) {
  return <Badge variant={status === "graded" ? "success" : "secondary"}>
    {status === "graded" ? "Graded" : "Awaiting grading"}
  </Badge>;
}

function SubmissionList({ token, status, page, onPageChange, onReview }: {
  token: string;
  status: InstructorSubmissionFilter;
  page: number;
  onPageChange: (page: number) => void;
  onReview: (id: string) => void;
}) {
  const { data, loading, error, reload } = useApi(() => instructorApi.getAllSubmissions(page, status));
  if (token !== getToken()) return <SessionUnavailable />;
  if (loading) return <LoadingState label="Loading submissions…" />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="No submissions found." />;

  const pageCount = Math.max(1, Math.ceil(data.maxCount / data.pageSize));
  return (
    <div className="space-y-3">
      {data.data.length === 0 && <EmptyState message="No submissions found." />}
      {data.data.map((item) => (
        <Card key={item.submissionId}>
          <CardContent className="flex flex-wrap items-center justify-between gap-4 p-4">
            <div className="min-w-0 space-y-1">
              <p className="break-words font-medium">{item.assignmentTitle}</p>
              <p className="break-words text-sm text-muted-foreground">{item.courseTitle} · {item.studentName}</p>
              <time className="text-xs text-muted-foreground" dateTime={item.submittedOn}>
                {new Date(item.submittedOn).toLocaleString()}
              </time>
            </div>
            <div className="flex items-center gap-3">
              <SubmissionStatus status={item.status} />
              <Button size="sm" variant="outline" onClick={() => onReview(item.submissionId)}>Review</Button>
            </div>
          </CardContent>
        </Card>
      ))}
      {(pageCount > 1 || page > 1) && (
        <nav aria-label="Submission pages" className="flex items-center justify-end gap-3">
          <Button variant="outline" size="sm" disabled={page <= 1}
            onClick={() => onPageChange(Math.min(page - 1, pageCount))}>Previous</Button>
          <span className="text-sm text-muted-foreground">Page {page} of {pageCount}</span>
          <Button variant="outline" size="sm" disabled={page >= pageCount}
            onClick={() => onPageChange(page + 1)}>Next</Button>
        </nav>
      )}
    </div>
  );
}

function SubmissionReview({ token, submissionId }: { token: string; submissionId: string }) {
  const { data, loading, error, reload } = useApi(async () => {
    try {
      const result = await instructorApi.getSubmission(submissionId);
      return result.submission.submissionId === submissionId ? result : null;
    } catch (err) {
      if (err instanceof ApiError && [400, 403, 404].includes(err.status)) return null;
      throw err;
    }
  });
  const [downloading, setDownloading] = useState<string | null>(null);
  const [downloadError, setDownloadError] = useState<string | null>(null);
  const activeDownload = useRef<AbortController | null>(null);

  useLayoutEffect(() => () => activeDownload.current?.abort(), []);

  async function download(file: InstructorSubmissionDetail["files"][number]) {
    if (activeDownload.current || token !== getToken()) return;
    const request = new AbortController();
    activeDownload.current = request;
    setDownloading(file.id);
    setDownloadError(null);
    try {
      const bytes = await instructorApi.downloadSubmissionFile(submissionId, file.id, request.signal);
      if (request.signal.aborted || token !== getToken()) return;

      const url = URL.createObjectURL(bytes);
      const link = document.createElement("a");
      link.href = url;
      link.download = file.originalFileName;
      document.body.appendChild(link);
      link.click();
      link.remove();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (err) {
      if (!request.signal.aborted && token === getToken()) {
        setDownloadError(err instanceof Error ? err.message : "Unable to download this attachment.");
      }
    } finally {
      activeDownload.current = null;
      if (!request.signal.aborted) setDownloading(null);
    }
  }

  if (token !== getToken()) return <SessionUnavailable />;
  if (loading) return <LoadingState label="Loading submission…" />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="This submission is unavailable." />;

  return (
    <div className="min-w-0 space-y-5">
      <div className="space-y-1">
        <h3 className="break-words font-medium">{data.submission.assignmentTitle}</h3>
        <p className="break-words text-sm text-muted-foreground">{data.submission.courseTitle} · {data.submission.studentName}</p>
        <time className="block text-sm text-muted-foreground" dateTime={data.submission.submittedOn}>
          {new Date(data.submission.submittedOn).toLocaleString()}
        </time>
        <SubmissionStatus status={data.submission.status} />
      </div>
      <section className="space-y-2">
        <h3 className="text-sm font-medium">Submitted text</h3>
        {data.submissionText
          ? <p className="whitespace-pre-wrap break-words rounded-md border bg-muted p-3 text-sm">{data.submissionText}</p>
          : <p className="text-sm text-muted-foreground">No text submitted.</p>}
      </section>
      <section className="space-y-2">
        <h3 className="text-sm font-medium">Attachments</h3>
        {data.files.length === 0 && <p className="text-sm text-muted-foreground">No attachments submitted.</p>}
        {downloadError && <p role="alert" className="text-sm text-destructive">{downloadError}</p>}
        {data.files.map((file) => (
          <Button key={file.id} variant="outline" disabled={downloading !== null}
            className="h-auto w-full justify-start whitespace-normal break-all text-left"
            onClick={() => void download(file)}>
            {downloading === file.id ? "Downloading…" : "Download"} {file.originalFileName}
          </Button>
        ))}
      </section>
      {(data.score !== null || data.feedbackText) && (
        <section className="space-y-2 rounded-md border p-3">
          {data.score !== null && <h3 className="text-sm font-medium">Grade {data.score}</h3>}
          {data.feedbackText && (
            <>
              <h3 className="text-sm font-medium">Feedback</h3>
              <p className="whitespace-pre-wrap break-words text-sm">{data.feedbackText}</p>
            </>
          )}
        </section>
      )}
    </div>
  );
}
