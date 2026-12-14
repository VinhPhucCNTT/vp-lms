import { useCallback, useId, useState, type FormEvent } from "react";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ErrorState, LoadingState } from "@/shared/components/api-states";
import { questionBankApi } from "../question-bank-api";
import { useQuestionBankWorkspace } from "../use-question-bank-workspace";
import { questionTypeLabels, type AuthoringType, type CopyQuestionsInput, type ManagedQuestionGroup } from "../assessment-question-management-api";
import { readAuthoringPoints } from "./assessment-question-form";
import { BankPagination } from "./question-bank-controls";

export function AssessmentBankCopyDialog({ sessionId, grouped, groups, limit, disabled, onClose, onCopy }: {
  sessionId: string; grouped: boolean; groups: ManagedQuestionGroup[]; limit: number; disabled: boolean;
  onClose: () => void; onCopy: (input: CopyQuestionsInput) => void;
}) {
  const field = useId();
  const [bankPage, setBankPage] = useState(1);
  const [bank, setBank] = useState<{ id: string; name: string } | null>(null);
  const [groupId, setGroupId] = useState("");
  const [points, setPoints] = useState("1");
  const [error, setError] = useState("");
  const loadBanks = useCallback((signal: AbortSignal) => questionBankApi.list(bankPage, sessionId, signal), [bankPage, sessionId]);
  const banks = useQuestionBankWorkspace({ id: sessionId, key: sessionId }, loadBanks);

  function submit(event: FormEvent, ids: string[]) {
    event.preventDefault();
    if (disabled || !bank || !ids.length || ids.length > limit) return;
    try {
      const localPoints = readAuthoringPoints(points);
      if (grouped && !groups.some(group => group.id === groupId)) throw new Error("Select a destination group.");
      onCopy({ bankId: bank.id, questionIds: ids, points: localPoints, groupId: grouped ? groupId : null });
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Check the copy selection.");
    }
  }

  return <Dialog open onOpenChange={open => { if (!open) onClose(); }}>
    <DialogContent className="max-h-[85vh] overflow-y-auto sm:max-w-2xl">
      <DialogHeader>
        <DialogTitle>Copy questions from a bank</DialogTitle>
        <DialogDescription>Choose an owned bank and up to {limit} questions. Copies are saved in this assessment.</DialogDescription>
      </DialogHeader>
      {!bank && <>
        {banks.state.kind === "loading" && <LoadingState label="Loading question banks..." />}
        {banks.state.kind === "error" && <ErrorState message="Could not load question banks." onRetry={banks.reload} />}
        {banks.state.kind === "ready" && <>
          {banks.state.value.data.length === 0 && <p className="text-sm text-muted-foreground">No question banks on this page.</p>}
          <ul className="space-y-2">
            {banks.state.value.data.map(row => <li key={row.id}>
              <Button type="button" variant="outline" className="h-auto w-full justify-between gap-3 whitespace-normal text-left"
                disabled={disabled} onClick={() => setBank(row)}>
                <span>{row.name}{row.courseTitle && <span className="block text-xs text-muted-foreground">{row.courseTitle}</span>}</span>
                <span>{row.questionCount} questions</span>
              </Button>
            </li>)}
          </ul>
          <BankPagination {...banks.state.value} label="Question bank pages" disabled={disabled}
            onPage={page => { setBankPage(page); banks.reload(); }} />
        </>}
        <DialogFooter><Button type="button" variant="outline" onClick={onClose}>Cancel</Button></DialogFooter>
      </>}
      {bank && <BankQuestionSelection key={bank.id} bankId={bank.id} sessionId={sessionId} limit={limit}
        disabled={disabled} onSubmit={submit} onBack={() => { setError(""); setBank(null); }}>
        {grouped && <div className="space-y-1">
          <Label htmlFor={field + "-group"}>Destination group</Label>
          <select id={field + "-group"} value={groupId} onChange={event => setGroupId(event.target.value)}
            className="block min-h-9 rounded-md border bg-background px-3 text-sm">
            <option value="">Choose a group</option>
            {groups.map((group, index) => <option key={group.id} value={group.id}>
              Group {index + 1} · {group.pointsPerQuestion} points per draw
            </option>)}
          </select>
        </div>}
        <div className="space-y-1">
          <Label htmlFor={field + "-points"}>{grouped ? "Local points per copy" : "Points per copy"}</Label>
          <Input className="w-32" id={field + "-points"} inputMode="decimal" value={points}
            onChange={event => setPoints(event.target.value)} />
        </div>
        {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      </BankQuestionSelection>}
    </DialogContent>
  </Dialog>;
}

function BankQuestionSelection({ bankId, sessionId, limit, disabled, children, onSubmit, onBack }: {
  bankId: string; sessionId: string; limit: number; disabled: boolean; children: React.ReactNode;
  onSubmit: (event: FormEvent, ids: string[]) => void; onBack: () => void;
}) {
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<string[]>([]);
  const load = useCallback((signal: AbortSignal) => questionBankApi.questions(bankId, page, sessionId, signal),
    [bankId, page, sessionId]);
  const workspace = useQuestionBankWorkspace({ id: sessionId, key: sessionId }, load);
  return <form className="space-y-3" onSubmit={event => onSubmit(event, selected)}>
    <fieldset disabled={disabled} className="space-y-3">
      {workspace.state.kind === "loading" && <LoadingState label="Loading bank questions..." />}
      {workspace.state.kind === "error" && <ErrorState message={workspace.state.unavailable ? "This bank is unavailable." :
        "Could not load bank questions."} onRetry={workspace.reload} />}
      {workspace.state.kind === "ready" && <>
        {workspace.state.value.data.length === 0 && <p className="text-sm text-muted-foreground">No bank questions on this page.</p>}
        <ul className="max-h-64 space-y-1 overflow-y-auto">
          {workspace.state.value.data.map(row => <li key={row.id}>
            <label className="flex items-start gap-3 rounded-md border p-2 text-sm">
              <input type="checkbox" className="mt-1" checked={selected.includes(row.id)}
                disabled={!row.content || (!selected.includes(row.id) && selected.length >= limit)}
                onChange={event => setSelected(current => event.target.checked ? [...current, row.id] : current.filter(id => id !== row.id))} />
              <span className="min-w-0 break-words">{row.prompt}
                <span className="block text-xs text-muted-foreground">
                  {row.contentIssue ?? (questionTypeLabels[row.type as AuthoringType] ?? row.type)}
                </span>
              </span>
            </label>
          </li>)}
        </ul>
        <BankPagination {...workspace.state.value} label="Bank question pages"
          onPage={next => { setPage(next); workspace.reload(); }} />
      </>}
      <p className="text-sm text-muted-foreground" role="status">{selected.length} of {limit} selected</p>
      {children}
    </fieldset>
    <DialogFooter>
      <Button type="button" variant="outline" onClick={onBack}>Choose another bank</Button>
      <Button type="submit" disabled={disabled || workspace.state.kind !== "ready" || selected.length === 0}>Copy selected questions</Button>
    </DialogFooter>
  </form>;
}
