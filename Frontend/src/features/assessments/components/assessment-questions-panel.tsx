import { useLayoutEffect, useState } from "react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import {
  contentMatches, inputFromQuestion, questionMatches, questionTypeLabels, type AuthoringType, type ManagedQuestion,
  type QuestionChange, type QuestionContent, type QuestionInput, type QuestionSnapshot,
} from "../assessment-question-management-api";
import { AssessmentQuestionForm } from "./assessment-question-form";

export type PendingQuestionChange = QuestionChange | "payloadUnavailable" | null;
type Form = { key: number; initial?: QuestionInput; target?: { id: string; base: QuestionInput; revision: string } };
const reasonText = {
  attemptHistory: "Questions are permanently read-only because this assessment has attempt history.",
  published: "Questions are read-only while this assessment is published.",
  grouped: "Questions and draw settings are read-only for grouped assessments.",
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
  saved: QuestionInput; change: Extract<QuestionChange, { kind: "edit" }>; onReview?: (input: QuestionInput) => void;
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

export function AssessmentQuestionsPanel({ snapshot, pending, disabled, busy, notice, error, onWrite, onDismiss, onRefresh, onDraftOpenChange }: {
  snapshot: QuestionSnapshot; pending: PendingQuestionChange; disabled: boolean; busy: boolean; notice: string; error: string;
  onWrite: (change: QuestionChange, retry?: boolean) => Promise<boolean>; onDismiss: () => void; onRefresh: () => void;
  onDraftOpenChange: (open: boolean) => void;
}) {
  const { questions, groups, settings, readOnlyReasons } = snapshot;
  const [form, setForm] = useState<Form | null>(null);
  const [formKey, setFormKey] = useState(0);
  const [remove, setRemove] = useState<{ row: ManagedQuestion; revision: string } | null>(null);
  const canChange = !disabled && !busy && readOnlyReasons.length === 0;
  const canStart = canChange && pending === null;
  const rowControls = canStart && !form;

  useLayoutEffect(() => { onDraftOpenChange(form !== null); }, [form, onDraftOpenChange]);

  function openForm(initial?: QuestionInput, target?: Form["target"]) {
    setFormKey(value => value + 1);
    setForm({ key: formKey + 1, initial, target });
  }

  function edit(row: ManagedQuestion, initial: QuestionInput) {
    const base = inputFromQuestion(row);
    if (base) openForm(initial, { id: row.id, base, revision: settings.revision });
  }

  function confirmRemoval(row: ManagedQuestion) {
    setRemove({ row, revision: settings.revision });
  }

  const candidateIds = pending && pending !== "payloadUnavailable" && pending.kind === "create"
    ? questions.filter(row => !pending.previousIds.includes(row.id) && questionMatches(row, pending.input)).map(row => row.id)
    : [];
  const target = pending && pending !== "payloadUnavailable" && pending.kind !== "create"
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
          {snapshot.liveQuestionCount} {snapshot.liveQuestionCount === 1 ? "question" : "questions"}
          {groups.length > 0 && snapshot.participationQuestionCount !== null && ` · ${snapshot.participationQuestionCount} per attempt`}
          {" · "}{snapshot.availablePoints === null ? "Available points unavailable" : `${snapshot.availablePoints} available points`}
        </p>
      </div>
      <Button type="button" disabled={!rowControls || questions.length >= 100} onClick={() => openForm()}>Add question</Button>
    </div>
    {readOnlyReasons.map(reason => <p key={reason} className="text-sm text-muted-foreground">{reasonText[reason]}</p>)}
    {readOnlyReasons.length === 0 && questions.length >= 100 && <p className="text-sm text-muted-foreground">
      This assessment has reached the 100-question limit.
    </p>}
    {snapshot.selectionIssue && <p className="text-sm text-muted-foreground">
      The stored question set does not have a valid participation plan.
      {readOnlyReasons.length === 0 && " Remove invalid rows individually or correct the set before adding questions."}
    </p>}
    {groups.length > 0 && <ul aria-label="Question groups" className="space-y-1 rounded-lg border p-3 text-sm">
      {groups.map((group, index) => <li key={group.id}>
        Group {index + 1}{group.isDeleted ? " (retained)" : ""} · {group.candidateCount} candidates · Draw {group.drawCount}
        {" · "}{group.pointsPerQuestion} points per draw
      </li>)}
    </ul>}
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
        {!editMatches && editSaved && target && <EditRecovery saved={editSaved} change={pending}
          onReview={canChange ? input => { onDismiss(); edit(target, input); } : undefined} />}
        {!editMatches && !editSaved && <div>
          <p>The target is unavailable for editing. Your intended question is still available for review.</p>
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
        }}>{pending !== "payloadUnavailable" && pending.kind === "create"
          ? "Dismiss unresolved creation" : "Finish reviewing"}</Button>
      </div>
    </div>}
    {form && <div hidden={pending !== null}><AssessmentQuestionForm key={form.key} initial={form.initial} editing={!!form.target}
      disabled={!canStart} onCancel={() => setForm(null)} onSave={input => {
        if (!canStart) return;
        const edit = form.target;
        const current = edit && questions.find(row => row.id === edit.id);
        // The base comes from an owner snapshot, including all persisted option IDs.
        const change: QuestionChange = edit
          ? { kind: "edit", ...edit, input, revision: current && questionMatches(current, edit.base) ? settings.revision : edit.revision }
          : { kind: "create", revision: settings.revision, input, previousIds: questions.map(row => row.id) };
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
              <Badge variant="outline">{row.points} points</Badge>
              {row.bankLinked && <Badge variant="outline">Bank copy</Badge>}
              {groupIndex >= 0 && <Badge variant="outline">Group {groupIndex + 1}</Badge>}
            </div>
            <p className="whitespace-pre-wrap break-words">{row.prompt || "No saved prompt."}</p>
            {row.content ? <details className="space-y-1 text-sm">
              <summary className="cursor-pointer font-medium">Grading key</summary>
              <GradingContent content={row.content} />
            </details> : <p className="text-sm text-muted-foreground">Unsupported or invalid grading content.</p>}
            {readOnlyReasons.length === 0 && <div className="flex flex-wrap gap-2">
              <Button type="button" variant="outline" size="sm" disabled={!rowControls || !input}
                onClick={() => { if (input) edit(row, input); }}>Edit<span className="sr-only"> question {index + 1}</span></Button>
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
  </section>;
}
