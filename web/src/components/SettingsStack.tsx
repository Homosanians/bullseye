import { ArrowLeft, ChevronRight } from 'lucide-react';
import { useEffect, useId, useRef, type ReactNode, type Ref } from 'react';
import { Button } from './Button';
import { cx } from './cx';
import { Icon } from './Icon';
import styles from './SettingsStack.module.css';

/*
 * The settings stack (of View options: "Spacings inconsistent"): a panel of
 * options in one rhythm. Each setting is its label and its control, `--space-row` apart; settings
 * are `--space-4` apart, whatever their control (a segmented choice, a select, a switch line, a
 * summary row); groups are `--space-group` apart with a hairline between them, each under a
 * heading in the section-title style. Panels build from these and set no margins of their own.
 */

/** The stack: groups one under the other, a hairline between two. */
export function SettingsStack({
  children,
  className,
  ref,
}: {
  children: ReactNode;
  className?: string;
  ref?: Ref<HTMLDivElement>;
}) {
  return (
    <div ref={ref} className={cx(styles.settingsStack, className)}>
      {children}
    </div>
  );
}

/** A named group of settings ("This browser"): a group for assistive technology, named by its heading. */
export function SettingsGroup({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return (
    <section role="group" aria-labelledby={id} className={styles.settingsGroup}>
      <h3 id={id} className={styles.settingsHeading}>
        {title}
      </h3>
      {children}
    </section>
  );
}

/**
 * One setting: its label over its control (`--space-row` apart), a note under the control at the
 * same distance. Without a label it is one line the height of a control: a switch with its words
 * on the left and the switch at the right end, or a line of words.
 */
export function Setting({
  label,
  info,
  children,
}: {
  label?: string;
  /** The (i) after the label. */
  info?: ReactNode;
  children: ReactNode;
}) {
  return (
    <div className={cx(styles.setting, label === undefined && styles.settingLine)} data-setting="">
      {label !== undefined && (
        <span className={styles.settingLabel}>
          {label}
          {info}
        </span>
      )}
      {children}
    </div>
  );
}

/**
 * A setting that opens its own panel (a list too long for the stack): the label at the left, a
 * short summary of the value at the right, then a chevron. One line the height of a control.
 */
export function SettingSummaryRow({
  label,
  value,
  onOpen,
  ref,
}: {
  label: string;
  value: string;
  onOpen: () => void;
  ref?: Ref<HTMLButtonElement>;
}) {
  return (
    <button
      ref={ref}
      type="button"
      className={styles.settingSummary}
      data-setting=""
      aria-label={`${label}: ${value}`}
      aria-haspopup="true"
      onClick={onOpen}
    >
      <span className={styles.settingSummaryLabel}>{label}</span>
      <span className={styles.settingSummaryValue}>{value}</span>
      <span className={styles.settingSummaryChevron} aria-hidden="true">
        <Icon icon={ChevronRight} size="sm" />
      </span>
    </button>
  );
}

/**
 * A summary row's panel, drawn in the stack's place (in a popover, and in a phone's sheet): Back,
 * its title and Done over its controls. Each change is kept as it is made; Back and Done both
 * return to the stack. Back takes the focus when it opens.
 */
export function SettingsPanel({
  title,
  onClose,
  children,
}: {
  title: string;
  onClose: () => void;
  children: ReactNode;
}) {
  const titleId = useId();
  const back = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    back.current?.focus();
  }, []);
  return (
    <section role="group" aria-labelledby={titleId} className={styles.settingsPanel}>
      <div className={styles.settingsPanelHead}>
        <Button ref={back} variant="text" icon aria-label="Back" title="Back" onClick={onClose}>
          <Icon icon={ArrowLeft} size="sm" />
        </Button>
        <h3 id={titleId} className={styles.settingsHeading}>
          {title}
        </h3>
        <Button variant="primary" onClick={onClose}>
          Done
        </Button>
      </div>
      {children}
    </section>
  );
}
