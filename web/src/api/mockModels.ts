import {
  PROBLEM_MODEL_LIBRARY,
  type ModelCard,
  type ModelLibrary,
  type ModelLibraryReason,
  type ModelLinkProgress,
  type ModelLinkRequest,
  type ModelTest,
  type ModuleModelDownload,
} from './types';
import { forbidden, noContent, notFound, ok, problem, type Answer } from './mockPhase1b';

interface MockManifest {
  id: string;
  models?: string[];
  /** Tasks it can run without: their models are never needed. */
  optionalModels?: string[];
  /** The admin's choice among the module's models (2026-11-16): its setting, and the field naming a set. */
  modelChoice?: { setting: string; by: string };
}

/** The modules' manifests: a model's module is the one whose manifest lists its task, as the server finds it. */
const MANIFESTS = Object.values(
  import.meta.glob<{ default: MockManifest }>('../modules/*/manifest.json', {
    eager: true,
  }),
).map((module) => module.default);

/**
 * What the catalogue says of a model beyond its card: the fields that group a set (embedModel),
 * and optional for a model used beside the others when needed, as models.json has them.
 */
const ENTRY_FIELDS: Readonly<Record<string, { fields?: Record<string, string>; optional?: true }>> =
  {
    'easyocr-cyrillic-g2': { optional: true },
    'siglip2-b16-224-image': { fields: { embedModel: 'siglip2-b16-224', title: 'SigLIP 2 B/16' } },
    'siglip2-b16-224-text': { fields: { embedModel: 'siglip2-b16-224', title: 'SigLIP 2 B/16' } },
    'mobileclip2-s0-image': { fields: { embedModel: 'mobileclip2-s0', title: 'MobileCLIP2-S0' } },
    'mobileclip2-s0-text': { fields: { embedModel: 'mobileclip2-s0', title: 'MobileCLIP2-S0' } },
  };

const isPresent = (model: ModelCard) => model.state === 'installed' || model.state === 'built_in';

/**
 * How each model is used, as the server's ModelUsage says it: the detector detection.model
 * names; a module's optional model when needed; a module with a model choice the complete set its
 * setting names, else the first complete one, the others fallbacks it may choose; any other task its
 * first present model.
 */
export function modelUsage(
  models: readonly ModelCard[],
  inForce: string,
  setting: (path: string) => unknown,
): Map<string, Pick<ModelCard, 'usage' | 'choice' | 'set'>> {
  const roles = new Map<string, Pick<ModelCard, 'usage' | 'choice' | 'set'>>();
  for (const model of models) {
    roles.set(model.name, {
      usage: model.task === 'detect' && model.name === inForce ? 'in_use' : 'not_used',
      choice: null,
      set: null,
    });
  }
  for (const manifest of MANIFESTS) {
    const tasks = (manifest.models ?? []).filter((task) => task !== 'detect');
    if (tasks.length === 0) continue;
    const own = models.filter((model) => tasks.includes(model.task));
    for (const model of own) {
      if (isPresent(model) && ENTRY_FIELDS[model.name]?.optional) {
        roles.set(model.name, { usage: 'when_needed', choice: null, set: null });
      }
    }
    const required = own.filter((model) => !ENTRY_FIELDS[model.name]?.optional);
    const choice = manifest.modelChoice;
    if (choice === undefined) {
      for (const task of tasks) {
        const first = required.find((model) => model.task === task && isPresent(model));
        if (first) roles.set(first.name, { usage: 'in_use', choice: null, set: null });
      }
      continue;
    }
    const sets = new Map<string, ModelCard[]>();
    for (const model of required) {
      const name = ENTRY_FIELDS[model.name]?.fields?.[choice.by];
      if (name !== undefined) sets.set(name, [...(sets.get(name) ?? []), model]);
    }
    const complete = [...sets.entries()]
      .filter(([, members]) => {
        const present = members.filter(isPresent);
        return (
          tasks.every((task) => present.some((model) => model.task === task)) &&
          new Set(present.map((model) => model.version)).size === 1
        );
      })
      .map(([name]) => name);
    const named = setting(choice.setting);
    const used =
      typeof named === 'string' && complete.includes(named) ? named : (complete[0] ?? null);
    // Every model of a set carries it, installed or not: the page shows the set as one block.
    for (const [name, members] of sets) {
      const whole = complete.includes(name);
      const label =
        members.map((model) => ENTRY_FIELDS[model.name]?.fields?.title).find(Boolean) ?? name;
      const set = { setting: choice.setting, value: name, label, complete: whole };
      for (const model of members) {
        const was = roles.get(model.name);
        roles.set(
          model.name,
          !whole || !isPresent(model)
            ? { usage: was?.usage ?? 'not_used', choice: was?.choice ?? null, set }
            : name === used
              ? { usage: 'in_use', choice: null, set }
              : { usage: 'fallback', choice: { setting: choice.setting, value: name, label }, set },
        );
      }
    }
  }
  return roles;
}

