import { useId, useState, type FormEvent, type ReactNode } from "react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import {
  authoringTypes, questionTypeLabels, type AuthoredQuestionInput, type AuthoringType, type QuestionInput,
} from "../assessment-question-management-api";

type Choice = { key: number; id?: string; text: string; isCorrect: boolean };
type Draft = {
  type: AuthoringType; prompt: string; points: string; options: Choice[];
  answers: { key: number; text: string }[]; sensitive: boolean; correct: boolean | null;
};
let nextFieldKey = 0;
const newChoice = (text = "", isCorrect = false, id?: string): Choice => ({ key: ++nextFieldKey, text, isCorrect, id });
const newAnswer = (text = "") => ({ key: ++nextFieldKey, text });

function draftFrom(initial?: AuthoredQuestionInput & { points?: number }): Draft {
  const content = initial?.content;
  return {
    type: initial?.type ?? "MultipleChoice", prompt: initial?.prompt ?? "", points: String(initial?.points ?? 1),
    options: content && "options" in content
      ? content.options.map(({ id, text, isCorrect }) => newChoice(text, isCorrect, id)) : [newChoice(), newChoice()],
    answers: content && "acceptedAnswers" in content ? content.acceptedAnswers.map(newAnswer) : [newAnswer()],
    sensitive: content && "isCaseSensitive" in content ? content.isCaseSensitive : false,
    correct: content && "correctAnswer" in content ? content.correctAnswer : null,
  };
}

function trim(text: string) {
  return text.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
}

export function readAuthoringPoints(text: string) {
  const points = Number(text);
  if (!/^(?:\d+|\d*\.\d{1,2})$/.test(text) || points < 0.01 || points > 999.99)
    throw new Error("Enter points from 0.01 to 999.99 with up to two decimal places.");
  return points;
}

function inputFrom(draft: Draft, prompt: string): AuthoredQuestionInput {
  const { type } = draft;

  if (type === "TrueFalse") {
    if (draft.correct === null) throw new Error("Select True or False as the correct answer.");
    return { type, prompt, content: { correctAnswer: draft.correct } };
  }
  if (type === "ShortAnswer") {
    const acceptedAnswers = draft.answers.map(answer => trim(answer.text));
    if (acceptedAnswers.some(answer => /[\r\n]/.test(answer)))
      throw new Error("Enter accepted answers on a single line each.");
    if (acceptedAnswers.length < 1 || acceptedAnswers.length > 20 ||
        acceptedAnswers.some(answer => !answer || answer.length > 500 || answer.includes("\0")))
      throw new Error("Enter 1 to 20 accepted answers of up to 500 characters each.");
    return { type, prompt, content: { acceptedAnswers, isCaseSensitive: draft.sensitive } };
  }
  const options = draft.options.map(({ id, text, isCorrect }) => ({ id, text: trim(text), isCorrect }));
  if (options.length < 2 || options.length > 12 || options.some(o => !o.text || o.text.length > 500 || o.text.includes("\0")))
    throw new Error("Enter 2 to 12 options of up to 500 characters each.");
  const correctCount = options.filter(o => o.isCorrect).length;
  if (type === "MultipleChoice" && correctCount !== 1) throw new Error("Select one correct option.");
  if (type === "MultipleSelect" && correctCount === 0) throw new Error("Select at least one correct option.");
  return { type, prompt, content: { options } };
}

type FormState = { editing: boolean; disabled: boolean; onCancel: () => void };
type AssessmentForm = FormState & {
  initial?: QuestionInput; defaultPrompt?: string; defaultPoints?: number;
  grouping?: ReactNode; grouped?: boolean; onSave: (input: QuestionInput) => void;
};
type BankForm = FormState & { initial?: AuthoredQuestionInput; onSave: (input: AuthoredQuestionInput) => void };

export function AssessmentQuestionForm(props: AssessmentForm) {
  return <QuestionAuthoringForm {...props} mode="assessment" />;
}

export function BankQuestionForm(props: BankForm) {
  return <QuestionAuthoringForm {...props} mode="bank" />;
}

