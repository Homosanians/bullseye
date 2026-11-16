import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
  MODEL_MAX_FILE_BYTES,
  MODEL_TEST_MAX_PIXELS,
  MODEL_TEST_MAX_SIDE,
  PROBLEM_AI_UNAVAILABLE,
  PROBLEM_MODEL_LIBRARY,
  type ModelCard,
  type ModelLibraryReason,
  type ModelLibrary as Library,
  type ModelTest,
} from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Card } from '../../components/Card';
import { ConfirmAction, ConfirmDialog } from '../../components/ConfirmDialog';
import { Group, Groups } from '../../components/Grouping';
import { InfoTip } from '../../components/InfoTip';
import { Select } from '../../components/Select';
import { Skeleton } from '../../components/Skeleton';
import { Modal, ModalActions } from '../../components/Modal';
import { SegmentedControl } from '../../components/SegmentedControl';
import {
  CompactRows,
  SettingGroup,
  SettingRow,
  SettingSubheading,
} from '../../components/SettingRow';
import { KeyValueList } from '../../components/SidePanel';
import { TextInput } from '../../components/TextInput';
import { useSaveFailures } from '../../components/saveFailure';
import { MODULES_CHANGED, useModules, modulesOn } from '../../modules/useModules';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { DETECTION } from '../../modules/detection/detection';
import { moduleTaskKey, moduleTaskWords } from '../../modules/modelTasks';
import { useModuleWords } from '../../modules/moduleWords';
import { MODEL_LABEL, MODEL_PATH } from './DetectionSettings';
import { choiceText, current } from './fields';
import type { SettingsScope } from './useSettingsScope';
import styles from './modelLibrary.module.css';

/** How often the library is read while a download runs, and while none does. */
export const MODEL_LIBRARY_FAST_MS = 1000;
export const MODEL_LIBRARY_POLL_MS = 5000;

type T = ReturnType<typeof useTranslation<'core'>>['t'];

/** Why the library did not do it, in the page's words; anything else in the box's. */
export function modelReason(t: T, error: unknown): string {
  if (error instanceof ApiError) {
    const { type, reason } = error.problem;
    if (type === PROBLEM_AI_UNAVAILABLE) return t('modelLibrary.reasonAiUnavailable');
    if (type === PROBLEM_MODEL_LIBRARY) {
      const said = reasonWords(t, reason);
      if (said !== null) return said;
    }
    // The server's own body limit answers 413 with no reason of the library's.
    if (error.problem.status === 413) return t('modelLibrary.reasonTooLarge');
  }
  const problem = describeError(error);
  return [problem.title, problem.detail].filter(Boolean).join('. ');
}

function reasonWords(t: T, reason: string | undefined): string | null {
  switch (reason as ModelLibraryReason | undefined) {
    case 'BuiltIn':
      return t('modelLibrary.reasonBuiltIn');
    case 'NoSource':
      return t('modelLibrary.reasonNoSource');
    case 'Present':
      return t('modelLibrary.reasonPresent');
    case 'NoFile':
      return t('modelLibrary.reasonNoFile');
    case 'HashDiffers':
      return t('modelLibrary.reasonHashDiffers');
    case 'TooLarge':
      return t('modelLibrary.reasonTooLarge');
    case 'BadName':
      return t('modelLibrary.reasonBadName');
    case 'BadFamily':
      return t('modelLibrary.reasonBadFamily');
    case 'Taken':
      return t('modelLibrary.reasonTaken');
    case 'InUse':
      return t('modelLibrary.reasonInUse');
    case 'NotPending':
      return t('modelLibrary.reasonNotPending');
    case 'NotFound':
      return t('modelLibrary.reasonNotFound');
    case 'NotRun':
      return t('modelLibrary.reasonNotRun');
    case 'NoSpace':
      return t('modelLibrary.reasonNoSpace');
    case 'Busy':
      return t('modelLibrary.reasonBusy');
    case 'CutOff':
      return t('modelLibrary.reasonCutOff');
    default:
      return null;
  }
}

