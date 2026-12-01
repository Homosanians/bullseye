import type { JSX } from 'react';
import { useTranslation } from 'react-i18next';
import { sourceCodeUrl } from '../sourceCode';
import styles from './SourceCode.module.css';

/**
 * The link to the source of the running version, and the licence it is under (AGPL section 13).
 * It reaches every user: the sign-in page and the System page show it.
 * `version` is the server's, `X.Y.Z[-pre][+commit]`; without a commit the link goes to main.
 */
export function SourceCode({ version }: { version: string }): JSX.Element {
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
