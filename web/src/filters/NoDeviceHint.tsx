import { useTranslation } from 'react-i18next';
import { Callout } from '../components/Callout';
import { THIS_DEVICE_HREF } from '../screens/preferences/preferencesAddress';

/**
 * Notices go by push and no device of mine is set up: one line, and the way to the place that sets
 * one up. `useNoDevice` says when it is due. One look wherever there is a Notify me.
 */
export function NoDeviceHint({
  onLeave,
}: {
  /** Where leaving asks first (an editor with changes): called in place of following the link. */
  onLeave?: (go: () => void) => void;
}) {
  const { t } = useTranslation('core');
  return (
    <Callout
      tone="warning"
      action={
        <a
          href={THIS_DEVICE_HREF}
          onClick={(event) => {
            if (onLeave === undefined) return;
            event.preventDefault();
            onLeave(() => {
              window.location.hash = THIS_DEVICE_HREF;
            });
          }}
        >
          {t('noDevice.link')}
        </a>
      }
    >
      {t('noDevice.words')}
    </Callout>
  );
}
