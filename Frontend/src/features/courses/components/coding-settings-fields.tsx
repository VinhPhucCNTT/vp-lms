import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { MarkdownContent } from "@/shared/components/markdown-content";
import { codingDraftSchema, codingLanguages, codingLanguageSchema, type CodingDraft } from "../api/coding-management-api";

export const emptyCodingDraft: CodingDraft = { title: "", statement: "", constraints: null, difficulty: "Unspecified" };

export function CodingSettingsFields({ draft, onChange, prefix }: {
  draft: CodingDraft; onChange: (draft: CodingDraft) => void; prefix: string;
}) {
  return <div className="space-y-4">
    <fieldset className="space-y-2">
      <legend className="text-sm font-medium">Languages</legend>
      <div className="flex flex-wrap gap-4">
        {codingLanguageSchema.options.map((language) => (
          <label className="flex items-center gap-2 text-sm" key={language}>
            <input type="checkbox" checked={(draft.languages ?? ["Python"]).includes(language)}
              onChange={(event) => onChange({ ...draft, languages: codingLanguageSchema.options.filter((choice) =>
                choice === language ? event.target.checked : (draft.languages ?? ["Python"]).includes(choice)) })} />
            {codingLanguages[language]}
          </label>
        ))}
      </div>
      {draft.languages?.length === 0 && <p className="text-sm text-destructive">Select at least one language.</p>}
    </fieldset>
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
