import { describe, expect, it } from 'vitest';
import { can, type AccessSnapshot } from '@/lib/permissions';

const access = (...companyCodes: string[]): AccessSnapshot => ({
  status: 'ready',
  isInstallationAdministrator: false,
  companyId: 'c1',
  companyCodes,
});

describe('attribute permission hints', () => {
  it('follows the company codes of a user who is not an installation administrator', () => {
    expect(can(access('inventory.attributes.create'), 'inventory.attributes.create', 'c1')).toBe(true);
    expect(can(access('inventory.attributes.edit'), 'inventory.attributes.view', 'c1')).toBe(true);
    expect(can(access('inventory.attributes.view'), 'inventory.attributes.edit', 'c1')).toBe(false);
  });
});
