import { useEffect, useState } from "react";
import { isPendingStatus, isSubmissionId, judgeApi, type SubmissionResult } from "@/features/courses/api/judge-api";
import { ApiError, getToken } from "@/lib/api-client";

const POLL_WINDOW_MS = 180_000;
const POLL_INTERVAL_MS = 2_000;
const REQUEST_TIMEOUT_MS = 10_000;
const MAX_CONSECUTIVE_FAILURES = 3;

interface ResultState {
  submissionId: string | null;
  phase: "idle" | "checking" | "complete" | "retrying" | "paused" | "failed" | "unavailable" | "unauthorized";
  result: SubmissionResult | null;
}

function initialState(submissionId: string | null): ResultState {
  return {
    submissionId,
    phase: submissionId === null ? "idle" : isSubmissionId(submissionId) ? "checking" : "unavailable",
    result: null,
  };
}

export function useSubmissionResult(activityId: string, submissionId: string | null, token: string) {
  const [state, setState] = useState(() => initialState(submissionId));
  const [check, setCheck] = useState(0);

  useEffect(() => {
    if (!isSubmissionId(submissionId)) return;
    const requestedId = submissionId;

    let stopped = false;
    let nextRead: number | undefined;
    let requestTimeout: number | undefined;
    let request: AbortController | undefined;
    let consecutiveFailures = 0;
    const deadline = performance.now() + POLL_WINDOW_MS;

    function update(phase: ResultState["phase"], result?: SubmissionResult | null) {
      setState((current) => ({
        submissionId,
        phase,
        result: result === undefined && current.submissionId === submissionId ? current.result : result ?? null,
      }));
    }

    function schedule(delay: number) {
      if (performance.now() + delay >= deadline) {
        update("paused");
      } else {
        nextRead = window.setTimeout(read, delay);
      }
    }

    async function read() {
      if (stopped) return;
      if (getToken() !== token) {
        update("unauthorized", null);
        return;
      }
      const remaining = deadline - performance.now();
      if (remaining <= 0) {
        update("paused");
        return;
      }

      const controller = new AbortController();
      request = controller;
      requestTimeout = window.setTimeout(() => controller.abort(), Math.min(REQUEST_TIMEOUT_MS, remaining));
      try {
        const result = await judgeApi.getSubmission(activityId, requestedId, controller.signal);
        if (stopped) return;
        if (getToken() !== token) {
          update("unauthorized", null);
          return;
        }
        consecutiveFailures = 0;
        if (isPendingStatus(result.status)) {
          update("checking", result);
          schedule(POLL_INTERVAL_MS);
        } else {
          update("complete", result);
        }
      } catch (error) {
        if (stopped) return;
        const status = error instanceof ApiError ? error.status : undefined;
        if (status === 401 || status === 403 || getToken() !== token) {
          update("unauthorized", null);
        } else if (status === 400 || status === 404) {
          update("unavailable", null);
        } else {
          consecutiveFailures++;
          const transient = controller.signal.aborted || error instanceof TypeError ||
            status === 0 || status === 429 || (status !== undefined && status >= 500);
          if (transient && consecutiveFailures < MAX_CONSECUTIVE_FAILURES) {
            update("retrying");
            schedule(POLL_INTERVAL_MS * 2 ** (consecutiveFailures - 1));
          } else {
            update("failed");
          }
        }
      } finally {
        window.clearTimeout(requestTimeout);
      }
    }

    update("checking");
    void read();
    return () => {
      stopped = true;
      window.clearTimeout(nextRead);
      window.clearTimeout(requestTimeout);
      request?.abort();
    };
  }, [activityId, submissionId, token, check]);

  return {
    ...(state.submissionId === submissionId ? state : initialState(submissionId)),
    checkResult: () => setCheck((previous) => previous + 1),
  };
}
