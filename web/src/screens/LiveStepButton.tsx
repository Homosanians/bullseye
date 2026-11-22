import { useTranslation } from 'react-i18next';
import { useSettledSay } from '../components/useWheelNotches';
import { StageMenuButton } from './StageMenuButton';
import { DEFAULT_STEP, stepAlong, stepOf, STEPS, writeStep, type StepId } from './stepping';

/** The steps back from live: Playback's, without the frame (live has no frame before the last). */
const LIVE_STEPS = STEPS.filter((each) => each.ms !== null);

/** The step the live bar uses for a remembered one: a frame is the default step. */
export function liveStep(id: StepId): StepId {
  return stepOf(id).ms === null ? DEFAULT_STEP : id;
}

/**
 * The wide live bar's step back into Playback: Playback's step button, a click
 * steps, resting on it or Up opens the steps. A step chosen here is Playback's back step too.
 */
export function LiveStepButton({
  step,
  onStep,
  onChoose,
  announce,
}: {
  step: StepId;
  onStep: (ms: number) => void;
  onChoose: (step: StepId) => void;
  /** Says the step the wheel left it on, once it rests (a view's polite region). */
  announce?: (text: string) => void;
}) {
  const { t } = useTranslation();
  const words = stepOf(step);
  const sayWheel = useSettledSay(announce);
  return (
    <StageMenuButton
      label={t('liveBar.stepBack', { step: words.spoken })}
      title={t('liveBar.stepBackTitle', { step: words.label })}
      menuLabel={t('liveBar.stepMenu')}
      options={LIVE_STEPS.map((each) => ({ value: each.id, label: each.label }))}
      value={step}
      onPress={() => {
        onStep(words.ms ?? 0);
      }}
      onChoose={(picked) => {
        const chosen = LIVE_STEPS.find((each) => each.id === picked);
        if (!chosen || chosen.ms === null) return;
        onChoose(chosen.id);
        writeStep(chosen.id);
        onStep(chosen.ms);
      }}
      onWheelStep={(direction) => {
        // The wheel changes the step only; it steps nothing.
        const next = stepAlong(step, direction, LIVE_STEPS);
        if (next === step) return;
        onChoose(next);
        writeStep(next);
        sayWheel(t('liveBar.stepBackSaid', { step: stepOf(next).spoken }));
      }}
    >
      −{words.short}
    </StageMenuButton>
  );
}
