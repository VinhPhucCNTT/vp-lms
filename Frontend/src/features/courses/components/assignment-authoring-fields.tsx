import { useState } from "react";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import { MarkdownContent } from "@/shared/components/markdown-content";
import { submissionModeLabels, submissionModes, type ManagedAssignment } from "../api/assignment-management-api";
import { maxMarkdownLength, type LessonText } from "../api/lesson-management-api";

export type AssignmentDraft = LessonText & {
  submissionType: ManagedAssignment["submissionType"];
  allowedExtensions: string;
  maxFileSizeKb: string;
  maxFileCount: string;
  minTextLength: string;
  maxTextLength: string;
  openDate: string;
  closeDate: string;
};

export const emptyAssignmentDraft: AssignmentDraft = {
  title: "", contentMarkdown: "", submissionType: "Text", allowedExtensions: "",
  maxFileSizeKb: "1024", maxFileCount: "", minTextLength: "", maxTextLength: "", openDate: "", closeDate: "",
};

export function AssignmentMarkdown({ markdown }: { markdown: string }) {
  return markdown.trim() ? <MarkdownContent markdown={markdown} />
    : <p className="text-sm text-muted-foreground">This assignment has no written instructions.</p>;
}

export function AssignmentTextFields<T extends LessonText>({ prefix, value, onChange }: {
  prefix: string; value: T; onChange: (value: T) => void;
}) {
  const [preview, setPreview] = useState(false);
  return <>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-title`}>Assignment title</Label>
      <Input id={`${prefix}-title`} required maxLength={200} value={value.title}
        onChange={(event) => onChange({ ...value, title: event.target.value })} />
    </div>
    <div className="space-y-2">
      <Label htmlFor={`${prefix}-markdown`}>Markdown instructions</Label>
      <Textarea id={`${prefix}-markdown`} rows={8} maxLength={maxMarkdownLength} value={value.contentMarkdown}
        onChange={(event) => onChange({ ...value, contentMarkdown: event.target.value })} />
    </div>
    <details className="space-y-2 text-sm" onToggle={(event) => setPreview(event.currentTarget.open)}>
      <summary>Preview Markdown</summary>
      {preview && <AssignmentMarkdown markdown={value.contentMarkdown} />}
    </details>
  </>;
}

export function AssignmentSettingsFields({ value, onChange }: {
  value: AssignmentDraft; onChange: (value: AssignmentDraft) => void;
}) {
  function numeric(key: "minTextLength" | "maxTextLength" | "maxFileSizeKb" | "maxFileCount", label: string,
    min: number, required = false) {
    return <div className="space-y-2">
      <Label htmlFor={`assignment-${key}`}>{label}</Label>
      <Input id={`assignment-${key}`} type="number" min={min} max={2147483647} required={required} value={value[key]}
        onChange={(event) => onChange({ ...value, [key]: event.target.value })} />
    </div>;
  }

  return <fieldset className="space-y-3">
    <legend className="font-medium mb-2">Submission settings</legend>
    <p className="text-sm text-muted-foreground">Submission settings and availability dates are fixed after creation.</p>
    <div className="space-y-2">
      <Label htmlFor="assignment-submission-type">Submission mode</Label>
      <select id="assignment-submission-type" className="h-9 rounded-md border bg-background px-3 text-sm"
        value={value.submissionType} onChange={(event) => {
          const mode = submissionModes.find((option) => option === event.target.value);
          if (mode) onChange({ ...value, submissionType: mode });
        }}>
        {submissionModes.map((mode) => <option key={mode} value={mode}>{submissionModeLabels[mode]}</option>)}
      </select>
    </div>
    {value.submissionType !== "File" && <div className="grid gap-3 sm:grid-cols-2">
      {numeric("minTextLength", "Minimum text length (optional)", 0)}
      {numeric("maxTextLength", "Maximum text length (optional)", 1)}
    </div>}
    {value.submissionType !== "Text" && <>
      <div className="grid gap-3 sm:grid-cols-2">
        {numeric("maxFileSizeKb", "Maximum size per file (KB)", 1, true)}
        {numeric("maxFileCount", "Maximum file count (optional)", 1)}
      </div>
      <div className="space-y-2">
        <Label htmlFor="assignment-file-extensions">Allowed file extensions (optional)</Label>
        <Input id="assignment-file-extensions" placeholder=".pdf, .txt" value={value.allowedExtensions}
          aria-describedby="assignment-file-extensions-help" maxLength={4000}
          onChange={(event) => onChange({ ...value, allowedExtensions: event.target.value })} />
        <p id="assignment-file-extensions-help" className="text-sm text-muted-foreground">
          Separate extensions with commas, or leave blank to accept any extension.
        </p>
      </div>
    </>}
    <div className="grid gap-3 sm:grid-cols-2">
      <div className="space-y-2">
        <Label htmlFor="assignment-open-date">Opens (optional)</Label>
        <Input id="assignment-open-date" type="datetime-local" value={value.openDate}
          onChange={(event) => onChange({ ...value, openDate: event.target.value })} />
      </div>
      <div className="space-y-2">
        <Label htmlFor="assignment-close-date">Closes (optional)</Label>
        <Input id="assignment-close-date" type="datetime-local" value={value.closeDate}
          onChange={(event) => onChange({ ...value, closeDate: event.target.value })} />
      </div>
    </div>
    <p className="text-sm text-muted-foreground">Enter dates in your browser’s local timezone.</p>
  </fieldset>;
}

export function SavedAssignmentSettings({ assignment }: { assignment: ManagedAssignment }) {
  const formatDate = (date: string | null) => date === null ? "None" :
    new Date(date).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
  return <div className="space-y-2">
    <h6 className="text-sm font-medium">Submission settings (read-only)</h6>
    <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 text-sm">
      <dt>Mode</dt><dd>{submissionModeLabels[assignment.submissionType]}</dd>
      {assignment.submissionType !== "File" && <>
        <dt>Minimum text length</dt><dd>{assignment.minTextLength ?? "None"}</dd>
        <dt>Maximum text length</dt><dd>{assignment.maxTextLength ?? "None"}</dd>
      </>}
      {assignment.submissionType !== "Text" && <>
        <dt>Size per file</dt><dd>{assignment.maxFileSizeKb} KB</dd>
        <dt>File count limit</dt><dd>{assignment.maxFileCount ?? "None"}</dd>
        <dt>Extensions</dt><dd className="break-words">{assignment.allowedExtensions === null ? "Any" :
          assignment.allowedExtensions.join(", ") || "None allowed"}</dd>
      </>}
      <dt>Opens</dt><dd>{formatDate(assignment.openDate)}</dd>
      <dt>Closes</dt><dd>{formatDate(assignment.closeDate)}</dd>
    </dl>
  </div>;
}
