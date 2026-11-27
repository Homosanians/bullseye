import { useId, type CSSProperties, type InputHTMLAttributes } from 'react';
import { cx } from './cx';
import styles from './Slider.module.css';

export interface SliderProps extends Omit<
  InputHTMLAttributes<HTMLInputElement>,
  'type' | 'value' | 'onChange' | 'min' | 'max' | 'step'
> {
  label: string;
  value: number;
  onChange: (value: number) => void;
  min?: number;
  max?: number;
  step?: number;
  /** Text shown at the right of the label and read out as the value. */
  formatValue?: (value: number) => string;
  /**
   * `stacked` (default): the label and the value over the track. `inline`: the track alone with
   * the value at its right, for a setting row whose label is in the row's label column
   * (the label is then read out only).
   */
  layout?: 'stacked' | 'inline';
}

/** A native range input: arrow keys, Home, End and Page keys work as in any slider. */
export function Slider({
  label,
  value,
  onChange,
  min = 0,
  max = 100,
  step = 1,
  formatValue = String,
  layout = 'stacked',
  className,
  id,
  ...rest
}: SliderProps) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const ratio = max === min ? 0 : (value - min) / (max - min);
  const text = formatValue(value);

  return (
    <div className={cx(styles.slider, layout === 'inline' && styles.inline, className)}>
      <div className={styles.head}>
        <label htmlFor={inputId} className={layout === 'inline' ? 'sr-only' : undefined}>
          {label}
        </label>
        {/* The slider announces the same text itself, through aria-valuetext. */}
        {layout === 'stacked' && <span aria-hidden="true">{text}</span>}
      </div>
      <input
        id={inputId}
        type="range"
        min={min}
        max={max}
        step={step}
        value={value}
        aria-valuetext={text}
        style={{ '--ratio': ratio } as CSSProperties}
        onChange={(event) => {
          onChange(event.target.valueAsNumber);
        }}
        {...rest}
      />
      {layout === 'inline' && (
        <span aria-hidden="true" className={styles.inlineValue} data-slider-value="">
          {text}
        </span>
      )}
    </div>
  );
}
