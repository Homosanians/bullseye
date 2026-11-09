import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { ApiError } from '../../api/client';
import {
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
import { useModules, modulesOn } from '../../modules/useModules';
import { formatBytes } from '../dashboardFacts';
import { describeError } from '../errors';
import { DETECTION } from '../../modules/detection/detection';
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
    case 'Running':
      return t('modelLibrary.reasonRunning');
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

function taskWords(t: T, task: string): string {
  switch (task) {
    case 'detect':
      return t('modelLibrary.taskDetect');
    case 'plate_detect':
      return t('modelLibrary.taskPlateDetect');
    case 'plate_ocr':
      return t('modelLibrary.taskPlateOcr');
    default:
      return t('modelLibrary.taskOther');
  }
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
  switch (model.state) {
    case 'built_in':
      return <Badge variant="subtle">{t('modelLibrary.stateBuiltIn')}</Badge>;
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
      return <Badge variant="subtle">{t('modelLibrary.stateNotInstalled')}</Badge>;
  }
}

/** The library, read now and again while the page shows: every second while a download runs. */
export function useModelLibrary() {
  const api = useApi();
  const [library, setLibrary] = useState<Library | null>(null);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  const refresh = useCallback(() => {
    api.getModelLibrary().then(
      (next) => {
        if (mounted.current) {
          setLibrary((last) => (JSON.stringify(last) === JSON.stringify(next) ? last : next));
        }
      },
      () => {
        // The cards stay as they were; the next read tries again.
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
  return { library, refresh };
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
}: {
  model: ModelCard;
  onChanged: () => void;
  onUse: (name: string) => void;
  onTest: (model: ModelCard) => void;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const [busy, setBusy] = useState(false);
  const act = (key: string, label: string, run: () => Promise<unknown>) => {
    setBusy(true);
    return run().then(
      () => {
        failures.succeed(key);
        setBusy(false);
        onChanged();
      },
      (error: unknown) => {
        failures.fail(key, label, modelReason(t, error));
        setBusy(false);
        onChanged();
      },
    );
  };
  const upload = useFilePicker('.onnx', (file) => {
    void act('install', t('modelLibrary.uploadToInstall'), () => api.uploadModel(model.name, file));
  });
  const percent =
    model.done === null || model.size === 0 ? 0 : Math.floor((model.done * 100) / model.size);
  const detector = model.task === 'detect';
  const facts = [
    { key: 'size', label: t('modelLibrary.size'), value: formatBytes(model.size) },
    {
      key: 'licence',
      label: t('modelLibrary.licence'),
      value: model.licence === 'not recorded' ? t('modelLibrary.notRecorded') : model.licence,
    },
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
        {taskWords(t, model.task)}
        {model.custom ? `, ${formatWords(t, model.family)}` : ''}
      </p>
      <KeyValueList items={facts} />
      {model.notTakenByAiHost && <Callout tone="warning">{t('modelLibrary.notTaken')}</Callout>}
      <div className={styles.actions}>
        {model.state === 'not_installed' && model.downloadable && (
          <Button
            type="button"
            busy={busy}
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
              busy={busy}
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
        {model.offered && !model.inUse && detector && (
          <Button
            type="button"
            onClick={() => {
              onUse(model.name);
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
            <SegmentedControl
              label={t('modelLibrary.format')}
              options={families.map((value) => ({ value, label: formatWords(t, value) }))}
              value={family}
              onChange={setFamily}
            />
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
                run(
                  'upload',
                  t('modelLibrary.upload'),
                  () => api.uploadModel(chosen, file, family),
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
export function ModelLibrarySection({ scope }: { scope: SettingsScope }) {
  const { t } = useTranslation('core');
  const { library, refresh } = useModelLibrary();
  const modules = useModules();
  const on = modulesOn(modules);
  const [asking, setAsking] = useState<string | null>(null);
  const [adding, setAdding] = useState<ModelCard | 'new' | null>(null);
  // Confirmed: the choice is written as soon as its edit is in the layer.
  const saveModel = useRef(false);
  useEffect(() => {
    if (!saveModel.current || scope.draft[MODEL_PATH] === undefined) return;
    saveModel.current = false;
    scope.save([MODEL_PATH]);
  });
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
  const tiles = (list: readonly ModelCard[]) => (
    <div className={styles.grid}>
      {list.map((model) => (
        <ModelTile
          key={model.name}
          model={model}
          onChanged={refresh}
          onUse={setAsking}
          onTest={(waiting) => {
            setAdding(waiting);
          }}
        />
      ))}
    </div>
  );
  const resetting = scope.draft[MODEL_PATH]?.inherit === true;
  const target = asking ?? (resetting ? inForce : null);
  return (
    <SettingGroup
      title={t('modelLibrary.title')}
      info={t('modelLibrary.info')}
      variant="plain"
      action={
        library !== null && library.customFamilies.length > 0 ? (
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
      <CompactRows value>
        <SettingRow label={MODEL_LABEL} labelFor="group" path={MODEL_PATH} wide>
          {tiles(detectors)}
        </SettingRow>
      </CompactRows>
      {byModule.map(({ module, models: own }) => (
        <div key={module.id}>
          <SettingSubheading>{module.name}</SettingSubheading>
          {tiles(own)}
        </div>
      ))}
      {target !== null && (
        <ConfirmDialog
          title={t('modelLibrary.switchTitle', { model: target })}
          confirmLabel={t('modelLibrary.switchConfirm')}
          onCancel={() => {
            if (asking === null) scope.discard([MODEL_PATH]);
            setAsking(null);
          }}
          onConfirm={() => {
            if (asking !== null) scope.setDraft(MODEL_PATH, { wire: asking, complete: true });
            setAsking(null);
            saveModel.current = true;
          }}
        >
          {t('modelLibrary.switchBody')}
        </ConfirmDialog>
      )}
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
