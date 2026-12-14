import { useLayoutEffect, useState } from "react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import {
  contentMatches, inputFromQuestion, questionMatches, questionTypeLabels, type AuthoringType, type ManagedQuestion, type ManagedQuestionGroup,
  type QuestionChange, type QuestionContent, type QuestionInput, type QuestionSnapshot,
} from "../assessment-question-management-api";
import { AssessmentQuestionForm } from "./assessment-question-form";
import { AssessmentBankCopyDialog } from "./assessment-bank-copy-dialog";
import { AssessmentGroupForm } from "./assessment-group-form";

export type PendingQuestionChange = QuestionChange | "payloadUnavailable" | null;
type Form = { key: number; initial?: QuestionInput; target?: { row: ManagedQuestion; base: QuestionInput | null; revision: string } };
type GroupAction = Extract<QuestionChange, { kind: "removeGroup" | "ungroup" }>;
const reasonText = {
  attemptHistory: "Questions are permanently read-only because this assessment has attempt history.",
  published: "Questions are read-only while this assessment is published.",
};

function typeLabel(type: string) {
  return Object.hasOwn(questionTypeLabels, type) ? questionTypeLabels[type as AuthoringType] : type;
}

function GradingContent({ content }: { content: QuestionContent }) {
  if ("options" in content) return <ul className="list-disc space-y-1 pl-5">
    {content.options.map((option, index) => <li key={option.id ?? index} className="whitespace-pre-wrap break-words">
      {option.text} {option.isCorrect && <Badge variant="outline">Correct</Badge>}
    </li>)}
  </ul>;
  if ("acceptedAnswers" in content) return <div className="space-y-1">
    <p>{content.isCaseSensitive ? "Case-sensitive" : "Case-insensitive"}</p>
    <ul className="list-disc pl-5">{content.acceptedAnswers.map((answer, index) =>
      <li key={index} className="whitespace-pre-wrap break-words">{answer}</li>)}</ul>
  </div>;
  return <p>Correct answer: {content.correctAnswer ? "True" : "False"}</p>;
}

function EditRecovery({ saved, change, onReview }: {
  saved: QuestionInput; change: Extract<QuestionChange, { kind: "edit" }> & { base: QuestionInput }; onReview?: (input: QuestionInput) => void;
}) {
  const { base, input } = change;
  const promptChanged = input.prompt !== base.prompt;
  const pointsChanged = input.points !== base.points;
  const sameKey = (a: QuestionInput, b: QuestionInput) => a.type === b.type && contentMatches(a.content, b.content);
  const gradingChanged = !sameKey(input, base);
  const promptConflict = promptChanged && saved.prompt !== base.prompt && saved.prompt !== input.prompt;
  const pointsConflict = pointsChanged && saved.points !== base.points && saved.points !== input.points;
  const gradingConflict = gradingChanged && !sameKey(saved, base) && !sameKey(saved, input);
  const hasConflict = promptConflict || pointsConflict || gradingConflict;

  function review(keepOverlaps: boolean) {
    const keepKey = gradingChanged && (!gradingConflict || keepOverlaps) && !sameKey(saved, input);
    const grading = keepKey ? input : saved;
    const savedIds = grading.type === saved.type && "options" in saved.content
      ? saved.content.options.map(option => option.id) : [];
    const content = "options" in grading.content
      ? { options: grading.content.options.map(({ id, text, isCorrect }) =>
          ({ id: savedIds.includes(id) ? id : undefined, text, isCorrect })) } : grading.content;
    onReview?.({
      type: grading.type,
      content,
      prompt: promptChanged && (!promptConflict || keepOverlaps) ? input.prompt : saved.prompt,
      points: pointsChanged && (!pointsConflict || keepOverlaps) ? input.points : saved.points,
    });
  }

  return <div className="space-y-3">
    {hasConflict && <p>The saved question and your edit changed the same fields.</p>}
    {promptConflict && <div className="space-y-1">
      <p className="whitespace-pre-wrap break-words"><strong>Saved prompt</strong> {saved.prompt}</p>
      <p className="whitespace-pre-wrap break-words"><strong>Your prompt</strong> {input.prompt}</p>
    </div>}
    {pointsConflict && <p><strong>Saved points</strong> {saved.points} <strong>Your points</strong> {input.points}</p>}
    {gradingConflict && <div className="grid gap-3 sm:grid-cols-2">
      <div><p className="font-medium">Saved grading key · {typeLabel(saved.type)}</p><GradingContent content={saved.content} /></div>
      <div><p className="font-medium">Your grading key · {typeLabel(input.type)}</p><GradingContent content={input.content} /></div>
    </div>}
    {onReview && <div className="flex flex-wrap gap-2">
      <Button type="button" variant="outline" onClick={() => review(true)}>
        {hasConflict ? "Keep my values for conflicts" : "Review my edit"}
      </Button>
      {hasConflict && <Button type="button" variant="outline" onClick={() => review(false)}>Use saved values for conflicts</Button>}
    </div>}
  </div>;
}

