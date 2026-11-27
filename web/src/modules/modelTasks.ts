/*
 * What a module's models do, in its own words: each module's folder may have a
 * `models.ts` exporting `MODEL_TASKS`, by the task names its manifest's `models` lists, or
 * `MODEL_TASK_KEYS`, the same as keys of its own text catalog (the namespace is the
 * module's id, the folder's name). The core names no module: the model library asks here and finds
 * a module's words or none.
 */
interface ModelTasksModule {
  MODEL_TASKS?: Readonly<Record<string, string>>;
  MODEL_TASK_KEYS?: Readonly<Record<string, string>>;
  /** What the module's switch says while no model of a task is installed, as keys of its catalog. */
  MISSING_TASK_KEYS?: Readonly<Record<string, string>>;
}

const FILES = import.meta.glob<ModelTasksModule>('./*/models.ts', { eager: true });

const TASKS: Readonly<Record<string, string>> = Object.values(FILES).reduce<Record<string, string>>(
  (all, module) => ({ ...all, ...(module.MODEL_TASKS ?? {}) }),
  {},
);

const KEYS: ReadonlyMap<string, { module: string; key: string }> = new Map(
  Object.entries(FILES).flatMap(([file, module]) => {
    const folder = /^\.\/([^/]+)\//.exec(file)?.[1];
    return folder === undefined
      ? []
      : Object.entries(module.MODEL_TASK_KEYS ?? {}).map(
          ([task, key]) => [task, { module: folder, key }] as const,
        );
  }),
);

const MISSING: ReadonlyMap<string, { module: string; key: string }> = new Map(
  Object.entries(FILES).flatMap(([file, module]) => {
    const folder = /^\.\/([^/]+)\//.exec(file)?.[1];
    return folder === undefined
      ? []
      : Object.entries(module.MISSING_TASK_KEYS ?? {}).map(
          ([task, key]) => [`${folder}:${task}`, { module: folder, key }] as const,
        );
  }),
);

/** Where a module keeps what it says while no model of this task is installed; null when it says nothing of its own. */
export function moduleMissingKey(
  module: string,
  task: string,
): { module: string; key: string } | null {
  return MISSING.get(`${module}:${task}`) ?? null;
}

/** What a module's model of this task does; null when no module says. */
export function moduleTaskWords(task: string): string | null {
  return TASKS[task] ?? null;
}

/** Where a module keeps what its model of this task does: its catalog's namespace and key; null when none does. */
export function moduleTaskKey(task: string): { module: string; key: string } | null {
  return KEYS.get(task) ?? null;
}
