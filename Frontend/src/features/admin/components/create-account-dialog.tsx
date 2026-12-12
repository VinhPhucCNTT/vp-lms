import { useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { z } from "zod";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { ApiError, getToken } from "@/lib/api-client";
import { useAuth } from "@/features/auth/auth-context";
import { adminUserApi } from "../admin-api";

const count = (value: string) => [...value].length;
const singleLine = (value: string) => !/[\0\r\n\uD800-\uDFFF]/u.test(value);
const trimIdentity = (value: string) => value.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
const name = (label: string) => z.string().transform(trimIdentity).refine(
  (value) => value.length > 0 && count(value) <= 100 && singleLine(value),
  `${label} must contain 1 to 100 characters on one line.`,
);
const accountInput = z.object({
  email: z.string().transform(trimIdentity).pipe(z.string().max(255).regex(
    /^(?!\.)(?!.*\.\.)[A-Za-z0-9_'+.\-]*[A-Za-z0-9_+\-]@(?:[A-Za-z0-9](?:[A-Za-z0-9\-]*[A-Za-z0-9])?\.)+[A-Za-z]{2,}$/,
    "Enter a valid email address of at most 255 characters.",
  )),
  firstName: name("First name"),
  lastName: name("Last name"),
  password: z.string().refine(
    (value) => /\P{White_Space}/u.test(value) && count(value) >= 15 && count(value) <= 128 && singleLine(value),
    "Use 15 to 128 characters on one line, including at least one non-whitespace character.",
  ),
  role: z.enum(["Student", "Instructor"], { message: "Select Student or Instructor." }),
});

const savedAccount = z.object({
  id: z.string().min(1),
  email: z.string(),
  firstName: z.string(),
  lastName: z.string(),
  role: z.union([z.literal(0), z.literal(1)]),
  createdAt: z.string().refine((value) => Number.isFinite(Date.parse(value))),
});

const unconfirmed = "Account creation could not be confirmed. Search the directory for the submitted email before trying again. A match shows an existing account, but does not confirm this request or its password.";

export function CreateAccountDialog({ onCreated, onOpen }: {
  onCreated: (account: z.infer<typeof savedAccount>) => void;
  onOpen: () => void;
}) {
  const { logout } = useAuth();
  const session = getToken();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const pending = useRef<AbortController | null>(null);

  useLayoutEffect(() => {
    function clearPending() {
      pending.current?.abort();
      pending.current = null;
    }
    function resetDialog() {
      clearPending();
      setOpen(false);
      setBusy(false);
      setError("");
    }
    function handleStorageChange() {
      if (getToken() !== session) resetDialog();
    }
    resetDialog();
    window.addEventListener("storage", handleStorageChange);
    return () => {
      clearPending();
      window.removeEventListener("storage", handleStorageChange);
    };
  }, [session]);

  function changeOpen(next: boolean) {
    if (pending.current) return;
    setError("");
    if (next) onOpen();
    setOpen(next);
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending.current || !session || getToken() !== session) return;
    const form = event.currentTarget;
    const data = accountInput.safeParse(Object.fromEntries(new FormData(form)));
    if (!data.success) {
      setError(data.error.issues[0].message);
      return;
    }

    const request = new AbortController();
    pending.current = request;
    setBusy(true);
    setError("");
    const active = () => pending.current === request && getToken() === session;
    try {
      const account = savedAccount.safeParse(await adminUserApi.createUser(data.data, request.signal));
      if (!active()) return;
      const { email, firstName, lastName, role } = data.data;
      if (!account.success || account.data.email !== email || account.data.firstName !== firstName
        || account.data.lastName !== lastName || account.data.role !== (role === "Student" ? 0 : 1)) {
        setError(unconfirmed);
        return;
      }
      form.reset();
      onCreated(account.data);
      setOpen(false);
    } catch (failure) {
      if (pending.current !== request) return;
      if (failure instanceof ApiError && failure.status === 401 && (!getToken() || active())) {
        logout();
        return;
      }
      if (!active()) return;
      if (failure instanceof ApiError && failure.status === 409) {
        setError("An account already uses this email address.");
      } else if (failure instanceof ApiError && failure.status === 403) {
        setError("Administrator permission is required to create accounts.");
      } else if (failure instanceof ApiError && failure.status === 400) {
        setError("The server rejected the account details or session verification. Check the fields and sign in again if needed.");
      } else if (failure instanceof ApiError && failure.status === 413) {
        setError("The account request is too large.");
      } else {
        setError(unconfirmed);
      }
    } finally {
      if (pending.current === request) {
        pending.current = null;
        setBusy(false);
      }
    }
  }

  return (
    <Dialog open={open} onOpenChange={changeOpen}>
      <DialogTrigger asChild><Button>Create account</Button></DialogTrigger>
      {open && <DialogContent showCloseButton={!busy}>
        <DialogHeader>
          <DialogTitle>Create account</DialogTitle>
          <DialogDescription>Create an active Student or Instructor account.</DialogDescription>
        </DialogHeader>
        <form className="space-y-3" onSubmit={submit} noValidate>
          <fieldset disabled={busy} className="space-y-3">
            <div className="space-y-1">
              <Label htmlFor="account-email">Email</Label>
              <Input id="account-email" name="email" type="email" autoComplete="off" required />
            </div>
            <div className="space-y-1">
              <Label htmlFor="account-first-name">First name</Label>
              <Input id="account-first-name" name="firstName" required />
            </div>
            <div className="space-y-1">
              <Label htmlFor="account-last-name">Last name</Label>
              <Input id="account-last-name" name="lastName" required />
            </div>
            <div className="space-y-1">
              <Label htmlFor="account-role">Role</Label>
              <Select name="role" required disabled={busy}>
                <SelectTrigger id="account-role"><SelectValue placeholder="Select role" /></SelectTrigger>
                <SelectContent>
                  <SelectItem value="Student">Student</SelectItem>
                  <SelectItem value="Instructor">Instructor</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="space-y-1">
              <Label htmlFor="account-password">Password</Label>
              <Input id="account-password" name="password" type="password" autoComplete="new-password"
                aria-describedby="account-password-length" required />
              <p id="account-password-length" className="text-xs text-muted-foreground">15 to 128 characters</p>
            </div>
          </fieldset>
          {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
          <DialogFooter>
            <Button type="button" variant="outline" disabled={busy} onClick={() => changeOpen(false)}>Cancel</Button>
            <Button type="submit" disabled={busy}>{busy ? "Creating…" : "Create account"}</Button>
          </DialogFooter>
        </form>
      </DialogContent>}
    </Dialog>
  );
}
