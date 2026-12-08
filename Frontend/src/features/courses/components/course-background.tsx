import { useState } from "react";
import { getBaseUrl } from "@/lib/api-client";

export function CourseBackground({ fileId, className }: { fileId: string; className: string }) {
  const [failedId, setFailedId] = useState<string | null>(null);
  return failedId === fileId ? null : (
    <img alt="" className={className} src={`${getBaseUrl()}/api/file/${encodeURIComponent(fileId)}`}
      onError={() => setFailedId(fileId)} />
  );
}
