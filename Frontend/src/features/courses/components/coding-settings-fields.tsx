import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { MarkdownContent } from "@/shared/components/markdown-content";
import { codingDraftSchema, type CodingDraft } from "../api/coding-management-api";

export const emptyCodingDraft: CodingDraft = { title: "", statement: "", constraints: null, difficulty: "Unspecified" };

export function CodingSettingsFields({ draft, onChange, prefix }: {
  draft: CodingDraft; onChange: (draft: CodingDraft) => void; prefix: string;
}) {
  return <div className="space-y-4">
    <label className="block space-y-1">Title
      <Input id={prefix + "-title"} required maxLength={200} value={draft.title}
        onChange={(event) => onChange({ ...draft, title: event.target.value })} />
    </label>
    <label className="block space-y-1">Difficulty
      <select className="block rounded-md border bg-background p-2" value={draft.difficulty}
        onChange={(event) => onChange({ ...draft, difficulty: codingDraftSchema.shape.difficulty.parse(event.target.value) })}>
        {codingDraftSchema.shape.difficulty.options.map((option) => <option key={option}>{option}</option>)}
      </select>
    </label>
    <label className="block space-y-1">Problem statement (Markdown)
      <Textarea rows={6} maxLength={100000} value={draft.statement}
        onChange={(event) => onChange({ ...draft, statement: event.target.value })} />
    </label>
    <label className="block space-y-1">Constraints (optional Markdown)
      <Textarea rows={3} maxLength={100000} value={draft.constraints ?? ""}
        onChange={(event) => onChange({ ...draft, constraints: event.target.value || null })} />
    </label>
    <details className="rounded-md border p-3">
      <summary>Preview Markdown</summary>
      <MarkdownContent markdown={draft.statement} />
      {draft.constraints && <MarkdownContent markdown={draft.constraints} />}
    </details>
  </div>;
}
