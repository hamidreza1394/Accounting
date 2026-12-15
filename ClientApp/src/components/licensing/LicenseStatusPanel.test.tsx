import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { LicenseStatusPanel } from './LicenseStatusPanel';
import { licenseStateView } from './licenseMessages';

afterEach(cleanup);

type Props = React.ComponentProps<typeof LicenseStatusPanel>;

function renderPanel(overrides: Partial<Props> = {}) {
	const onRefresh = vi.fn();
	const props: Props = {
		view: licenseStateView('unlicensed'),
		deploymentMode: 'dedicated',
		third: { label: 'علت وضعیت', value: 'مجوز یافت نشد' },
		refreshing: false,
		onRefresh,
		details: [],
		...overrides,
	};
	const result = render(<LicenseStatusPanel {...props} />);
	return { ...result, onRefresh };
}

describe('LicenseStatusPanel', () => {
	it('renders the installation kind and the no-license warning with text, not only colour', () => {
		renderPanel();
		expect(screen.getByText('وضعیت نصب')).toBeTruthy();
		expect(screen.getByText('اختصاصی')).toBeTruthy();
		expect(screen.getByRole('heading', { level: 2, name: 'مجوز فعال نیست' })).toBeTruthy();
		expect(screen.getByText(/مجوز معتبری برای این نصب شناسایی نشده است/)).toBeTruthy();
		expect(screen.getByText('فاقد مجوز معتبر')).toBeTruthy();
		expect(screen.getByText('غیرفعال')).toBeTruthy();
		expect(screen.getByText('مجوز یافت نشد')).toBeTruthy();
	});

	it('never shows an internal status code', () => {
		const { container } = renderPanel();
		expect(container.textContent).not.toContain('license_missing');
		expect(container.textContent).not.toMatch(/\b[a-z]+_[a-z_]+\b/);
	});

	it('refreshes the status when the update button is pressed', () => {
		const { onRefresh } = renderPanel();
		fireEvent.click(screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' }));
		expect(onRefresh).toHaveBeenCalledTimes(1);
	});

	it('disables the update button and announces progress while refreshing', () => {
		renderPanel({ refreshing: true });
		const button = screen.getByRole('button', { name: /به‌روزرسانی وضعیت/ }) as HTMLButtonElement;
		expect(button.disabled).toBe(true);
		expect(button.getAttribute('aria-busy')).toBe('true');
	});

	it('shows the success state and license details when active', () => {
		renderPanel({
			view: licenseStateView('active'),
			third: { label: 'تاریخ انقضا', value: '۱۴۰۶/۰۱/۰۱' },
			details: [{ label: 'سقف شرکت‌ها', value: '۳' }],
		});
		expect(screen.getByRole('heading', { level: 2, name: 'مجوز با موفقیت فعال شد' })).toBeTruthy();
		expect(screen.getByText('دارای مجوز معتبر')).toBeTruthy();
		expect(screen.getByText('فعال')).toBeTruthy();
		expect(screen.getByText('تاریخ انقضا')).toBeTruthy();
		expect(screen.getByText('۱۴۰۶/۰۱/۰۱')).toBeTruthy();
		expect(screen.getByText('سقف شرکت‌ها')).toBeTruthy();
	});

	it('announces the loading state politely while activation is in progress', () => {
		renderPanel({ view: licenseStateView('unlicensed', true) });
		const heading = screen.getByRole('heading', { level: 2, name: 'در حال بررسی و فعال‌سازی مجوز...' });
		expect(heading).toBeTruthy();
		const region = heading.closest('[aria-live]');
		expect(region?.getAttribute('aria-live')).toBe('polite');
	});

	it('marks the panel with its tone for styling and tests', () => {
		const { container } = renderPanel({ view: licenseStateView('restricted') });
		expect(container.querySelector('[data-tone="warning"]')).toBeTruthy();
	});

	it('shows a status-loading error next to the panel', () => {
		renderPanel({ error: 'ارتباط با سرور برقرار نشد. لطفاً دوباره تلاش کنید.' });
		expect(screen.getByRole('alert').textContent).toContain('ارتباط با سرور برقرار نشد');
	});

	it('refreshes through the shared button, which is disabled and busy while refreshing', () => {
		const onRefresh = vi.fn();
		const props = { view: licenseStateView('unlicensed'), deploymentMode: 'dedicated', third: { label: 'علت وضعیت', value: 'مجوز یافت نشد' }, details: [], onRefresh };
		const { rerender } = render(<LicenseStatusPanel {...props} refreshing={false} />);
		const button = screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' }) as HTMLButtonElement;
		expect(button.getAttribute('data-slot')).toBe('button');
		fireEvent.click(button);
		expect(onRefresh).toHaveBeenCalledTimes(1);
		rerender(<LicenseStatusPanel {...props} refreshing />);
		const busy = screen.getByRole('button', { name: 'به‌روزرسانی وضعیت' }) as HTMLButtonElement;
		expect(busy.disabled).toBe(true);
		expect(busy.getAttribute('aria-busy')).toBe('true');
		fireEvent.click(busy);
		expect(onRefresh).toHaveBeenCalledTimes(1);
	});
});
