declare module "monaco-editor/*?worker" {
  const WorkerConstructor: new () => Worker;
  export default WorkerConstructor;
}
