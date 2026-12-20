import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import type { Me, PlateRead } from '../../api/types';
import { Badge } from '../../components/Badge';
import { Button } from '../../components/Button';
import { leadInOf, playFromMs } from '../../events/playFrom';
import { liveHref } from '../../screens/liveAddress';
import { StillImage } from '../../search/StillImage';
import { formatDateTime } from '../../time/boxTime';
import { regionNames } from './regionNames';
import { matchWords, MatchedPlate } from './matchedPlate';
import { formatWords } from './readWords';
import readStyles from './plateReads.module.css';
import styles from './plates.module.css';

/** A plate's crop is a cut-out four times as wide as it is high: its slot keeps that shape. */
const CROP_ASPECT = '4 / 1';

export interface PlateReadRowProps {
  read: PlateRead;
  cameraName: string;
  me: Me | null;
  /** An administrator's "Add to list"; left out, the row has none. */
  onAddToList?: () => void;
}

/**
 * One read of the Recent reads list (design-system/components.md › Plate reads): the plate's crop,
 * its text as read (a part a search found marked), the camera and the time, how it matched a search, the confidence in a word
 * (`Unsure`, marked, for a read below the confidence setting), the plate format in words (its
 * country's name, or Unknown format; nothing for a read stored before formats), and the lists and
 * the known vehicle it is on. The row is a link that plays its moment, from the box's lead-in, as an event's does.
 */
export function PlateReadRow({ read, cameraName, me, onAddToList }: PlateReadRowProps) {
  const { t, i18n } = useTranslation('core');
  const regions = useMemo(() => regionNames(i18n.language), [i18n.language]);
  const atMs = Date.parse(read.at);
  const time = formatDateTime(atMs);
  // A vehicle made from a read has no name of its own and is shown by its plate: said once.
  const vehicle = read.vehicle !== null && read.vehicle.name !== read.text ? read.vehicle : null;
  const match = matchWords(read, t);
  // The format in words: never a percentage, a number or a flag.
  const format = formatWords(read, t, regions);

  return (
    <li className={styles.read}>
      <a className={styles.open} href={liveHref(read.camera, playFromMs(atMs, leadInOf(me)))}>
        {read.cropKept === false ? (
          <span className={styles.noCrop} aria-hidden="true" />
        ) : (
          <StillImage
            className={styles.crop}
            aspect={CROP_ASPECT}
            cameraName={cameraName}
            time={time}
            still={{ url: read.cropUrl, atMs }}
            timeChip={false}
          />
        )}
        <span className={styles.what}>
          <span className={styles.plateText}>
            <MatchedPlate read={read} />
          </span>
          <span className={readStyles.meta}>{t('plates.where', { camera: cameraName, time })}</span>
          {format !== null && <span className={readStyles.meta}>{format}</span>}
          {match !== null && <span className={readStyles.meta}>{match}</span>}
        </span>
        <span className={styles.sure}>
          {read.low === true ? (
            <Badge tone="warning">{t('plates.unsure')}</Badge>
          ) : (
            <span className={readStyles.meta}>{t('plates.sure')}</span>
          )}
        </span>
      </a>
      {(read.lists.length > 0 || vehicle !== null || onAddToList) && (
        <span className={readStyles.on}>
          {vehicle !== null && <span className={readStyles.meta}>{vehicle.name}</span>}
          {read.lists.map((list) => (
            <Badge key={list.id} tone="neutral">
              {list.name}
            </Badge>
          ))}
          {onAddToList && (
            <Button variant="link" className={readStyles.addToList} onClick={onAddToList}>
              {t('plates.addToList')}
            </Button>
          )}
        </span>
      )}
    </li>
  );
}
