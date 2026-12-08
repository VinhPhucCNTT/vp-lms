import { useLayoutEffect, useRef, useState, type FormEvent } from "react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Textarea } from "@/components/ui/textarea";
import {
  instructorApi,
  refreshAssignmentGradeLists,
  type InstructorSubmissionDetail,
} from "@/features/courses/api/instructor-api";
import { ApiError, getToken } from "@/lib/api-client";

export function AssignmentGradeForm({ detail, token, onRefresh }: {
  detail: InstructorSubmissionDetail;
  token: string;
  onRefresh: (detail: InstructorSubmissionDetail) => void;
}) {
  const [score, setScore] = useState(detail.score?.toString() ?? "");
  const [feedback, setFeedback] = useState(detail.feedbackText ?? "");
  const [phase, setPhase] = useState<"saving" | "checking" | "idle">("idle");
  const [needsCheck, setNeedsCheck] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const working = useRef(false);
  const mounted = useRef(false);
  const submissionId = detail.submission.submissionId;
  const correcting = detail.submission.status === "graded";
  const unchanged = correcting && score.trim() === String(detail.score) && feedback === (detail.feedbackText ?? "");

  useLayoutEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  function current() {
    return mounted.current && getToken() === token;
  }

  async function checkPersistedGrade() {
    setPhase("checking");
    setNeedsCheck(true);
    try {
      const fresh = await instructorApi.getSubmission(submissionId);
      if (!current()) return;
      if (fresh?.submission?.submissionId !== submissionId) throw new Error("Submission identity changed.");
      onRefresh(fresh);
      refreshAssignmentGradeLists(token);
      setNeedsCheck(false);
    } catch {
      if (current()) setError("Could not verify the stored grade. Check it again before saving.");
    }
  }

  async function checkAgain() {
    if (working.current || !current()) return;
    working.current = true;
    setError(null);
    try {
      await checkPersistedGrade();
    } finally {
      working.current = false;
      if (mounted.current) setPhase("idle");
    }
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (working.current || needsCheck || unchanged || !current()) return;
    setError(null);
    setNotice(null);
    const text = score.trim();
    const value = Number(text);
    if (!/^(?:\d+(?:\.\d{0,2}0*)?|\.\d{1,2}0*)$/.test(text) || value < 0 || value > 100) {
      setError("Enter a score from 0 to 100 in increments of 0.01.");
      return;
    }
    if (feedback.length > 4000) {
      setError("Feedback must be 4,000 characters or fewer.");
      return;
    }

    working.current = true;
    setPhase("saving");
    try {
      const saved = await instructorApi.saveAssignmentGrade(submissionId,
        { score: value, feedbackText: feedback || null }, correcting);
      refreshAssignmentGradeLists(token);
      if (!current()) return;
      if (saved?.submissionId !== submissionId || !saved.id || !saved.graderId ||
          saved.score !== value || saved.feedbackText !== (feedback || null)) {
        throw new Error("Unexpected grade receipt.");
      }
      setScore(String(saved.score));
      setFeedback(saved.feedbackText ?? "");
      setNotice(correcting ? "Correction saved." : "Grade saved.");
      await checkPersistedGrade();
    } catch (reason) {
      const conflict = reason instanceof ApiError && reason.status === 409;
      const rejected = reason instanceof ApiError && [400, 401, 403, 404, 415, 422].includes(reason.status);
      if (!rejected) refreshAssignmentGradeLists(token);
      if (!current()) return;
      if (rejected) {
        setError(reason.message);
      } else {
        setNotice(conflict ? "A grade already exists. Check it before making a correction."
          : "The save could not be confirmed. Check the stored grade before saving again.");
        await checkPersistedGrade();
      }
    } finally {
      working.current = false;
      if (mounted.current) setPhase("idle");
    }
  }

  return (
    <form onSubmit={(event) => void save(event)} className="space-y-4 rounded-md border p-3">
      <section className="space-y-1">
        <h3 className="text-sm font-medium">
          {detail.score === null ? "No grade recorded" : <>Recorded grade {detail.score} / 100</>}
        </h3>
        {detail.feedbackText && <p className="whitespace-pre-wrap break-words text-sm">{detail.feedbackText}</p>}
      </section>
      <div className="space-y-2">
        <Label htmlFor="assignment-grade-score">Score (0–100)</Label>
        <Input id="assignment-grade-score" inputMode="decimal" value={score}
          onChange={(event) => setScore(event.target.value)} disabled={phase !== "idle"} />
      </div>
      <div className="space-y-2">
        <Label htmlFor="assignment-grade-feedback">Feedback (optional)</Label>
        <Textarea id="assignment-grade-feedback" rows={3} value={feedback}
          onChange={(event) => setFeedback(event.target.value)} disabled={phase !== "idle"} maxLength={4000} />
      </div>
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      {phase === "checking" ? <p role="status" className="text-sm">Checking stored grade…</p>
        : needsCheck ? <Button type="button" variant="outline" onClick={() => void checkAgain()}>Check stored grade</Button>
          : <Button type="submit" disabled={phase !== "idle" || unchanged}>
              {phase === "saving" ? "Saving…" : correcting ? "Save correction" : "Assign grade"}
            </Button>}
    </form>
  );
}
