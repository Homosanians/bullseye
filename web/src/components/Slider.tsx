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
  className,
  id,
  ...rest
}: SliderProps) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const ratio = max === min ? 0 : (value - min) / (max - min);
  const text = formatValue(value);

  return (
    <div className={cx(styles.slider, className)}>
      <div className={styles.head}>
        <label htmlFor={inputId}>{label}</label>
        {/* The slider announces the same text itself, through aria-valuetext. */}
        <span aria-hidden="true">{text}</span>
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
    </div>
  );
}
