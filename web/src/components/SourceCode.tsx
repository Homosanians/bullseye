import type { JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { sourceCodeUrl } from '../sourceCode';
import styles from './SourceCode.module.css';

/**
 * The link to the source of the running version, and the licence it is under (AGPL section 13).
 * The sign-in page shows it without a `version` (the server names no build before a sign-in) and the link goes to
 * the repository; the System page passes the server's, `X.Y.Z[-pre][+commit]`, and the link goes to that commit
 * (to main when the build has none).
 */
export function SourceCode({ version = null }: { version?: string | null }): JSX.Element {
  const { t } = useTranslation('core');
  return (
    <span className={styles.sourceCode}>
      <a href={sourceCodeUrl(version)} target="_blank" rel="noreferrer">
        {t('sourceCode.link')}
      </a>
      <span className={styles.licence}>{t('sourceCode.licence')}</span>
    </span>
  );
}
