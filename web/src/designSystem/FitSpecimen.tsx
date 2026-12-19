import { CellStack } from '../components/CellStack';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { Truncate } from '../components/Truncate';
import { DoDont } from './DoDont';
import styles from './fitSpecimen.module.css';

const PRESETS = ['Global', 'Standard', 'Events only', 'Saver', 'Custom'].map((label) => ({
  value: label,
  label,
}));

const ALERT =
  'The login of this camera cannot be opened. It is not recorded until it is entered again.';
const NAME = 'Front garden by the old gate, left side of the yard';
const noop = () => undefined;

/** Words and controls in a container too narrow for them, each the right way and the wrong one. */
export function FitSpecimen() {
  return (
    <>
      <DoDont
        good={{
          example: (
            <div className={styles.box}>
              <SegmentedControl
                wrap
                label="Preset"
                options={PRESETS}
                value="Global"
                onChange={noop}
              />
            </div>
          ),
          why: 'A control stays inside its container: first its side room gives way, then it takes a second line or opens as a sheet.',
        }}
        bad={{
          example: (
            <div className={styles.spill}>
              <div className={styles.box}>
                <SegmentedControl label="Preset" options={PRESETS} value="Global" onChange={noop} />
              </div>
            </div>
          ),
          why: 'The last choice past the edge of its track and of the card.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.box}>
              <Truncate>{NAME}</Truncate>
            </div>
          ),
          why: 'A name is cut with an ellipsis and its title holds the whole.',
        }}
        bad={{
          example: (
            <div className={styles.box}>
              <div className={styles.cut}>{NAME}</div>
            </div>
          ),
          why: 'Cut mid-letter with no ellipsis, and nothing says the rest.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.box}>
              <CellStack value={ALERT} whole />
            </div>
          ),
          why: 'A sentence to act on is never cut: it takes the lines it needs.',
        }}
        bad={{
          example: (
            <div className={styles.box}>
              <Truncate>{ALERT}</Truncate>
            </div>
          ),
          why: 'A sentence cut to one line: a phone has no tooltip to read the rest.',
        }}
      />
      <DoDont
        good={{
          example: (
            <div className={styles.box}>
              <NumberField label="Talk volume" unit="%" value="100" onChange={noop} />
            </div>
          ),
          why: 'Words keep the room of their container at both sides.',
        }}
        bad={{
          example: (
            <div className={styles.box}>
              <div className={styles.flush}>
                <span>100</span>
                <span>%</span>
              </div>
            </div>
          ),
          why: 'The unit against the edge of its field.',
        }}
      />
    </>
  );
}
