import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { useApi } from "@/lib/use-api";
import { departmentApi, type DepartmentSummary } from "@/features/departments/department-api";

export function useDepartmentChoices(sessionId: string, enabled = true) {
  return useApi((signal) => enabled
    ? departmentApi.list({ signal, expectedSessionId: sessionId })
    : Promise.resolve([]), [sessionId, enabled]);
}

type Props = {
  id: string;
  value: string | null;
  saved?: DepartmentSummary | null;
  choices: ReturnType<typeof useDepartmentChoices>;
  onChange: (id: string | null) => void;
  disabled: boolean;
};

const noDepartment = ":none";

export function DepartmentPicker({ id, value, saved, choices, onChange, disabled }: Props) {
  const options = choices.data ?? [];
  const missing = value !== null && !options.some((department) => department.id === value);
  const savedName = saved && saved.id === value ? saved.name : null;
  return (
    <div className="space-y-2">
      <Label htmlFor={id}>Department (optional)</Label>
      <Select value={value ?? noDepartment} onValueChange={(next) => onChange(next === noDepartment ? null : next)}
        disabled={disabled || choices.loading || !!choices.error}>
        <SelectTrigger id={id} className="w-full"><SelectValue /></SelectTrigger>
        <SelectContent>
          <SelectItem value={noDepartment}>No department</SelectItem>
          {missing && <SelectItem value={value} disabled>{savedName ?? "Previously selected department"}</SelectItem>}
          {options.map((department) => <SelectItem key={department.id} value={department.id}>{department.name}</SelectItem>)}
        </SelectContent>
      </Select>
      {choices.loading && <p role="status" className="text-sm text-muted-foreground">Loading departments…</p>}
      {choices.error && <div className="flex flex-wrap items-center gap-2 text-sm">
        <p role="alert">Departments could not be loaded.</p>
        <Button type="button" variant="outline" size="sm" onClick={choices.reload} disabled={disabled}>Retry departments</Button>
      </div>}
      {missing && !choices.loading && !choices.error && !savedName &&
        <p role="alert" className="text-sm text-destructive">Choose an available department or No department before saving the association.</p>}
    </div>
  );
}
