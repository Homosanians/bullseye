import {
  PROBLEM_MODEL_LIBRARY,
  type ModelCard,
  type ModelLibrary,
  type ModelLibraryReason,
  type ModelTest,
} from './types';
import { forbidden, noContent, notFound, ok, problem, type Answer } from './mockPhase1b';

/** The modules' manifests: a model's module is the one whose manifest lists its task, as the server finds it. */
const MANIFESTS = Object.values(
  import.meta.glob<{ default: { id: string; models?: string[] } }>('../modules/*/manifest.json', {
    eager: true,
  }),
).map((module) => module.default);

const moduleOf = (task: string): string | null =>
  MANIFESTS.find((manifest) => manifest.models?.includes(task))?.id ?? null;

/** The model tasks the named modules' manifests list. */
export const modelTasksOf = (moduleIds: readonly string[]): string[] =>
  MANIFESTS.filter((manifest) => moduleIds.includes(manifest.id)).flatMap(
    (manifest) => manifest.models ?? [],
  );

/** A download in the mock moves on by this share of the file at each read of the library. */
const DOWNLOAD_STEP = 0.35;

/** The catalogue as the box ships it (1d Task 18b), and the plate module's two models. */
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
    // Smart search's pair (1g Task 4), as `models.json` lists them: our own exports, upload only.
    card({
      name: 'siglip2-b16-224-image',
      version: '2026-11-16-6233b0d8',
      task: 'image_embed',
      family: 'embed-image',
      size: 372_034_870,
      licence: 'Apache-2.0 (to verify)',
      licenceUrl: 'https://huggingface.co/google/siglip2-base-patch16-224',
      trainingData: 'WebLI (multilingual), per its model card (to verify)',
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
}

/** The model library routes of the mock (1d Task 18b): downloads move on as the page reads the library. */
export function createMockModels(env: MockModelsEnv) {
  const models = catalogue();
  const families = ['yolo-e2e', 'yolo', 'detr-post'];
  const find = (name: string) => models.find((model) => model.name === name);

  const library = (): ModelLibrary => {
    const inForce = env.detectionModel();
    for (const model of models) {
      if (model.state === 'downloading') {
        const done = Math.min(
          model.size,
          (model.done ?? 0) + Math.ceil(model.size * DOWNLOAD_STEP),
        );
        model.done = done;
        if (done >= model.size) {
          model.state = 'installed';
          model.done = null;
        }
      }
      model.offered =
        model.task === 'detect' && (model.state === 'built_in' || model.state === 'installed');
      model.inUse = model.name === inForce;
    }
    return { models: models.map((model) => ({ ...model })), customFamilies: families };
  };

  const admin = <Body>(answer: () => Answer<Body>): Answer<Body> =>
    env.mayManageSystem() ? answer() : forbidden();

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
        const family = query.get('family');
        if (family === null || !families.includes(family)) return refused('BadFamily', 422);
        if (!/^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$/.test(name) || name.includes('..')) {
          return refused('BadName', 422);
        }
        const added: ModelCard = {
          name,
          task: 'detect',
          module: moduleOf('detect'),
          downloadable: false,
          inUse: false,
          done: null,
          notTakenByAiHost: false,
          version: 'custom',
          family,
          size: request.size,
          licence: 'not recorded',
          licenceUrl: null,
          trainingData: 'not recorded',
          state: 'unconfirmed',
          custom: true,
          offered: false,
          inferenceMs: null,
        };
        models.push(added);
        return ok(200, { ...added });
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
        if (model.name === env.detectionModel()) return refused('InUse');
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
  /** Whether every task has a model present (installed or built in), as `GET modules` asks for `needs_models` (1f Q7). */
  const present = (tasks: readonly string[]) =>
    tasks.every((task) =>
      models.some(
        (model) =>
          model.task === task && (model.state === 'installed' || model.state === 'built_in'),
      ),
    );
  /** Whether the catalogue has a model of every task, present or not: `unavailable` without one. */
  const catalogued = (tasks: readonly string[]) =>
    tasks.every((task) => models.some((model) => model.task === task));
  return { handlers, present, catalogued };
}
