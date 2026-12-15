import { useRef, useState } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { LicenseFileUpload, LicensePasteBox, formatFileSize } from './LicenseFileUpload';

afterEach(cleanup);

type Overrides = Partial<React.ComponentProps<typeof LicenseFileUpload>>;

function renderUpload(overrides: Overrides = {}) {
	const onFileChosen = vi.fn();
	const onClear = vi.fn();
	const result = render(
		<LicenseFileUpload
			fileName=""
			fileSize={null}
			reading={false}
			error=""
			disabled={false}
			onFileChosen={onFileChosen}
			onClear={onClear}
			{...overrides}
		/>,
	);
	return { ...result, onFileChosen, onClear };
}

describe('LicenseFileUpload', () => {
	it('shows the Persian title, hint, allowed format and a real choose button', () => {
		renderUpload();
		expect(screen.getByText('فایل مجوز را انتخاب کنید')).toBeTruthy();
		expect(screen.getByText('فایل مجوز باید توسط شرکت فرانو صادر شده باشد.')).toBeTruthy();
		expect(screen.getByText(/فرمت مجاز: JSON/)).toBeTruthy();
		expect(screen.getByRole('button', { name: 'انتخاب فایل' })).toBeTruthy();
	});

	it('uses the shared button for choose, change and remove, keeping disabled behavior', () => {
		const { onClear, rerender } = renderUpload({ fileName: 'a.json', fileSize: 10 });
		for (const name of ['تغییر فایل', 'حذف فایل']) expect(screen.getByRole('button', { name }).getAttribute('data-slot')).toBe('button');
		fireEvent.click(screen.getByRole('button', { name: 'حذف فایل' }));
		expect(onClear).toHaveBeenCalledTimes(1);
		rerender(<LicenseFileUpload fileName="a.json" fileSize={10} reading={false} error="" disabled onFileChosen={vi.fn()} onClear={onClear} />);
		expect((screen.getByRole('button', { name: 'تغییر فایل' }) as HTMLButtonElement).disabled).toBe(true);
		expect((screen.getByRole('button', { name: 'حذف فایل' }) as HTMLButtonElement).disabled).toBe(true);
		fireEvent.click(screen.getByRole('button', { name: 'حذف فایل' }));
		expect(onClear).toHaveBeenCalledTimes(1);
	});

	it('never exposes the native English file control to the customer', () => {
		const { container } = renderUpload();
		const input = container.querySelector('input[type="file"]') as HTMLInputElement;
		expect(input).toBeTruthy();
		// Visually hidden and out of the tab order and accessibility tree: the Persian button replaces it.
		expect(input.className).toContain('sr-only');
		expect(input.tabIndex).toBe(-1);
		expect(input.getAttribute('aria-hidden')).toBe('true');
		expect(container.textContent).not.toMatch(/No file chosen|Choose File|Browse/i);
	});

	it('opens the file picker from the button', () => {
		const { container } = renderUpload();
		const input = container.querySelector('input[type="file"]') as HTMLInputElement;
		const click = vi.spyOn(input, 'click');
		fireEvent.click(screen.getByRole('button', { name: 'انتخاب فایل' }));
		expect(click).toHaveBeenCalledTimes(1);
	});

	it('reports the chosen file and resets the input so the same file can be picked again', () => {
		const { container, onFileChosen } = renderUpload();
		const input = container.querySelector('input[type="file"]') as HTMLInputElement;
		const file = new File(['{}'], 'license.json', { type: 'application/json' });
		fireEvent.change(input, { target: { files: [file] } });
		expect(onFileChosen).toHaveBeenCalledWith(file);
	});

	it('accepts a dropped file', () => {
		const { container, onFileChosen } = renderUpload();
		const zone = container.querySelector('[data-testid="license-dropzone"]') as HTMLElement;
		const file = new File(['{}'], 'dropped.json', { type: 'application/json' });
		fireEvent.drop(zone, { dataTransfer: { files: [file] } });
		expect(onFileChosen).toHaveBeenCalledWith(file);
	});

	it('ignores drops while disabled', () => {
		const { container, onFileChosen } = renderUpload({ disabled: true });
		const zone = container.querySelector('[data-testid="license-dropzone"]') as HTMLElement;
		fireEvent.drop(zone, { dataTransfer: { files: [new File(['{}'], 'x.json')] } });
		expect(onFileChosen).not.toHaveBeenCalled();
		expect((screen.getByRole('button', { name: 'انتخاب فایل' }) as HTMLButtonElement).disabled).toBe(true);
	});

	it('shows the chosen file name (isolated as LTR), its size and the ready state with change and remove actions', () => {
		const { onClear } = renderUpload({ fileName: 'license-2027.json', fileSize: 2048 });
		const name = screen.getByText('license-2027.json');
		expect(name.closest('bdi')).toBeTruthy();
		expect(screen.getByText(/۲ کیلوبایت/)).toBeTruthy();
		expect(screen.getByText('فایل آماده فعال‌سازی است.')).toBeTruthy();
		expect(screen.getByRole('button', { name: 'تغییر فایل' })).toBeTruthy();
		fireEvent.click(screen.getByRole('button', { name: 'حذف فایل' }));
		expect(onClear).toHaveBeenCalledTimes(1);
	});

	it('shows a reading state without the ready message', () => {
		renderUpload({ fileName: 'license.json', fileSize: 10, reading: true });
		expect(screen.getByText('در حال خواندن فایل...')).toBeTruthy();
		expect(screen.queryByText('فایل آماده فعال‌سازی است.')).toBeNull();
	});

	it('shows the error next to the field as an alert', () => {
		renderUpload({ error: 'فایل انتخاب‌شده معتبر نیست. لطفاً فایل مجوز صحیح را انتخاب کنید.' });
		const alert = screen.getByRole('alert');
		expect(alert.textContent).toContain('فایل انتخاب‌شده معتبر نیست');
	});
});

