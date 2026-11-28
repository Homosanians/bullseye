import { Fragment, useEffect, useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import { usePermissions } from '../../api/permissions';
import type { StaticPlace } from '../../api/types';
import { Button } from '../../components/Button';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { SettingGroup, SettingRow, SettingSubheading } from '../../components/SettingRow';
import { describeError } from '../../screens/errors';
import { formatDateTime } from '../../time/boxTime';
import type { ModulePanelProps } from '../modulePanels';
import { PLACES_SNAPSHOT_WIDTH, PlacesPicture } from './PlacesPicture';
import { placeWords } from './placeWords';

/*
 * The Licence plates tab's own panel (plates precision, Task 5; Settings › Intelligence ›
 * Licence plates, after its settings): "On-screen text", the places Bullseye learned on each
 * camera's picture and sets plate boxes aside on, by camera, each with Forget. Administrators
 * only; nothing at all while no place is learned. Forget is busy on its button while it runs, the
 * row leaves on success, and a refusal marks the button (README rule 23), never a line of text.
 */

function PlaceRow({
  place,
  busy,
  failure,
  onForget,
}: {
  place: StaticPlace;
  busy: boolean;
  failure: SaveFailure | null;
  onForget: () => void;
}) {
  const { t } = useTranslation('core');
  const buttonId = useId();
  return (
    <SettingRow
      label={placeWords(t, place.box)}
      labelFor="group"
      note={t('plates.staticPlaces.lastUsed', { time: formatDateTime(place.lastSeenAt) })}
    >
      {(ids) => (
        <Button
          id={buttonId}
          variant="secondary"
          busy={busy}
          disabled={busy}
          saveFailure={failure}
          aria-labelledby={`${buttonId} ${ids.labelId}`}
          aria-describedby={ids.describedBy}
          onClick={onForget}
        >
          {t('plates.staticPlaces.forget')}
        </Button>
      )}
    </SettingRow>
  );
}

export function ModulePanel({ module }: ModulePanelProps) {
  const api = useApi();
  const { t } = useTranslation('core');
  const { isAdmin } = usePermissions();
  const failures = useSaveFailures();
  const [places, setPlaces] = useState<readonly StaticPlace[]>([]);
  const [forgetting, setForgetting] = useState<ReadonlySet<string>>(new Set());

  useEffect(() => {
    if (!isAdmin) return;
    let current = true;
    api.listStaticPlaces().then(
      (all) => {
        if (current) setPlaces(all.filter((one) => one.state === 'learned'));
      },
      // Unread, the panel stays away: the rest of the tab is what matters.
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, isAdmin, module.id]);

  async function forget(place: StaticPlace) {
    setForgetting((now) => new Set(now).add(place.id));
    try {
      await api.forgetStaticPlace(place.id);
      failures.succeed(place.id);
      setPlaces((now) => now.filter((one) => one.id !== place.id));
    } catch (error) {
      failures.fail(place.id, placeWords(t, place.box), describeError(error).title);
    } finally {
      setForgetting((now) => {
        const next = new Set(now);
        next.delete(place.id);
        return next;
      });
    }
  }

  if (!isAdmin || places.length === 0) return null;
  // By camera, in the order the places came (the server lists them by camera).
  const cameras = new Map<string, StaticPlace[]>();
  for (const place of places)
    cameras.set(place.camera, [...(cameras.get(place.camera) ?? []), place]);

  return (
    <SettingGroup title={t('plates.staticPlaces.title')} info={t('plates.staticPlaces.info')}>
      {[...cameras].map(([camera, list]) => {
        const name = list[0]?.cameraName ?? camera;
        return (
          <Fragment key={camera}>
            <SettingSubheading>
              {t('plates.staticPlaces.camera', { count: list.length, camera: name })}
            </SettingSubheading>
            <PlacesPicture
              src={api.snapshotUrl(camera, PLACES_SNAPSHOT_WIDTH)}
              label={t('plates.staticPlaces.picture', { camera: name })}
              places={list}
            />
            {list.map((place) => (
              <PlaceRow
                key={place.id}
                place={place}
                busy={forgetting.has(place.id)}
                failure={failures.of(place.id)}
                onForget={() => {
                  void forget(place);
                }}
              />
            ))}
          </Fragment>
        );
      })}
      {failures.announcer}
    </SettingGroup>
  );
}
