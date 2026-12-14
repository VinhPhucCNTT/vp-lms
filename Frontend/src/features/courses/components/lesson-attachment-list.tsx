import { useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { Button } from "@/components/ui/button";
import { downloadLessonAttachment, type LessonAttachment } from "@/features/activity/lesson-attachments-api";
import { ApiError } from "@/lib/api-client";
import { getApiSession } from "@/lib/api-session";

function fileSize(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  const unit = bytes < 1024 ** 2 ? "KiB" : "MiB";
  return `${Number((bytes / (unit === "KiB" ? 1024 : 1024 ** 2)).toFixed(1))} ${unit}`;
}

export function LessonAttachmentList({ activityId, sessionId, attachments, actions }: {
  activityId: string;
  sessionId: string;
  attachments: LessonAttachment[];
  actions?: (attachment: LessonAttachment) => ReactNode;
}) {
  const request = useRef<AbortController | null>(null);
  const [downloading, setDownloading] = useState<string>();
  const [error, setError] = useState("");
  useLayoutEffect(() => () => request.current?.abort(), [activityId, sessionId]);

  async function download(attachment: LessonAttachment) {
    if (request.current || getApiSession()?.id !== sessionId) return;
    const controller = new AbortController();
    request.current = controller;
    const active = () => !controller.signal.aborted && getApiSession()?.id === sessionId;
    setDownloading(attachment.id);
    setError("");
    try {
      const bytes = await downloadLessonAttachment(activityId, attachment.id, sessionId, controller.signal);
      if (!active()) return;
      const url = URL.createObjectURL(bytes);
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = attachment.originalFileName;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (failure) {
      if (active()) setError(failure instanceof ApiError && failure.status === 404
        ? "This attachment is no longer available." : "Could not download the attachment. Try again.");
    } finally {
      request.current = null;
      if (active()) setDownloading(undefined);
    }
  }

  return <>
    <ul className="divide-y">
      {attachments.map((attachment) => (
        <li key={attachment.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
          <div className="min-w-0">
            <p className="break-all text-sm font-medium">{attachment.originalFileName}</p>
            <p className="text-xs text-muted-foreground">{fileSize(attachment.sizeInBytes)}</p>
          </div>
          <div className="flex flex-wrap gap-2">
            <Button type="button" variant="outline" size="sm" disabled={downloading !== undefined}
              aria-label={`Download ${attachment.originalFileName}`} onClick={() => void download(attachment)}>
              {downloading === attachment.id ? "Downloading…" : "Download"}
            </Button>
            {actions?.(attachment)}
          </div>
        </li>
      ))}
    </ul>
    {error && <p className="text-sm text-destructive" role="alert">{error}</p>}
  </>;
}