const moduleOf = (task: string): string | null =>
  MANIFESTS.find((manifest) => manifest.models?.includes(task))?.id ?? null;

/** The model tasks the named modules' manifests list. */
export const modelTasksOf = (moduleIds: readonly string[]): string[] =>
  MANIFESTS.filter((manifest) => moduleIds.includes(manifest.id)).flatMap(
    (manifest) => manifest.models ?? [],
  );

/** The size of a model fetched from a link in the mock. */
const LINK_BYTES = 12_000_000;
/** A download in the mock moves on by this share of the file at each read of the library. */
const DOWNLOAD_STEP = 0.35;

/** The catalogue as the box ships it, and the plate module's two models. */
function catalogue(): ModelCard[] {
  const card = (
    model: Partial<ModelCard> & Pick<ModelCard, 'name' | 'task' | 'family' | 'size'>,
  ): ModelCard => ({
    version: '1',
    module: moduleOf(model.task),
    licence: 'not recorded',
    licenceUrl: null,
    trainingData: 'not recorded',
    state: 'not_installed',
    custom: false,
    downloadable: false,
    offered: false,
    inUse: false,
    done: null,
    inferenceMs: null,
    notTakenByAiHost: false,
    notLoadedByAiHost: false,
    refusedByAiHost: false,
    usage: 'not_used',
    choice: null,
    set: null,
    ...model,
  });
  return [
    card({
      name: 'yolo26n',
      version: '2026-11-02-88690e11',
      task: 'detect',
      family: 'yolo-e2e',
      size: 9_942_036,
      licence: 'Ultralytics licence, or the Ultralytics Enterprise licence',
      licenceUrl: 'https://github.com/ultralytics/ultralytics/blob/v8.4.188/LICENSE',
      trainingData: 'COCO train2017 (80 classes)',
      state: 'built_in',
      offered: true,
      inferenceMs: 11.5,
    }),
    card({
      name: 'yolo26s',
      version: '2026-11-11-8263eba6',
      task: 'detect',
      family: 'yolo-e2e',
      size: 38_291_209,
      licence: 'Ultralytics licence, or the Ultralytics Enterprise licence',
      licenceUrl: 'https://github.com/ultralytics/ultralytics/blob/v8.4.188/LICENSE',
      trainingData: 'COCO train2017 (80 classes)',
    }),
    card({
      name: 'yolo11n',
      version: '2026-10-25-0174f479',
      task: 'detect',
      family: 'yolo',
      size: 10_741_396,
      licence: 'Ultralytics licence, or the Ultralytics Enterprise licence',
      trainingData: 'COCO train2017 (80 classes)',
    }),
    card({
      name: 'dfine-n',
      version: '2026-10-25-4a2d460e',
      task: 'detect',
      family: 'detr-post',
      size: 15_464_177,
      licence: 'Apache-2.0',
      licenceUrl: 'https://github.com/Peterande/D-FINE/blob/master/LICENSE',
      trainingData: 'COCO train2017',
    }),
    card({
      name: 'oim-v9t-384',
      task: 'plate_detect',
      family: 'plate-yolo-e2e',
      size: 7_771_218,
      licence: 'Code MIT; weights licence not stated',
      downloadable: true,
    }),
    card({
      name: 'fpo-cct-xs-v2',
      task: 'plate_ocr',
      family: 'plate-ocr-slots',
      size: 3_344_292,
      licence: 'MIT',
      downloadable: true,
    }),
    // The plates' Cyrillic reader: optional, read beside the fixed-slot one for formats that need it.
    card({
      name: 'easyocr-cyrillic-g2',
      version: '2026-11-16-ec6f003c',
      task: 'plate_ocr',
      family: 'plate-ocr-ctc',
      size: 15_251_318,
      licence: 'Apache-2.0 (JaidedAI/EasyOCR)',
      downloadable: true,
    }),
    // Smart search's two models of two towers each, as `models.json` lists them.
    card({
      name: 'siglip2-b16-224-image',
      version: '2026-11-16-6233b0d8',
      task: 'image_embed',
      family: 'embed-image',
      size: 372_034_870,
      licence: 'Apache-2.0 (to verify)',
      licenceUrl: 'https://huggingface.co/google/siglip2-base-patch16-224',
      trainingData: 'WebLI (multilingual), per its model card (to verify)',
      downloadable: true,
    }),
    card({
      name: 'siglip2-b16-224-text',
      version: '2026-11-16-6233b0d8',
      task: 'text_embed',
      family: 'embed-text',
      size: 532_403_957,
      licence: 'Apache-2.0 (to verify)',
      licenceUrl: 'https://huggingface.co/google/siglip2-base-patch16-224',
      trainingData: 'WebLI (multilingual), per its model card (to verify)',
      downloadable: true,
    }),
    card({
      name: 'mobileclip2-s0-image',
      version: '2026-11-16-a3a6810b',
      task: 'image_embed',
      family: 'embed-image',
      size: 45_746_720,
      licence: 'Apple ML research licence (weights) (to verify)',
      trainingData: 'DFNDR-2B, per its model card (to verify)',
      downloadable: true,
    }),
    card({
      name: 'mobileclip2-s0-text',
      version: '2026-11-16-a3a6810b',
      task: 'text_embed',
      family: 'embed-text',
      size: 255_767_085,
      licence: 'Apple ML research licence (weights) (to verify)',
      trainingData: 'DFNDR-2B, per its model card (to verify)',
      downloadable: true,
    }),
  ];
}

