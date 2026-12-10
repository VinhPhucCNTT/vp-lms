import * as React from "react";
import { ClockIcon } from "lucide-react";
import { cn } from "@/lib/utils";

type CountdownTimerProps = ({
  startTime: string;
  durationMinutes: number;
  expiresAt?: never;
  serverNow?: never;
  receivedAt?: never;
} | {
  startTime?: never;
  durationMinutes?: never;
  expiresAt: string;
  serverNow: string;
  receivedAt: number;
}) & {
  onExpire?: () => void;
  className?: string;
}

export function CountdownTimer({ startTime, durationMinutes, expiresAt, serverNow, receivedAt, onExpire, className }: CountdownTimerProps) {
  const deadline = React.useMemo(() => {
    const remainingMs = expiresAt && serverNow
      ? Date.parse(expiresAt) - Date.parse(serverNow)
      : Date.parse(startTime ?? "") + (durationMinutes ?? 0) * 60_000 - Date.now();
    return (receivedAt ?? performance.now()) + remainingMs;
  }, [startTime, durationMinutes, expiresAt, serverNow, receivedAt]);
  const calculateRemaining = React.useCallback(() => Math.max(0, Math.ceil((deadline - performance.now()) / 1000)), [deadline]);
  const [remaining, setRemaining] = React.useState(calculateRemaining);

  React.useEffect(() => {
    const interval = setInterval(() => {
      const r = calculateRemaining();
      setRemaining(r);
      if (r <= 0) {
        clearInterval(interval);
        onExpire?.();
      }
    }, 1000);
    return () => clearInterval(interval);
  }, [calculateRemaining, onExpire]);

  const minutes = Math.floor(remaining / 60);
  const seconds = remaining % 60;
  const isLow = remaining <= 300;
  const isCritical = remaining <= 60;

  return (
    <div
      className={cn(
        "flex items-center gap-2 rounded-lg border px-3 py-2 font-mono text-sm font-medium tabular-nums",
        isCritical
          ? "border-destructive bg-destructive text-destructive-foreground"
          : isLow
            ? "border-warning bg-warning text-warning-foreground"
            : "border-border bg-muted/30 text-foreground",
        className
      )}
    >
      <ClockIcon className="size-4" />
      <span>
        {String(minutes).padStart(2, "0")}:{String(seconds).padStart(2, "0")}
      </span>
    </div>
  );
}
