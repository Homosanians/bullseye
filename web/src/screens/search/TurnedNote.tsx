import { useTranslation } from 'react-i18next';

/**
 * "Camera was turned; the zone was not checked": an event seen while its PTZ camera was turned away
 * from home (or where it pointed was not known), which a filter's zone let through as the whole
 * picture. A muted line of its own under the result's facts, never joined to
 * them by a separator, so it never reads as a zone event (patterns/events.md).
 */
export function TurnedNote({ turned, className }: { turned: boolean; className?: string }) {
  const { t } = useTranslation('core');
  if (!turned) return null;
  return <span className={className}>{t('eventDetails.ptzAway')}</span>;
}
