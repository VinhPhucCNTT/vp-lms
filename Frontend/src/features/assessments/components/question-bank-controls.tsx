import { useId, useState, type FormEvent, type ReactNode } from "react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import type { BankMetadata } from "../question-bank-api";

export function BankMetadataForm({ initial, disabled, canSubmit = true, onSave, onCancel, children }: {
  initial?: BankMetadata; disabled: boolean; canSubmit?: boolean; onSave: (input: BankMetadata) => void;
  onCancel: () => void; children?: ReactNode;
}) {
  const prefix = useId();
  const [name, setName] = useState(initial?.name ?? "");
  const [description, setDescription] = useState(initial?.description ?? "");
  const [error, setError] = useState("");
  const title = initial ? "Edit bank metadata" : "Create question bank";

  function submit(event: FormEvent) {
    event.preventDefault();
    if (disabled || !canSubmit) return;
    const cleanedName = name.trim();
    if (!cleanedName) {
      setError("Enter a bank name.");
      return;
    }
    setError("");
    onSave({ name: cleanedName, description: description.trim() || null });
  }

  return (
    <form aria-label={title} className="rounded-lg border p-4" onSubmit={submit}>
      <fieldset className="space-y-4" disabled={disabled}>
        <legend className="px-1 font-semibold">{title}</legend>
        {children}
        <div className="space-y-2">
          <Label htmlFor={prefix + "-name"}>Bank name</Label>
          <Input id={prefix + "-name"} value={name} maxLength={200} required onChange={event => setName(event.target.value)} />
        </div>
        <div className="space-y-2">
          <Label htmlFor={prefix + "-description"}>Description (optional)</Label>
          <Textarea id={prefix + "-description"} value={description} maxLength={2000}
            onChange={event => setDescription(event.target.value)} />
        </div>
        {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
        <div className="flex gap-2">
          <Button type="submit" disabled={!canSubmit}>{initial ? "Save bank" : "Create bank"}</Button>
          <Button type="button" variant="outline" onClick={onCancel}>Cancel</Button>
        </div>
      </fieldset>
    </form>
  );
}

export function BankPagination({ pageNumber, pageSize, maxCount, onPage, disabled, label }: {
  pageNumber: number; pageSize: number; maxCount: number; onPage: (page: number) => void;
  disabled?: boolean; label: string;
}) {
  const lastPage = Math.max(1, Math.ceil(maxCount / pageSize));
  if (lastPage === 1 && pageNumber === 1) return null;

  return (
    <nav className="flex flex-wrap items-center gap-3" aria-label={label}>
      <Button type="button" variant="outline" size="sm" disabled={disabled || pageNumber <= 1}
        onClick={() => onPage(Math.min(lastPage, pageNumber - 1))}>Previous</Button>
      <span className="text-sm text-muted-foreground">Page {pageNumber} of {lastPage}</span>
      <Button type="button" variant="outline" size="sm" disabled={disabled || pageNumber >= lastPage}
        onClick={() => onPage(pageNumber + 1)}>Next</Button>
    </nav>
  );
}

export function ConfirmBankRemoval({ target, disabled, onCancel, onConfirm }: {
  target: { title: string; description: string; action: string } | null;
  disabled: boolean; onCancel: () => void; onConfirm: () => void;
}) {
  return (
    <AlertDialog open={target !== null} onOpenChange={open => { if (!open) onCancel(); }}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{target?.title}</AlertDialogTitle>
          <AlertDialogDescription className="whitespace-pre-wrap break-words">{target?.description}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          <AlertDialogAction disabled={disabled} onClick={onConfirm}>{target?.action}</AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}
