import { z } from "zod";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { maxMarkdownLength } from "@/features/courses/api/lesson-management-api";
import { assessmentEditSchema, type AssessmentEdit, type ManagedAssessment } from "../assessment-management-api";

export const assessmentDraftSchema = z.object({
  title: z.string(), description: z.string(), timeLimitMinutes: z.string(), maxAttempts: z.string(),
  availableFrom: z.string(), availableUntil: z.string(), showResults: z.boolean(),
});
export type AssessmentDraft = z.infer<typeof assessmentDraftSchema>;
export const emptyAssessmentDraft: AssessmentDraft = {
  title: "", description: "", timeLimitMinutes: "30", maxAttempts: "1",
  availableFrom: "", availableUntil: "", showResults: true,
};

function localDate(utc: string | null) {
  if (utc === null) return "";
  const date = new Date(utc);
  const local = new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 19);
  return local.endsWith(":00") ? local.slice(0, 16) : local;
}

export function settingsDraft(value: Pick<ManagedAssessment, keyof AssessmentDraft>): AssessmentDraft {
  return {
    title: value.title, description: value.description, timeLimitMinutes: String(value.timeLimitMinutes),
    maxAttempts: String(value.maxAttempts), availableFrom: localDate(value.availableFrom),
    availableUntil: localDate(value.availableUntil), showResults: value.showResults,
  };
}

function utc(value: string) {
  if (value === "") return null;
  const date = new Date(value);
  const canonical = value.length === 19 && value.endsWith(":00") ? value.slice(0, 16) : value;
  if (!Number.isFinite(date.getTime()) || localDate(date.toISOString()) !== canonical)
    throw new Error("Enter a valid opening or closing time in your local timezone.");
  return date.toISOString();
}

export function assessmentSettingsInput(draft: AssessmentDraft, persisted?: ManagedAssessment): AssessmentEdit {
  const before = persisted && settingsDraft(persisted);
  const changes: AssessmentEdit = {};
  if (!before || draft.title !== before.title) changes.title = draft.title;
  if (!before || draft.description !== before.description) changes.description = draft.description;
  if (!before || draft.timeLimitMinutes !== before.timeLimitMinutes) {
    const value = Number(draft.timeLimitMinutes);
    if (!Number.isInteger(value) || value < 1 || value > 1440) throw new Error("Enter a whole time limit from 1 to 1,440 minutes.");
    changes.timeLimitMinutes = value;
  }
  if (!before || draft.maxAttempts !== before.maxAttempts) {
    const value = Number(draft.maxAttempts);
    if (!Number.isInteger(value) || value < 1 || value > 100) throw new Error("Enter a maximum from 1 to 100 attempts.");
    changes.maxAttempts = value;
  }
  if (!before || draft.availableFrom !== before.availableFrom) changes.availableFrom = utc(draft.availableFrom);
  if (!before || draft.availableUntil !== before.availableUntil) changes.availableUntil = utc(draft.availableUntil);
  if (!before || draft.showResults !== before.showResults) changes.showResults = draft.showResults;
  if (changes.availableFrom !== undefined || changes.availableUntil !== undefined) {
    const opens = changes.availableFrom === undefined ? persisted?.availableFrom : changes.availableFrom;
    const closes = changes.availableUntil === undefined ? persisted?.availableUntil : changes.availableUntil;
    // ISO UTC values have variable fractional precision. Pad before comparing.
    const precise = (value: string) => value.replace(/(?:\.(\d+))?Z$/, (_, fraction: string | undefined) =>
      `.${(fraction ?? "").padEnd(6, "0")}Z`);
    if (opens && closes && precise(closes) <= precise(opens)) throw new Error("Closing must be after opening.");
  }
  return assessmentEditSchema.parse(changes);
}

export function assessmentValidationMessage(error: unknown) {
  return error instanceof z.ZodError ? (error.issues[0]?.message ?? "Check the assessment settings.") :
    error instanceof Error ? error.message : "Check the assessment settings.";
}

export function AssessmentSettingsFields({ prefix, draft, onChange, disabled }: {
  prefix: string; draft: AssessmentDraft; onChange: (draft: AssessmentDraft) => void; disabled: boolean;
}) {
  return <fieldset disabled={disabled} className="space-y-4">
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-title`}>Title</Label>
      <Input id={`${prefix}-title`} value={draft.title} maxLength={200}
        onChange={(event) => onChange({ ...draft, title: event.target.value })} />
    </div>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-description`}>Description or instructions</Label>
      <Textarea id={`${prefix}-description`} value={draft.description} maxLength={maxMarkdownLength}
        onChange={(event) => onChange({ ...draft, description: event.target.value })} />
    </div>
    <div className="grid gap-4 sm:grid-cols-2">
      <div className="space-y-2">
        <Label htmlFor={`${prefix}-minutes`}>Time limit in minutes</Label>
        <Input id={`${prefix}-minutes`} inputMode="numeric" value={draft.timeLimitMinutes}
          onChange={(event) => onChange({ ...draft, timeLimitMinutes: event.target.value })} />
      </div>
      <div className="space-y-2">
        <Label htmlFor={`${prefix}-attempts`}>Maximum attempts</Label>
        <Input id={`${prefix}-attempts`} inputMode="numeric" value={draft.maxAttempts}
          onChange={(event) => onChange({ ...draft, maxAttempts: event.target.value })} />
      </div>
      <div className="space-y-2">
        <Label htmlFor={`${prefix}-opens`}>Opens (local time, optional)</Label>
        <Input id={`${prefix}-opens`} type="datetime-local" step={1} value={draft.availableFrom}
          onChange={(event) => onChange({ ...draft, availableFrom: event.target.value })} />
      </div>
      <div className="space-y-2">
        <Label htmlFor={`${prefix}-closes`}>Closes for starts (local time, optional)</Label>
        <Input id={`${prefix}-closes`} type="datetime-local" step={1} value={draft.availableUntil}
          onChange={(event) => onChange({ ...draft, availableUntil: event.target.value })} />
      </div>
    </div>
    <label className="flex items-center gap-2 text-sm">
      <input type="checkbox" className="size-4" checked={draft.showResults}
        onChange={(event) => onChange({ ...draft, showResults: event.target.checked })} />
      Show results to students
    </label>
  </fieldset>;
}
