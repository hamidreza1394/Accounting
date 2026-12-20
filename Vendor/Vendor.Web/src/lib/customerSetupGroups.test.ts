import { describe, expect, it } from 'vitest';
import { SETUP_STEPS, progressPercent } from './customerSetup';
import {
  SETUP_STEP_GROUPS, deriveSetupGroups, deriveStepState, validateSetupGroups,
} from './customerSetupGroups';

const setupOf = (verifiedSteps: number[], contractSkipped = false) => ({ verifiedSteps, contractSkipped });

describe('setup step grouping (visual layer over the eight real steps)', () => {
  it('has exactly five groups', () => {
    expect(SETUP_STEP_GROUPS).toHaveLength(5);
    expect(deriveSetupGroups(null, 1).groupCount).toBe(5);
  });

  it('covers every real step exactly once and keeps the original order', () => {
    const flattened = SETUP_STEP_GROUPS.flatMap(group => [...group.steps]);
    expect(flattened).toEqual(SETUP_STEPS.map(item => item.step));
    expect(new Set(flattened).size).toBe(flattened.length);
    expect(new Set(flattened)).toEqual(new Set(SETUP_STEPS.map(item => item.step)));
    expect(validateSetupGroups()).toEqual([]);
  });

  it.each([
    ['a missing step', [{ id: 'a', steps: [1, 2, 3, 4, 5, 6, 7] }], 'step 8 is not in any group'],
    ['a duplicated step', [{ id: 'a', steps: [1, 2, 3, 4] }, { id: 'b', steps: [4, 5, 6, 7, 8] }], 'duplicate step 4'],
    ['an invented step', [{ id: 'a', steps: [1, 2, 3, 4, 5, 6, 7, 8, 9] }], 'unknown step 9 in group a'],
    ['a changed order', [{ id: 'a', steps: [2, 1, 3, 4, 5, 6, 7, 8] }], 'group order differs from the step order'],
    ['an empty group', [{ id: 'a', steps: [1, 2, 3, 4, 5, 6, 7, 8] }, { id: 'b', steps: [] }], 'empty group: b'],
    ['a duplicated group id', [{ id: 'a', steps: [1, 2, 3, 4] }, { id: 'a', steps: [5, 6, 7, 8] }], 'duplicate group id: a'],
  ])('rejects %s', (_name, groups, expected) => {
    expect(validateSetupGroups(groups)).toContain(expected);
  });

  it('refuses to derive a view from an inconsistent grouping instead of hiding a step', () => {
    const broken = [{ id: 'a', title: 'a', description: '', steps: [1, 2, 3, 4, 5, 6, 7] }];
    expect(() => deriveSetupGroups(null, 1, broken)).toThrow(/step 8 is not in any group/);
  });

  it('derives step state only from the server verifiedSteps and the contract-skip flag', () => {
    const contract = SETUP_STEPS[1]!; // step 2, optional
    const license = SETUP_STEPS[2]!;
    expect(deriveStepState(setupOf([]), license)).toBe('pending');
    expect(deriveStepState(setupOf([3]), license)).toBe('verified');
    expect(deriveStepState(setupOf([], true), contract)).toBe('skipped');
    // the server lists step 2 as verified when the contract is skipped: the explicit skip wins (never shown as verified)
    expect(deriveStepState(setupOf([2], true), contract)).toBe('skipped');
    // without a skip, a verified contract stays verified; a skip never applies to other steps
    expect(deriveStepState(setupOf([2]), contract)).toBe('verified');
    expect(deriveStepState(setupOf([], true), license)).toBe('pending');
    expect(deriveStepState(null, license)).toBe('pending');
  });

  it('marks all groups pending when nothing is verified and highlights the current group', () => {
    const snapshot = deriveSetupGroups(setupOf([]), 1);
    expect(snapshot.groups.map(group => group.state)).toEqual(['pending', 'pending', 'pending', 'pending', 'pending']);
    expect(snapshot.activeGroupIndex).toBe(1);
    expect(snapshot.verifiedStepCount).toBe(0);
  });

  it('derives group state from the real steps when verifiedSteps changes', () => {
    expect(deriveSetupGroups(setupOf([1]), 2).groups[0]!.state).toBe('partial');
    expect(deriveSetupGroups(setupOf([1, 2]), 3).groups[0]!.state).toBe('done');
    expect(deriveSetupGroups(setupOf([1, 2, 3]), 4).groups[1]!.state).toBe('partial');
    expect(deriveSetupGroups(setupOf([1, 2, 3, 4]), 5).groups[1]!.state).toBe('done');
    expect(deriveSetupGroups(setupOf([1, 2, 3, 4]), 5).verifiedStepCount).toBe(4);
    // verification can be revoked by the server; the group follows
    expect(deriveSetupGroups(setupOf([1, 2, 3]), 4).groups[1]!.state).toBe('partial');
    expect(deriveSetupGroups(setupOf([1, 2]), 4).groups[1]!.state).toBe('pending');
  });

  it('keeps a skipped contract visible and never counts it as verified', () => {
    // the server also lists step 2 in verifiedSteps when the contract is skipped; the skip wins
    const snapshot = deriveSetupGroups(setupOf([1, 2], true), 3);
    const customer = snapshot.groups[0]!;
    expect(customer.steps.map(item => item.state)).toEqual(['verified', 'skipped']);
    expect(customer.verifiedCount).toBe(1);
    expect(customer.skippedCount).toBe(1);
    expect(customer.state).toBe('done'); // nothing is left to do in this group
    expect(snapshot.verifiedStepCount).toBe(1);
    // a skipped contract alone does not make the group look verified
    expect(deriveSetupGroups(setupOf([], true), 1).groups[0]!.state).toBe('partial');
    // progress keeps the existing contract: optional step 2 is not part of the percentage
    expect(progressPercent([1])).toBe(progressPercent([1, 2]));
  });

  it('moves the active group with the step on screen without touching verification', () => {
    const verified = setupOf([1, 2, 3]);
    const expected: Record<number, number> = { 1: 1, 2: 1, 3: 2, 4: 2, 5: 3, 6: 4, 7: 4, 8: 5 };
    for (const step of SETUP_STEPS.map(item => item.step)) {
      const snapshot = deriveSetupGroups(verified, step);
      expect(snapshot.activeGroupIndex).toBe(expected[step]);
      expect(snapshot.groups.filter(group => group.active)).toHaveLength(1);
      expect(snapshot.groups.flatMap(group => group.steps).filter(item => item.current).map(item => item.step)).toEqual([step]);
      expect(snapshot.verifiedStepCount).toBe(3);
    }
  });

  it('reports no active group for a step outside the contract', () => {
    expect(deriveSetupGroups(setupOf([]), 99).activeGroupIndex).toBe(0);
  });

  it('does not mutate its inputs', () => {
    const setup = setupOf([1, 3]);
    const frozenSetup = Object.freeze({ ...setup, verifiedSteps: Object.freeze([...setup.verifiedSteps]) as unknown as number[] });
    const groupsBefore = JSON.stringify(SETUP_STEP_GROUPS);
    const stepsBefore = JSON.stringify(SETUP_STEPS);
    deriveSetupGroups(frozenSetup, 3);
    expect(JSON.stringify(SETUP_STEP_GROUPS)).toBe(groupsBefore);
    expect(JSON.stringify(SETUP_STEPS)).toBe(stepsBefore);
    expect(frozenSetup.verifiedSteps).toEqual([1, 3]);
  });

  it('is deterministic: the same input gives an equal result', () => {
    expect(deriveSetupGroups(setupOf([1, 2, 3]), 4)).toEqual(deriveSetupGroups(setupOf([1, 2, 3]), 4));
  });
});