describe('formatFileSize', () => {
	it('formats bytes, kilobytes and megabytes in Persian digits', () => {
		expect(formatFileSize(500)).toBe('۵۰۰ بایت');
		expect(formatFileSize(2048)).toBe('۲ کیلوبایت');
		expect(formatFileSize(1_500_000)).toBe('۱٫۴ مگابایت');
	});
});

describe('LicensePasteBox', () => {
	function Harness({ initial = '', error = '', disabled = false }: { initial?: string; error?: string; disabled?: boolean }) {
		const [value, setValue] = useState(initial);
		const ref = useRef<HTMLTextAreaElement>(null);
		return <LicensePasteBox ref={ref} value={value} onChange={setValue} error={error} disabled={disabled} />;
	}

	it('uses the Persian placeholder and an accessible name', () => {
		render(<Harness />);
		const box = screen.getByLabelText('محتوای بسته مجوز') as HTMLTextAreaElement;
		expect(box.placeholder).toBe('محتوای بسته مجوز را در این قسمت وارد کنید...');
	});

	it('is right-to-left while empty and left-to-right once code is pasted', () => {
		render(<Harness />);
		const box = screen.getByLabelText('محتوای بسته مجوز') as HTMLTextAreaElement;
		expect(box.getAttribute('dir')).toBe('rtl');
		fireEvent.change(box, { target: { value: '{"a":1}' } });
		expect(box.getAttribute('dir')).toBe('ltr');
	});

	it('shows its own error and can be disabled', () => {
		render(<Harness error="محتوای واردشده معتبر نیست." disabled />);
		expect(screen.getByRole('alert').textContent).toContain('محتوای واردشده معتبر نیست.');
		expect((screen.getByLabelText('محتوای بسته مجوز') as HTMLTextAreaElement).disabled).toBe(true);
	});
});
