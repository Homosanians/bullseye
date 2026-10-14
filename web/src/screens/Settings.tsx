import { HardDrive, RotateCcw } from 'lucide-react';
import { useEffect, useId, useRef, useState, type ReactNode, type SubmitEvent } from 'react';
import { ApiError } from '../api/client';
import { useApi } from '../api/context';
import {
  PROBLEM_SETTINGS_CHANGED,
  PROBLEM_SETTINGS_UNREADABLE,
  PROBLEM_VALIDATION,
  type FieldError,
  type Health,
  type SettingValue,
  type Settings as SettingsAnswer,
  type UpdateSettingsRequest,
} from '../api/types';
import { Button } from '../components/Button';
import { Card } from '../components/Card';
import { Icon } from '../components/Icon';
import { Status } from '../components/Status';
import { TextInput } from '../components/TextInput';
import { Toast, ToastRegion, ToastRow } from '../components/Toast';
import { describeError } from './errors';
import styles from './screens.module.css';

/** The settings this page shows, in order, with the words a person reads. */
const FIELDS = [
  {
    path: 'retention.total_days',
    label: 'Keep recordings for (days)',
    min: 1,
    step: 1,
    inputMode: 'numeric',
  },
  {
    path: 'storage.space_limit_percent',
    label: 'Space limit (% of the disk)',
    min: 1,
    max: 100,
    // The server takes a fraction of a percent.
    step: 'any',
    inputMode: 'decimal',
  },
] as const;

const SOURCE_TEXT: Record<SettingValue['source'], string> = {
  default: 'Built-in default',
  global: 'Set for this box',
  camera: 'Set for this camera',
};

const gigabytes = (bytes: number) => `${Math.round(bytes / 1e9)} GB`;

/** What the alert region says. Never holds a value the user typed. */
type Notice =
  | { kind: 'failure'; text: string }
  /** The save was refused because the stored layer has parts that cannot be read. */
  | { kind: 'unreadable'; retry: UpdateSettingsRequest }
  | { kind: 'changed' }
  /** Refusals that belong to no field of this page: another camera's, or another setting's. */
  | { kind: 'refused'; entries: FieldError[] };

/** Whether a refusal belongs to one of this page's fields (and not to a camera). */
const isFieldError = (entry: FieldError) =>
  (entry.cameraId ?? null) === null && FIELDS.some((field) => field.path === entry.path);

/**
 * The alert region is in the page from the start and its content comes later, so that a screen
 * reader announces it. A notice that needs a decision moves the keyboard focus to its first
 * button: the region itself is announced, not focused.
 */
function NoticeRegion({
  notice,
  focus,
  children,
}: {
  notice: Notice | null;
  focus: boolean;
  children: ReactNode;
}) {
  const region = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (notice !== null && focus) region.current?.querySelector('button')?.focus();
  }, [notice, focus]);
  return (
    <div ref={region} role="alert" className={styles.settingNotice}>
      {children}
    </div>
  );
}