/** What a model does: the detector's in the core's words, a module's in its module's. */
function taskWords(
  t: T,
  task: string,
  own: (module: string, key: string) => string | null,
): string {
  if (task === 'detect') return t('modelLibrary.taskDetect');
  const at = moduleTaskKey(task);
  return (
    (at === null ? null : own(at.module, at.key)) ??
    moduleTaskWords(task) ??
    t('modelLibrary.taskOther')
  );
}

function formatWords(t: T, family: string): string {
  switch (family) {
    case 'yolo-e2e':
      return t('modelLibrary.formatYoloE2e');
    case 'yolo':
      return t('modelLibrary.formatYolo');
    case 'detr-post':
      return t('modelLibrary.formatDetr');
    default:
      return family;
  }
}

function stateBadge(t: T, model: ModelCard) {
  if (model.inUse) return <Badge tone="accent">{t('modelLibrary.inUse')}</Badge>;
  // A module's model says how its module uses it (2026-11-16), as the detector's says In use.
  if (model.task !== 'detect') {
    switch (model.usage) {
      case 'in_use':
        return <Badge tone="accent">{t('modelLibrary.inUse')}</Badge>;
      case 'fallback':
        // Not the one in use: a quiet fact, neutral as Not installed is (the Badge rule).
        return (
          <Badge variant="subtle" tone="neutral">
            {t('modelLibrary.usageFallback')}
          </Badge>
        );
      case 'when_needed':
        return <Badge variant="subtle">{t('modelLibrary.usageWhenNeeded')}</Badge>;
      default:
        break;
    }
  }
  switch (model.state) {
    case 'built_in':
      return (
        <Badge variant="subtle" tone="neutral">
          {t('modelLibrary.stateBuiltIn')}
        </Badge>
      );
    case 'installed':
      return (
        <Badge variant="subtle">
          {model.custom ? t('modelLibrary.custom') : t('modelLibrary.stateInstalled')}
        </Badge>
      );
    case 'downloading':
      return <Badge variant="subtle">{t('modelLibrary.stateDownloading')}</Badge>;
    case 'unconfirmed':
      return <Badge tone="warning">{t('modelLibrary.stateUnconfirmed')}</Badge>;
    default:
      return (
        <Badge variant="subtle" tone="neutral">
          {t('modelLibrary.stateNotInstalled')}
        </Badge>
      );
  }
}

/**
 * A model choice waiting for its confirmation: the setting it writes (`detection.model`, or a
 * module's choice setting), the value, its name as people read it, and the module whose choice it is
 * (null for the detector).
 */
interface Choosing {
  path: string;
  value: string;
  label: string;
  module: string | null;
}

/** The names of the models present (installed or built in), as one key. */
const presentModels = (library: Library) =>
  library.models
    .filter((model) => model.state === 'installed' || model.state === 'built_in')
    .map((model) => model.name)
    .sort()
    .join(',');

