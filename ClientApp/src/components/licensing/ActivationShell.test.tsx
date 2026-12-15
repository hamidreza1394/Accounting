import { afterEach, describe, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { ActivationShell } from './ActivationShell';

afterEach(cleanup);

describe('ActivationShell', () => {
	it('renders the right-to-left page with header, title, content and footer landmarks', () => {
		const { container } = render(
			<ActivationShell title="فعال‌سازی مجوز فرانو" subtitle="برای استفاده کامل از امکانات نرم‌افزار، ابتدا مجوز خود را فعال کنید.">
				<p>محتوای آزمایشی</p>
			</ActivationShell>,
		);
		expect(container.firstElementChild?.getAttribute('dir')).toBe('rtl');
		expect(screen.getByRole('banner')).toBeTruthy();
		expect(screen.getByRole('main')).toBeTruthy();
		expect(screen.getByRole('contentinfo')).toBeTruthy();
		const heading = screen.getByRole('heading', { level: 1 });
		expect(heading.textContent).toBe('فعال‌سازی مجوز فرانو');
		expect(screen.getByText('برای استفاده کامل از امکانات نرم‌افزار، ابتدا مجوز خود را فعال کنید.')).toBeTruthy();
		expect(screen.getByText('محتوای آزمایشی')).toBeTruthy();
		expect(screen.getByText('راهکاری مطمئن برای مدیریت هوشمند کسب‌وکار شما')).toBeTruthy();
	});

	it('highlights the brand word in the title in gold without splitting the heading text', () => {
		render(<ActivationShell title="فعال‌سازی مجوز فرانو" subtitle="x"><span /></ActivationShell>);
		expect(screen.getByText('فرانو', { selector: 'h1 span' })).toBeTruthy();
	});

	it('uses only local images', () => {
		const { container } = render(<ActivationShell title="فعال‌سازی مجوز فرانو" subtitle="x"><span /></ActivationShell>);
		for (const image of Array.from(container.querySelectorAll('img'))) {
			expect(image.getAttribute('src')).toMatch(/^\/images\//);
		}
	});

	it('shows the header action in the header', () => {
		render(
			<ActivationShell title="فعال‌سازی مجوز فرانو" subtitle="x" headerAction={<a href="/Account/Login">ورود</a>}>
				<span />
			</ActivationShell>,
		);
		const header = screen.getByRole('banner');
		expect(header.querySelector('a[href="/Account/Login"]')).toBeTruthy();
	});
});