function QuestionAuthoringForm(props: (AssessmentForm & { mode: "assessment" }) | (BankForm & { mode: "bank" })) {
  const { initial, editing, disabled, onCancel } = props;
  const prefix = useId();
  const [draft, setDraft] = useState(() => initial || props.mode === "bank" ? draftFrom(initial) : {
    ...draftFrom(), prompt: props.defaultPrompt ?? "", points: String(props.defaultPoints ?? 1),
  });
  const [error, setError] = useState("");
  const choices = draft.type === "MultipleChoice" || draft.type === "MultipleSelect";
  const patch = (change: Partial<Draft>) => setDraft(current => ({ ...current, ...change }));

  function setType(type: AuthoringType) {
    const fresh = draftFrom();
    setDraft(current => ({ ...fresh, type, prompt: current.prompt, points: current.points }));
    setError("");
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    if (disabled) return;
    try {
      const prompt = trim(draft.prompt);
      if (!prompt || prompt.length > 4000 || prompt.includes("\0")) throw new Error("Enter a prompt of up to 4,000 characters.");
      setError("");
      if (props.mode === "assessment") {
        const points = readAuthoringPoints(draft.points);
        props.onSave({ ...inputFrom(draft, prompt), points });
      } else {
        props.onSave(inputFrom(draft, prompt));
      }
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Check the question before saving.");
    }
  }

  function moveOption(from: number, to: number) {
    const next = [...draft.options];
    [next[from], next[to]] = [next[to], next[from]];
    patch({ options: next });
  }

  return <form aria-label={editing ? "Edit question" : "Add question"} className="rounded-lg border p-4" onSubmit={submit}>
    <fieldset disabled={disabled} className="space-y-4">
      <legend className="px-1 font-semibold">{editing ? "Edit question" : "Add question"}</legend>
      <div className="flex flex-wrap gap-4">
        <div className="space-y-2">
          <Label htmlFor={prefix + "-type"}>Question type</Label>
          <select id={prefix + "-type"} value={draft.type} onChange={event => setType(event.target.value as AuthoringType)}
            className="block min-h-9 rounded-md border bg-background px-3 text-sm">
            {authoringTypes.map(type => <option value={type} key={type}>{questionTypeLabels[type]}</option>)}
          </select>
        </div>
        {props.mode === "assessment" && <div className="space-y-2">
          <Label htmlFor={prefix + "-points"}>{props.grouped ? "Local points" : "Points"}</Label>
          <Input id={prefix + "-points"} inputMode="decimal" value={draft.points} className="w-28"
            onChange={event => patch({ points: event.target.value })} />
        </div>}
        {props.mode === "assessment" && props.grouping}
      </div>
      {props.mode === "assessment" && props.grouped && <p className="text-sm text-muted-foreground">
        Local points are used for ungrouped attempts. Grouped attempts use points per draw.
      </p>}
      <div className="space-y-2">
        <Label htmlFor={prefix + "-prompt"}>Prompt</Label>
        <Textarea id={prefix + "-prompt"} maxLength={4000} value={draft.prompt}
          onChange={event => patch({ prompt: event.target.value })} />
      </div>
      {choices && <fieldset className="space-y-3">
        <legend className="font-medium">{draft.type === "MultipleChoice" ? "Options and correct answer" : "Options and correct answers"}</legend>
        {draft.options.map((option, index) => <div key={option.key} className="space-y-2">
          <Label htmlFor={prefix + "-option-" + option.key}>Option {index + 1}</Label>
          <Input id={prefix + "-option-" + option.key} maxLength={500} value={option.text}
            onChange={event => patch({ options: draft.options.map(o => o.key === option.key ? { ...o, text: event.target.value } : o) })} />
          <div className="flex flex-wrap items-center gap-2">
            <label className="flex items-center gap-2 text-sm">
              <input name={prefix + "-choice"} type={draft.type === "MultipleChoice" ? "radio" : "checkbox"} checked={option.isCorrect}
                onChange={event => patch({ options: draft.options.map(o => {
                  if (draft.type === "MultipleChoice") return { ...o, isCorrect: o.key === option.key };
                  return o.key === option.key ? { ...o, isCorrect: event.target.checked } : o;
                }) })} />
              Correct option {index + 1}
            </label>
            <Button type="button" size="sm" variant="ghost" disabled={index === 0} onClick={() => moveOption(index, index - 1)}
              aria-label={`Move option ${index + 1} up`}>Up</Button>
            <Button type="button" size="sm" variant="ghost" disabled={index === draft.options.length - 1}
              onClick={() => moveOption(index, index + 1)} aria-label={`Move option ${index + 1} down`}>Down</Button>
            <Button type="button" size="sm" variant="ghost" disabled={draft.options.length <= 2}
              onClick={() => patch({ options: draft.options.filter(o => o.key !== option.key) })}>Remove option {index + 1}</Button>
          </div>
        </div>)}
        <Button type="button" size="sm" variant="outline" disabled={draft.options.length >= 12}
          onClick={() => patch({ options: [...draft.options, newChoice()] })}>Add option</Button>
      </fieldset>}
      {draft.type === "ShortAnswer" && <fieldset className="space-y-3">
        <legend className="font-medium">Accepted answers</legend>
        {draft.answers.map((answer, index) => <div className="space-y-2" key={answer.key}>
          <Label htmlFor={prefix + "-answer-" + answer.key}>Accepted answer {index + 1}</Label>
          <div className="flex gap-2">
            <Input id={prefix + "-answer-" + answer.key} maxLength={500} value={answer.text}
              onChange={event => patch({ answers: draft.answers.map(item =>
                item.key === answer.key ? { ...item, text: event.target.value } : item) })} />
            <Button type="button" variant="ghost" disabled={draft.answers.length <= 1}
              onClick={() => patch({ answers: draft.answers.filter(item => item.key !== answer.key) })}>Remove answer {index + 1}</Button>
          </div>
        </div>)}
        <Button type="button" size="sm" variant="outline" disabled={draft.answers.length >= 20}
          onClick={() => patch({ answers: [...draft.answers, newAnswer()] })}>Add accepted answer</Button>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={draft.sensitive} onChange={event => patch({ sensitive: event.target.checked })} />
          Match case
        </label>
      </fieldset>}
      {draft.type === "TrueFalse" && <fieldset className="space-y-2">
        <legend className="font-medium">Correct answer</legend>
        {[true, false].map(value => <label key={String(value)} className="mr-4 inline-flex items-center gap-2 text-sm">
          <input name={prefix + "-boolean"} type="radio" checked={draft.correct === value} onChange={() => patch({ correct: value })} />
          {value ? "True" : "False"}
        </label>)}
      </fieldset>}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      <div className="flex flex-wrap gap-2">
        <Button type="submit">{editing ? "Save question" : "Create question"}</Button>
        <Button type="button" variant="outline" onClick={onCancel}>Cancel</Button>
      </div>
    </fieldset>
  </form>;
}
