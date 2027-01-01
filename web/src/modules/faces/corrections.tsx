import { useCallback, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ApiClient } from '../../api/client';
import { useApi } from '../../api/context';
import type {
  FaceIdentityRef,
  FaceMatchedSample,
  FaceSighting,
  FaceSightingsQuery,
} from '../../api/types';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import type { ListMenuOption } from '../../components/ListMenu';
import { MenuButton } from '../../components/MenuButton';
import { Modal, ModalActions } from '../../components/Modal';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { SavingFields } from '../../components/SavingFields';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { useDismiss } from '../../screens/useDismiss';
import { FacePicture, reasonOf } from './parts';
import { WhoIsThisPanel } from './WhoIsThis';
import pageStyles from './facesPage.module.css';

/**
 * A track's sighting as Recent sightings lists it now, or null when it lists none the user may
 * see: what a row is put back with after an edit, so the list around it stays as it was
 * (never reload and jump to the top).
 */
export async function sightingNow(
  api: ApiClient,
  sighting: Pick<FaceSighting, 'id' | 'objectId'>,
): Promise<FaceSighting | null> {
  const page = await api.listFaceSightings({ objects: [sighting.objectId] });
  return page.items.find((one) => one.id === sighting.id) ?? null;
}

/**
 * Whether a list asked with `query` still shows the sighting as it is now, by the server's own
 * filters: an edited row that no longer matches (named under Unknown, taken off the person under
 * that person) leaves the list, never staying with its new name.
 */
export function stillListed(query: FaceSightingsQuery, sighting: FaceSighting): boolean {
  if (query.unknown === true && (sighting.identity !== null || sighting.unclear !== null)) {
    return false;
  }
  if (query.identity !== undefined && sighting.identity?.id !== query.identity) return false;
  if (query.list !== undefined && !sighting.lists.some((list) => list.id === query.list)) {
    return false;
  }
  return query.camera === undefined || sighting.camera === query.camera;
}

/**
 * The rows after one was edited: that row put back in its place as Bullseye says it is now, or
 * taken out when there is none or the list's query no longer finds it. The other rows stay as they
 * were, so the pages read and the place in the list stay.
 */
export function putBackRow(
  rows: readonly FaceSighting[],
  edited: Pick<FaceSighting, 'id'>,
  now: FaceSighting | null,
  query: FaceSightingsQuery,
): FaceSighting[] {
  return now !== null && stillListed(query, now)
    ? rows.map((one) => (one.id === edited.id ? now : one))
    : rows.filter((one) => one.id !== edited.id);
}

/** What a face's "⋯" corrects: the sighting, the person it is said to be, and how a move goes. */
export interface FaceActionsProps {
  /** The sighting (its track's id). */
  id: string;
  /**
   * The person Not and Move are about: the one the sighting names, or the person a group looks
   * like; null offers Move only, as Identify of this one face.
   */
  person: FaceIdentityRef | null;
  /** The sample the name matched, shown with Not and offered to remove with it. */
  matched?: FaceMatchedSample | null;
  /** The face is one of the person's own samples: Move says it leaves them too. */
  heldAsSample?: boolean;
  /** Why Bullseye would refuse the face as a sample: the picker's adds say it and are disabled. */
  blocked?: string | null;
  /** The host's own commands, before Not and Move (a tile's Add as sample). */
  extra?: readonly ListMenuOption[];
  onExtra?: (value: string) => void;
  /**
   * Bullseye took a correction: `answer` is the sighting as it is now, when Bullseye said it;
   * undefined when the host should ask for it (`sightingNow`). `failed`: a part that did not take
   * (the matched sample's removal after a Not), in words, for the host to say on the row.
   */
  onChanged: (answer?: FaceSighting | null, failed?: string) => void;
}

const NOT = 'not';
const MOVE = 'move';

/**
 * A face's "⋯", wherever a sighting is shown to a faces manager: **Not
 * <name>** takes it off that person and Bullseye keeps that, so nothing names it as them again; it
 * deletes nothing. When the name matched one of the person's samples, Not asks once in a short
 * dialog that shows that sample and offers **Remove that sample too**. **Move to…** opens the
 * Identify picker under the "⋯" for anyone but that person, or a new person; its adds go through
 * Bullseye's own rule, "Add to X?" and the questions it asks. The row is updated in place by its
 * host (`onChanged`).
 */