/** The minimal settings page: how long recordings are kept, and how much of the disk they may use. */
export function Settings() {
  const api = useApi();
  const titleId = useId();
  const form = useRef<HTMLFormElement>(null);
  const [settings, setSettings] = useState<SettingsAnswer | null>(null);
  const [health, setHealth] = useState<Health | null>(null);
  const [names, setNames] = useState<ReadonlyMap<string, string>>(new Map());
  const [draft, setDraft] = useState<Record<string, string>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [notice, setNotice] = useState<Notice | null>(null);
  const [focusNotice, setFocusNotice] = useState(false);
  const [pending, setPending] = useState(false);
  const [saved, setSaved] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let current = true;
    api.getSettings().then(
      (answer) => {
        if (current) setSettings(answer);
      },
      (error: unknown) => {
        if (current) setNotice({ kind: 'failure', text: describeError(error).title });
      },
    );
    return () => {
      current = false;
    };
  }, [api, attempt]);

  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  /** After a save the numbers of the old limit are no longer true; when they cannot be read again they go. */
  function loadHealth() {
    api.getHealth().then(
      (answer) => {
        if (mounted.current) setHealth(answer);
      },
      () => {
        if (mounted.current) setHealth(null);
      },
    );
  }
  useEffect(() => {
    let current = true;
    api.getHealth().then(
      (answer) => {
        if (current) setHealth(answer);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api]);

  // Refusals about a camera name it by the name the user gave it.
  const needsNames = notice?.kind === 'refused' && notice.entries.some((entry) => entry.cameraId);
  useEffect(() => {
    if (!needsNames) return;
    let current = true;
    api.listDevices().then(
      (devices) => {
        if (current) setNames(new Map(devices.map((device) => [device.id, device.name])));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, needsNames]);

  const focusFirstField = () => form.current?.querySelector<HTMLElement>('input')?.focus();
  const focusAfterLoad = useRef(false);
  useEffect(() => {
    if (settings !== null && focusAfterLoad.current) {
      focusAfterLoad.current = false;
      focusFirstField();
    }
  });

  // A refused field takes the focus, so that its message is the next thing read.
  useEffect(() => {
    if (Object.keys(errors).length > 0) {
      form.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
    }
  }, [errors]);

  const stored = (path: string) => settings?.values.find((value) => value.path === path);
  const storedText = (path: string) => {
    const value = stored(path)?.value;
    return typeof value === 'number' || typeof value === 'string' ? String(value) : '';
  };
  const text = (path: string) => draft[path] ?? storedText(path);
  const changed = FIELDS.filter(
    (field) => draft[field.path] !== undefined && draft[field.path] !== storedText(field.path),
  );
  const complete = FIELDS.every(
    (field) => text(field.path).trim() !== '' && Number.isFinite(Number(text(field.path))),
  );

  function send(change: Pick<UpdateSettingsRequest, 'values' | 'inherit'>, discard = false) {
    if (settings === null) return;
    const request: UpdateSettingsRequest = {
      ...change,
      revision: settings.revision,
      ...(discard ? { discardUnreadable: true } : {}),
    };
    setPending(true);
    setErrors({});
    setNotice(null);
    setSaved(false);
    api.updateSettings(request).then(
      (answer) => {
        setPending(false);
        setSettings(answer);
        const sent = new Set([...Object.keys(change.values ?? {}), ...(change.inherit ?? [])]);
        setDraft((was) =>
          Object.fromEntries(Object.entries(was).filter(([path]) => !sent.has(path))),
        );
        setSaved(true);
        loadHealth();
      },
      (error: unknown) => {
        setPending(false);
        if (!(error instanceof ApiError)) {
          setFocusNotice(true);
          setNotice({ kind: 'failure', text: describeError(error).title });
          return;
        }
        const { problem } = error;
        if (problem.type === PROBLEM_SETTINGS_UNREADABLE) {
          setFocusNotice(true);
          setNotice({ kind: 'unreadable', retry: request });
        } else if (problem.type === PROBLEM_SETTINGS_CHANGED) {
          setFocusNotice(true);
          setNotice({ kind: 'changed' });
        } else if (problem.type === PROBLEM_VALIDATION && problem.errors) {
          const own = problem.errors.filter(isFieldError);
          const others = problem.errors.filter((entry) => !isFieldError(entry));
          setErrors(Object.fromEntries(own.map((entry) => [entry.path, entry.message])));
          setFocusNotice(own.length === 0);
          setNotice(others.length > 0 ? { kind: 'refused', entries: others } : null);
        } else {
          setFocusNotice(true);
          setNotice({ kind: 'failure', text: describeError(error).title });
        }
      },
    );
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || changed.length === 0 || !complete) return;
    send({
      values: Object.fromEntries(changed.map((field) => [field.path, Number(text(field.path))])),
    });
  }

  function reload() {
    setNotice(null);
    setDraft({});
    setErrors({});
    setSettings(null);
    focusAfterLoad.current = true;
    setAttempt((was) => was + 1);
  }

  function describe(current: Notice | null) {
    switch (current?.kind) {
      case undefined:
        return null;
      case 'failure':
        return <p>{current.text}</p>;
      case 'unreadable':
        return (
          <>
            <p>
              Some stored settings cannot be read. Saving now removes them for good; nothing has
              been saved yet.
            </p>
            <div className={styles.settingNoticeActions}>
              <Button
                variant="primary"
                disabled={pending}
                onClick={() => {
                  send({ values: current.retry.values, inherit: current.retry.inherit }, true);
                }}
              >
                Save and discard the unreadable parts
              </Button>
              <Button
                onClick={() => {
                  setNotice(null);
                  focusFirstField();
                }}
              >
                Keep them
              </Button>
            </div>
          </>
        );
      case 'changed':
        return (
          <>
            <p>The settings were changed by someone else. Your changes were not saved.</p>
            <div className={styles.settingNoticeActions}>
              <Button variant="primary" onClick={reload}>
                Load the current settings
              </Button>
            </div>
          </>
        );
      case 'refused':
        return (
          <>
            <p>These settings were refused.</p>
            <ul className={styles.settingNoticeList}>
              {current.entries.map((entry, index) => (
                <li key={index}>
                  {entry.cameraId ? `${names.get(entry.cameraId) ?? entry.cameraId}: ` : ''}
                  {entry.message}
                </li>
              ))}
            </ul>
          </>
        );
    }
  }

  if (settings === null) {
    const failed = notice?.kind === 'failure';
    return (
      <div className={styles.page}>
        <Status className={styles.settingMessage}>{failed ? null : 'Loading settings…'}</Status>
        <NoticeRegion notice={notice} focus={focusNotice || failed}>
          {describe(notice)}
        </NoticeRegion>
        {failed && (
          <div>
            <Button variant="primary" onClick={reload}>
              Try again
            </Button>
          </div>
        )}
      </div>
    );
  }

  const storage = health?.storage ?? null;

  return (
    <div className={styles.page}>
      <Card title="Recording storage" icon={HardDrive} className={styles.settingsCard}>
        {settings.unreadable === true && (
          <p className={`${styles.textSm} ${styles.settingWarning}`}>
            Some stored settings cannot be read, so a value below may be a default instead of what
            was saved. Saving asks you whether to discard the unreadable parts.
          </p>
        )}
        <form
          ref={form}
          aria-labelledby={titleId}
          className={styles.fields}
          noValidate
          onSubmit={submit}
        >
          <span id={titleId} className="sr-only">
            Recording storage
          </span>
          {FIELDS.map((field) => {
            const value = stored(field.path);
            return (
              <div key={field.path} className={styles.settingRow}>
                <TextInput
                  label={field.label}
                  type="number"
                  inputMode={field.inputMode}
                  min={field.min}
                  max={'max' in field ? field.max : undefined}
                  step={field.step}
                  className={styles.settingInput}
                  variant="outline"
                  value={text(field.path)}
                  error={errors[field.path]}
                  onChange={(event) => {
                    setDraft((was) => ({ ...was, [field.path]: event.target.value }));
                    // The message was about the old text.
                    setErrors((was) =>
                      Object.fromEntries(
                        Object.entries(was).filter(([path]) => path !== field.path),
                      ),
                    );
                  }}
                />
                <span className={`${styles.textSm} ${styles.settingSource}`}>
                  {SOURCE_TEXT[value?.source ?? 'default']}
                </span>
                {value?.source === 'global' && (
                  <Button
                    variant="text"
                    aria-label={`Reset “${field.label}” to the default`}
                    disabled={pending}
                    onClick={() => {
                      send({ inherit: [field.path] });
                    }}
                  >
                    <Icon icon={RotateCcw} size="sm" />
                  </Button>
                )}
              </div>
            );
          })}
          <NoticeRegion notice={notice} focus={focusNotice}>
            {describe(notice)}
          </NoticeRegion>
          <div>
            <Button
              variant="primary"
              type="submit"
              disabled={pending || changed.length === 0 || !complete}
            >
              Save
            </Button>
          </div>
        </form>
        {storage && (
          <div className={`${styles.textSm} ${styles.settingFacts}`}>
            <p>
              {gigabytes(storage.usedBytes)} of {gigabytes(storage.limitBytes)} used (the space
              limit)
              {storage.filesystemBytes === null
                ? '. The size of the disk could not be read; the limit is used as set.'
                : `; the disk can hold ${gigabytes(storage.filesystemBytes)} of recordings.`}
            </p>
            {storage.reachDays !== null && (
              <p>The space limit holds about {Math.round(storage.reachDays)} days of footage.</p>
            )}
            {storage.reachDays !== null && storage.reachDays < storage.totalDays && (
              <p className={styles.settingWarning}>
                That is fewer than the {storage.totalDays} days asked for: when space runs out, the
                oldest footage is removed first.
              </p>
            )}
          </div>
        )}
      </Card>
      <ToastRegion className={styles.toastCorner}>
        {saved && (
          <Toast
            title="Settings saved"
            dismissAfterMs={4000}
            onDismiss={() => {
              setSaved(false);
            }}
          >
            <ToastRow done>The recorder uses them from now on.</ToastRow>
          </Toast>
        )}
      </ToastRegion>
    </div>
  );
}
