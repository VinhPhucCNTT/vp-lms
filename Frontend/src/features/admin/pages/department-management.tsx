import { useCallback, useLayoutEffect, useRef, useState, useSyncExternalStore, type FormEvent } from "react";
import { AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription, AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger } from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { useAuth } from "@/features/auth/auth-context";
import { departmentApi, type DepartmentSummary } from "@/features/departments/department-api";
import { ApiError } from "@/lib/api-client";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { PageHeader } from "@/shared/components/page-header";

type Change =
  | { kind: "create"; name: string }
  | { kind: "rename"; id: string; name: string }
  | { kind: "remove"; id: string };

export function DepartmentManagement() {
  const { user } = useAuth();
  const session = useSyncExternalStore(subscribeApiSession, getApiSession);
  return user?.role === "admin" && session?.user.role === "admin" && user.id === session.user.id
    ? <DepartmentDirectory key={session.id} sessionId={session.id} />
    : <p>Sign in as an administrator to manage departments.</p>;
}

function DepartmentDirectory({ sessionId }: { sessionId: string }) {
  const [rows, setRows] = useState<DepartmentSummary[] | null>(null);
  const [name, setName] = useState("");
  const [renameId, setRenameId] = useState<string>();
  const [uncertain, setUncertain] = useState<Change | null>(null);
  const [busy, setBusy] = useState(true);
  const [error, setError] = useState("");
  const [readFailed, setReadFailed] = useState(false);
  const [notice, setNotice] = useState("");
  const operation = useRef<AbortController | null>(null);
  const active = useCallback((request: AbortController) =>
    !request.signal.aborted && getApiSession()?.id === sessionId, [sessionId]);

  const reload = useCallback(async (request: AbortController, check?: Change) => {
    try {
      const items = await departmentApi.list({ signal: request.signal, expectedSessionId: sessionId });
      if (!active(request)) return;
      setRows(items);
      setReadFailed(false);
      if (check) {
        const current = check.kind === "create" ? undefined : items.find((row) => row.id === check.id);
        setNotice(check.kind === "create"
          ? "Review the refreshed list for your submitted name before creating again."
          : current ? `The department is currently saved as “${current.name}”.` : "The department is absent from the refreshed list.");
        if (check.kind === "rename" && !current) setRenameId(undefined);
        setUncertain(null);
      }
    } catch {
      if (active(request)) setReadFailed(true);
    }
  }, [active, sessionId]);

  const runRead = useCallback(async (check?: Change) => {
    if (operation.current || getApiSession()?.id !== sessionId) return;
    const request = new AbortController();
    operation.current = request;
    setBusy(true);
    setError("");
    try {
      await reload(request, check);
    } finally {
      if (operation.current === request) operation.current = null;
      if (active(request)) setBusy(false);
    }
  }, [active, reload, sessionId]);

  useLayoutEffect(() => {
    void runRead();
    return () => {
      operation.current?.abort();
      operation.current = null;
    };
  }, [runRead]);

  async function mutate(change: Change) {
    if (operation.current || readFailed || uncertain || getApiSession()?.id !== sessionId) return;
    const request = new AbortController();
    operation.current = request;
    const context = { signal: request.signal, expectedSessionId: sessionId };
    setBusy(true);
    setError("");
    setNotice("");
    try {
      if (change.kind === "remove") {
        await departmentApi.remove(change.id, context);
      } else {
        const saved = await (change.kind === "create"
          ? departmentApi.create(change.name, context)
          : departmentApi.rename(change.id, change.name, context));
        if (typeof saved?.name !== "string" || typeof saved?.id !== "string" ||
            (change.kind === "rename" && saved.id !== change.id)) throw new Error("Unconfirmed department.");
      }
      if (!active(request)) return;
      setNotice(change.kind === "remove" ? "Department removed." : "Department saved.");
      if (change.kind !== "remove" || renameId === change.id) {
        setName("");
        setRenameId(undefined);
      }
      await reload(request);
    } catch (failure) {
      if (!active(request)) return;
      if (!(failure instanceof ApiError) || failure.status === 0 || failure.status >= 500) {
        setUncertain(change);
        setError("The change may have been saved. Check the stored departments before making another change.");
      } else {
        setError(failure.message);
        if (failure.status === 404) await reload(request);
      }
    } finally {
      if (operation.current === request) operation.current = null;
      if (active(request)) setBusy(false);
    }
  }

  function save(event: FormEvent) {
    event.preventDefault();
    const trimmed = name.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
    if (!trimmed || [...trimmed].length > 200 || /\p{Cc}/u.test(name)) {
      setError("Enter a department name of 1 to 200 characters without control characters.");
      return;
    }
    // Send the original input so the server applies the authoritative normalization.
    void mutate(renameId ? { kind: "rename", id: renameId, name } : { kind: "create", name });
  }

  const blocked = busy || readFailed || !!uncertain;
  return (
    <div className="space-y-6">
      <PageHeader title="Departments" breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: "Departments" }]} />
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      {readFailed && <ErrorState message="Could not load the current department list." onRetry={() => void runRead(uncertain ?? undefined)} />}
      {uncertain && !readFailed && <Button type="button" variant="outline" disabled={busy} onClick={() => void runRead(uncertain)}>Check saved departments</Button>}
      {!rows && busy && <LoadingState label="Loading departments…" />}
      {rows && <>
        <Card className="max-w-xl">
          <CardContent>
            <form onSubmit={save} className="space-y-3">
              <Label htmlFor="department-name">{renameId ? "New department name" : "Department name"}</Label>
              <Input id="department-name" required value={name} onChange={(event) => setName(event.target.value)} disabled={blocked} />
              <div className="flex flex-wrap gap-2">
                <Button type="submit" disabled={blocked}>{renameId ? "Save name" : "Create department"}</Button>
                {renameId && <Button type="button" variant="outline" disabled={blocked} onClick={() => { setRenameId(undefined); setName(""); }}>Cancel rename</Button>}
              </div>
            </form>
          </CardContent>
        </Card>
        {rows.length === 0 ? <EmptyState message="No departments yet." /> : (
          <ul className="max-w-3xl divide-y rounded-md border">
            {rows.map((row) => <li key={row.id} className="flex flex-wrap items-center justify-between gap-3 px-4 py-3">
              <span className="min-w-0 break-words font-medium">{row.name}</span>
              <div className="flex flex-wrap gap-2">
                <Button size="sm" variant="outline" disabled={blocked} aria-label={`Rename ${row.name}`}
                  onClick={() => { setRenameId(row.id); setName(row.name); setError(""); }}>Rename</Button>
                <AlertDialog>
                  <AlertDialogTrigger asChild><Button size="sm" variant="outline" disabled={blocked} aria-label={`Remove ${row.name}`}>Remove</Button></AlertDialogTrigger>
                  <AlertDialogContent>
                    <AlertDialogHeader>
                      <AlertDialogTitle>Remove {row.name}?</AlertDialogTitle>
                      <AlertDialogDescription>A department can be removed only when no course still references it.</AlertDialogDescription>
                    </AlertDialogHeader>
                    <AlertDialogFooter>
                      <AlertDialogCancel>Cancel</AlertDialogCancel>
                      <AlertDialogAction onClick={() => void mutate({ kind: "remove", id: row.id })}>Remove department</AlertDialogAction>
                    </AlertDialogFooter>
                  </AlertDialogContent>
                </AlertDialog>
              </div>
            </li>)}
          </ul>
        )}
      </>}
    </div>
  );
}
