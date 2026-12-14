import { useEffect, useState } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { ApiError, getBaseUrl } from "@/lib/api-client";
import { getApiSession } from "@/lib/api-session";
import { localDateTime, utcFromLocalDateTime } from "@/lib/local-date-time";
import { savedCodingDraft, codingManagementApi, type CodingAvailability, type ManagedCoding } from "../api/coding-management-api";
import { CodingSettingsFields } from "../components/coding-settings-fields";

const pending = new Set<string>();
const needsCheck = new Set<string>();

export function InstructorCodingEditor() {
  const { activityId = "" } = useParams();
  const session = getApiSession();
  if (!activityId || !session) return null;
  return <Editor key={session.id + ":" + activityId} id={activityId} sessionId={session.id} accountId={session.user.id} />;
}

function Editor({ id, sessionId, accountId }: { id: string; sessionId: string; accountId: string }) {
  const [context] = useSearchParams();
  const [saved, setSaved] = useState<ManagedCoding | null>(null);
  const [error, setError] = useState("");
  const [read, setRead] = useState(0);
  const scope = JSON.stringify([getBaseUrl(), accountId, id]);
  useEffect(() => {
    const controller = new AbortController();
    const active = () => !controller.signal.aborted && getApiSession()?.id === sessionId;
    if (pending.has(scope)) {
      setError("A save is still finishing. Check the saved problem again shortly.");
      return () => controller.abort();
    }
    setError("");
    codingManagementApi.get(id, sessionId, controller.signal).then((result) => {
      if (!active()) return;
      if (result.id !== id || (context.has("course") && result.courseId !== context.get("course")) ||
          (context.has("module") && result.moduleId !== context.get("module")))
        throw new Error("The saved problem does not match this activity.");
      needsCheck.delete(scope);
      setSaved(result);
    }).catch((failure: unknown) => {
      if (active()) setError(failure instanceof Error ? failure.message : "Could not open this problem.");
    });
    return () => controller.abort();
  }, [id, sessionId, scope, context, read]);

  if (!saved) return <div className="space-y-3">
    <Link to="/instructor/coding-problems">Back to coding problems</Link>
    {error ? <><p role="alert">{error}</p><Button onClick={() => setRead(read + 1)}>Check saved problem</Button></> :
      <p role="status">Loading coding problem…</p>}
  </div>;

  const courseReturn = new URLSearchParams({
    module: saved.moduleId, modulePage: context.get("modulePage") ?? "1", activityPage: context.get("activityPage") ?? "1",
  });
  return <div className="mx-auto max-w-4xl space-y-5">
    <div className="flex flex-wrap gap-4 text-sm">
      <Link className="underline" to="/instructor/coding-problems">Coding problems</Link>
      <Link className="underline" to={"/instructor/courses/" + encodeURIComponent(saved.courseId) + "?" + courseReturn}>Back to module activities</Link>
    </div>
    <ProblemForm key={read} initial={saved} id={id} sessionId={sessionId} scope={scope}
      onCheck={() => { setSaved(null); setRead(read + 1); }} />
  </div>;
}

