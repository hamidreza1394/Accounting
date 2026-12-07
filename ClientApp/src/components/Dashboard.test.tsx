import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { SelectedContext, Session } from '../api/types';
import { Dashboard } from './Dashboard';

vi.mock('./CompanyOverviewPanel', () => ({ CompanyOverviewPanel: () => <div>اطلاعات واقعی شرکت</div> }));

const session: Session = { username: 'demo', fullName: 'کاربر آزمایشی', accountKind: 'User', isAdministrator: false };
const context: SelectedContext = {
  company: { id: 'company-1', name: 'شرکت نمونه', nationalId: '1234567890', roleName: 'حسابدار' },
  fiscalPeriod: { id: 'period-1', title: 'سال مالی ۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'Open', isSelectable: true, accessMode: 'readWrite' },
};

describe('Dashboard', () => {
  it('renders the approved welcome identity and live company and period values', () => {
    render(<Dashboard session={session} context={context} onUnauthenticated={vi.fn(() => false)} />);
    expect(screen.getByRole('heading', { name: /به نرم‌افزار حسابداری فرانو خوش آمدید/ })).toBeInTheDocument();
    expect(screen.getByText('مدیریت هوشمند، رشد پایدار')).toBeInTheDocument();
    expect(screen.getAllByText('شرکت نمونه').length).toBeGreaterThan(0);
    expect(screen.getAllByText('سال مالی ۱۴۰۵').length).toBeGreaterThan(0);
    expect(screen.getAllByText('حسابدار').length).toBeGreaterThan(0);
    expect(screen.getByText('اطلاعات واقعی شرکت')).toBeInTheDocument();
  });

  it('uses the local Tehran and Milad Tower SVG as a decorative hero asset', () => {
    render(<Dashboard session={session} context={context} onUnauthenticated={vi.fn(() => false)} />);
    const panorama = screen.getByAltText('');
    expect(panorama).toHaveAttribute('src', '/images/dashboard-tehran-panorama.svg');
    expect(panorama).toHaveAttribute('aria-hidden', 'true');
    expect(panorama.closest('section')).toHaveClass('faranou-welcome--reference');
    expect(screen.getByRole('heading', { name: /به نرم‌افزار حسابداری فرانو خوش آمدید/ }).closest('section')).toHaveClass('faranou-welcome');
  });

  it('shows the three reference panels and does not fabricate notices or financial data', () => {
    render(<Dashboard session={session} context={context} onUnauthenticated={vi.fn(() => false)} />);
    expect(screen.getByRole('heading', { name: 'اطلاعات محیط کاری' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'اطلاعیه‌ها' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'میانبرهای پرکاربرد' })).toBeInTheDocument();
    expect(screen.getByText('اطلاعیه‌ای برای نمایش وجود ندارد.')).toBeInTheDocument();
    expect(document.querySelectorAll('.faranou-reference-panel')).toHaveLength(3);
    expect(screen.getByText('اطلاعات واقعی شرکت')).toBeInTheDocument();
    const companyOverview = screen.getByRole('region', { name: 'اطلاعات شرکت و دوره‌های مالی' });
    const workplacePanel = screen.getByRole('heading', { name: 'اطلاعات محیط کاری' }).closest('article');
    expect(companyOverview.compareDocumentPosition(workplacePanel as Node) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(companyOverview).toHaveClass('faranou-company-data-glass');
    expect(screen.queryByText(/۱۲۳,۴۵۰,۰۰۰/)).not.toBeInTheDocument();
  });

  it('clearly identifies a closed fiscal period as read-only', () => {
    const readOnlyContext: SelectedContext = { ...context, fiscalPeriod: { ...context.fiscalPeriod, status: 'Closed', accessMode: 'readOnly' } };
    render(<Dashboard session={session} context={readOnlyContext} onUnauthenticated={vi.fn(() => false)} />);
    expect(screen.getByText('فقط مشاهده و گزارش‌گیری')).toBeInTheDocument();
  });
});
