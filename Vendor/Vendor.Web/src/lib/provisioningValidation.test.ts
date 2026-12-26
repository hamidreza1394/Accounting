import {
  isProvisioningDraftDirty,
  orderedErrorFields,
  validateProvisioningDraft,
  type ProvisioningDraft,
  type ProvisioningDraftEdit,
} from '@/lib/provisioningValidation';

const valid: ProvisioningDraft = {
  installationId: 'i1',
  licenseId: 'l1',
  companyName: 'شرکت الف',
  companyType: 'independent',
  parentCompanyReference: '',
  fiscalPeriodTitle: 'سال مالی ۱۴۰۵',
  fiscalPeriodStartDate: '2026-03-21',
  fiscalPeriodEndDate: '2027-03-20',
  adminUserName: 'admin.alef',
  adminEmail: 'admin@example.com',
  subsystems: ['finance'],
};

describe('provisioning validation', () => {
  it('accepts a complete draft', () => {
    expect(validateProvisioningDraft(valid)).toEqual({});
  });

  it('reports every missing item in form order', () => {
    const errors = validateProvisioningDraft({
      ...valid, installationId: '', licenseId: '', companyName: ' ', adminUserName: '', adminEmail: '',
      fiscalPeriodTitle: '', fiscalPeriodStartDate: '', fiscalPeriodEndDate: '',
    });
    expect(orderedErrorFields(errors)).toEqual([
      'installationId', 'licenseId', 'companyName', 'fiscalPeriodTitle', 'fiscalPeriodStartDate', 'fiscalPeriodEndDate', 'adminUserName', 'adminEmail',
    ]);
  });

  it('requires a subsystem only once a license is chosen', () => {
    expect(validateProvisioningDraft({ ...valid, subsystems: [] }).subsystems).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, licenseId: '', subsystems: [] }).subsystems).toBeUndefined();
  });

  it('requires a parent company only for a subsidiary', () => {
    expect(validateProvisioningDraft({ ...valid, companyType: 'subsidiary' }).parentCompanyReference).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, companyType: 'subsidiary', parentCompanyReference: 'r1' }).parentCompanyReference).toBeUndefined();
    expect(validateProvisioningDraft({ ...valid, companyType: 'holding' }).companyType).toBeTruthy();
  });

  it('mirrors the server username and email rules without being stricter', () => {
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'ab' }).adminUserName).toBeTruthy();
    // The server's rule is ^[a-zA-Z0-9._@+-]{3,20}$ (VendorProvisioningRequestRules): 21..64
    // characters and non-Latin letters are refused by the server, so the form refuses them too.
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'a'.repeat(21) }).adminUserName).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'a'.repeat(20) }).adminUserName).toBeUndefined();
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'مدیر_اول' }).adminUserName).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'a b' }).adminUserName).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminUserName: 'admin.alef' }).adminUserName).toBeUndefined();
    expect(validateProvisioningDraft({ ...valid, companyName: 'x'.repeat(201) }).companyName).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, companyName: 'bad\u0007name' }).companyName).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminEmail: 'not-an-email' }).adminEmail).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminEmail: 'a b@example.com' }).adminEmail).toBeTruthy();
    expect(validateProvisioningDraft({ ...valid, adminEmail: '"ops team"@example.com' }).adminEmail).toBeUndefined();
    // MailAddress on the server accepts intranet addresses without a dot in the domain.
    expect(validateProvisioningDraft({ ...valid, adminEmail: 'admin@localhost' }).adminEmail).toBeUndefined();
  });

  it('rejects an end date that is not after the start', () => {
    expect(validateProvisioningDraft({ ...valid, fiscalPeriodEndDate: '2026-03-21' }).fiscalPeriodEndDate)
      .toBe('تاریخ پایان باید بعد از تاریخ شروع باشد.');
  });
});

describe('isProvisioningDraftDirty', () => {
  const untouched: ProvisioningDraftEdit = {
    touched: {},
    companyName: '',
    adminUserName: '',
    adminEmail: '',
    parentCompanyReference: '',
    companyType: 'independent',
    fiscalTitleEdited: false,
  };

  it('reports an untouched form as clean', () => {
    expect(isProvisioningDraftDirty(untouched)).toBe(false);
  });

  it('counts typed values even when the field was never blurred', () => {
    expect(isProvisioningDraftDirty({ ...untouched, companyName: 'شرکت در حال راه‌اندازی' })).toBe(true);
    expect(isProvisioningDraftDirty({ ...untouched, adminEmail: 'admin@example.com' })).toBe(true);
    expect(isProvisioningDraftDirty({ ...untouched, touched: { licenseId: true } })).toBe(true);
  });

  it('counts a changed company type although its control never marks the field touched', () => {
    expect(isProvisioningDraftDirty({ ...untouched, companyType: 'parent' })).toBe(true);
    expect(isProvisioningDraftDirty({ ...untouched, companyType: 'subsidiary' })).toBe(true);
  });

  it('does not treat license-driven subsystem defaults as an edit', () => {
    // The form fills `subsystems` from the selected license; only a user change marks the field.
    const withDefaults = { ...untouched, touched: {}, companyName: '', adminUserName: '', adminEmail: '' } as ProvisioningDraftEdit;
    expect(isProvisioningDraftDirty(withDefaults)).toBe(false);
    expect(isProvisioningDraftDirty({ ...withDefaults, touched: { subsystems: true } })).toBe(true);
  });
});