/** The library, read now and again while the page shows: every second while a download runs. */
export function useModelLibrary() {
  const api = useApi();
  const [library, setLibrary] = useState<Library | null>(null);
  /** The last read failed: `forbidden` for a user who may not manage the box, else `failed`. */
  const [failure, setFailure] = useState<'forbidden' | 'failed' | null>(null);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  // The models present when last read: a model installed or removed changes what a module needs.
  const present = useRef<string | null>(null);
  const refresh = useCallback(() => {
    api.getModelLibrary().then(
      (next) => {
        if (mounted.current) {
          setLibrary((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
          setFailure(null);
          const now = presentModels(next);
          // The box reports "Needs models" (1f Q7): the modules are read again, with no reload.
          if (present.current !== null && present.current !== now) {
            window.dispatchEvent(new Event(MODULES_CHANGED));
          }
          present.current = now;
        }
      },
      (error: unknown) => {
        // Cards already drawn stay as they were; the next read tries again.
        if (mounted.current) {
          setFailure(
            error instanceof ApiError && error.problem.status === 403 ? 'forbidden' : 'failed',
          );
        }
      },
    );
  }, [api]);
  const downloading = library?.models.some((model) => model.state === 'downloading') === true;
  useEffect(() => {
    refresh();
    const timer = setInterval(
      () => {
        if (document.visibilityState !== 'hidden') refresh();
      },
      downloading ? MODEL_LIBRARY_FAST_MS : MODEL_LIBRARY_POLL_MS,
    );
    return () => {
      clearInterval(timer);
    };
  }, [refresh, downloading]);
  return { library, failure, refresh };
}

/** A hidden file picker, opened by a button. */
function useFilePicker(accept: string, onPick: (file: File) => void) {
  const input = useRef<HTMLInputElement>(null);
  const picker = (
    <input
      ref={input}
      type="file"
      accept={accept}
      hidden
      onChange={(event) => {
        const file = event.target.files?.[0];
        event.target.value = '';
        if (file) onPick(file);
      }}
    />
  );
  return { picker, open: () => input.current?.click() };
}

function ModelTile({
  model,
  onChanged,
  onUse,
  onTest,
  choosable = true,
}: {
  model: ModelCard;
  onChanged: () => void;
  /** "Use this model": the detector's through `detection.model`, a module's fallback through its `choice`. */
  onUse: (model: ModelCard) => void;
  onTest: (model: ModelCard) => void;
  /** False on the other cards of a set whose first card already offers "Use this model": one button per set. */
  choosable?: boolean;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const own = useModuleWords(model.module === null ? [] : [model.module]);
  // What the card waits for: an action's answer, then the library's next read showing its state, so
  // a button never flickers back between the two (Install, then Installing).
  const [busy, setBusy] = useState<{ key: string; from: ModelCard['state'] } | null>(null);
  // The state moved on: what the card waited for has come.
  if (busy !== null && model.state !== busy.from) setBusy(null);
  const aborts = useRef<AbortController | null>(null);
  useEffect(
    () => () => {
      aborts.current?.abort();
    },
    [],
  );
  const act = (key: string, label: string, run: () => Promise<unknown>) => {
    setBusy({ key, from: model.state });
    return run().then(
      () => {
        failures.succeed(key);
        onChanged();
      },
      (error: unknown) => {
        failures.fail(key, label, modelReason(t, error));
        setBusy(null);
        onChanged();
      },
    );
  };
  const upload = useFilePicker('.onnx', (file) => {
    const label = t('modelLibrary.uploadToInstall');
    // Checked before a byte goes: the server takes no larger file.
    if (file.size > MODEL_MAX_FILE_BYTES) {
      failures.fail('install', label, t('modelLibrary.reasonTooLarge'));
      return;
    }
    const controller = new AbortController();
    aborts.current = controller;
    void act('install', label, () =>
      api.uploadModel(model.name, file, undefined, controller.signal),
    );
  });
  const busyOn = (key: string) => busy?.key === key;
  const percent =
    model.done === null || model.size === 0 ? 0 : Math.floor((model.done * 100) / model.size);
  const detector = model.task === 'detect';
  const facts = [
    { key: 'size', label: t('modelLibrary.size'), value: formatBytes(model.size) },
    ...(detector && model.inUse
      ? [
          {
            key: 'speed',
            label: t('modelLibrary.speed'),
            value:
              model.inferenceMs === null
                ? t('modelLibrary.notMeasured')
                : t('modelLibrary.speedValue', { ms: Math.round(model.inferenceMs) }),
          },
        ]
      : []),
  ];

  return (
    <Card title={model.name} status={stateBadge(t, model)} className={styles.tile}>
      <p className={styles.task}>
        {taskWords(t, model.task, own)}
        {model.custom ? `, ${formatWords(t, model.family)}` : ''}
      </p>
      <KeyValueList items={facts} />
      {/* The licence under the facts, at the card's width: it is often a sentence. */}
      <div className={styles.licence}>
        <span className={styles.licenceLabel}>{t('modelLibrary.licence')}</span>
        <span>
          {model.licence === 'not recorded' ? t('modelLibrary.notRecorded') : model.licence}
        </span>
      </div>
      {model.notTakenByAiHost && <Callout tone="warning">{t('modelLibrary.notTaken')}</Callout>}
      <div className={styles.actions}>
        {model.state === 'not_installed' && model.downloadable && (
          <Button
            type="button"
            busy={busyOn('install')}
            saveFailure={failures.of('install')}
            onClick={() =>
              void act('install', t('modelLibrary.install'), () => api.downloadModel(model.name))
            }
          >
            {t('modelLibrary.install')}
          </Button>
        )}
        {model.state === 'not_installed' && !model.downloadable && (
          <>
            {upload.picker}
            <Button
              type="button"
              busy={busyOn('install')}
              saveFailure={failures.of('install')}
              onClick={upload.open}
            >
              {t('modelLibrary.uploadToInstall')}
            </Button>
          </>
        )}
        {model.state === 'downloading' && (
          <>
            <Button type="button" disabled aria-busy>
              {t('modelLibrary.installing', { percent })}
            </Button>
            <Button
              type="button"
              variant="text"
              busy={busyOn('stop')}
              saveFailure={failures.of('stop')}
              onClick={() =>
                void act('stop', t('modelLibrary.stop'), () => api.stopModelDownload(model.name))
              }
            >
              {t('modelLibrary.stop')}
            </Button>
          </>
        )}
        {model.state === 'unconfirmed' && (
          <Button
            type="button"
            onClick={() => {
              onTest(model);
            }}
          >
            {t('modelLibrary.testAndAdd')}
          </Button>
        )}
        {((model.offered && !model.inUse && detector) ||
          (!detector && model.choice !== null && choosable)) && (
          <Button
            type="button"
            onClick={() => {
              onUse(model);
            }}
          >
            {t('modelLibrary.use')}
          </Button>
        )}
        {(model.state === 'installed' || model.state === 'unconfirmed') && !model.inUse && (
          <ConfirmAction
            label={t('modelLibrary.remove')}
            title={t('modelLibrary.removeTitle', { model: model.name })}
            confirmLabel={t('modelLibrary.remove')}
            destructive
            saveFailure={failures.of('remove')}
            onConfirm={() =>
              act('remove', t('modelLibrary.remove'), () => api.removeModel(model.name))
            }
          >
            {t('modelLibrary.removeBody')}
          </ConfirmAction>
        )}
      </div>
      {failures.announcer}
    </Card>
  );
}

/** A picture's pixels as the AI host takes them: packed BGR rows, from the canvas's RGBA. */
export function toBgr(
  rgba: Uint8ClampedArray,
  width: number,
  height: number,
): Uint8Array<ArrayBuffer> {
  const bgr = new Uint8Array(width * height * 3);
  for (let pixel = 0, out = 0; pixel < width * height; pixel++, out += 3) {
    bgr[out] = rgba[pixel * 4 + 2] ?? 0;
    bgr[out + 1] = rgba[pixel * 4 + 1] ?? 0;
    bgr[out + 2] = rgba[pixel * 4] ?? 0;
  }
  return bgr;
}

/** The size a picture is tested at: its own, or smaller to fit the AI host's limits, keeping its shape. */
export function testSize(width: number, height: number): { width: number; height: number } {
  const scale = Math.min(
    1,
    MODEL_TEST_MAX_SIDE / Math.max(width, height),
    Math.sqrt(MODEL_TEST_MAX_PIXELS / (width * height)),
  );
  return {
    width: Math.max(1, Math.floor(width * scale)),
    height: Math.max(1, Math.floor(height * scale)),
  };
}

async function pictureRows(
  file: File,
): Promise<{ url: string; width: number; height: number; bgr: Uint8Array<ArrayBuffer> }> {
  const bitmap = await createImageBitmap(file);
  const { width, height } = testSize(bitmap.width, bitmap.height);
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const context = canvas.getContext('2d');
  if (!context) throw new Error('no canvas');
  context.drawImage(bitmap, 0, 0, width, height);
  bitmap.close();
  const rgba = context.getImageData(0, 0, width, height).data;
  return {
    url: canvas.toDataURL('image/jpeg', 0.85),
    width,
    height,
    bgr: toBgr(rgba, width, height),
  };
}

/** Add a custom model: its name, its output format and its file; then a test on a picture; then the confirmation. */
function CustomModelDialog({
  families,
  testing,
  onClose,
  onChanged,
}: {
  families: readonly string[];
  /** A custom model uploaded before, waiting for its test: the dialog opens at the test. */
  testing: ModelCard | null;
  onClose: () => void;
  onChanged: () => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [name, setName] = useState('');
  const [family, setFamily] = useState(families[0] ?? '');
  const [file, setFile] = useState<File | null>(null);
  const [uploaded, setUploaded] = useState<string | null>(testing?.name ?? null);
  const [busy, setBusy] = useState<'upload' | 'test' | 'confirm' | 'discard' | null>(null);
  const [result, setResult] = useState<{ url: string; test: ModelTest } | null>(null);
  // Closing the dialog stops an upload on its way.
  const aborts = useRef<AbortController | null>(null);
  useEffect(
    () => () => {
      aborts.current?.abort();
    },
    [],
  );
  const pick = useFilePicker('.onnx', setFile);
  const picture = useFilePicker('image/*', (chosen) => {
    if (uploaded === null) return;
    setBusy('test');
    pictureRows(chosen)
      .then(async (rows) => {
        const test = await api.testModel(uploaded, rows.width, rows.height, rows.bgr);
        failures.succeed('test');
        setResult({ url: rows.url, test });
      })
      .catch((error: unknown) => {
        failures.fail(
          'test',
          t('modelLibrary.choosePicture'),
          error instanceof ApiError ? modelReason(t, error) : t('modelLibrary.pictureUnreadable'),
        );
      })
      .finally(() => {
        setBusy(null);
      });
  });
  const run = (
    key: 'upload' | 'confirm' | 'discard',
    label: string,
    action: () => Promise<unknown>,
    after: () => void,
  ) => {
    setBusy(key);
    action().then(
      () => {
        setBusy(null);
        failures.succeed(key);
        onChanged();
        after();
      },
      (error: unknown) => {
        setBusy(null);
        failures.fail(key, label, modelReason(t, error));
      },
    );
  };

  const title =
    uploaded === null ? t('modelLibrary.add') : t('modelLibrary.testTitle', { model: uploaded });
  return (
    <Modal title={title} onClose={onClose}>
      {uploaded === null ? (
        <Groups>
          <Group>
            <TextInput
              label={t('modelLibrary.name')}
              labelAfter={
                <InfoTip about={t('modelLibrary.name')}>{t('modelLibrary.nameHint')}</InfoTip>
              }
              value={name}
              onChange={(event) => {
                setName(event.target.value);
              }}
            />
          </Group>
          <Group label={t('modelLibrary.format')}>
            {/* Two to four choices in a track; more go in a list (components.md). */}
            {families.length <= 4 ? (
              <SegmentedControl
                label={t('modelLibrary.format')}
                options={families.map((value) => ({ value, label: formatWords(t, value) }))}
                value={family}
                onChange={setFamily}
              />
            ) : (
              <Select
                label={t('modelLibrary.format')}
                hideLabel
                options={families.map((value) => ({ value, label: formatWords(t, value) }))}
                value={family}
                onChange={(event) => {
                  setFamily(event.target.value);
                }}
              />
            )}
          </Group>
          <Group label={t('modelLibrary.file')}>
            <div className={styles.fileRow}>
              {pick.picker}
              <Button type="button" onClick={pick.open}>
                {t('modelLibrary.chooseFile')}
              </Button>
              {file && (
                <span className={styles.hint}>
                  {t('modelLibrary.chosen', { size: formatBytes(file.size) })}
                </span>
              )}
            </div>
          </Group>
        </Groups>
      ) : (
        <div className={styles.form}>
          <p className={styles.hint}>{t('modelLibrary.testHint')}</p>
          {picture.picker}
          <div>
            <Button
              type="button"
              busy={busy === 'test'}
              saveFailure={failures.of('test')}
              onClick={picture.open}
            >
              {t('modelLibrary.choosePicture')}
            </Button>
          </div>
          {result && (
            <figure className={styles.result}>
              <div className={styles.picture}>
                <img src={result.url} alt="" />
                {result.test.detections.map((found, index) => (
                  <span
                    key={index}
                    className={styles.box}
                    style={{
                      left: `${String(found.x * 100)}%`,
                      top: `${String(found.y * 100)}%`,
                      width: `${String(found.width * 100)}%`,
                      height: `${String(found.height * 100)}%`,
                    }}
                  >
                    <span className={styles.boxLabel}>
                      {t('modelLibrary.foundBox', {
                        label: found.subLabel ?? found.label,
                        percent: Math.round(found.score * 100),
                      })}
                    </span>
                  </span>
                ))}
              </div>
              <figcaption className={styles.hint}>
                {t('modelLibrary.found', {
                  count: result.test.detections.length,
                  ms: Math.round(result.test.inferenceMs),
                })}
              </figcaption>
            </figure>
          )}
        </div>
      )}
      <ModalActions>
        {uploaded === null ? (
          <>
            <Button type="button" block onClick={onClose}>
              {t('modelLibrary.cancel')}
            </Button>
            <Button
              type="button"
              variant="primary"
              block
              disabled={file === null || name.trim() === ''}
              busy={busy === 'upload'}
              saveFailure={failures.of('upload')}
              onClick={() => {
                if (file === null) return;
                const chosen = name.trim();
                if (file.size > MODEL_MAX_FILE_BYTES) {
                  failures.fail(
                    'upload',
                    t('modelLibrary.upload'),
                    t('modelLibrary.reasonTooLarge'),
                  );
                  return;
                }
                const controller = new AbortController();
                aborts.current = controller;
                run(
                  'upload',
                  t('modelLibrary.upload'),
                  () => api.uploadModel(chosen, file, family, controller.signal),
                  () => {
                    setUploaded(chosen);
                  },
                );
              }}
            >
              {t('modelLibrary.upload')}
            </Button>
          </>
        ) : (
          <>
            <Button
              type="button"
              block
              busy={busy === 'discard'}
              saveFailure={failures.of('discard')}
              onClick={() => {
                run('discard', t('modelLibrary.discard'), () => api.removeModel(uploaded), onClose);
              }}
            >
              {t('modelLibrary.discard')}
            </Button>
            <Button
              type="button"
              variant="primary"
              block
              disabled={result === null}
              busy={busy === 'confirm'}
              saveFailure={failures.of('confirm')}
              onClick={() => {
                run(
                  'confirm',
                  t('modelLibrary.confirm'),
                  () => api.confirmModel(uploaded),
                  onClose,
                );
              }}
            >
              {t('modelLibrary.confirm')}
            </Button>
          </>
        )}
      </ModalActions>
      {failures.announcer}
    </Modal>
  );
}

/**
 * The model library on Settings › Intelligence (1d Task 18b): a card per model with what
 * it does, its size and licence (before it is installed) and its state, never a file name. A model
 * is installed from its card, or its file uploaded when it has no download; the one the cameras use
 * is chosen here (`detection.model`), after one confirmation. A module's models show while the module
 * is on. "Add a custom model" uploads one, tests it on a picture, then adds it.
 */
export function ModelLibrarySection({
  scope,
  detector = true,
}: {
  scope: SettingsScope;
  /**
   * The detector's row (its models, "Add a custom model"): drawn while detection is on. Off, only
   * the modules' models show, so a module that needs models can get them (1f Q7, Task 19).
   */
  detector?: boolean;
}) {
  const { t } = useTranslation('core');
  const { library, failure, refresh } = useModelLibrary();
  const switchFailures = useSaveFailures();
  // The setting being saved after its confirmation: the dialog stays open, its button busy, until the box answers.
  const [switching, setSwitching] = useState<string | null>(null);
  const [seenPending, setSeenPending] = useState(false);
  const [answer, setAnswer] = useState<{ saved: boolean; reason: string; path: string } | null>(
    null,
  );
  const modules = useModules();
  const on = modulesOn(modules);
  const [asking, setAsking] = useState<Choosing | null>(null);
  const [adding, setAdding] = useState<ModelCard | 'new' | null>(null);
  // Confirmed: the choice is written as soon as its edit is in the layer.
  const saveModel = useRef(false);
  useEffect(() => {
    if (!saveModel.current || switching === null || scope.draft[switching] === undefined) return;
    saveModel.current = false;
    scope.save([switching]);
  });
  // The save's answer, seen as its pending ends: on success the dialog closes and the cards are read
  // again; on a refusal it stays, the reason on its button, and the choice is let go.
  if (switching !== null && scope.pending && !seenPending) setSeenPending(true);
  if (switching !== null && !scope.pending && seenPending) {
    setSeenPending(false);
    setSwitching(null);
    const saved = scope.draft[switching] === undefined;
    if (saved) setAsking(null);
    const notice = scope.notice?.kind === 'failure' ? scope.notice.text : null;
    setAnswer({
      saved,
      path: switching,
      reason: scope.errors[switching] ?? notice ?? t('modelLibrary.reasonNotRun'),
    });
  }
  useEffect(() => {
    if (answer === null) return;
    if (answer.saved) {
      switchFailures.succeed('switch');
      refresh();
    } else {
      switchFailures.fail(
        'switch',
        answer.path === MODEL_PATH
          ? t('modelLibrary.switchConfirm')
          : t('modelLibrary.chooseConfirm'),
        answer.reason,
      );
      scope.discard([answer.path]);
    }
    // Once per answer.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [answer]);
  const inForce = choiceText(current(scope, MODEL_PATH));
  // What the cards say is in use is what is saved: a choice not yet written is not.
  const models = library?.models ?? [];
  // The detector's models are the setting's choices; a module's show under its name while it is on.
  const detectors = models.filter((model) => model.task === 'detect');
  const byModule = modules
    .filter((module) => module.id !== DETECTION && on.has(module.id))
    .map((module) => ({
      module,
      models: models.filter((model) => model.task !== 'detect' && model.module === module.id),
    }))
    .filter((group) => group.models.length > 0);
  const own = useModuleWords(byModule.map((group) => group.module.id));
  const ask = (model: ModelCard) => {
    setAsking(
      model.task !== 'detect' && model.choice !== null
        ? {
            path: model.choice.setting,
            value: model.choice.value,
            label: model.choice.label,
            module: model.module,
          }
        : { path: MODEL_PATH, value: model.name, label: model.name, module: null },
    );
  };
  const tiles = (list: readonly ModelCard[]) => {
    // One "Use this model" per set: on its first card, as the models of a set switch together.
    const offered = new Set<string>();
    return (
      <div className={styles.grid}>
        {list.map((model) => {
          const set =
            model.choice === null ? null : `${model.choice.setting}=${model.choice.value}`;
          const first = set !== null && !offered.has(set);
          if (set !== null) offered.add(set);
          return (
            <ModelTile
              key={model.name}
              model={model}
              onChanged={refresh}
              onUse={ask}
              choosable={set === null || first}
              onTest={(waiting) => {
                setAdding(waiting);
              }}
            />
          );
        })}
      </div>
    );
  };
  const resetting = scope.draft[MODEL_PATH]?.inherit === true;
  const target: Choosing | null =
    asking ??
    (resetting ? { path: MODEL_PATH, value: inForce, label: inForce, module: null } : null);
  const targetModule =
    target?.module == null ? undefined : modules.find((module) => module.id === target.module);
  // The model in use when the library does not list it (a name saved before, or a box that cannot be read).
  const unlisted =
    inForce !== '' && library !== null && !models.some((model) => model.name === inForce);
  const inUseAlone = (note: string | null) => (
    <Card
      title={inForce}
      status={<Badge tone="accent">{t('modelLibrary.inUse')}</Badge>}
      className={styles.tile}
    >
      {note !== null && <p className={styles.task}>{note}</p>}
    </Card>
  );

  // Detection off and no module with models of its own: nothing to show.
  if (!detector && byModule.length === 0) return null;
  // A user who may not manage the box sees the model in use, read only, as before the library.
  if (failure === 'forbidden') {
    return (
      <SettingGroup title={t('modelLibrary.title')} variant="plain">
        <CompactRows value>
          <SettingRow label={MODEL_LABEL} labelFor="group" path={MODEL_PATH} wide>
            <div className={styles.grid}>{inForce !== '' && inUseAlone(null)}</div>
          </SettingRow>
        </CompactRows>
      </SettingGroup>
    );
  }

  return (
    <SettingGroup
      title={t('modelLibrary.title')}
      info={t('modelLibrary.info')}
      variant="plain"
      action={
        detector && library !== null && library.customFamilies.length > 0 ? (
          <Button
            type="button"
            variant="text"
            onClick={() => {
              setAdding('new');
            }}
          >
            {t('modelLibrary.add')}
          </Button>
        ) : undefined
      }
    >
      {/* Compact: the cards go under their label at the page's width, as many to a line as fit. */}
      {detector && (
        <CompactRows value>
          <SettingRow label={MODEL_LABEL} labelFor="group" path={MODEL_PATH} wide>
            {library === null && failure === 'failed' ? (
              <Callout tone="danger">
                {t('modelLibrary.readFailed')}{' '}
                <Button type="button" variant="link" onClick={refresh}>
                  {t('modelLibrary.tryAgain')}
                </Button>
              </Callout>
            ) : library === null ? (
              // The first read: the cards' places, never a line of words (README rule 24).
              <div className={styles.grid} aria-hidden="true">
                <Skeleton shape="block" height="10rem" />
                <Skeleton shape="block" height="10rem" />
              </div>
            ) : (
              <>
                {unlisted && (
                  <div className={styles.grid}>{inUseAlone(t('modelLibrary.notInLibrary'))}</div>
                )}
                {tiles(detectors)}
              </>
            )}
          </SettingRow>
        </CompactRows>
      )}
      {byModule.map(({ module, models: own }) => (
        <div key={module.id}>
          <SettingSubheading>{module.name}</SettingSubheading>
          {tiles(own)}
        </div>
      ))}
      {target !== null && (
        <ConfirmDialog
          title={
            target.path === MODEL_PATH
              ? t('modelLibrary.switchTitle', { model: target.value })
              : // The set by its name as people read it, the module by its name; never an id.
                targetModule === undefined
                ? t('modelLibrary.chooseTitleAlone', { model: target.label })
                : t('modelLibrary.chooseTitle', { model: target.label, module: targetModule.name })
          }
          confirmLabel={
            target.path === MODEL_PATH
              ? t('modelLibrary.switchConfirm')
              : t('modelLibrary.chooseConfirm')
          }
          busy={switching !== null}
          saveFailure={switchFailures.of('switch')}
          onCancel={() => {
            if (switching !== null) return;
            if (asking === null) scope.discard([MODEL_PATH]);
            setAsking(null);
          }}
          onConfirm={() => {
            if (asking !== null) {
              scope.setDraft(asking.path, { wire: asking.value, complete: true });
            }
            setSwitching(target.path);
            saveModel.current = true;
          }}
        >
          {target.path === MODEL_PATH
            ? t('modelLibrary.switchBody')
            : // The module says what its stored data does at a switch in its own words; the core's otherwise.
              ((target.module === null ? null : own(target.module, 'models.chooseBody')) ??
              t('modelLibrary.chooseBody'))}
        </ConfirmDialog>
      )}
      {switchFailures.announcer}
      {adding !== null && library !== null && (
        <CustomModelDialog
          families={library.customFamilies}
          testing={adding === 'new' ? null : adding}
          onClose={() => {
            setAdding(null);
            refresh();
          }}
          onChanged={refresh}
        />
      )}
    </SettingGroup>
  );
}
