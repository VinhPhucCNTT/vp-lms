import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { getApiSession } from "@/lib/api-session";
import { codingEditorPath, codingManagementApi } from "../api/coding-management-api";

export function InstructorCodingProblems() {
  const session = getApiSession();
  return session ? <OwnedCatalog key={session.id} sessionId={session.id} /> : null;
}

function OwnedCatalog({ sessionId }: { sessionId: string }) {
  const [page, setPage] = useState(1);
  const [retry, setRetry] = useState(0);
  const [result, setResult] = useState<Awaited<ReturnType<typeof codingManagementApi.list>> | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    const active = () => !controller.signal.aborted && getApiSession()?.id === sessionId;
    setError("");
    codingManagementApi.list(page, sessionId, controller.signal).then((response) => {
      if (active()) setResult(response);
    }).catch((failure: unknown) => {
      if (active()) setError(failure instanceof Error ? failure.message : "Could not load coding problems.");
    });
    return () => controller.abort();
  }, [page, retry, sessionId]);

  const current = result?.pageNumber === page && !error ? result : null;
  const pages = Math.max(1, Math.ceil((current?.maxCount ?? 0) / (current?.pageSize ?? 10)));
  return <div className="space-y-5">
    <h1 className="text-2xl font-semibold">Coding Problems</h1>
    <p className="text-sm text-muted-foreground">Create problems from the Activities panel in an owned module.</p>
    {error && <div role="alert" className="space-y-2"><p>{error}</p><Button onClick={() => setRetry(retry + 1)}>Retry</Button></div>}
    {!current && !error && <p role="status">Loading coding problems…</p>}
    {current?.data.length === 0 && <p>No coding problems on this page.</p>}
    <ul className="divide-y rounded-md border empty:hidden">
      {current?.data.map((row) => <li key={row.id} className="flex flex-wrap items-center gap-3 p-4">
        <div className="min-w-40 flex-1">
          <p className="font-medium">{row.title}</p>
          <p className="text-sm text-muted-foreground">{row.courseTitle} · {row.moduleTitle} · {row.difficulty}</p>
        </div>
        <Badge variant={row.isPublished ? "success" : "outline"}>{row.isPublished ? "Published" : "Unpublished"}</Badge>
        <Button asChild variant="outline"><Link to={codingEditorPath(row.id)}>Open problem</Link></Button>
      </li>)}
    </ul>
    {(page > 1 || pages > 1) && <nav className="flex items-center gap-3" aria-label="Coding problem pages">
      <Button variant="outline" disabled={page <= 1} onClick={() => setPage(page - 1)}>Previous</Button>
      <span className="text-sm">Page {page}</span>
      <Button variant="outline" disabled={!current || page >= pages} onClick={() => setPage(page + 1)}>Next</Button>
    </nav>}
  </div>;
}
