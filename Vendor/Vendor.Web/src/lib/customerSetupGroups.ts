import { SETUP_STEPS, isStepVerified, type SetupResponse, type SetupStep } from '@/lib/customerSetup';

/**
 * Visual grouping of the eight REAL customer-setup steps into five management groups.
 * This is presentation only: it never changes the step contract, the saved `currentStep`, the
 * server `verifiedSteps` or provisioning. Group state is DERIVED from the per-step state on every
 * call (pure functions, no parallel state), so it cannot disagree with the stepper.
 */

export type SetupStepGroupDefinition = {
  id: string;
  title: string;
  description: string;
  /** Step numbers of `SETUP_STEPS`, in their original order. */
  steps: readonly number[];
};

export const SETUP_STEP_GROUPS: readonly SetupStepGroupDefinition[] = [
  { id: 'customer', title: 'مشتری و قرارداد', description: 'ثبت مشتری و قرارداد اختیاری', steps: [1, 2] },
  { id: 'license-installation', title: 'مجوز و نصب', description: 'لایسنس پیش‌نویس و ثبت نصب', steps: [3, 4] },
  { id: 'issuance', title: 'بازبینی و صدور', description: 'تأیید و صدور امضاشدهٔ مجوز', steps: [5] },
  { id: 'provisioning', title: 'راه‌اندازی و فعال‌سازی', description: 'Provisioning و بستهٔ فعال‌سازی', steps: [6, 7] },
  { id: 'completion', title: 'نصب مجوز و اتمام', description: 'ثبت پاسخ امضاشدهٔ مشتری', steps: [8] },
];

/** Per-step state, exactly the three the stepper shows besides "current". `rejected` does not exist in the contract. */
export type SetupStepState = 'verified' | 'skipped' | 'pending';

export type SetupStepView = { step: number; title: string; critical: boolean; state: SetupStepState; current: boolean };

/**
 * Group state: `done` = every step is verified or is the optional contract step knowingly skipped
 * (nothing is left to do); `partial` = at least one step verified/skipped but work remains;
 * `pending` = nothing verified or skipped yet. A skipped step is never counted as verified.
 */
export type SetupGroupState = 'done' | 'partial' | 'pending';

export type SetupGroupView = {
  id: string;
  title: string;
  description: string;
  /** 1-based position among the groups. */
  index: number;
  steps: readonly SetupStepView[];
  state: SetupGroupState;
  /** True when the step currently on screen belongs to this group. */
  active: boolean;
  verifiedCount: number;
  skippedCount: number;
  firstStep: number;
};

export type SetupGroupingSnapshot = {
  groups: readonly SetupGroupView[];
  groupCount: number;
  stepCount: number;
  /** 1-based group index of the current step, or 0 when the step is not part of any group. */
  activeGroupIndex: number;
  verifiedStepCount: number;
};

/**
 * Step state of the real model. An explicit contract skip takes precedence: the server also lists step 2
 * in `verifiedSteps` when the contract is skipped (VendorCustomerSetupRules), and a skipped optional step
 * must never be shown or counted as verified. Only the optional contract step can be skipped.
 */
export function deriveStepState(setup: Pick<SetupResponse, 'verifiedSteps' | 'contractSkipped'> | null | undefined, definition: Pick<SetupStep, 'step' | 'critical'>): SetupStepState {
  if (definition.step === 2 && Boolean(setup?.contractSkipped)) return 'skipped';
  if (isStepVerified(setup, definition.step)) return 'verified';
  return 'pending';
}

/**
 * The union of the group step lists must equal the real step list exactly: no step missing, none
 * duplicated, none invented, original order kept. Returns the problems (empty = consistent).
 */
export function validateSetupGroups(
  groups: readonly Pick<SetupStepGroupDefinition, 'id' | 'steps'>[] = SETUP_STEP_GROUPS,
  steps: readonly Pick<SetupStep, 'step'>[] = SETUP_STEPS,
): string[] {
  const problems: string[] = [];
  const known = new Set(steps.map(item => item.step));
  const seen = new Set<number>();
  const flattened: number[] = [];
  const ids = new Set<string>();
  for (const group of groups) {
    if (ids.has(group.id)) problems.push(`duplicate group id: ${group.id}`);
    ids.add(group.id);
    if (group.steps.length === 0) problems.push(`empty group: ${group.id}`);
    for (const step of group.steps) {
      if (!known.has(step)) problems.push(`unknown step ${step} in group ${group.id}`);
      if (seen.has(step)) problems.push(`duplicate step ${step}`);
      seen.add(step);
      flattened.push(step);
    }
  }
  for (const item of steps) if (!seen.has(item.step)) problems.push(`step ${item.step} is not in any group`);
  const expected = steps.map(item => item.step).filter(step => seen.has(step));
  if (flattened.filter(step => known.has(step)).join(',') !== expected.join(',')) problems.push('group order differs from the step order');
  return problems;
}

/**
 * Derives the group view from the real state. Throws on an inconsistent grouping so a bad edit is
 * caught by tests/CI instead of silently hiding a step from the navigator.
 */
export function deriveSetupGroups(
  setup: Pick<SetupResponse, 'verifiedSteps' | 'contractSkipped'> | null | undefined,
  viewStep: number,
  groups: readonly SetupStepGroupDefinition[] = SETUP_STEP_GROUPS,
  steps: readonly SetupStep[] = SETUP_STEPS,
): SetupGroupingSnapshot {
  const problems = validateSetupGroups(groups, steps);
  if (problems.length > 0) throw new Error(`Invalid setup step grouping: ${problems.join('; ')}`);
  const byStep = new Map(steps.map(item => [item.step, item]));
  const views = groups.map((group, position): SetupGroupView => {
    const stepViews = group.steps.map((stepNumber): SetupStepView => {
      const definition = byStep.get(stepNumber)!;
      return {
        step: stepNumber, title: definition.title, critical: definition.critical,
        state: deriveStepState(setup, definition), current: stepNumber === viewStep,
      };
    });
    const verifiedCount = stepViews.filter(item => item.state === 'verified').length;
    const skippedCount = stepViews.filter(item => item.state === 'skipped').length;
    const handled = verifiedCount + skippedCount;
    const state: SetupGroupState = handled === 0 ? 'pending' : handled === stepViews.length ? 'done' : 'partial';
    return {
      id: group.id, title: group.title, description: group.description, index: position + 1,
      steps: stepViews, state, active: stepViews.some(item => item.current),
      verifiedCount, skippedCount, firstStep: group.steps[0]!,
    };
  });
  return {
    groups: views, groupCount: views.length, stepCount: steps.length,
    activeGroupIndex: views.find(item => item.active)?.index ?? 0,
    verifiedStepCount: views.reduce((sum, item) => sum + item.verifiedCount, 0),
  };
}

export const SETUP_GROUP_STATE_LABELS: Record<SetupGroupState, string> = {
  done: 'تکمیل‌شده', partial: 'در حال انجام', pending: 'انجام نشده',
};
