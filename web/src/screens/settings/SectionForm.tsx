import { useEffect, useRef, type ReactNode, type SubmitEvent } from 'react';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { Status } from '../../components/Status';
import styles from './settings.module.css';
import type { Notice, SettingsScope } from './useSettingsScope';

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
    <div ref={region} role="alert" className={styles.notice}>
      {children}
    </div>
  );
}

function NoticeText({
  scope,
  names,
  onKeep,
}: {
  scope: SettingsScope;
  names: ReadonlyMap<string, string>;
  onKeep: () => void;
}) {
  const { notice } = scope;
  switch (notice?.kind) {
    case undefined:
      return null;
    case 'failure':
      return <p>{notice.text}</p>;
    case 'unreadable':
      return (
        <>
          <p>
            Some stored settings cannot be read. Saving now removes them for good; nothing has been
            saved yet.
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
      );
    case 'changed':
      return (
        <>
          <p>The settings were changed by someone else. Your changes were not saved.</p>
          <div className={styles.noticeActions}>
            <Button variant="primary" onClick={scope.reload}>
              Load the current settings
            </Button>
          </div>
        </>
      );
    case 'refused':
      return (
        <>
          <p>These settings were refused.</p>
          <ul className={styles.noticeList}>
            {notice.entries.map((entry, index) => (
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

export interface SectionFormProps {
  scope: SettingsScope;
  /** Names the form. */
  name: string;
  /** The settings this form edits; Save sends the edited ones among them. */
  paths: readonly string[];
  /** Camera names, for refusals that name a camera. */
  names: ReadonlyMap<string, string>;
  children: ReactNode;
  /** Where the Save row goes: under the rows (default) or nowhere (a side panel's footer holds it). */
  actions?: 'inline' | 'none';
}

/** Loading, failure and Try again for a scope that has no settings yet. */
export function ScopeLoading({ scope }: { scope: SettingsScope }) {
  const failed = scope.notice?.kind === 'failure';
  return (
    <div className={styles.loading}>
      <Status>{failed ? null : 'Loading settings…'}</Status>
      <NoticeRegion notice={scope.notice} focus={failed}>
        {failed && scope.notice?.kind === 'failure' ? <p>{scope.notice.text}</p> : null}
      </NoticeRegion>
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

/** The Save and Discard buttons of a form, for a place outside it (a side panel's footer). */
export function SaveButtons({
  scope,
  paths,
  form,
}: {
  scope: SettingsScope;
  paths: readonly string[];
  /** The form's id, when the buttons are outside it. */
  form?: string;
}) {
  const edited = scope.changed(paths).length > 0;
  return (
    <>
      {edited && (
        <Button
          variant="text"
          disabled={scope.pending}
          onClick={() => {
            scope.discard(paths);
          }}
        >
          Discard changes
        </Button>
      )}
      <Button
        variant="primary"
        type="submit"
        form={form}
        disabled={scope.pending || !edited || !scope.complete(paths)}
      >
        Save
      </Button>
    </>
  );
}

/**
 * One section's form: its rows, the alert region, and Save (which sends only what changed in
 * this section, with the layer's revision). A refused field takes the focus.
 */
export function SectionForm({
  scope,
  name,
  paths,
  names,
  children,
  actions = 'inline',
  id,
}: SectionFormProps & { id?: string }) {
  const form = useRef<HTMLFormElement>(null);
  const focusFirstField = () =>
    form.current?.querySelector<HTMLElement>('input, button[role="switch"], select')?.focus();

  // A refused field takes the focus, so that its message is the next thing read.
  useEffect(() => {
    if (Object.keys(scope.errors).length > 0) {
      form.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
    }
  }, [scope.errors]);

  // After "Load the current settings" the focus goes back to the first field.
  useEffect(() => {
    if (scope.settings !== null && scope.takeFocusAfterLoad()) focusFirstField();
  });

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    scope.save(paths);
  }

  return (
    <form ref={form} id={id} aria-label={name} className={styles.form} noValidate onSubmit={submit}>
      {scope.settings?.unreadable === true && (
        <Callout tone="warning">
          Some stored settings cannot be read, so a value below may be a default instead of what was
          saved. Saving asks you whether to discard the unreadable parts.
        </Callout>
      )}
      {children}
      <NoticeRegion notice={scope.notice} focus={scope.focusNotice}>
        <NoticeText scope={scope} names={names} onKeep={focusFirstField} />
      </NoticeRegion>
      {actions === 'inline' && (
        <div className={styles.saveBar}>
          <SaveButtons scope={scope} paths={paths} />
        </div>
      )}
    </form>
  );
}
