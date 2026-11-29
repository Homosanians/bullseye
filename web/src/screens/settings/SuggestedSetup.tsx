import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { SavedFilter, Settings } from '../../api/types';
import { Button } from '../../components/Button';
import { Callout } from '../../components/Callout';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { useSaveFailures } from '../../components/saveFailure';
import { Skeleton, SkeletonGroup } from '../../components/Skeleton';
import { CameraPlaces, type SheetCamera } from '../../filters/CameraPlaces';
import { useZones } from '../../filters/FilterEditor';
import { NO_PLACES, type Places } from '../../filters/places';
import {
  ANY_PERSON_NAME,
  findSuggested,
  noPlaces,
  PERIMETER_NAME,
} from '../../filters/suggestedFilters';
import { areaHref } from '../areas';
import { describeError } from '../errors';
import { useModeValues } from '../useModeValues';
import styles from './settings.module.css';

const FAILURE = 'modes.suggested';
const NO_CAMERAS: readonly SheetCamera[] = [];

/**
 * The dialog's pick of the perimeter: the filter editor's own `CameraPlaces`, each camera its whole
 * picture or some of its zones. No "Draw zones…" here: it would leave the dialog for the camera.
 */
function PerimeterPick({ value, onChange }: { value: Places; onChange: (places: Places) => void }) {
  const { t } = useTranslation('core');
  const api = useApi();
  // null while the cameras are read; 'failed' when they could not be.
  const [cameras, setCameras] = useState<SheetCamera[] | null | 'failed'>(null);
  const [asks, setAsks] = useState(0);
  useEffect(() => {
    let live = true;
    api.listDevices().then(
      (devices) => {
        if (!live) return;
        setCameras(
          devices
            .filter((device) => device.kind === 'camera')
            .map(({ id, name }) => ({ id, name })),
        );
      },
      () => {
        if (live) setCameras('failed');
      },
    );
    return () => {
      live = false;
    };
  }, [api, asks]);
  const { byCamera } = useZones(Array.isArray(cameras) ? cameras : NO_CAMERAS);
  const label = t('modes.suggestedPick');
  return (
    <div className={styles.modeSuggestedPick}>
      <p className={styles.modeCaption}>
        <span>{label}</span>
        <span className={styles.modeZone}>{t('modes.suggestedPickHint')}</span>
      </p>
      {cameras === null ? (
        <SkeletonGroup label={label}>
          <Skeleton shape="block" width="100%" height={120} />
        </SkeletonGroup>
      ) : cameras === 'failed' ? (
        <Callout
          tone="danger"
          action={
            <Button
              variant="link"
              onClick={() => {
                setCameras(null);
                setAsks((n) => n + 1);
              }}
            >
              {t('modes.tryAgain')}
            </Button>
          }
        >
          {t('modes.suggestedCamerasUnread')}
        </Callout>
      ) : (
        <CameraPlaces
          cameras={cameras}
          zones={byCamera}
          value={value}
          admin={false}
          onChange={onChange}
        />
      )}
    </div>
  );
}

const RETENTION_HREF = `${areaHref('settings')}/storage/retention`;

/** The global event footage settings: how `keep_footage` keeps Any person's footage. */
type Footage =
  | { mode: 'off' }
  | { mode: 'days'; hq: number; lq: number }
  | { mode: 'share' }
  | { mode: 'unknown' };

function footageOf(settings: Settings): Footage {
  const value = (path: string) => settings.values.find((one) => one.path === path)?.value;
  const mode = value('retention.event_mode');
  const hq = value('retention.event_hq_days');
  const lq = value('retention.event_lq_days');
  if (mode === 'off') return { mode: 'off' };
  if (mode === 'share') return { mode: 'share' };
  if (mode === 'days' && typeof hq === 'number' && typeof lq === 'number')
    return { mode: 'days', hq, lq };
  return { mode: 'unknown' };
}

/**
 * What `keep_footage` does for Any person, in facts (event footage is kept by its share by default;
 * off keeps nothing longer): Off says so, Fixed days says the days, and every line links to
 * Storage & Retention, where each camera's event days are set.
 */
