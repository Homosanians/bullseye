import { useTranslation } from 'react-i18next';
import { Callout } from '../components/Callout';
import { navigate } from '../navigation';
import { THIS_DEVICE_HREF } from '../screens/preferences/preferencesAddress';
import { channelName } from './urgencyWords';
import type { DeviceLack } from './useNoDevice';
import styles from './filters.module.css';

/**
 * Notices go by push and no device of mine is set up: one line, and the way to the place that sets
 * one up; a warning where nothing else reaches me. `useNoDevice` says when it is due. One look
 * wherever there is a Notify me. Always mounted there: it is a live region, which reads the line out
 * as a switch brings it.
 */
export function NoDeviceHint({
  lack,
  onLeave,
  className,
}: {
  lack: DeviceLack | null;
  /** Where leaving asks first (an editor with changes): called in place of following the link. */
  onLeave?: (go: () => void) => void;
  className?: string;
}) {
  const { t } = useTranslation('core');
  return (
    <div role="status">
      {lack !== null && (
        <div className={lack.over ? styles.filtersHintOver : undefined} aria-hidden={lack.over}>
          <Callout
            tone={lack.reaching.length === 0 ? 'warning' : 'info'}
            className={className}
            action={
              <a
                href={THIS_DEVICE_HREF}
                tabIndex={lack.over ? -1 : undefined}
                onClick={(event) => {
                  // A press for a new tab or window leaves nothing here.
                  const elsewhere =
                    event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey;
                  if (onLeave === undefined || elsewhere) return;
                  event.preventDefault();
                  onLeave(() => {
                    navigate(THIS_DEVICE_HREF, { force: true });
                  });
                }}
              >
                {t('noDevice.link')}
              </a>
            }
          >
            {lack.reaching.length === 0
              ? t('noDevice.words')
              : t('noDevice.othersReach', {
                  count: lack.reaching.length,
                  channels: lack.reaching.map((one) => channelName(t, one)).join(', '),
                })}
          </Callout>
        </div>
      )}
    </div>
  );
}
