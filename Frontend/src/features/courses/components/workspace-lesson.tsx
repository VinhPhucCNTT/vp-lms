import { useSyncExternalStore } from "react";
import { Card, CardContent } from "@/components/ui/card";
import { getLesson } from "@/features/activity/lesson-api";
import { ApiError } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { MarkdownContent } from "@/shared/components/markdown-content";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { LessonAttachmentList } from "./lesson-attachment-list";

export function WorkspaceLesson({ activityId }: { activityId: string }) {
  const sessionId = useSyncExternalStore(subscribeApiSession, () => getApiSession()?.id);
  return sessionId ? <WorkspaceLessonContent key={JSON.stringify([sessionId, activityId])}
    activityId={activityId} sessionId={sessionId} /> : <EmptyState message="Lesson content is unavailable." />;
}

function WorkspaceLessonContent({ activityId, sessionId }: { activityId: string; sessionId: string }) {
  const { data, loading, error, reload } = useApi(async (signal) => {
    try {
      const lesson = await getLesson(activityId, sessionId, signal);
      return getApiSession()?.id === sessionId ? lesson : null;
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  }, [activityId, sessionId]);

  if (loading) return <LoadingState label="Loading lesson..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="Lesson content is unavailable." />;

  const { contentMarkdown: markdown, attachments } = data.info;
  if (!markdown.trim() && !attachments.length) return <EmptyState message="This lesson has no written content." />;

  return (
    <Card className="pt-4">
      <CardContent className="min-w-0 space-y-4">
        {markdown.trim() && <MarkdownContent markdown={markdown} />}
        {attachments.length > 0 && <section aria-label="Lesson attachments">
          <h3 className="font-semibold">Attachments</h3>
          <LessonAttachmentList activityId={activityId} sessionId={sessionId} attachments={attachments} />
        </section>}
      </CardContent>
    </Card>
  );
}
