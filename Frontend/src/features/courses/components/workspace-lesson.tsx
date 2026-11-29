import { Card, CardContent } from "@/components/ui/card";
import { getLesson } from "@/features/activity/lesson-api";
import { ApiError } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { MarkdownContent } from "@/shared/components/markdown-content";

export function WorkspaceLesson({ activityId }: { activityId: string }) {
  const { data, loading, error, reload } = useApi(async () => {
    try {
      return await getLesson(activityId);
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return null;
      throw error;
    }
  });

  if (loading) return <LoadingState label="Loading lesson..." />;
  if (error) return <ErrorState message={error} onRetry={reload} />;
  if (!data) return <EmptyState message="Lesson content is unavailable." />;

  const markdown = data.info.contentMarkdown;
  if (!markdown.trim()) return <EmptyState message="This lesson has no written content." />;

  return (
    <Card className="pt-4">
      <CardContent className="min-w-0">
        <MarkdownContent markdown={markdown} />
      </CardContent>
    </Card>
  );
}
