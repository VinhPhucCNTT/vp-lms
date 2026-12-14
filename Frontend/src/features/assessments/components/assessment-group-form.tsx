import { useId, useState, type FormEvent } from "react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import type { GroupInput } from "../assessment-question-management-api";
import { readAuthoringPoints } from "./assessment-question-form";

export function AssessmentGroupForm({ initial, disabled, onSave, onCancel }: {
  initial: GroupInput | null; disabled: boolean; onSave: (input: GroupInput) => void; onCancel: () => void;
}) {
  const id = useId();
  const [draw, setDraw] = useState(String(initial?.drawCount ?? 1));
  const [points, setPoints] = useState(String(initial?.pointsPerQuestion ?? 1));
  const [error, setError] = useState("");
  function submit(event: FormEvent) {
    event.preventDefault();
    if (disabled) return;
    try {
      const drawCount = Number(draw);
      if (!/^\d+$/.test(draw) || drawCount < 1 || drawCount > 100) throw new Error("Enter a draw count from 1 to 100.");
      const pointsPerQuestion = readAuthoringPoints(points);
      setError("");
      onSave({ drawCount, pointsPerQuestion });
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Check the group settings.");
    }
  }
  return <form className="rounded-lg border p-3" onSubmit={submit}>
    <fieldset disabled={disabled} className="space-y-3">
      <legend className="font-medium">{initial ? "Edit group" : "Add group"}</legend>
      <div className="flex flex-wrap gap-3">
        <div className="space-y-1">
          <Label htmlFor={id + "-draw"}>Questions drawn per attempt</Label>
          <Input className="w-28" id={id + "-draw"} inputMode="numeric" value={draw} onChange={event => setDraw(event.target.value)} />
        </div>
        <div className="space-y-1">
          <Label htmlFor={id + "-points"}>Points per draw</Label>
          <Input className="w-28" id={id + "-points"} inputMode="decimal" value={points} onChange={event => setPoints(event.target.value)} />
        </div>
      </div>
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      <div className="flex gap-2">
        <Button type="submit">Save group</Button>
        <Button type="button" variant="outline" onClick={onCancel}>Cancel</Button>
      </div>
    </fieldset>
  </form>;
}
