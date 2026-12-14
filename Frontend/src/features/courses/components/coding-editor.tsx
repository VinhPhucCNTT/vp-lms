import Editor, { loader } from "@monaco-editor/react";
import * as monaco from "monaco-editor";
import EditorWorker from "monaco-editor/esm/vs/editor/editor.worker.js?worker";
import CssWorker from "monaco-editor/esm/vs/language/css/css.worker.js?worker";
import HtmlWorker from "monaco-editor/esm/vs/language/html/html.worker.js?worker";
import JsonWorker from "monaco-editor/esm/vs/language/json/json.worker.js?worker";
import TypeScriptWorker from "monaco-editor/esm/vs/language/typescript/ts.worker.js?worker";
import { LoadingState } from "@/shared/components/api-states";

const workers: Record<string, new () => Worker> = {
  css: CssWorker,
  scss: CssWorker,
  less: CssWorker,
  html: HtmlWorker,
  handlebars: HtmlWorker,
  razor: HtmlWorker,
  json: JsonWorker,
  javascript: TypeScriptWorker,
  typescript: TypeScriptWorker,
};

// Supply the existing React wrapper with local Monaco assets before it mounts.
// Keep standard workers available because the wrapper loader is shared.
globalThis.MonacoEnvironment ??= {
  getWorker: (_workerId, label) => {
    const WorkerConstructor = workers[label] ?? EditorWorker;
    return new WorkerConstructor();
  },
};
loader.config({ monaco });

export default function CodingEditor({ value, onChange, language }: {
  value: string;
  onChange: (source: string) => void;
  language: "python" | "c" | "cpp" | "plaintext";
}) {
  return (
    <Editor
      height="100%"
      language={language}
      value={value}
      onChange={(source) => onChange(source ?? "")}
      loading={<LoadingState label="Loading code editor..." />}
      theme="vs-dark"
      options={{
        ariaLabel: "Source code",
        minimap: { enabled: false },
        fontSize: 14,
        padding: { top: 16 },
        scrollBeyondLastLine: false,
      }}
    />
  );
}