function ProblemForm({ initial, id, sessionId, scope, onCheck }: {
  initial: ManagedCoding; id: string; sessionId: string; scope: string; onCheck: () => void;
}) {
  const [saved, setSaved] = useState(initial);
  const [draft, setDraft] = useState(() => savedCodingDraft(initial));
  const [opens, setOpens] = useState(() => localDateTime(initial.availableFrom));
  const [closes, setCloses] = useState(() => localDateTime(initial.availableUntil));
  const [cases, setCases] = useState(initial.cases);
  const [pendingWrite, setPendingWrite] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [requireCheck, setRequireCheck] = useState(needsCheck.has(scope));
  const editable = !saved.isPublished && !saved.hasRetainedSubmissions;
  const settingsDirty = JSON.stringify(draft) !== JSON.stringify(savedCodingDraft(saved));
  const opensDirty = opens !== localDateTime(saved.availableFrom);
  const closesDirty = closes !== localDateTime(saved.availableUntil);
  const casesDirty = JSON.stringify(cases) !== JSON.stringify(saved.cases);
  const disabled = pendingWrite || requireCheck;

  async function write(kind: "settings" | "availability" | "cases" | "publication", send: () => Promise<ManagedCoding>) {
    if (pending.has(scope) || needsCheck.has(scope) || getApiSession()?.id !== sessionId) return;
    pending.add(scope);
    needsCheck.add(scope);
    setPendingWrite(true);
    setError("");
    setNotice("");
    try {
      const result = await send();
      if (result.id !== id || !result.revision) throw new Error("The saved response could not be confirmed.");
      needsCheck.delete(scope);
      if (getApiSession()?.id !== sessionId) return;
      setSaved(result);
      if (kind === "settings") setDraft(savedCodingDraft(result));
      if (kind === "availability") {
        setOpens(localDateTime(result.availableFrom));
        setCloses(localDateTime(result.availableUntil));
      }
      if (kind === "cases") setCases(result.cases);
      setNotice(kind === "publication" ? (result.isPublished ? "Problem published." : "Problem unpublished.") :
        kind === "cases" ? "Test cases saved." : kind === "availability" ? "Availability saved." : "Settings saved.");
    } catch (failure) {
      const check = !(failure instanceof ApiError) || [0, 401, 404, 409, 412].includes(failure.status) ||
        (failure instanceof ApiError && failure.status >= 500);
      if (!check) needsCheck.delete(scope);
      if (getApiSession()?.id !== sessionId) return;
      setRequireCheck(check);
      setError(failure instanceof Error ? failure.message : "The save could not be confirmed.");
    } finally {
      pending.delete(scope);
      setPendingWrite(false);
    }
  }

  function saveAvailability() {
    const dates: CodingAvailability = {};
    try {
      if (opensDirty) dates.availableFrom = utcFromLocalDateTime(opens);
      if (closesDirty) dates.availableUntil = utcFromLocalDateTime(closes);
    } catch (failure) {
      setNotice("");
      setError(failure instanceof Error ? failure.message : "Check the availability dates.");
      return;
    }
    void write("availability", () => codingManagementApi.availability(id, dates, saved.revision, sessionId));
  }

  function move(index: number, target: number) {
    const next = [...cases];
    [next[index], next[target]] = [next[target], next[index]];
    setCases(next);
  }

  return <>
    <div className="flex flex-wrap items-center gap-3">
      <h1 className="text-2xl font-semibold">{saved.title}</h1>
      <Badge variant={saved.isPublished ? "success" : "outline"}>{saved.isPublished ? "Published" : "Unpublished"}</Badge>
    </div>
    {!saved.parentsPublished && <p className="text-sm">The course and module must both be published for students to have access.</p>}
    {saved.hasRetainedSubmissions ? <p className="text-sm">Retained submissions make settings and test cases read-only.</p> :
      saved.isPublished && <p className="text-sm">Unpublish this problem to edit settings and test cases.</p>}
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {requireCheck && <div className="space-y-2">
      <p className="text-sm">Check the saved problem before trying another write. This reload discards unsaved edits.</p>
      <Button variant="outline" onClick={onCheck}>Check saved problem</Button>
    </div>}
    <section className="space-y-3 rounded-md border p-4" aria-label="Problem settings">
      <h2 className="font-semibold">Settings</h2>
      <p className="text-sm">{saved.timeLimitMs} ms · {saved.memoryLimitMb} MiB</p>
      <form onSubmit={(event) => {
        event.preventDefault();
        if (draft.languages?.length === 0) return;
        void write("settings", () => codingManagementApi.edit(id, draft, saved.revision, sessionId));
      }}>
        <fieldset disabled={!editable || disabled} className="space-y-3">
          <CodingSettingsFields draft={draft} onChange={setDraft} prefix="coding" />
          <Button type="submit" disabled={!settingsDirty || draft.languages?.length === 0}>Save settings</Button>
        </fieldset>
      </form>
    </section>
    <section className="space-y-3 rounded-md border p-4" aria-labelledby="coding-availability">
      <h2 id="coding-availability" className="font-semibold">Submission availability</h2>
      <p className="text-sm text-muted-foreground">
        Times use your local time zone ({Intl.DateTimeFormat().resolvedOptions().timeZone}). Leave a date blank for no limit on that side.
      </p>
      <form onSubmit={(event) => { event.preventDefault(); saveAvailability(); }}>
        <fieldset disabled={disabled} className="space-y-3">
          <div className="grid gap-3 sm:grid-cols-2">
            <label className="space-y-2 text-sm">
              Opens (optional)
              <Input type="datetime-local" step={1} value={opens} onChange={(event) => setOpens(event.target.value)} />
            </label>
            <label className="space-y-2 text-sm">
              Closes for submissions (optional)
              <Input type="datetime-local" step={1} value={closes} onChange={(event) => setCloses(event.target.value)} />
            </label>
          </div>
          <Button type="submit" disabled={!opensDirty && !closesDirty}>Save availability</Button>
        </fieldset>
      </form>
    </section>
    <section className="space-y-3 rounded-md border p-4" aria-label="Test cases">
      <h2 className="font-semibold">Test cases</h2>
      <p className="text-sm">Up to eight cases, with 16 KiB per input or expected output. Empty strings are allowed. The judge normalizes CRLF line endings, trims leading and trailing whitespace from the full output, then compares the result exactly.</p>
      <fieldset className="space-y-3" disabled={!editable || disabled}>
        {cases.map((test, index) => <div key={test.id ?? "new-" + index} className="space-y-2 rounded-md border p-3">
          <div className="flex flex-wrap items-center gap-2">
            <h3 className="me-auto font-medium">Case {index + 1}</h3>
            <label className="text-sm"><input type="checkbox" checked={test.isVisible}
              onChange={(event) => setCases(cases.map((row, i) => i === index ? { ...row, isVisible: event.target.checked } : row))} /> Visible example</label>
            <Button variant="outline" size="sm" disabled={index === 0} onClick={() => move(index, index - 1)}>Move up</Button>
            <Button variant="outline" size="sm" disabled={index === cases.length - 1} onClick={() => move(index, index + 1)}>Move down</Button>
            <Button variant="outline" size="sm" onClick={() => setCases(cases.filter((_, i) => i !== index))}>Remove case</Button>
          </div>
          <div className="grid gap-2 sm:grid-cols-2">
            <label className="text-sm">Input<Textarea className="font-mono" value={test.input}
              onChange={(event) => setCases(cases.map((row, i) => i === index ? { ...row, input: event.target.value } : row))} /></label>
            <label className="text-sm">Expected output<Textarea className="font-mono" value={test.expectedOutput}
              onChange={(event) => setCases(cases.map((row, i) => i === index ? { ...row, expectedOutput: event.target.value } : row))} /></label>
          </div>
        </div>)}
        <div className="flex gap-2">
          <Button variant="outline" disabled={cases.length >= 8}
            onClick={() => setCases([...cases, { input: "", expectedOutput: "", isVisible: false }])}>Add case</Button>
          <Button disabled={!casesDirty} onClick={() => void write("cases", () =>
            codingManagementApi.cases(id, cases, saved.revision, sessionId))}>Save test cases</Button>
        </div>
      </fieldset>
    </section>
    <section className="space-y-3 rounded-md border p-4" aria-label="Publication">
      <h2 className="font-semibold">Publication</h2>
      {saved.isPublished ? <p className="text-sm">Unpublishing pauses student access. Existing submissions and results are preserved.</p> :
        <p className="text-sm">{settingsDirty || casesDirty ? "Save the current edits before publishing." :
          saved.publicationIssue ?? "The saved problem is ready to publish."}</p>}
      <Button disabled={disabled || (!saved.isPublished && (!!saved.publicationIssue || settingsDirty || casesDirty))}
        onClick={() => void write("publication", () => codingManagementApi.publish(id, !saved.isPublished, saved.revision, sessionId))}>
        {saved.isPublished ? "Unpublish problem" : "Publish problem"}
      </Button>
    </section>
  </>;
}