function FootageLine({ onLeave }: { onLeave: () => void }) {
  const { t } = useTranslation('core');
  const api = useApi();
  const [footage, setFootage] = useState<Footage | null>(null);
  useEffect(() => {
    let live = true;
    api.getSettings().then(
      (settings) => {
        if (live) setFootage(footageOf(settings));
      },
      () => {
        if (live) setFootage({ mode: 'unknown' });
      },
    );
    return () => {
      live = false;
    };
  }, [api]);
  if (footage === null) return null;
  const said =
    footage.mode === 'off'
      ? t('modes.suggestedFootageOff')
      : footage.mode === 'days'
        ? t('modes.suggestedFootageDays', { hq: footage.hq, lq: footage.lq })
        : footage.mode === 'share'
          ? t('modes.suggestedFootageShare')
          : t('modes.suggestedFootageUnknown');
  return (
    <span>
      {said}{' '}
      <a href={RETENTION_HREF} onClick={onLeave}>
        {t('modes.suggestedFootageLink')}
      </a>
    </span>
  );
}

/**
 * Settings › Modes, Set up as suggested (modes plan, Task 5; the owner's O3), in the foot of
 * Filters that check the mode: a secondary button that asks first (`ConfirmDialog`), lists what it
 * makes, and needs the perimeter picked; it never runs by itself. Once both filters are there, a
 * line says so in place of the button. The notification matrix is not changed by it.
 */
export function SuggestedSetup({
  filters,
  reload,
}: {
  filters: readonly SavedFilter[];
  reload: () => Promise<void>;
}) {
  const { t } = useTranslation('core');
  const api = useApi();
  const failures = useSaveFailures();
  const modeValues = useModeValues();
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [places, setPlaces] = useState<Places>(NO_PLACES);
  const { perimeter, anyPerson } = findSuggested(filters);
  const matrix = <p className={styles.modeSuggestedNote}>{t('modes.suggestedMatrix')}</p>;

  if (perimeter !== null && anyPerson !== null) {
    return (
      <>
        <p className={styles.modeSuggestedNote}>
          {t('modes.suggestedDone', { perimeter: perimeter.name, anyPerson: anyPerson.name })}
        </p>
        {matrix}
      </>
    );
  }

  const needsPick = perimeter === null && noPlaces(places);
  const close = () => {
    setOpen(false);
    setPlaces(NO_PLACES);
    failures.succeed(FAILURE);
  };
  const setUp = () => {
    if (busy || needsPick) return;
    setBusy(true);
    api.setUpModesAsSuggested({ whole: [...places.whole], zoned: { ...places.zoned } }).then(
      () => {
        // The Automatic autotrack card shows what the setup set in each mode.
        modeValues.refresh();
        void reload().then(() => {
          setBusy(false);
          close();
        });
      },
      (error: unknown) => {
        const said = describeError(error);
        setBusy(false);
        failures.fail(FAILURE, t('modes.suggestedNotDone'), said.detail ?? said.title);
      },
    );
  };

  return (
    <>
      <Button
        aria-haspopup="dialog"
        onClick={() => {
          setOpen(true);
        }}
      >
        {t('modes.suggested')}
      </Button>
      {matrix}
      {failures.announcer}
      {open && (
        <ConfirmDialog
          title={t('modes.suggested')}
          confirmLabel={t('modes.suggestedConfirm')}
          cancelLabel={t('modes.cancel')}
          busy={busy}
          saveFailure={failures.of(FAILURE)}
          confirmDisabledReason={needsPick ? t('modes.suggestedNeedsPick') : null}
          onConfirm={setUp}
          onCancel={close}
        >
          <div className={styles.modeSuggested}>
            <p className={styles.modeSuggestedLead}>{t('modes.suggestedLead')}</p>
            <ul className={styles.modeSuggestedList}>
              {perimeter === null && (
                <li>
                  <strong>{PERIMETER_NAME}</strong>
                  <span>{t('modes.suggestedPerimeter')}</span>
                </li>
              )}
              {anyPerson === null && (
                <li>
                  <strong>{ANY_PERSON_NAME}</strong>
                  <span>{t('modes.suggestedAnyPerson')}</span>
                  <FootageLine onLeave={close} />
                </li>
              )}
              <li>
                <strong>{t('modes.autotrackTitle')}</strong>
                <span>{t('modes.suggestedAutotrack')}</span>
              </li>
            </ul>
            {perimeter === null && <PerimeterPick value={places} onChange={setPlaces} />}
          </div>
        </ConfirmDialog>
      )}
    </>
  );
}
