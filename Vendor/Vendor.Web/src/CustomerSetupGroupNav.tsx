import { CheckCircle2, Circle, CircleDot, MinusCircle } from 'lucide-react';
import { toPersianDigits } from '@/lib/persian';
import { SETUP_GROUP_STATE_LABELS, type SetupGroupView, type SetupGroupingSnapshot } from '@/lib/customerSetupGroups';

type Props = {
  snapshot: SetupGroupingSnapshot;
  /** The step currently shown; opening the active group never moves away from it. */
  currentStep: number;
  /** Same reachability rule the step list uses; the navigator never opens a step the stepper would not. */
  isReachable: (step: number) => boolean;
  disabled: boolean;
  /** Goes through the Wizard's guarded step navigation (unsaved-change protection included). */
  onSelectStep: (step: number) => void;
};

/**
 * Where a click on a non-active group goes: the first pending step that is reachable, else the group's first
 * reachable step; null when no member is reachable (then the group is disabled). Reads the derived view only.
 */
export function groupTargetStep(group: SetupGroupView, isReachable: (step: number) => boolean = () => true): number | null {
  const pending = group.steps.find(item => item.state === 'pending' && isReachable(item.step));
  if (pending) return pending.step;
  return group.steps.find(item => isReachable(item.step))?.step ?? null;
}

function describe(group: SetupGroupView, groupCount: number): string {
  const parts = [
    // Starts with the visible text (WCAG 2.5.3 Label in Name), then adds the position among the groups.
    `${toPersianDigits(group.index)}. ${group.title}`,
    `گروه ${toPersianDigits(group.index)} از ${toPersianDigits(groupCount)}`,
    group.active ? 'گروه جاری' : SETUP_GROUP_STATE_LABELS[group.state],
    `${toPersianDigits(group.verifiedCount)} از ${toPersianDigits(group.steps.length)} مرحله تأییدشده در سرور`,
  ];
  if (group.active) parts.splice(2, 0, SETUP_GROUP_STATE_LABELS[group.state]);
  if (group.skippedCount > 0) parts.push(`${toPersianDigits(group.skippedCount)} مرحلهٔ اختیاری ردشده`);
  return parts.join(' — ');
}

/**
 * Visual grouping of the eight real setup steps. Every status is derived from the real step state
 * (see lib/customerSetupGroups); status is always written as text, not only shown by colour/icon.
 */
export function CustomerSetupGroupNav({ snapshot, currentStep, isReachable, disabled, onSelectStep }: Props) {
  return <nav aria-label="گروه‌های راه‌اندازی مشتری" className="vw-setup-groups-nav">
    <ol className="vw-setup-groups">
      {snapshot.groups.map(group => {
        const target = group.active ? currentStep : groupTargetStep(group, isReachable);
        const Icon = group.state === 'done' ? CheckCircle2 : group.active ? CircleDot : group.state === 'partial' ? MinusCircle : Circle;
        return <li key={group.id}>
          <button type="button" className="vw-setup-group" data-state={group.state} data-active={group.active ? 'true' : 'false'}
            aria-current={group.active ? 'step' : undefined} disabled={disabled || target === null}
            aria-label={describe(group, snapshot.groupCount)} onClick={() => { if (target !== null && target !== currentStep) onSelectStep(target); }}>
            <Icon aria-hidden="true" size={16} className="vw-setup-group-icon" />
            <span className="vw-setup-group-text">
              <b>{toPersianDigits(group.index)}. {group.title}</b>
              <small aria-hidden="true">
                {SETUP_GROUP_STATE_LABELS[group.state]} · {toPersianDigits(group.verifiedCount)}/{toPersianDigits(group.steps.length)}
                {group.skippedCount > 0 ? ' · ردشده' : ''}
              </small>
            </span>
          </button>
        </li>;
      })}
    </ol>
  </nav>;
}
