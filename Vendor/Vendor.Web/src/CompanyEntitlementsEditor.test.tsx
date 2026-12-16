import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import {
  CompanyEntitlementsEditor, buildCompanyPayload,
  type CompanyDraft,
} from './CompanyEntitlementsEditor';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

/**
 * Regression suite for the v2 company-scoped module selection (issue #988): the modern subsystem
 * cards + independent-capability panel reused from the shared selector, per-company ownership and
 * the Trade company-level rule. The legacy plain-checkbox layout and capability dropdown are gone.
 */
describe('CompanyEntitlementsEditor (v2) module selection', () => {
  let latest: CompanyDraft[] = [];

  function Harness(props?: {
    initial?: CompanyDraft[];
    requireSubject?: boolean;
    subjects?: ReadonlyArray<{ value: string; label: string; modules?: readonly string[] }>;
  }) {
    const [companies, setCompanies] = useState<CompanyDraft[]>(props?.initial ?? []);
    latest = companies;
    return (
      <CompanyEntitlementsEditor
        companies={companies}
        onChange={setCompanies}
        disabled={false}
        maxCompanies={5}
        defaultMaxUsers={10}
        subjects={props?.subjects ?? []}
        requireSubject={props?.requireSubject ?? false}
      />
    );
  }

  function draft(key: string, extra: Partial<CompanyDraft> = {}): CompanyDraft {
    return { key, descriptor: `شرکت ${key}`, modules: [], maxUsers: '10', features: [], ...extra };
  }

  it('explains that module selection lives inside company cards and exposes the Add Company action', () => {
    render(<Harness />);

    expect(screen.getByText('ماژول‌ها و قابلیت‌های هر شرکت، داخل کارت همان شرکت انتخاب می‌شوند.')).toBeInTheDocument();
    expect(screen.getByText(/هنوز شرکتی اضافه نشده است/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'افزودن شرکت' })).toBeInTheDocument();
  });

  it('shows the modern subsystem cards immediately after adding a company', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));

    // Modern card presentation: checkbox + label + description for every catalog module.
    expect(screen.getByLabelText('حسابداری (Accounting) — شرکت 1')).toBeInTheDocument();
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1')).toBeInTheDocument();
    expect(screen.getByText('مدیریت اسناد، دفاتر و گزارش‌های مالی')).toBeInTheDocument();
    expect(screen.getByText('مدیریت پرونده‌های واردات و بازرگانی خارجی')).toBeInTheDocument();
    // The capability panel is part of the same visual hierarchy (modern selector layout).
    expect(screen.getByRole('heading', { name: 'ماژول‌ها و قابلیت‌های مستقل شرکت 1' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'قابلیت‌های مستقل' })).toBeInTheDocument();
    expect(screen.getByText('ابتدا یک ماژول را انتخاب کنید')).toBeInTheDocument();
  });

  it('keeps module ownership isolated between two companies', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));

    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    fireEvent.click(screen.getByLabelText('فروش (Sales) — شرکت 2'));

    expect(latest[0]?.modules).toEqual(['finance']);
    expect(latest[1]?.modules).toEqual(['sales']);

    // Unchecking company 1 must never touch company 2's selection.
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    expect(latest[0]?.modules).toEqual([]);
    expect(latest[1]?.modules).toEqual(['sales']);
  });

  it('grants Trade per purchasing company (company-level entitlement, D-059)', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'الف' } });
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 2'), { target: { value: 'ب' } });

    fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1'));

    expect(latest[0]?.modules).toEqual(['TRADE_IMPORT']);
    // Trade never leaks to the sibling company or to any installation-level list.
    expect(latest[1]?.modules).toEqual([]);
    const payload = buildCompanyPayload(latest);
    expect('companies' in payload && payload.companies[0]?.modules).toEqual(['TRADE_IMPORT']);
    expect('companies' in payload && payload.companies[1]?.modules).toEqual([]);
  });

  it('selects, persists and removes independent capabilities on the active module', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'الف' } });
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));

    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت مراکز هزینه — شرکت 1' }));
    fireEvent.change(screen.getByLabelText('سقف مراکز هزینه — شرکت 1'), { target: { value: '7' } });
    expect(latest[0]?.features).toEqual([
      { code: 'finance.cost_centers', type: 'max_count', enabled: true, maxCount: '7', enumValue: '' },
    ]);

    const payload = buildCompanyPayload(latest);
    expect('companies' in payload && payload.companies[0]?.features).toEqual([
      { code: 'finance.cost_centers', type: 'max_count', maxCount: 7 },
    ]);

    fireEvent.click(screen.getByRole('button', { name: 'حذف قابلیت مراکز هزینه — شرکت 1' }));
    expect(latest[0]?.features).toEqual([]);
  });

  it('removes a module capabilities together with the module and never touches another company', () => {
    render(<Harness />);
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت بودجه‌بندی — شرکت 1' }));
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 2'));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت بودجه‌بندی — شرکت 2' }));

    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));

    expect(latest[0]?.features).toEqual([]);
    expect(latest[1]?.features.map(feature => feature.code)).toEqual(['finance.budgeting']);
    expect(latest[1]?.modules).toEqual(['finance']);
  });

  it('v3 allocation: modules not purchased by the owning Subject are shown as unavailable', () => {
    render(
      <Harness
        requireSubject
        subjects={[
          { value: 'subject-a', label: 'الف (legal)', modules: ['finance'] },
          { value: 'subject-b', label: 'ب (legal)', modules: ['TRADE_IMPORT'] },
        ]}
        initial={[draft('c1', { subjectReference: '' })]}
      />,
    );

    // No owning Subject selected yet: nothing is selectable and the state explains why.
    const trade = screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1');
    expect(trade).toBeDisabled();
    expect(screen.getAllByText('برای انتخاب این ماژول، ابتدا Subject مالک این شرکت را انتخاب کنید.')).toHaveLength(6);

    // Subject A purchased finance only: Trade stays unavailable with the purchased/available state.
    fireEvent.change(screen.getByLabelText('Subject مالک Company 1'), { target: { value: 'subject-a' } });
    expect(screen.getByLabelText('حسابداری (Accounting) — شرکت 1')).toBeEnabled();
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1')).toBeDisabled();
    expect(screen.getAllByText('این ماژول در خرید Subject مالک این شرکت نیست.')).toHaveLength(5);

    // Changing the owner preserves the draft. The unavailable checked module can be removed
    // explicitly, while the v3 payload builder refuses to submit it under the new owner.
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    fireEvent.change(screen.getByLabelText('Subject مالک Company 1'), { target: { value: 'subject-b' } });
    expect(latest[0]?.modules).toEqual(['finance']);
    expect(screen.getByLabelText('واردات و بازرگانی خارجی (Trade) — شرکت 1')).toBeEnabled();
    // Finance belonged to Subject A, not the new owner B. It stays checked for explicit
    // removal; once removed, the payload is valid for Subject B's Trade purchase.
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    expect(latest[0]?.modules).toEqual([]);
    expect('companies' in buildCompanyPayload(latest, true, [
      { subjectReference: 'subject-a', modules: ['finance'] },
      { subjectReference: 'subject-b', modules: ['TRADE_IMPORT'] },
    ])).toBe(true);
  });
});