/** A catalogue model by name: the Detection status card's facts for the model in use come from the same entry. */
export function catalogueModel(name: string): ModelCard | undefined {
  return catalogue().find((model) => model.name === name);
}

const refused = (reason: ModelLibraryReason, status = 409) =>
  problem(status, 'The model library did not do that', { type: PROBLEM_MODEL_LIBRARY, reason });

export interface MockModelsEnv {
  mayManageSystem(): boolean;
  /** The model `detection.model` names now. */
  detectionModel(): string;
  /** A setting's global value: a module's model choice is read through it, by the path its manifest names. */
  globalSetting?(path: string): unknown;
}

/** The models of one module as one download, for the routes of the modules. */
export interface MockModuleModels {
  /** Every running download comes a step further, as at each read of the library. */
  step: () => void;
  progress: (moduleId: string) => ModuleModelDownload | null;
  /** `size`: the bytes the admin was shown; refused when they are others. */
  start: (moduleId: string, size: number) => Answer<undefined>;
  /** False when none runs. */
  stop: (moduleId: string) => boolean;
}

/** The model library routes of the mock: downloads move on as the page reads the library. */
export function createMockModels(env: MockModelsEnv) {
  const models = catalogue();
  const families = ['yolo-e2e', 'yolo', 'detr-post'];
  const find = (name: string) => models.find((model) => model.name === name);
  /** Puts each model's usage on its card, from the settings as they are now. */
  const usage = () => {
    const roles = modelUsage(models, env.detectionModel(), (path) => env.globalSetting?.(path));
    for (const model of models) Object.assign(model, roles.get(model.name));
  };

  /** Every running download comes a step further. */
  const step = () => {
    for (const model of models) {
      if (model.state !== 'downloading') continue;
      const done = Math.min(model.size, (model.done ?? 0) + Math.ceil(model.size * DOWNLOAD_STEP));
      model.done = done;
      if (done >= model.size) {
        model.state = 'installed';
        model.done = null;
      }
    }
  };

  const library = (): ModelLibrary => {
    const inForce = env.detectionModel();
    step();
    for (const model of models) {
      model.offered =
        model.task === 'detect' && (model.state === 'built_in' || model.state === 'installed');
      model.inUse = model.name === inForce;
    }
    usage();
    return { models: models.map((model) => ({ ...model })), customFamilies: families };
  };

  const admin = <Body>(answer: () => Answer<Body>): Answer<Body> =>
    env.mayManageSystem() ? answer() : forbidden();

  /** The links asked for, by the custom model's name. */
  const links = new Map<string, ModelLinkProgress>();
  const linkFamily = new Map<string, string>();
  /** Why a custom model of this name and format cannot be added; null when it can. */
  const mayAdd = (name: string, family: string) => {
    if (!families.includes(family)) return refused('BadFamily', 422);
    if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/.test(name) || name.includes('..')) {
      return refused('BadName', 422);
    }
    return null;
  };
  /** A custom model whose file has come: it waits for its test. */
  const addCustom = (name: string, family: string, size: number): ModelCard => {
    const added: ModelCard = {
      name,
      usage: 'not_used',
      choice: null,
      set: null,
      task: 'detect',
      module: moduleOf('detect'),
      downloadable: false,
      inUse: false,
      done: null,
      notTakenByAiHost: false,
      notLoadedByAiHost: false,
      refusedByAiHost: false,
      version: 'custom',
      family,
      size,
      licence: 'not recorded',
      licenceUrl: null,
      trainingData: 'not recorded',
      state: 'unconfirmed',
      custom: true,
      offered: false,
      inferenceMs: null,
    };
    models.push(added);
    return added;
  };

  const handlers = {
    'GET intelligence/models': () => admin(() => ok(200, library())),
    'POST intelligence/models/{name}/download': (_request: undefined, name: string) =>
      admin<undefined>(() => {
        const model = find(name);
        if (!model || model.custom) return notFound('No such model');
        if (model.state === 'built_in') return refused('BuiltIn');
        if (!model.downloadable) return refused('NoSource');
        if (model.state === 'installed') return refused('Present');
        model.state = 'downloading';
        model.done = 0;
        return { kind: 'ok' as const, status: 202 as const, body: undefined };
      }),
    'DELETE intelligence/models/{name}/download': (_request: undefined, name: string) =>
      admin<undefined>(() => {
        const model = find(name);
        if (model?.state !== 'downloading') return notFound('No download runs');
        model.state = 'not_installed';
        model.done = null;
        return noContent;
      }),
    'PUT intelligence/models/{name}': (request: Blob, name: string, query: URLSearchParams) =>
      admin<ModelCard>(() => {
        const model = find(name);
        if (model && !model.custom) {
          if (model.state === 'built_in') return refused('BuiltIn');
          if (request.size !== model.size) return refused('HashDiffers', 422);
          model.state = 'installed';
          return ok(200, { ...model, offered: model.task === 'detect' });
        }
        if (model) return refused('Taken');
        const family = query.get('family') ?? '';
        const why = mayAdd(name, family);
        if (why !== null) return why;
        return ok(200, { ...addCustom(name, family, request.size) });
      }),
    'POST intelligence/models/{name}/link': (request: ModelLinkRequest, name: string) =>
      admin<undefined>(() => {
        if (!/^https:\/\/[^@/]+(\/|$)/.test(request.url)) return refused('BadLink', 422);
        if (find(name)) return refused('Taken');
        const why = mayAdd(name, request.family);
        if (why !== null) return why;
        // An address that is no .onnx file answers with a web page, as a repository's front page does.
        links.set(
          name,
          new URL(request.url).pathname.endsWith('.onnx')
            ? { state: 'downloading', done: 0, total: LINK_BYTES, reason: null }
            : { state: 'failed', done: 0, total: null, reason: 'NotAFile' },
        );
        linkFamily.set(name, request.family);
        return { kind: 'ok' as const, status: 202 as const, body: undefined };
      }),
    // Moves on at each read, as the library's downloads do.
    'GET intelligence/models/{name}/link': (_request: undefined, name: string) =>
      admin<ModelLinkProgress>(() => {
        const link = links.get(name);
        if (!link) return notFound('No download runs');
        if (link.state === 'downloading') {
          link.done = Math.min(LINK_BYTES, link.done + Math.ceil(LINK_BYTES * DOWNLOAD_STEP));
          if (link.done >= LINK_BYTES) {
            link.state = 'done';
            addCustom(name, linkFamily.get(name) ?? 'yolo', LINK_BYTES);
          }
        }
        return ok(200, { ...link });
      }),
    'DELETE intelligence/models/{name}/link': (_request: undefined, name: string) =>
      admin<undefined>(() => {
        const link = links.get(name);
        if (link?.state !== 'downloading') return notFound('No download runs');
        links.set(name, { ...link, state: 'failed', reason: 'Stopped' });
        return noContent;
      }),
    'POST intelligence/models/{name}/confirm': (_request: undefined, name: string) =>
      admin<undefined>(() => {
        const model = find(name);
        if (!model) return notFound('No such model');
        if (model.state !== 'unconfirmed') return refused('NotPending');
        model.state = 'installed';
        return noContent;
      }),
    'DELETE intelligence/models/{name}': (_request: undefined, name: string) =>
      admin<undefined>(() => {
        const model = find(name);
        if (!model) return notFound('No such model');
        if (model.state === 'built_in') return refused('BuiltIn');
        // As the box: whatever uses it now stays, a module's model in use or used when needed too.
        usage();
        if (
          model.name === env.detectionModel() ||
          model.usage === 'in_use' ||
          model.usage === 'when_needed'
        ) {
          return problem(409, 'The model library did not do that', {
            type: PROBLEM_MODEL_LIBRARY,
            reason: 'InUse',
            ...(model.module === null ? {} : { usedBy: model.module }),
          });
        }
        if (model.custom) {
          models.splice(models.indexOf(model), 1);
        } else {
          if (model.state === 'not_installed') return notFound('Not installed');
          model.state = 'not_installed';
        }
        return noContent;
      }),
    'POST intelligence/models/{name}/test': (request: Blob, name: string, query: URLSearchParams) =>
      admin<ModelTest>(() => {
        const model = find(name);
        if (!model) return notFound('No such model');
        const width = Number(query.get('width'));
        const height = Number(query.get('height'));
        if (request.size !== width * height * 3) {
          return problem(422, 'The picture cannot be used', {
            errors: [{ path: 'body', message: 'The picture was cut off.' }],
          });
        }
        return ok(200, {
          inferenceMs: 14.2,
          device: 'cpu',
          detections: [
            {
              label: 'person',
              subLabel: null,
              score: 0.91,
              x: 0.18,
              y: 0.22,
              width: 0.16,
              height: 0.55,
            },
            {
              label: 'vehicle',
              subLabel: 'car',
              score: 0.84,
              x: 0.52,
              y: 0.48,
              width: 0.38,
              height: 0.3,
            },
          ],
        });
      }),
  };
  /**
   * Whether every task has a model it can use (a complete set of a model choice; an optional model
   * alone never), as `GET modules` asks for `needs_models`.
   */
  const present = (tasks: readonly string[]) => {
    usage();
    return tasks.every((task) =>
      models.some(
        (model) =>
          model.task === task && (task === 'detect' ? isPresent(model) : model.usage === 'in_use'),
      ),
    );
  };
  /** Whether the catalogue has a model of every task, present or not: `unavailable` without one. */
  const catalogued = (tasks: readonly string[]) =>
    tasks.every((task) => models.some((model) => model.task === task));
  /**
   * The tasks no installed model does, each with the family of its first catalogued model that is
   * not optional, as `GET modules` names them while a module needs models.
   */
  const missing = (tasks: readonly string[]) =>
    tasks.flatMap((task) => {
      const own = models.filter(
        (model) => model.task === task && ENTRY_FIELDS[model.name]?.optional !== true,
      );
      const first = own[0];
      return first === undefined || own.some(isPresent) ? [] : [{ task, family: first.family }];
    });

  const runs = (model: ModelCard) => model.state === 'downloading';
  const sizeOf = (all: readonly ModelCard[]) => all.reduce((sum, model) => sum + model.size, 0);
  /**
   * What a module still needs, as the server's ModelUsage.ToInstall picks it: one set of a model
   * choice (the one its setting names, else one on its way, else one partly installed, else the
   * first), or the first
   * model of each task that has none; never an optional one.
   */
  const toInstall = (moduleId: string): ModelCard[] => {
    const manifest = MANIFESTS.find((one) => one.id === moduleId);
    if (!manifest) return [];
    const tasks = (manifest.models ?? []).filter(
      (task) => !(manifest.optionalModels ?? []).includes(task),
    );
    if (present(tasks)) return [];
    let usable = models.filter(
      (model) => tasks.includes(model.task) && ENTRY_FIELDS[model.name]?.optional !== true,
    );
    const choice = manifest.modelChoice;
    if (choice !== undefined) {
      const setOf = (model: ModelCard) => ENTRY_FIELDS[model.name]?.fields?.[choice.by];
      const named = env.globalSetting?.(choice.setting);
      const chosen =
        usable.map(setOf).find((set) => set !== undefined && set === named) ??
        usable.filter(runs).map(setOf).find(Boolean) ??
        usable.filter(isPresent).map(setOf).find(Boolean) ??
        usable.map(setOf).find(Boolean);
      usable = usable.filter((model) => setOf(model) === chosen);
    }
    return tasks.flatMap((task) => {
      const own = usable.filter((model) => model.task === task);
      const first = own.find(runs) ?? own[0];
      return first === undefined || own.some(isPresent) ? [] : [first];
    });
  };
  /** The models each module's last download was asked for: its progress counts those done too. */
  const groups = new Map<string, readonly ModelCard[]>();
  const ofModule: MockModuleModels = {
    step,
    progress(moduleId) {
      const needed = toInstall(moduleId);
      const left = needed.filter((model) => !runs(model));
      if (left.length > 0) {
        return left.some((model) => !model.downloadable)
          ? null
          : { size: sizeOf(left), done: 0, models: left.length, running: false, failed: null };
      }
      if (needed.length === 0) return null;
      const group = groups.get(moduleId) ?? [];
      const counted = needed.every((model) => group.includes(model)) ? group : needed;
      return {
        size: sizeOf(counted),
        done:
          sizeOf(counted.filter((model) => !runs(model))) +
          counted.reduce((sum, model) => sum + (model.done ?? 0), 0),
        models: counted.length,
        running: true,
        failed: null,
      };
    },
    start(moduleId, size) {
      const needed = toInstall(moduleId);
      const left = needed.filter((model) => !runs(model));
      if (needed.length === 0) return refused('Present');
      if (left.some((model) => !model.downloadable)) return refused('NoSource');
      if (left.length > 0) {
        if (sizeOf(left) !== size) return refused('SizeChanged');
        groups.set(moduleId, needed);
      }
      for (const model of left) {
        model.state = 'downloading';
        model.done = 0;
      }
      return { kind: 'ok', status: 202, body: undefined };
    },
    stop(moduleId) {
      const running = toInstall(moduleId).filter(runs);
      for (const model of running) {
        model.state = 'not_installed';
        model.done = null;
      }
      return running.length > 0;
    },
  };
  return { handlers, present, catalogued, missing, ofModule };
}
