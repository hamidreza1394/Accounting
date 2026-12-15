import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { ActivationCard } from './ActivationCard';

afterEach(cleanup);

function setup(overrides: Partial<React.ComponentProps<typeof ActivationCard>> = {}) {
	const onSubmit = vi.fn((event: React.FormEvent<HTMLFormElement>) => event.preventDefault());
	const props: React.ComponentProps<typeof ActivationCard> = {
		intro: 'راهنمای فعال‌سازی',
		onSubmit,
		file: { fileName: '', fileSize: null, reading: false, error: '', disabled: false, onFileChosen: vi.fn(), onClear: vi.fn() },
		paste: { value: '', onChange: vi.fn(), error: '', disabled: false },
		busy: false,
		submitDisabled: false,
		formError: '',
		...overrides,
	};
	render(<ActivationCard {...props} />);
	return { onSubmit };
}

describe('ActivationCard', () => {
	it('submits through the shared button', () => {
		const { onSubmit } = setup();
		const button = screen.getByRole('button', { name: 'فعال‌سازی مجوز' });
		expect(button.getAttribute('data-slot')).toBe('button');
		expect(button.getAttribute('type')).toBe('submit');
		fireEvent.click(button);
		expect(onSubmit).toHaveBeenCalledTimes(1);
	});

	it('blocks a second submit while busy and announces the busy state in Persian', () => {
		const { onSubmit } = setup({ busy: true });
		const button = screen.getByRole('button', { name: 'در حال فعال‌سازی...' }) as HTMLButtonElement;
		expect(button.disabled).toBe(true);
		expect(button.getAttribute('aria-busy')).toBe('true');
		fireEvent.click(button);
		expect(onSubmit).not.toHaveBeenCalled();
	});

	it('stays disabled while the chosen file is still being read', () => {
		const { onSubmit } = setup({ submitDisabled: true });
		const button = screen.getByRole('button', { name: 'فعال‌سازی مجوز' }) as HTMLButtonElement;
		expect(button.disabled).toBe(true);
		fireEvent.click(button);
		expect(onSubmit).not.toHaveBeenCalled();
	});

	it('shows the operation error as an alert, the reference and the extra controls', () => {
		setup({ formError: 'فعال‌سازی انجام نشد.', reference: 'ref-1', extra: <p>یادداشت اضافی</p> });
		expect(screen.getByRole('alert').textContent).toContain('فعال‌سازی انجام نشد.');
		expect(screen.getByText('ref-1')).toBeTruthy();
		expect(screen.getByText('یادداشت اضافی')).toBeTruthy();
	});

	it('shows the success message as a status', () => {
		setup({ success: 'عملیات فعال‌سازی با موفقیت انجام شد.' });
		expect(screen.getByRole('status').textContent).toContain('با موفقیت');
	});
});
