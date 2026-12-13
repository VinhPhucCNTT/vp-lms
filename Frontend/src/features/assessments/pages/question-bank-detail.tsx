import { useCallback, useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { ArrowLeftIcon, PlusIcon } from "lucide-react";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { PageHeader } from "@/shared/components/page-header";
import { questionTypeLabels } from "../assessment-question-management-api";
import { BankQuestionForm } from "../components/assessment-question-form";
import { BankMetadataForm, BankPagination, ConfirmBankRemoval } from "../components/question-bank-controls";
import { editInput, questionBankApi, type ManagedBankQuestion } from "../question-bank-api";
import { useQuestionBankSession, useQuestionBankWorkspace } from "../use-question-bank-workspace";

const banksPath = "/instructor/question-banks";
type Editor = { kind: "bank" } | { kind: "question"; question: ManagedBankQuestion | null };
type Removal = { kind: "bank" } | { kind: "question"; question: ManagedBankQuestion };

export function QuestionBankDetail() {
  const { bankId } = useParams<{ bankId: string }>();
  const session = useQuestionBankSession();
  if (!session || !bankId) return <ErrorState message="This question bank is unavailable." />;
  return <OwnedBank key={JSON.stringify([session.key, bankId])} bankId={bankId} session={session} />;
}

function OwnedBank({ bankId, session }: { bankId: string; session: { id: string; key: string } }) {
  const navigate = useNavigate();
  const [page, setPage] = useState(1);
  const [editor, setEditor] = useState<Editor | null>(null);
  const [removal, setRemoval] = useState<Removal | null>(null);
  const [checkFirstPage, setCheckFirstPage] = useState(false);
  const read = useCallback(async (signal: AbortSignal) => {
    const [bank, questions] = await Promise.all([
      questionBankApi.detail(bankId, session.id, signal),
      questionBankApi.questions(bankId, page, session.id, signal),
    ]);
    return { bank, questions };
  }, [bankId, page, session.id]);
  const { state, reload, canWrite, saving, needsRead, problem, notice, write } = useQuestionBankWorkspace(session, read);
  const saved = state.kind === "ready" ? state.value : null;

  function closeEditor() { setEditor(null); }
  function closeRemoval() { setRemoval(null); }

  const back = <Button variant="outline" asChild>
    <Link to={banksPath}><ArrowLeftIcon className="size-4" /> Back to Question Banks</Link>
  </Button>;

  return (
    <div className="space-y-6">
      <PageHeader title={saved?.bank.name ?? "Question Bank"} description={saved?.bank.description ?? undefined}
        breadcrumbs={[
          { label: "Dashboard", href: "/instructor" },
          { label: "Question Banks", href: banksPath },
          { label: saved?.bank.name ?? "Question Bank" },
        ]}
        actions={back} />
      {saving && <p role="status" className="text-sm text-muted-foreground">Saving changes…</p>}
      {notice && <p role="status" className="text-sm">{notice}</p>}
      {problem && <div role="alert" className="flex flex-wrap items-center gap-3 rounded-md border p-3 text-sm">
        <p>{problem}</p>
        {needsRead && <Button size="sm" variant="outline" onClick={() => {
          if (checkFirstPage) setPage(1);
          setCheckFirstPage(false);
          reload();
        }}>Check saved content</Button>}
      </div>}
      {state.kind === "loading" && <LoadingState label="Loading question bank…" />}
      {state.kind === "error" && (state.unavailable
        ? <EmptyState message="This question bank is unavailable." />
        : <ErrorState message="The question bank could not be loaded." onRetry={reload} />)}
      {saved && <>
        <Card>
          <CardContent className="flex flex-wrap items-center justify-between gap-4 p-4">
            <div>
              <p className="text-sm font-medium">{saved.bank.courseTitle ?? "Course unavailable"}</p>
              <p className="text-sm text-muted-foreground">
                {saved.bank.questionCount} {saved.bank.questionCount === 1 ? "question" : "questions"}
              </p>
            </div>
            <div className="flex flex-wrap gap-2">
              <Button variant="outline" disabled={!canWrite || editor !== null}
                onClick={() => setEditor({ kind: "bank" })}>Edit bank</Button>
              <Button variant="outline" disabled={!canWrite || editor !== null}
                onClick={() => setRemoval({ kind: "bank" })}>Remove bank</Button>
            </div>
          </CardContent>
        </Card>
        {editor?.kind === "bank" && <BankMetadataForm initial={saved.bank} disabled={!canWrite}
          onSave={metadata => void write(() => questionBankApi.edit(bankId, metadata, session.id),
            closeEditor, "Bank details saved.", closeEditor)} onCancel={closeEditor} />}
        <Card>
          <CardHeader className="flex flex-row flex-wrap items-center justify-between gap-3">
            <CardTitle>Questions</CardTitle>
            <Button disabled={!canWrite || editor !== null} onClick={() => setEditor({ kind: "question", question: null })}>
              <PlusIcon className="size-4" /> Add question
            </Button>
          </CardHeader>
          <CardContent className="space-y-4">
            {editor?.kind === "question" && <BankQuestionForm key={editor.question?.id ?? "new"} editing={editor.question !== null}
              initial={editor.question ? editInput(editor.question) : undefined} disabled={!canWrite}
              onSave={input => {
                const questionId = editor.question?.id ?? null;
                void write(() => questionBankApi.saveQuestion(bankId, questionId, input, session.id),
                  () => { closeEditor(); if (!questionId) setPage(1); },
                  questionId ? "Question saved." : "Question added.", () => {
                    closeEditor();
                    setCheckFirstPage(questionId === null);
                  });
              }} onCancel={closeEditor} />}
            {saved.questions.maxCount === 0 && <EmptyState message="No questions in this bank yet." />}
            {saved.questions.data.map(question => <QuestionRow key={question.id} question={question}
              disabled={!canWrite || editor !== null} onEdit={() => setEditor({ kind: "question", question })}
              onRemove={() => setRemoval({ kind: "question", question })} />)}
            <BankPagination {...saved.questions} label="Bank question pages" disabled={editor !== null || saving || needsRead}
              onPage={next => { setPage(next); reload(); }} />
          </CardContent>
        </Card>
        <ConfirmBankRemoval target={removal?.kind === "bank"
          ? { title: "Remove question bank?", description: `Remove “${saved.bank.name}” and hide its questions from your bank list.`,
            action: "Remove bank" }
          : removal?.kind === "question"
            ? { title: "Remove question?", description: removal.question.prompt, action: "Remove question" } : null}
          disabled={!canWrite} onCancel={closeRemoval} onConfirm={() => {
            closeRemoval();
            if (removal?.kind === "bank") {
              void write(() => questionBankApi.remove(bankId, session.id), () => navigate(banksPath, { replace: true }),
                "Bank removed.", closeRemoval);
            } else if (removal?.kind === "question") {
              const { question } = removal;
              void write(() => questionBankApi.removeQuestion(bankId, question.id, session.id), () => {
                const lastPage = Math.max(1, Math.ceil((saved.questions.maxCount - 1) / saved.questions.pageSize));
                setPage(Math.min(page, lastPage));
              }, "Question removed.", closeRemoval);
            }
          }} />
      </>}
    </div>
  );
}

function QuestionRow({ question, disabled, onEdit, onRemove }: {
  question: ManagedBankQuestion; disabled: boolean; onEdit: () => void; onRemove: () => void;
}) {
  const input = editInput(question);
  const content = input?.content;
  return (
    <article className="space-y-3 rounded-lg border p-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0 flex-1 space-y-2">
          <Badge variant="secondary">{input ? questionTypeLabels[input.type] : question.type}</Badge>
          <p className="whitespace-pre-wrap break-words text-sm">{question.prompt}</p>
        </div>
        <div className="flex gap-2">
          <Button variant="outline" size="sm" disabled={disabled || !input} onClick={onEdit}>Edit question</Button>
          <Button variant="ghost" size="sm" disabled={disabled} onClick={onRemove}>Remove question</Button>
        </div>
      </div>
      {content ? <details className="space-y-2 text-sm">
        <summary className="w-fit cursor-pointer font-medium">Grading content</summary>
        {"options" in content && <ul className="list-disc space-y-1 pl-5">
          {content.options.map(option => <li key={option.id} className="break-words">
            {option.text}{option.isCorrect && <Badge variant="success" className="ml-2">Correct</Badge>}
          </li>)}
        </ul>}
        {"acceptedAnswers" in content && <>
          <p>{content.isCaseSensitive ? "Match case" : "Ignore case"}</p>
          <ul className="list-disc space-y-1 pl-5">{content.acceptedAnswers.map((answer, index) =>
            <li key={index} className="break-words">{answer}</li>)}</ul>
        </>}
        {"correctAnswer" in content && <p>Correct answer {content.correctAnswer ? "True" : "False"}</p>}
      </details> : <p className="text-sm text-muted-foreground">{question.contentIssue ?? "Grading content is unavailable."}</p>}
    </article>
  );
}
