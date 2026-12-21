import { useEffect, useId, useRef, useState, type ReactNode, type SubmitEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { cx } from '../../components/cx';
import { Status } from '../../components/Status';
import styles from './settings.module.css';
import { PRESET_LABELS } from './jurisdiction';
import type { SettingsScope } from './useSettingsScope';

/** Where a setting's row is: for a refusal listed in the save bar as a link to it. */
export interface SettingPlace {
  /** The row's label. */
  label: string;
  /** The section (and tab) it is in, as read: "Retention". */
  where: string;
  href: string;
}

/** A refused control, or a phone's sheet row whose control is refused (its summary button). */
const REFUSED = '[aria-invalid="true"], [data-setting-summary][data-invalid]';

/** The control of a row to focus: its refused control, else the first one; a radio group's checked radio. */
export function focusRow(row: Element) {
  const target =
    row.querySelector<HTMLElement>(REFUSED) ??
    row.querySelector<HTMLElement>('[role="radiogroup"]') ??
    // A phone's sheet row: its control is in the sheet, so its summary button is the control here.
    row.querySelector<HTMLElement>('[data-setting-summary]') ??
    row.querySelector<HTMLElement>(
      'input:not(:disabled), select, textarea, button[role="switch"]',
    ) ??
    // The (i) of the label comes first in the row; any other button is the control's.
    Array.from(row.querySelectorAll<HTMLElement>('button')).find(
      (button) => !button.getAttribute('aria-label')?.startsWith('More about '),
    ) ??
    // A setting titled by a heading (`SettingSubheading` `path`) with no reset to press: its heading.
    row.querySelector<HTMLElement>('[data-setting-heading]') ??
    null;
  focusControl(target);
}

function focusControl(target: HTMLElement | null) {
  if (!target) return;
  if (target.getAttribute('role') === 'radiogroup') {
    (
      target.querySelector<HTMLElement>('input:checked:not(:disabled)') ??
      target.querySelector<HTMLElement>('input:not(:disabled)')
    )?.focus();
    return;
  }
  target.focus();
}

/**
 * The row of a setting in one layer: the row that has its path, else a part of a row that writes it among others (a
 * retention grid cell's `data-setting-paths`).
 */
function rowOf(root: Element, path: string): HTMLElement | undefined {
  const quoted = CSS.escape(path);
  return (
    inLayer(root, `[data-setting-path="${quoted}"]`)[0] ??
    inLayer(root, `[data-setting-paths~="${quoted}"]`)[0]
  );
}

/** The elements of one layer under its root: a camera panel inside the page is another layer. */
function inLayer(root: Element, selector: string): HTMLElement[] {
  return Array.from(root.querySelectorAll<HTMLElement>(selector)).filter(
    (element) => element.closest('[data-scope]') === root,
  );
}

function NoticeText({
  scope,
  names,
  places,
  isHere,
  onKeep,
  layerName,
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  places: Readonly<Record<string, SettingPlace>>;
  isHere: (path: string) => boolean;
  onKeep: () => void;
  /** For a layer saved with the bar's own (a camera of a table): its name leads each notice. */
  layerName?: string;
}) {
  const { t } = useTranslation('core');
  const { notice } = scope;
  const lead = layerName === undefined ? '' : `${layerName}: `;
  // Refusals of this layer's settings whose rows are on another page: links that go there.
  const elsewhere = Object.entries(scope.errors).filter(([path]) => !isHere(path) && places[path]);
  return (
    <>
      {notice?.kind === 'failure' && (
        <p>
          {lead}
          {notice.text}
        </p>
      )}
      {notice?.kind === 'unreadable' && (
        <>
          <p>
            {lead}Some stored settings cannot be read. Saving now removes them for good; nothing has
            been saved yet.
          </p>
          <div className={styles.noticeActions}>
            <Button variant="primary" disabled={scope.pending} onClick={scope.discardUnreadable}>
              Save and discard the unreadable parts
            </Button>
            <Button
              onClick={() => {
                scope.dismissNotice();
                onKeep();
              }}
            >
              Keep them
            </Button>
          </div>
        </>
      )}
      {notice?.kind === 'beyondPreset' && (
        <>
          <p>
            {lead}
            {t('jurisdiction.beyond')}
          </p>
          <ul className={styles.noticeList}>
            {notice.entries.map((entry) => (
              <li key={entry.path}>
                {places[entry.path]?.label ?? PRESET_LABELS[entry.path] ?? entry.path}:{' '}
                {entry.message}
              </li>
            ))}
          </ul>
          <div className={styles.noticeActions}>
            <Button variant="primary" waiting={scope.pending} onClick={scope.confirmBeyondPreset}>
              {t('jurisdiction.saveBeyond')}
            </Button>
            <Button
              onClick={() => {
                scope.dismissNotice();
                onKeep();
              }}
            >
              {t('jurisdiction.keepEditing')}
            </Button>
          </div>
        </>
      )}
      {notice?.kind === 'changed' && (
        <>
          <p>
            {layerName === undefined
              ? 'The settings were changed by someone else. Your changes were not saved. Loading the current settings throws away every unsaved change on these pages.'
              : `The settings of ${layerName} were changed by someone else. Its changes were not saved. Loading its current settings throws away its unsaved changes.`}
          </p>
          <div className={styles.noticeActions}>
            <Button variant="primary" onClick={scope.reload}>
              {layerName === undefined
                ? 'Load the current settings'
                : `Load the current settings of ${layerName}`}
            </Button>
          </div>
        </>
      )}
      {notice?.kind === 'refused' && (
        <>
          <p>{lead}These settings were refused.</p>
          <ul className={styles.noticeList}>
            {notice.entries.map((entry, index) => (
              <li key={index}>
                {entry.cameraId ? `${names.get(entry.cameraId) ?? entry.cameraId}: ` : ''}
                {entry.message}
              </li>
            ))}
          </ul>
        </>
      )}
      {elsewhere.length > 0 && (
        <>
          <p>Refused on another page:</p>
          <ul className={styles.noticeList}>
            {elsewhere.map(([path, message]) => {
              const place = places[path];
              if (!place) return null;
              return (
                <li key={path}>
                  <a
                    href={place.href}
                    className={styles.link}
                    onClick={() => {
                      scope.requestFocus(path);
                    }}
                  >
                    {place.label}, in {place.where}
                  </a>
                  : {message}
                </li>
              );
            })}
          </ul>
        </>
      )}
    </>
  );
}

export interface SaveBarProps {
  scope: SettingsScope;
  /** Camera names, for refusals that name a camera. */
  names: ReadonlyMap<string, string>;
  /** Where each setting's row is, for refusals of rows that are not in the page now. */
  places?: Readonly<Record<string, SettingPlace>>;
  /** Whether a setting's row is on the page now. */
  isHere?: (path: string) => boolean;
  /** `page`: sticky at the bottom of the content column. `panel`: a side panel's footer. */
  variant?: 'page' | 'panel';
  /** A polite status line: the panel's "Saved for this camera at …". */
  status?: string | null;
  /**
   * Other layers whose rows are on the same page and are saved with this one (the Intelligence
   * page's camera table: each camera's own layer, with the camera's name). One count, one Save,
   * one Discard for all of them (a setting in a table joins the screen's Save
   * bar); each one's failure, conflict or refusal is said in the bar under its name.
   */
  alsoSaves?: readonly { scope: SettingsScope; name: string }[];
  /**
   * Edits of the same screen that are not settings (a camera's zone list), saved and discarded
   * with the layers: each is one unsaved change of the count. Save sends them first; one that is
   * refused keeps the layers' edits unsent, says itself at its own fields, and its first refused
   * control takes the focus (one Save bar per screen).
   */
  edits?: readonly StagedEdit[];
  /**
   * Whether the page shows rows this bar saves. Then its Save is there at rest, disabled until an
   * edit (README rule 23: save state lives on the button); a page with none shows the bar only
   * while something is unsaved.
   */
  rows?: boolean;
}

/** An edit the bar saves with its layers that is not a setting: see `SaveBarProps.edits`. */
export interface StagedEdit {
  /** True while it differs from what is kept. */
  changed: boolean;
  /** True while its save runs. */
  pending: boolean;
  /** Sends it; true when it was kept. A refusal is shown at its own fields. */
  save: () => Promise<boolean>;
  /** Goes back to what is kept, and drops its refusals. */
  discard: () => void;
}

const changesText = (count: number) => `${count} unsaved ${count === 1 ? 'change' : 'changes'}`;

/**
 * The bar of a settings layer (README rule 23): Save, disabled while nothing is unsaved, busy while
 * a save runs, and Discard beside it after an edit (every edited setting of the layer, with the
 * revision). The count of unsaved changes is only read out, with Save. Its alert region and status
 * line are always in the page, so what they say is announced; refusals of rows on another page are
 * listed as links that go there and focus the field.
 */
export function SaveBar({
  scope,
  names,
  places = {},
  isHere = () => true,
  variant = 'page',
  status,
  alsoSaves = [],
  edits = [],
  rows = true,
}: SaveBarProps) {
  const countId = useId();
  const whyId = useId();
  const bar = useRef<HTMLDivElement>(null);
  const alert = useRef<HTMLDivElement>(null);
  // Save and Discard go away with the edits; the focus then goes to the first field they were
  // about, or to the heading, not to the page's body.
  const refocus = useRef<string | null>(null);
  const layers = [scope, ...alsoSaves.map((layer) => layer.scope)];
  // The layers are saved after the staged edits are kept: by then they are this render's no more.
  const latestLayers = useRef(layers);
  useEffect(() => {
    latestLayers.current = layers;
  });
  // Counts the refusals of staged edits: each moves the focus to the first refused control.
  const [editRefusals, setEditRefusals] = useState(0);
  const edited = edits.filter((edit) => edit.changed);
  const count = layers.reduce((sum, layer) => sum + layer.changed().length, 0) + edited.length;
  const dirty = count > 0;
  const pending = layers.some((layer) => layer.pending) || edits.some((edit) => edit.pending);
  const complete = layers.every((layer) => layer.complete());
  // Why Save is off with something unsaved: the first incomplete edit that says why.
  const why = complete
    ? undefined
    : layers
        .flatMap((layer) => Object.values(layer.draft))
        .find((draft) => !draft.complete && draft.reason !== undefined)?.reason;
  // A layer that could not be read is said where its rows are (its cells), not here: the bar
  // speaks of what Save did.
  const loaded = alsoSaves.filter((layer) => layer.scope.settings !== null);
  const refusedElsewhere = loaded.some(
    (layer) => layer.scope.notice !== null || Object.keys(layer.scope.errors).length > 0,
  );
  // At rest the row is there, Save disabled, wherever the page shows rows the bar saves.
  const shown = dirty || (rows && scope.settings !== null);
  const idle =
    !shown &&
    scope.notice === null &&
    Object.keys(scope.errors).length === 0 &&
    !refusedElsewhere &&
    !status;
  // The first edited setting; only staged edits: no row, so the focus goes to the heading.
  const firstChanged = () =>
    layers.flatMap((layer) => layer.changed())[0] ?? (edited.length > 0 ? '' : null);

  const root = () => bar.current?.closest('[data-scope]') ?? null;
  const focusFirstField = () => {
    const layer = root();
    if (layer) focusControl(inLayer(layer, 'input, button[role="switch"], select')[0] ?? null);
  };

  // A notice that needs a decision moves the focus to its first button.
  useEffect(() => {
    if (scope.notice !== null) refocus.current = null;
    if (scope.notice !== null && scope.focusNotice) alert.current?.querySelector('button')?.focus();
  }, [scope.notice, scope.focusNotice]);

  // After Save or Discard, when the focus has fallen to the body.
  useEffect(() => {
    if (refocus.current === null || scope.pending) return;
    const active = document.activeElement;
    // Save goes off once nothing is unsaved: the focus it held falls, as to the body.
    const fell = active instanceof HTMLButtonElement && active.disabled;
    if (active && active !== document.body && document.contains(active) && !fell) return;
    const path = refocus.current;
    refocus.current = null;
    const layer = root();
    const row = layer ? rowOf(layer, path) : undefined;
    if (row) {
      focusRow(row);
      return;
    }
    const heading =
      layer?.querySelector<HTMLElement>('h2[tabindex="-1"]') ??
      document.querySelector<HTMLElement>('[data-settings-title]');
    heading?.focus();
  });

  // A refusal: the first refused control of the layer takes the focus, so its message is read
  // next; when none is in the page, the first link to one on another page.
  useEffect(() => {
    if (Object.keys(scope.errors).length === 0) return;
    refocus.current = null;
    const layer = root();
    if (!layer) return;
    const refused = inLayer(layer, REFUSED)[0];
    if (refused) focusControl(refused);
    else alert.current?.querySelector<HTMLElement>('a')?.focus();
  }, [scope.errors]);

  // A staged edit was refused: its first refused control takes the focus, once it is in the page.
  useEffect(() => {
    if (editRefusals === 0) return;
    const layer = root();
    const refused = layer ? inLayer(layer, REFUSED)[0] : undefined;
    if (refused) focusControl(refused);
  }, [editRefusals]);

  // A row asked for by a link takes the focus once it is in the page.
  useEffect(() => {
    if (!scope.focusRequest) return;
    const layer = root();
    const row = layer ? rowOf(layer, scope.focusRequest) : undefined;
    if (row) {
      focusRow(row);
      scope.requestFocus(null);
    }
  });

  // After "Load the current settings" the focus goes back to the first field.
  useEffect(() => {
    if (scope.settings !== null && scope.takeFocusAfterLoad()) focusFirstField();
  });

  // aria-disabled, not disabled, while a save runs: a disabled button drops the focus.
  const discard = dirty && (
    <Button
      variant="link"
      aria-disabled={pending || undefined}
      onClick={() => {
        if (pending) return;
        refocus.current = firstChanged();
        for (const layer of layers) layer.discard();
        for (const edit of edits) edit.discard();
      }}
    >
      Discard
    </Button>
  );

  return (
    <div
      ref={bar}
      className={cx(styles.saveBar, variant === 'panel' && styles.saveBarPanel)}
      data-idle={idle ? '' : undefined}
      // Sticky over the rows that scroll under it, now that Save is there at rest (rule 23).
      data-overlay=""
    >
      <div ref={alert} role="alert" className={styles.notice}>
        <NoticeText
          scope={scope}
          names={names}
          places={places}
          isHere={isHere}
          onKeep={focusFirstField}
        />
        {loaded.map((layer) => (
          <NoticeText
            key={layer.name}
            scope={layer.scope}
            names={names}
            places={places}
            isHere={() => true}
            onKeep={focusFirstField}
            layerName={layer.name}
          />
        ))}
      </div>
      {status !== undefined && <Status className="sr-only">{status}</Status>}
      {shown && (
        <div className={styles.saveRow} data-save-row="">
          {dirty && (
            <span id={countId} className="sr-only">
              {changesText(count)}
            </span>
          )}
          {/* Save keeps its place when Discard comes: Discard after it in a page's left-aligned
              row, before it in a panel's right-aligned foot. */}
          {variant === 'panel' && discard}
          <Button
            variant="primary"
            disabled={!pending && (!dirty || !complete)}
            busy={pending}
            aria-describedby={
              dirty ? (why !== undefined ? `${countId} ${whyId}` : countId) : undefined
            }
            data-save-bar=""
            onClick={() => {
              refocus.current = firstChanged();
              const saveLayers = () => {
                for (const layer of latestLayers.current) {
                  if (layer.changed().length > 0) layer.save();
                }
              };
              if (edited.length === 0) {
                saveLayers();
                return;
              }
              // The staged edits first: a refused one keeps the layers' edits staged with it.
              void Promise.all(edited.map((edit) => edit.save())).then((kept) => {
                if (kept.every(Boolean)) {
                  saveLayers();
                } else {
                  refocus.current = null;
                  setEditRefusals((was) => was + 1);
                }
              });
            }}
          >
            Save
          </Button>
          {variant === 'page' && discard}
          {/* Off with something unsaved that cannot be saved yet: why, in Save's description only. Save's state is on
              the button, never a status line (the problem itself stands at its field). */}
          {dirty && why !== undefined && (
            <span id={whyId} className="sr-only">
              {why}
            </span>
          )}
        </div>
      )}
    </div>
  );
}

/** A scope that has no settings yet: busy and wordless while they come (README rule 24); failure and Try again. */
export function ScopeLoading({ scope }: { scope: SettingsScope }) {
  const failed = scope.notice?.kind === 'failure';
  const alert = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (failed) alert.current?.parentElement?.querySelector('button')?.focus();
  }, [failed]);
  return (
    <div className={styles.loading} aria-busy={!failed || undefined}>
      <div ref={alert} role="alert" className={styles.notice}>
        {failed && scope.notice?.kind === 'failure' ? <p>{scope.notice.text}</p> : null}
      </div>
      {failed && (
        <div>
          <Button variant="primary" onClick={scope.reload}>
            Try again
          </Button>
        </div>
      )}
    </div>
  );
}

