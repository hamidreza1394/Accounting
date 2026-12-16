import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import {
  SubjectEntitlementsEditor, buildSubjectPayload,
  type SubjectDraft, type SubjectResponse,
} from './SubjectEntitlementsEditor';
import { buildCompanyPayload, type CompanyDraft } from './CompanyEntitlementsEditor';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const storedSubject1: SubjectResponse = {
  id: 'subject-0001', customerId: 'customer-1', subjectReference: 'subject-0001',
  subjectKind: 'legal', descriptor: 'الف تجارت', status: 'Active',
  createdAtUtc: '2026-01-01T00:00:00.000Z', rowVersion: '1',
};
const storedSubject2: SubjectResponse = {
  id: 'subject-0002', customerId: 'customer-1', subjectReference: 'subject-0002',
  subjectKind: 'legal', descriptor: 'ب پخش', status: 'Active',
  createdAtUtc: '2026-01-01T00:00:00.000Z', rowVersion: '1',
};

/**
 * Regression suite for the v3 subject-scoped module selection (issue #988): purchased subsystem
 * checkboxes appear immediately after adding a Subject, ownership stays per-Subject, and company
 * allocation can never exceed the owning Subject's purchase (Trade included — D-059).
 */
describe('SubjectEntitlementsEditor (v3) module selection', () => {
  let latestSubjects: SubjectDraft[] = [];
  let latestCompanies: CompanyDraft[] = [];

  function Harness() {
    const [subjects, setSubjects] = useState<SubjectDraft[]>([]);
    const [companies, setCompanies] = useState<CompanyDraft[]>([]);
    latestSubjects = subjects;
    latestCompanies = companies;
    return (
      <SubjectEntitlementsEditor
        customerId="customer-1"
        subjects={subjects}
        companies={companies}
        onSubjectsChange={setSubjects}
        onCompaniesChange={setCompanies}
        deploymentModel="dedicated"
        disabled={false}
        maxCompanies={5}
        defaultMaxUsers={10}
      />
    );
  }

  function stubSubjectFetch(items: SubjectResponse[]) {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes('/api/vendor/license-subjects/')) return response({ items, hasNextPage: false });
      return response({});
    });
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
  }

  async function addStoredSubject(optionLabel: string) {
    const option = await screen.findByRole('option', { name: optionLabel });
    fireEvent.change(screen.getByLabelText('افزودن Subject ذخیره‌شده'), {
      target: { value: (option as HTMLOptionElement).value },
    });
    fireEvent.click(screen.getByRole('button', { name: 'افزودن به لایسنس' }));
  }

  it('explains that purchased module selection lives inside Subject cards and exposes the add actions', () => {
    stubSubjectFetch([]);
    render(<Harness />);

    expect(screen.getByText('ماژول‌های خریداری‌شده و قابلیت‌های مستقل هر Subject، داخل کارت همان Subject انتخاب می‌شوند.')).toBeInTheDocument();
    expect(screen.getByText(/هنوز Subjectی به این لایسنس اضافه نشده است/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'ثبت Subject' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'افزودن به لایسنس' })).toBeInTheDocument();
  });

  it('shows the purchased subsystem checkboxes immediately after adding a Subject', async () => {
    stubSubjectFetch([storedSubject1]);
    render(<Harness />);
    await addStoredSubject('الف تجارت (legal)');

    expect(screen.getByRole('heading', { name: 'ماژول‌های خریداری‌شده و قابلیت‌های مستقل Subject 1' })).toBeInTheDocument();
    expect(screen.getByLabelText('حسابداری (Accounting) — Subject 1')).toBeInTheDocument();
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — Subject 1')).toBeInTheDocument();
    // Modern card presentation: label + description for every catalog module.
    expect(screen.getByText('مدیریت اسناد، دفاتر و گزارش‌های مالی')).toBeInTheDocument();
    expect(screen.getByText('مدیریت پرونده‌های واردات و بازرگانی خارجی')).toBeInTheDocument();
    // The capability panel is part of the same visual hierarchy (modern selector layout).
    expect(screen.getByText('ابتدا یک ماژول را انتخاب کنید')).toBeInTheDocument();
    // Company allocation with its own module panel lives on the same v3 card.
    expect(screen.getByRole('button', { name: 'افزودن شرکت' })).toBeInTheDocument();
    // Checking a purchased module also seeds its module term (draft persistence).
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — Subject 1'));
    expect(latestSubjects[0]?.modules).toEqual(['finance']);
    expect(latestSubjects[0]?.moduleTerms.finance).toEqual({
      accessUntil: '', supportUntil: '', updatesUntil: '', supportUntilSpecified: false, updatesUntilSpecified: false,
    });
  });

  it('keeps purchased module ownership isolated between two Subjects', async () => {
    stubSubjectFetch([storedSubject1, storedSubject2]);
    render(<Harness />);
    await addStoredSubject('الف تجارت (legal)');
    await addStoredSubject('ب پخش (legal)');

    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — Subject 1'));
    fireEvent.click(screen.getByLabelText('فروش (Sales) — Subject 2'));

    expect(latestSubjects[0]?.modules).toEqual(['finance']);
    expect(latestSubjects[1]?.modules).toEqual(['sales']);

    // Unchecking Subject 1 must never touch Subject 2's purchase.
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — Subject 1'));
    expect(latestSubjects[0]?.modules).toEqual([]);
    expect(latestSubjects[1]?.modules).toEqual(['sales']);
  });

  it('selects, persists and removes independent capabilities per Subject and per Company', async () => {
    stubSubjectFetch([storedSubject1]);
    render(<Harness />);
    await addStoredSubject('الف تجارت (legal)');

    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — Subject 1'));
    // Both capability types follow the same visual hierarchy: an enabled toggle and a max-count input.
    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت بودجه‌بندی — Subject 1' }));
    expect(screen.getByLabelText('فعال بودجه‌بندی — Subject 1')).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت مراکز هزینه — Subject 1' }));
    fireEvent.change(screen.getByLabelText('سقف مراکز هزینه — Subject 1'), { target: { value: '12' } });
    expect(latestSubjects[0]?.features).toEqual([
      { code: 'finance.budgeting', type: 'enabled', enabled: true, maxCount: '', enumValue: '' },
      { code: 'finance.cost_centers', type: 'max_count', enabled: true, maxCount: '12', enumValue: '' },
    ]);

    // Company allocated to the Subject: its capabilities are a separate, company-owned list.
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'دفتر اصلی' } });
    fireEvent.change(screen.getByLabelText('Subject مالک Company 1'), { target: { value: 'subject-0001' } });
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت مراکز هزینه — شرکت 1' }));
    fireEvent.change(screen.getByLabelText('سقف مراکز هزینه — شرکت 1'), { target: { value: '3' } });
    expect(latestCompanies[0]?.features.map(feature => feature.code)).toEqual(['finance.cost_centers']);

    // Payload contracts are unchanged: v3 sends subjects and companies as separate sections.
    const subjectPayload = buildSubjectPayload(latestSubjects, 'dedicated');
    expect('subjects' in subjectPayload && subjectPayload.subjects[0]?.features).toEqual([
      { code: 'finance.budgeting', type: 'enabled', enabled: true },
      { code: 'finance.cost_centers', type: 'max_count', maxCount: 12 },
    ]);
    const companyPayload = buildCompanyPayload(latestCompanies, true);
    expect('companies' in companyPayload && companyPayload.companies[0]?.subjectReference).toBe('subject-0001');
    expect('companies' in companyPayload && companyPayload.companies[0]?.features).toEqual([
      { code: 'finance.cost_centers', type: 'max_count', maxCount: 3 },
    ]);

    fireEvent.click(screen.getByRole('button', { name: 'حذف قابلیت بودجه‌بندی — Subject 1' }));
    expect(latestSubjects[0]?.features.map(feature => feature.code)).toEqual(['finance.cost_centers']);
  });

  it('restricts Trade allocation to the owning Subject purchase and blocks submission when the purchase is removed', async () => {
    stubSubjectFetch([storedSubject1]);
    render(<Harness />);
    await addStoredSubject('الف تجارت (legal)');

    // Trade is purchasable at the Subject level (v3 purchase), never installation-level.
    fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — Subject 1'));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'دفتر مرکزی' } });
    fireEvent.change(screen.getByLabelText('Subject مالک Company 1'), { target: { value: 'subject-0001' } });

    // Allocation is gated by the purchase: available now…
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1')).toBeEnabled();
    fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1'));
    expect(latestCompanies[0]?.modules).toEqual(['TRADE_IMPORT']);

    // Removing the Subject purchase preserves Company draft values for recovery, but the
    // allocation is blocked from submission and remains explicitly removable.
    fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — Subject 1'));
    expect(latestSubjects[0]?.modules).toEqual([]);
    expect(latestCompanies[0]?.modules).toEqual(['TRADE_IMPORT']);
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1')).toBeEnabled();
    // The payload rejects exactly the allocation-vs-purchase mismatch (not some other error).
    const blocked = buildCompanyPayload(latestCompanies, true, latestSubjects);
    expect('error' in blocked && blocked.error).toContain('در خرید Subject مالک');
    // All six cards are outside the purchase now: the kept Trade allocation shows why it is
    // blocked (and stays deselectable) and the five unselected modules stay disabled with the
    // same reason.
    expect(screen.getAllByText('این ماژول در خرید Subject مالک این شرکت نیست.')).toHaveLength(6);

    // Re-purchasing restores a valid allocation without re-entry.
    fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — Subject 1'));
    expect(latestCompanies[0]?.modules).toEqual(['TRADE_IMPORT']);
    expect('companies' in buildCompanyPayload(latestCompanies, true, latestSubjects)).toBe(true);
  });
});
