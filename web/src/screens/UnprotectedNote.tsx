import { useTranslation } from 'react-i18next';
import { Callout } from '../components/Callout';

/**
 * Above a form that takes a password: says that the connection is not protected, when the app was
 * opened over plain HTTP from another machine. The browser counts localhost as protected.
 */
export function UnprotectedNote() {
  const { t } = useTranslation('core');
  // `false`, not "falsy": a test's browser has no such word.
  if ((window.isSecureContext as boolean | undefined) !== false) return null;
  return <Callout tone="warning">{t('signIn.notProtected')}</Callout>;
}
