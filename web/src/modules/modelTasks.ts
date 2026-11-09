/*
 * What a module's models do, in its own words: each module's folder may have a
 * `models.ts` exporting `MODEL_TASKS`, by the task names its manifest's `models` lists. The core
 * names no module: the model library asks here and finds a module's words or none.
 */
interface ModelTasksModule {
  MODEL_TASKS?: Readonly<Record<string, string>>;
}

const TASKS: Readonly<Record<string, string>> = Object.values(
  import.meta.glob<ModelTasksModule>('./*/models.ts', { eager: true }),
).reduce<Record<string, string>>((all, module) => ({ ...all, ...(module.MODEL_TASKS ?? {}) }), {});

/** What a module's model of this task does; null when no module says. */
export function moduleTaskWords(task: string): string | null {
  return TASKS[task] ?? null;
}
