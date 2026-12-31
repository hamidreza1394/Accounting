import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { appRoutes } from '@/components/AppRoutes';
import { Root } from '@/Root';
import { KendoGridPilotPage } from './KendoGridPilotPage';
import { KENDO_PILOT_COPY } from './copy';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

describe('KendoGridPilotPage (KendoReact Free pilot, ADR D-050)', () => {
  it('renders RTL Persian grid, formatted sample data, and emits zero Kendo license warnings or watermarks', () => {
    const warnSpy = vi.spyOn(console, 'warn');
    const errorSpy = vi.spyOn(console, 'error');

    const { container } = render(<KendoGridPilotPage />);

    expect(
      screen.getByRole('heading', { name: KENDO_PILOT_COPY.pageTitle }),
    ).toBeInTheDocument();

    const kendoSurface = container.querySelector('.farano-kendo-surface');
    expect(kendoSurface).not.toBeNull();
    expect(kendoSurface).toHaveAttribute('dir', 'rtl');

    // Localized Persian search input & pager labels
    expect(screen.getByPlaceholderText('جستجو در جدول...')).toBeInTheDocument();
    expect(screen.getByText(/1 تا 5 از 12 ردیف/)).toBeInTheDocument();
    expect(screen.getByText('ردیف در هر صفحه')).toBeInTheDocument();

    // First page displays first 5 sample rows and formats amounts with Persian group separator (٬)
    expect(screen.getByText('SMP-1405-001')).toBeInTheDocument();
    expect(screen.getByText('تجهیز ایستگاه کاری تیم پشتیبانی فنی')).toBeInTheDocument();
    expect(screen.getByText('485٬000٬000')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-006')).not.toBeInTheDocument();

    // Zero watermark overlay and zero Kendo licensing console warnings
    expect(container.querySelector('.k-watermark-overlay')).toBeNull();
    const licenseCalls = [...warnSpy.mock.calls, ...errorSpy.mock.calls]
      .flat()
      .map(String)
      .filter((msg) => /kendo.*licen|license.*kendo|telerik.*licen/i.test(msg));
    expect(licenseCalls).toEqual([]);
  });

  it('supports numeric paging across sample pages', async () => {
    const user = userEvent.setup();
    render(<KendoGridPilotPage />);

    expect(screen.getByText('SMP-1405-001')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-006')).not.toBeInTheDocument();

    const pager = document.querySelector('.k-grid-pager') as HTMLElement;
    expect(pager).not.toBeNull();

    await user.click(within(pager).getByRole('button', { name: /2/ }));
    expect(screen.getByText('SMP-1405-006')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-001')).not.toBeInTheDocument();
    expect(screen.getByText(/6 تا 10 از 12 ردیف/)).toBeInTheDocument();

    await user.click(within(pager).getByRole('button', { name: /3/ }));
    expect(screen.getByText('SMP-1405-011')).toBeInTheDocument();
    expect(screen.getByText('SMP-1405-012')).toBeInTheDocument();
    expect(screen.getByText(/11 تا 12 از 12 ردیف/)).toBeInTheDocument();
  });

  it('supports single-column sorting (ascending, descending, and reset)', async () => {
    const user = userEvent.setup();
    render(<KendoGridPilotPage />);

    const itemCountHeader = screen.getByText(KENDO_PILOT_COPY.columns.itemCount);

    // Click once -> ascending by itemCount (smallest itemCount = 1: SMP-1405-002 / SMP-1405-005)
    await user.click(itemCountHeader);
    expect(screen.getByText('SMP-1405-002')).toBeInTheDocument();

    // Click twice -> descending by itemCount (largest itemCount = 50: SMP-1405-007)
    await user.click(itemCountHeader);
    const bodyRows = Array.from(document.querySelectorAll('.k-table-tbody .k-table-row'));
    expect(bodyRows[0]?.textContent).toContain('SMP-1405-007');

    // Reset button restores default order
    await user.click(
      screen.getByRole('button', { name: KENDO_PILOT_COPY.quickFilters.resetAll }),
    );
    const resetRows = Array.from(document.querySelectorAll('.k-table-tbody .k-table-row'));
    expect(resetRows[0]?.textContent).toContain('SMP-1405-001');
  });

  it('supports quick filtering, global search, Persian empty state, and single-row selection', async () => {
    const user = userEvent.setup();
    const { container } = render(<KendoGridPilotPage />);

    // Quick status filter (shadcn Button + Kendo Grid filter state)
    await user.click(
      screen.getByRole('button', { name: KENDO_PILOT_COPY.quickFilters.draft }),
    );
    expect(screen.getByText('SMP-1405-005')).toBeInTheDocument();
    expect(screen.getByText('SMP-1405-012')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-001')).not.toBeInTheDocument();

    // Reset and use Kendo GridSearchBox
    await user.click(
      screen.getByRole('button', { name: KENDO_PILOT_COPY.quickFilters.resetAll }),
    );

    const searchInput = screen.getByPlaceholderText('جستجو در جدول...');
    await user.type(searchInput, 'بارکدخوان');
    expect(screen.getByText('SMP-1405-006')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-001')).not.toBeInTheDocument();

    // jsdom does not expose PointerEvent by default. KendoReact 18 uses pointer events
    // for row selection, so provide the small browser-compatible surface needed by this test.
    vi.stubGlobal(
      'PointerEvent',
      class TestPointerEvent extends MouseEvent {
        readonly pointerId = 1;
        readonly pointerType = 'mouse';
        readonly isPrimary = true;
      },
    );

    await user.click(screen.getByText('SMP-1405-006'));
    expect(screen.getByText('SMP-1405-006')).toBeInTheDocument();
    expect(
      screen.getByText('SMP-1405-006 — خرید بارکدخوان بی‌سیم برای سکوی تحویل'),
    ).toBeInTheDocument();
    expect(container.querySelector('.k-watermark-overlay')).toBeNull();

    // Unmatched search shows localized Persian empty message
    await user.clear(searchInput);
    await user.type(searchInput, 'عبارت‌ناموجود');
    expect(
      screen.getByText('هیچ ردیفی مطابق فیلترهای انتخابی یافت نشد.'),
    ).toBeInTheDocument();

    // Still zero watermarks after interactive state transitions
    expect(container.querySelector('.k-watermark-overlay')).toBeNull();
  });

  it('supports built-in Kendo column filter row inputs on Persian text columns', async () => {
    const user = userEvent.setup();
    const { container } = render(<KendoGridPilotPage />);

    const filterRow = container.querySelector('.k-filter-row') as HTMLElement;
    expect(filterRow).not.toBeNull();

    // Second column filter input corresponds to `title` («عنوان درخواست نمونه»)
    const textInputs = within(filterRow).getAllByRole('textbox');
    expect(textInputs.length).toBeGreaterThanOrEqual(2);
    const titleFilterInput = textInputs[1]!;

    await user.type(titleFilterInput, 'ارگونومیک');
    expect(await screen.findByText('SMP-1405-010')).toBeInTheDocument();
    expect(screen.queryByText('SMP-1405-001')).not.toBeInTheDocument();
  });

  it('registers lazy pilot routes in appRoutes and dev standalone Root', async () => {
    const pilotRoute = appRoutes.find((route) => route.path === '/ui/kendo-grid-pilot');
    expect(pilotRoute).toBeDefined();
    expect(pilotRoute?.title).toBe('پایلوت جدول کندو');

    render(<Root pathname="/dev/kendo-grid-pilot" />);
    expect(
      await screen.findByRole('heading', { name: KENDO_PILOT_COPY.pageTitle }),
    ).toBeInTheDocument();
  });
});