export interface SectionFormProps {
  scope: SettingsScope;
  /** Names the form. */
  name: string;
  children: ReactNode;
  /** False where the page says it once for several forms (the search results). */
  warnUnreadable?: boolean;
  /**
   * Enter presses the layer's save bar's Save, which also saves the bar's staged edits (a camera
   * panel's zones), instead of saving the layer alone.
   */
  savesWithBar?: boolean;
}

/** Says that the layer's stored settings could not all be read; nothing when they could. */
export function UnreadableWarning({ scope }: { scope: SettingsScope }) {
  if (scope.settings?.unreadable !== true) return null;
  return (
    <Callout tone="warning">
      Some stored settings cannot be read, so a value below may be a default instead of what was
      saved. Saving asks you whether to discard the unreadable parts.
    </Callout>
  );
}

/**
 * One section's rows, as a named form. Enter in a field saves the layer, as the bar's Save does.
 * The layer's notice and Save are in its `SaveBar`.
 */
export function SectionForm({
  scope,
  name,
  children,
  warnUnreadable = true,
  savesWithBar = false,
}: SectionFormProps) {
  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    // A search in the form (a table's filter) is no setting: Enter there saves nothing.
    const { activeElement } = document;
    if (activeElement instanceof HTMLInputElement && activeElement.type === 'search') return;
    const layer = event.currentTarget.closest('[data-scope]');
    const bar = savesWithBar ? layer?.querySelector<HTMLElement>('[data-save-bar]') : null;
    if (bar) bar.click();
    else scope.save();
  }

  return (
    <form aria-label={name} className={styles.form} noValidate onSubmit={submit}>
      {warnUnreadable && <UnreadableWarning scope={scope} />}
      {children}
      {/* Without a submit button a browser sends a form on Enter only where it has one field. */}
      <button type="submit" hidden />
    </form>
  );
}