export function AssessmentQuestionsPanel({ snapshot, pending, disabled, busy, notice, error, sessionId, onWrite, onDismiss, onRefresh, onDraftOpenChange }: {
  snapshot: QuestionSnapshot; pending: PendingQuestionChange; disabled: boolean; busy: boolean; notice: string; error: string; sessionId: string;
  onWrite: (change: QuestionChange, retry?: boolean) => Promise<boolean>; onDismiss: () => void; onRefresh: () => void;
  onDraftOpenChange: (open: boolean) => void;
}) {
  const { questions, settings, readOnlyReasons, isGrouped } = snapshot;
  const groups = snapshot.groups.filter(group => !group.isDeleted);
  const [form, setForm] = useState<Form | null>(null);
  const [formKey, setFormKey] = useState(0);
  const [remove, setRemove] = useState<{ row: ManagedQuestion; revision: string } | null>(null);
  const [groupForm, setGroupForm] = useState<{ group: ManagedQuestionGroup | null; revision: string } | null>(null);
  const [groupAction, setGroupAction] = useState<GroupAction | null>(null);
  const [newQuestionGroup, setNewQuestionGroup] = useState("");
  const [copyRevision, setCopyRevision] = useState<string | null>(null);
  const canChange = !disabled && !busy && readOnlyReasons.length === 0;
  const canStart = canChange && pending === null;
  const draftOpen = form !== null || groupForm !== null || groupAction !== null || copyRevision !== null || remove !== null;
  const rowControls = canStart && !draftOpen;

  useLayoutEffect(() => { onDraftOpenChange(draftOpen); }, [draftOpen, onDraftOpenChange]);

  function openForm(initial?: QuestionInput, target?: Form["target"]) {
    setFormKey(value => value + 1);
    setForm({ key: formKey + 1, initial, target });
    setNewQuestionGroup("");
  }

  function edit(row: ManagedQuestion, initial?: QuestionInput) {
    openForm(initial, { row, base: inputFromQuestion(row), revision: settings.revision });
  }

  function confirmRemoval(row: ManagedQuestion) {
    setRemove({ row, revision: settings.revision });
  }

  const candidateIds = pending && pending !== "payloadUnavailable" && pending.kind === "create"
    ? questions.filter(row => !pending.previousIds.includes(row.id) && row.groupId === (pending.groupId ?? null) &&
      questionMatches(row, pending.input)).map(row => row.id)
    : [];
  const target = pending && pending !== "payloadUnavailable" && (pending.kind === "remove" || pending.kind === "edit" || pending.kind === "reorder")
    ? questions.find(row => row.id === (pending.kind === "remove" ? pending.row.id : pending.id)) : undefined;
  const editSaved = pending && pending !== "payloadUnavailable" && pending.kind === "edit" && target ? inputFromQuestion(target) : null;
  const editMatches = pending && pending !== "payloadUnavailable" && pending.kind === "edit" && target && questionMatches(target, pending.input);
  const reorderMatches = pending && pending !== "payloadUnavailable" && pending.kind === "reorder" && target &&
    questions[questions.indexOf(target) + (pending.direction === "up" ? 1 : -1)]?.id === pending.neighbor;

  return <section aria-labelledby="assessment-questions-heading" className="space-y-4 border-t pt-5">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <h2 id="assessment-questions-heading" className="text-xl font-semibold">Questions</h2>
        <p className="text-sm text-muted-foreground">
          {snapshot.liveQuestionCount} {isGrouped ? "candidates" : snapshot.liveQuestionCount === 1 ? "question" : "questions"}
          {isGrouped && (snapshot.participationQuestionCount === null ? " · Draw plan incomplete or invalid" :
            ` · ${snapshot.participationQuestionCount} questions per attempt`)}
          {" · "}{snapshot.availablePoints === null ? "Available points unavailable" : `${snapshot.availablePoints} available points`}
        </p>
      </div>
      <div className="flex flex-wrap gap-2">
        <Button type="button" disabled={!rowControls || questions.length >= 100} onClick={() => openForm()}>Add question</Button>
        <Button type="button" variant="outline" disabled={!rowControls || questions.length >= 100 || (isGrouped && groups.length === 0)}
          onClick={() => setCopyRevision(settings.revision)}>Copy from bank</Button>
      </div>
    </div>
    {readOnlyReasons.map(reason => <p key={reason} className="text-sm text-muted-foreground">{reasonText[reason]}</p>)}
    {readOnlyReasons.length === 0 && questions.length >= 100 && <p className="text-sm text-muted-foreground">
      This assessment has reached the 100-question limit.
    </p>}
    {snapshot.selectionIssue && <p className="text-sm text-muted-foreground">
      {snapshot.publicationIssue?.message ?? "The stored question set does not have a valid participation plan."}
    </p>}
    {(isGrouped || readOnlyReasons.length === 0) && <div className="space-y-3 rounded-lg border p-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-medium">Question groups</h3>
        <div className="flex flex-wrap gap-2">
          <Button type="button" variant="outline" size="sm" disabled={!rowControls || groups.length >= 100}
            onClick={() => setGroupForm({ group: null, revision: settings.revision })}>Add group</Button>
          {isGrouped && <Button type="button" variant="outline" size="sm" disabled={!rowControls}
            onClick={() => setGroupAction({ kind: "ungroup", revision: settings.revision })}>Use ungrouped questions</Button>}
        </div>
      </div>
      {!isGrouped && <p className="text-sm text-muted-foreground">Adding a group leaves existing questions unassigned until you choose a group for each one.</p>}
      {isGrouped && <p className="text-sm text-muted-foreground">
        {questions.filter(row => !groups.some(group => group.id === row.groupId)).length} candidates without a live group
      </p>}
      {groups.length > 0 && <ol aria-label="Question groups" className="space-y-2">
        {groups.map((group, index) => <li key={group.id} className="flex flex-wrap items-center justify-between gap-2 rounded-md border p-2 text-sm">
          <div>
            <p className="font-medium">Group {index + 1}</p>
            <p>{group.candidateCount} candidates · Draw {group.drawCount} · {group.pointsPerQuestion} points per draw</p>
            {group.candidateCount < group.drawCount && <p className="text-destructive">Needs {group.drawCount - group.candidateCount} more candidates.</p>}
          </div>
          {readOnlyReasons.length === 0 && <div className="flex flex-wrap gap-1">
            <Button type="button" variant="outline" size="sm" disabled={!rowControls}
              onClick={() => setGroupForm({ group, revision: settings.revision })}>Edit<span className="sr-only"> group {index + 1}</span></Button>
            {(["up", "down"] as const).map(direction => {
              const neighbor = groups[index + (direction === "up" ? -1 : 1)];
              return <Button type="button" variant="ghost" size="sm" key={direction} disabled={!rowControls || !neighbor}
                aria-label={`Move group ${index + 1} ${direction}`}
                onClick={() => { if (neighbor) void onWrite({ kind: "reorderGroup", id: group.id, neighbor: neighbor.id, revision: settings.revision }); }}>
                {direction === "up" ? "Up" : "Down"}
              </Button>;
            })}
            {groups.length > 1 && <Button type="button" variant="ghost" size="sm" disabled={!rowControls}
              onClick={() => setGroupAction({ kind: "removeGroup", id: group.id, revision: settings.revision })}>
              Remove<span className="sr-only"> group {index + 1}</span>
            </Button>}
          </div>}
        </li>)}
      </ol>}
      {groupForm && <div hidden={pending !== null}>
        <AssessmentGroupForm initial={groupForm.group} disabled={!canStart} onCancel={() => setGroupForm(null)}
          onSave={input => {
            const { group, revision } = groupForm;
            void onWrite(group ? { kind: "editGroup", id: group.id, input, revision } : { kind: "createGroup", input, revision })
              .then(saved => { if (saved) setGroupForm(null); });
          }} />
      </div>}
    </div>}
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
    {notice && <p role="status" className="text-sm">{notice}</p>}
    {pending !== null && !busy && <div role="region" aria-label="Question recovery" className="space-y-3 rounded-lg border p-4 text-sm">
      {pending === "payloadUnavailable" && <p>A question change was pending. Its original draft is no longer available. Review the saved list before continuing.</p>}
      {pending !== "payloadUnavailable" && pending.kind === "create" && <>
        <p>The original creation is unconfirmed. Review the saved list before starting a separate creation.</p>
        <details className="space-y-1">
          <summary className="cursor-pointer font-medium">Original submitted question</summary>
          <p className="whitespace-pre-wrap break-words">{pending.input.prompt} · {pending.input.points} points</p>
          <GradingContent content={pending.input.content} />
        </details>
        {candidateIds.length > 0 && <p>
          Matching saved {candidateIds.length === 1 ? "question" : "questions"} at {candidateIds.length === 1 ? "position" : "positions"}{" "}
          {candidateIds.map(id => questions.findIndex(row => row.id === id) + 1).join(", ")}. The original request cannot be identified from the list.
        </p>}
        {canChange && settings.revision === pending.revision && <Button type="button" variant="outline"
          onClick={() => { void onWrite(pending, true).then(saved => { if (saved) setForm(null); }); }}>Retry original creation</Button>}
      </>}
      {pending !== "payloadUnavailable" && pending.kind === "edit" && <>
        {editMatches && <p>The saved question currently matches your edit.</p>}
        {!editMatches && editSaved && pending.base && target && <EditRecovery saved={editSaved} change={{ ...pending, base: pending.base }}
          onReview={canChange ? input => { onDismiss(); edit(target, input); } : undefined} />}
        {!editMatches && (!editSaved || !pending.base) && <div>
          <p>Review your submitted values against the saved question.</p>
          <p className="whitespace-pre-wrap break-words">{pending.input.prompt} · {pending.input.points} points</p>
          <GradingContent content={pending.input.content} />
        </div>}
      </>}
      {pending !== "payloadUnavailable" && pending.kind === "remove" && (target ? <div className="space-y-2">
        <p className="whitespace-pre-wrap break-words"><strong>Current removal target</strong> {target.prompt} · {target.points} points</p>
        {target.prompt !== pending.row.prompt && <p className="whitespace-pre-wrap break-words"><strong>Original prompt</strong> {pending.row.prompt}</p>}
        {canChange && <Button type="button" variant="outline" onClick={() => {
          onDismiss(); confirmRemoval(target);
        }}>Review removal again</Button>}
      </div> : <p>The target is absent from the current list.</p>)}
      {pending !== "payloadUnavailable" && pending.kind === "reorder" && <p>
        {reorderMatches ? "The two questions are currently in the requested order." :
          "The previous move is unconfirmed. Review the current neighbors and choose a move again if needed."}
      </p>}
      {pending !== "payloadUnavailable" && pending.kind === "copy" && <>
        <p>Review the saved list before starting a separate copy. The original selection has {pending.input.questionIds.length} questions.</p>
        {canChange && settings.revision === pending.revision && <Button type="button" variant="outline"
          onClick={() => void onWrite(pending, true)}>Retry original copy</Button>}
      </>}
      {pending !== "payloadUnavailable" && ["createGroup", "editGroup", "removeGroup", "reorderGroup", "membership", "ungroup"].includes(pending.kind) &&
        <p>Review the saved groups and memberships before making another change.</p>}
      <div className="flex flex-wrap gap-2">
        <Button type="button" variant="outline" disabled={disabled} onClick={onRefresh}>Check saved questions</Button>
        {pending !== "payloadUnavailable" && pending.kind === "create" && canChange &&
          <Button type="button" variant="outline" onClick={() => {
            onDismiss();
            openForm(pending.input);
          }}>Keep draft for a new creation</Button>}
        <Button type="button" variant="ghost" disabled={disabled} onClick={() => {
          onDismiss();
          setForm(null);
          setGroupForm(null);
        }}>{pending !== "payloadUnavailable" && pending.kind === "create"
          ? "Dismiss unresolved creation" : "Finish reviewing"}</Button>
      </div>
    </div>}
    {form && <div hidden={pending !== null}><AssessmentQuestionForm key={form.key} initial={form.initial} editing={!!form.target}
      defaultPrompt={form.target?.row.prompt} defaultPoints={form.target?.row.points} grouped={isGrouped}
      grouping={isGrouped && !form.target && <div className="space-y-2">
        <Label htmlFor="new-assessment-question-group">Question group</Label>
        <select id="new-assessment-question-group" className="block min-h-9 rounded-md border bg-background px-3 text-sm"
          value={newQuestionGroup} onChange={event => setNewQuestionGroup(event.target.value)}>
          <option value="">Unassigned</option>
          {groups.map((group, index) => <option key={group.id} value={group.id}>Group {index + 1}</option>)}
        </select>
      </div>}
      disabled={!canStart} onCancel={() => setForm(null)} onSave={input => {
        if (!canStart) return;
        const edit = form.target;
        const current = edit && questions.find(row => row.id === edit.row.id);
        // The base comes from an owner snapshot, including all persisted option IDs.
        const change: QuestionChange = edit
          ? { kind: "edit", id: edit.row.id, base: edit.base, input,
              revision: current && edit.base && questionMatches(current, edit.base) ? settings.revision : edit.revision }
          : { kind: "create", revision: settings.revision, input, previousIds: questions.map(row => row.id), groupId: newQuestionGroup || null };
        void onWrite(change).then(saved => { if (saved) setForm(null); });
      }} /></div>}
    {questions.length === 0 ? <p className="rounded-lg border border-dashed p-4 text-sm text-muted-foreground">No saved questions yet.</p> :
      <ol aria-label="Saved questions" className="space-y-3">
        {questions.map((row, index) => {
          const input = inputFromQuestion(row);
          const groupIndex = groups.findIndex(group => group.id === row.groupId);
          return <li key={row.id} className="space-y-2 rounded-lg border p-3">
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-medium">Question {index + 1}</span>
              <Badge variant="outline">{typeLabel(row.type)}</Badge>
              <Badge variant="outline">{row.points} {isGrouped ? "local points" : "points"}</Badge>
              {row.bankLinked && <Badge variant="outline">Bank copy</Badge>}
              {isGrouped && <Badge variant="outline">{groupIndex >= 0 ? `Group ${groupIndex + 1} · ${groups[groupIndex].pointsPerQuestion} points per draw`
                : row.groupId ? "Unavailable group" : "Unassigned"}</Badge>}
            </div>
            <p className="whitespace-pre-wrap break-words">{row.prompt || "No saved prompt."}</p>
            {row.content ? <details className="space-y-1 text-sm">
              <summary className="cursor-pointer font-medium">Grading key</summary>
              <GradingContent content={row.content} />
            </details> : <p className="text-sm text-muted-foreground">Unsupported or invalid grading content.</p>}
            {readOnlyReasons.length === 0 && <div className="flex flex-wrap gap-2">
              <Button type="button" variant="outline" size="sm" disabled={!rowControls}
                onClick={() => edit(row, input ?? undefined)}>{input ? "Edit" : "Replace grading content"}<span className="sr-only"> question {index + 1}</span></Button>
              {isGrouped && groups.length > 0 && <select aria-label={`Group for question ${index + 1}`}
                className="rounded-md border bg-background px-2 text-sm" disabled={!rowControls}
                value={groupIndex >= 0 ? row.groupId ?? "" : row.groupId ? "unavailable" : ""}
                onChange={event => void onWrite({ kind: "membership", revision: settings.revision,
                  questionIds: [row.id], groupId: event.target.value || null })}>
                <option value="">Unassigned</option>
                {row.groupId && groupIndex < 0 && <option value="unavailable" disabled>Unavailable group</option>}
                {groups.map((group, index) => <option key={group.id} value={group.id}>Group {index + 1}</option>)}
              </select>}
              {(["up", "down"] as const).map(direction => {
                const neighbor = questions[index + (direction === "up" ? -1 : 1)];
                return <Button type="button" variant="ghost" size="sm" key={direction} disabled={!rowControls || !neighbor}
                  aria-label={`Move question ${index + 1} ${direction}`} onClick={() => {
                    if (neighbor) void onWrite({ kind: "reorder", revision: settings.revision, id: row.id, neighbor: neighbor.id, direction });
                  }}>{direction === "up" ? "Up" : "Down"}</Button>;
              })}
              <Button type="button" variant="ghost" size="sm" disabled={!rowControls} onClick={() => confirmRemoval(row)}>
                Remove<span className="sr-only"> question {index + 1}</span>
              </Button>
            </div>}
          </li>;
        })}
      </ol>}
    <AlertDialog open={remove !== null && !disabled} onOpenChange={open => { if (!open) setRemove(null); }}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>Remove question?</AlertDialogTitle>
          <AlertDialogDescription className="whitespace-pre-wrap break-words">
            {remove?.row.prompt || "This question"} will be removed from the assessment.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction disabled={!canStart} onClick={() => {
            if (remove) void onWrite({ kind: "remove", ...remove });
          }}>Remove question</AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
    {copyRevision && <AssessmentBankCopyDialog sessionId={sessionId} grouped={isGrouped} groups={groups}
      disabled={!canStart} limit={Math.min(20, 100 - questions.length)} onClose={() => setCopyRevision(null)}
      onCopy={input => {
        setCopyRevision(null);
        void onWrite({ kind: "copy", revision: copyRevision, input });
      }} />}
    <AlertDialog open={groupAction !== null && !disabled} onOpenChange={open => { if (!open) setGroupAction(null); }}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{groupAction?.kind === "ungroup" ? "Use ungrouped questions?" : "Remove group?"}</AlertDialogTitle>
          <AlertDialogDescription>{groupAction?.kind === "ungroup"
            ? "All groups will be removed. The questions retain their order and local points, which will apply to every ungrouped attempt."
            : "The group will be removed. Its questions stay in the assessment as unassigned candidates."}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction disabled={!canStart} onClick={() => { if (groupAction) void onWrite(groupAction); }}>
            {groupAction?.kind === "ungroup" ? "Use ungrouped questions" : "Remove group"}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  </section>;
}