export function FaceActions({
  id,
  person,
  matched = null,
  heldAsSample = false,
  blocked = null,
  extra = [],
  onExtra,
  onChanged,
}: FaceActionsProps) {
  const { t } = useTranslation('core');
  const api = useApi();
  const phone = useMediaQuery(PHONE_QUERY);
  const panelId = useId();
  const root = useRef<HTMLSpanElement>(null);
  // The picker's anchor, kept as state so the panel is placed once the "⋯" is in the page.
  const [anchor, setAnchor] = useState<HTMLSpanElement | null>(null);
  const [moving, setMoving] = useState(false);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const failures = useSaveFailures();
  const close = useCallback((byKeyboard: boolean) => {
    setMoving(false);
    if (byKeyboard) root.current?.querySelector('button')?.focus();
  }, []);
  useDismiss(moving && !phone, root, close);

  const options: ListMenuOption[] = [
    ...extra,
    ...(person === null
      ? []
      : [{ value: NOT, label: t('faces.notPerson', { name: person.name }) }]),
    { value: MOVE, label: t('faces.moveTo') },
  ];

  /**
   * Not <name>, then the matched sample removed when asked. Once the Not took, the dialog closes
   * and the row is put back as Bullseye said it is now, at once; a refused removal goes with it as
   * the row's note (`onChanged`'s `failed`), never holding the row back.
   */
  async function notPerson(removeMatched: boolean) {
    if (person === null || busy) return;
    failures.succeed(NOT);
    setBusy(true);
    let answer: FaceSighting | null;
    try {
      answer = (await api.notFaceSighting(id, { identityId: person.id })).sighting;
    } catch (refused) {
      setBusy(false);
      failures.fail(NOT, t('faces.notPerson', { name: person.name }), reasonOf(refused));
      return;
    }
    let failed: string | undefined;
    if (removeMatched && matched !== null) {
      try {
        await api.removeFaceSample(person.id, matched.id);
      } catch (refused) {
        failed = `${t('faces.sampleNotRemoved', { name: person.name })} ${reasonOf(refused)}`;
      }
    }
    setBusy(false);
    setAsking(false);
    onChanged(answer, failed);
  }

  return (
    <span
      ref={(element) => {
        root.current = element;
        setAnchor(element);
      }}
      className={pageStyles.faceActions}
    >
      <MenuButton
        rowAction
        sheet
        label={t('faces.tileMenu')}
        menuLabel={t('faces.tileMenu')}
        align="end"
        options={options}
        onChoose={(value) => {
          if (value === MOVE) setMoving(true);
          else if (value === NOT) {
            if (matched === null) void notPerson(false);
            else setAsking(true);
          } else onExtra?.(value);
        }}
      />
      {failures.announcer}
      {/*
       * The picker is a Popover at the page's top level, opened from a menu command rather than a
       * button of its own: this names it as this "⋯"'s, so the focus going into it (its search
       * field) or a press in it is inside for `useDismiss`, and it does not close as it opens.
       */}
      {moving && !phone && <span hidden aria-controls={panelId} />}
      {moving && (
        <WhoIsThisPanel
          anchor={anchor}
          id={panelId}
          target={
            person === null
              ? { kind: 'sighting', id }
              : {
                  kind: 'move',
                  id,
                  from: person.id,
                  ...(heldAsSample ? { alsoRemovesFrom: person.name } : {}),
                }
          }
          {...(person === null ? {} : { exclude: person.id })}
          blocked={blocked}
          onClose={close}
          onDone={() => {
            setMoving(false);
            onChanged();
          }}
        />
      )}
      {asking && person !== null && (
        <NotPersonDialog
          person={person}
          matched={matched}
          busy={busy}
          failure={failures.of(NOT)}
          onNot={(removeMatched) => void notPerson(removeMatched)}
          onClose={() => {
            setAsking(false);
          }}
        />
      )}
    </span>
  );
}

/**
 * Not <name> when the name matched one of the person's samples: that sample shown, so a wrong
 * sample can be told, and **Remove that sample too** (off at first). The button is busy on itself
 * and the dialog closes once the Not took; a refused removal is then said on the row.
 */
function NotPersonDialog({
  person,
  matched,
  busy,
  failure,
  onNot,
  onClose,
}: {
  person: FaceIdentityRef;
  matched: FaceMatchedSample | null;
  busy: boolean;
  failure: SaveFailure | null;
  onNot: (removeMatched: boolean) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation('core');
  const [removeToo, setRemoveToo] = useState(false);
  const title = t('faces.notPerson', { name: person.name });
  return (
    <Modal title={title} onClose={onClose} compact>
      <form
        className={pageStyles.notForm}
        aria-label={title}
        onSubmit={(event) => {
          event.preventDefault();
          onNot(removeToo);
        }}
      >
        {matched !== null && (
          <span
            className={pageStyles.notMatched}
            role="img"
            aria-label={t('faces.matchedSampleOf', { name: person.name })}
          >
            <FacePicture url={matched.cropUrl} who={person.name} when="" />
          </span>
        )}
        <p className={pageStyles.hint}>{t('faces.notPersonWhat', { name: person.name })}</p>
        <SavingFields busy={busy}>
          {matched !== null && (
            <Checkbox
              label={t('faces.removeMatchedToo')}
              checked={removeToo}
              onChange={(event) => {
                setRemoveToo(event.target.checked);
              }}
            />
          )}
        </SavingFields>
        <ModalActions>
          <Button block onClick={onClose}>
            {t('faces.cancel')}
          </Button>
          <Button block variant="primary" type="submit" busy={busy} saveFailure={failure}>
            {title}
          </Button>
        </ModalActions>
      </form>
    </Modal>
  );
}
