import { cn } from "@/lib/utils";
import { Tooltip, TooltipContent, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip";

export interface NavigatorQuestionState {
  questionId: string;
  answered: boolean;
  flagged: boolean;
  answerStatus?: "pending" | "needs-attention";
  flagStatus?: "pending" | "needs-attention";
}

interface QuestionNavigatorProps {
  states: NavigatorQuestionState[];
  currentIndex: number;
  onJump: (index: number) => void;
}

export function QuestionNavigator({ states, currentIndex, onJump }: QuestionNavigatorProps) {
  return (
    <TooltipProvider delayDuration={200}>
      <div className="grid grid-cols-5 gap-2">
        {states.map((state, i) => {
          const isCurrent = i === currentIndex;
          const status = [
            state.answered ? "Answered" : "Unanswered",
            state.flagged ? "Flagged" : null,
            state.answerStatus === "needs-attention" ? "Answer needs attention" :
              state.answerStatus === "pending" ? "Answer save pending" : null,
            state.flagStatus === "needs-attention" ? "Flag change needs attention" :
              state.flagStatus === "pending" ? "Flag save pending" : null,
          ].filter(Boolean).join(" · ");
          return (
            <Tooltip key={state.questionId}>
              <TooltipTrigger asChild>
                <button
                  onClick={() => onJump(i)}
                  aria-label={`Question ${i + 1}. ${status}`}
                  aria-current={isCurrent ? "step" : undefined}
                  className={cn(
                    "relative size-9 rounded-md text-xs font-medium transition-all flex items-center justify-center border",
                    isCurrent && "ring-2 ring-ring ring-offset-1",
                    state.answered && !state.flagged && "bg-primary text-primary-foreground border-primary",
                    !state.answered && !state.flagged && "bg-muted text-muted-foreground border-border",
                    state.flagged && "bg-warning text-warning-foreground border-warning"
                  )}
                >
                  {i + 1}
                  {(state.answerStatus || state.flagStatus) &&
                    <span className={cn("absolute right-0.5 top-0.5 size-1.5 rounded-full",
                      state.answerStatus === "needs-attention" || state.flagStatus === "needs-attention" ? "bg-destructive" : "bg-current")} />}
                </button>
              </TooltipTrigger>
              <TooltipContent side="top" className="text-xs">
                <p>Question {i + 1}</p>
                <p className="text-muted-foreground">
                  {status}
                </p>
              </TooltipContent>
            </Tooltip>
          );
        })}
      </div>
    </TooltipProvider>
  );
}
