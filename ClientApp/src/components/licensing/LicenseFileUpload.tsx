import { forwardRef, useId, useRef, useState, type ChangeEvent, type DragEvent } from 'react';
import { CircleAlert, CircleCheck, FileJson, FileUp, FolderOpen, LoaderCircle, Pencil, Trash2 } from 'lucide-react';

const numberFormat = new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 1 });

/** A file size in Persian digits: «۵۰۰ بایت»، «۲ کیلوبایت»، «۱٫۴ مگابایت». */
export function formatFileSize(bytes: number): string {
	if (bytes < 1024) return `${numberFormat.format(bytes)} بایت`;
	if (bytes < 1024 * 1024) return `${numberFormat.format(Math.round(bytes / 1024))} کیلوبایت`;
	return `${numberFormat.format(bytes / (1024 * 1024))} مگابایت`;
}

type LicenseFileUploadProps = {
	fileName: string;
	fileSize: number | null;
	/** True while the chosen file is being read. */
	reading: boolean;
	/** The error of the file field, shown next to it. */
	error: string;
	disabled: boolean;
	onFileChosen: (file: File | null) => void;
	onClear: () => void;
	/** The allowed file types of the picker. */
	accept?: string;
};

/**
 * The license file chooser: a large dashed drop area with a Persian "choose file" button. The native
 * browser control (which shows English text) is visually hidden and left out of the accessibility
 * tree; the Persian button opens it, so the control is fully usable with the keyboard. This component
 * only presents and reports the chosen file: reading and validating the content stays with the page,
 * and the server remains the authority on the license.
 */
export function LicenseFileUpload({ fileName, fileSize, reading, error, disabled, onFileChosen, onClear, accept = '.json,.txt,application/json,text/plain' }: LicenseFileUploadProps) {
	const inputRef = useRef<HTMLInputElement>(null);
	const [dragging, setDragging] = useState(false);
	const hasFile = fileName !== '';
	const uid = useId();
	const errorId = `${uid}-error`;
	const hintId = `${uid}-hint`;

	function openPicker() {
		if (!disabled) inputRef.current?.click();
	}

	function onChange(event: ChangeEvent<HTMLInputElement>) {
		const file = event.target.files?.[0] ?? null;
		onFileChosen(file);
		// Allow choosing the same file again after removing it.
		event.target.value = '';
	}

	function onDrop(event: DragEvent<HTMLDivElement>) {
		event.preventDefault();
		setDragging(false);
		if (disabled) return;
		const file = event.dataTransfer?.files?.[0] ?? null;
		if (file) onFileChosen(file);
	}

	return (
		<div
			data-testid="license-dropzone"
			onDragOver={(event) => { event.preventDefault(); if (!disabled) setDragging(true); }}
			onDragLeave={() => setDragging(false)}
			onDrop={onDrop}
			className={`rounded-2xl border-2 border-dashed px-4 py-4 text-center transition-colors sm:px-8 ${
				error ? 'border-lic-red bg-lic-red-soft/50' : dragging ? 'border-lic-blue bg-lic-blue-soft' : 'border-lic-blue-line bg-lic-zone'
			}`}
		>
			<input
				ref={inputRef}
				type="file"
				accept={accept}
				disabled={disabled}
				onChange={onChange}
				tabIndex={-1}
				aria-hidden="true"
				aria-label="فایل مجوز"
				className="sr-only"
			/>
			<span className="mx-auto flex size-11 items-center justify-center text-lic-blue">
				{hasFile ? <FileJson aria-hidden="true" className="size-10" strokeWidth={1.5} /> : <FileUp aria-hidden="true" className="size-10" strokeWidth={1.5} />}
			</span>
			<p className="mt-1 text-lg font-extrabold text-title">فایل مجوز را انتخاب کنید</p>
			<p className="mt-0.5 flex flex-wrap items-center justify-center gap-x-3 text-sm text-sub">
				<span id={hintId}>فایل مجوز باید توسط شرکت فرانو صادر شده باشد.</span>
				<span className="text-xs">فرمت مجاز: JSON</span>
			</p>

			{hasFile ? (
				<div className="mx-auto mt-4 flex max-w-md flex-col items-center gap-1 rounded-xl border border-lic-blue-line bg-white px-4 py-3 text-sm">
					<p className="flex max-w-full items-center gap-2 font-semibold text-title">
						<bdi dir="ltr" className="truncate">{fileName}</bdi>
						{fileSize !== null ? <span className="shrink-0 font-normal text-sub">({formatFileSize(fileSize)})</span> : null}
					</p>
					{reading ? (
						<p role="status" className="flex items-center gap-1.5 text-lic-blue-deep">
							<LoaderCircle aria-hidden="true" className="size-4 motion-safe:animate-spin" />
							در حال خواندن فایل...
						</p>
					) : (
						<p role="status" className="flex items-center gap-1.5 text-lic-green">
							<CircleCheck aria-hidden="true" className="size-4" />
							فایل آماده فعال‌سازی است.
						</p>
					)}
				</div>
			) : null}

			<div className="mt-3 flex flex-wrap items-center justify-center gap-3">
				<button
					type="button"
					onClick={openPicker}
					disabled={disabled}
					aria-describedby={error ? `${errorId} ${hintId}` : hintId}
					className="inline-flex h-9 min-w-32 items-center justify-center gap-2 rounded-lg bg-lic-blue px-5 text-sm font-bold max-sm:h-11 text-white shadow-sm transition-colors hover:bg-lic-blue-deep focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-lic-blue/35 disabled:cursor-not-allowed disabled:opacity-60"
				>
					<FolderOpen aria-hidden="true" className="size-5" />
					{hasFile ? 'تغییر فایل' : 'انتخاب فایل'}
				</button>
				{hasFile ? (
					<button
						type="button"
						onClick={onClear}
						disabled={disabled}
						className="inline-flex h-9 items-center justify-center gap-2 rounded-lg border-2 border-lic-red-line bg-white px-4 text-sm font-bold max-sm:h-11 text-lic-red transition-colors hover:bg-lic-red-soft focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-lic-red/25 disabled:cursor-not-allowed disabled:opacity-60"
					>
						<Trash2 aria-hidden="true" className="size-5" />
						حذف فایل
					</button>
				) : null}
			</div>

			{error ? (
				<p id={errorId} role="alert" className="mx-auto mt-4 flex max-w-lg items-start justify-center gap-2 text-sm font-semibold text-lic-red">
					<CircleAlert aria-hidden="true" className="mt-0.5 size-4 shrink-0" />
					<span>{error}</span>
				</p>
			) : null}
		</div>
	);
}

type LicensePasteBoxProps = {
	value: string;
	onChange: (value: string) => void;
	error: string;
	disabled: boolean;
};

/** The alternative to the file: the license package text pasted into a box (right-to-left while empty, code is left-to-right). */
export const LicensePasteBox = forwardRef<HTMLTextAreaElement, LicensePasteBoxProps>(function LicensePasteBox({ value, onChange, error, disabled }, ref) {
	const errorId = useId();
	return (
		<div>
			<div className={`flex items-start gap-3 rounded-xl border bg-white px-3 py-2 focus-within:ring-4 ${error ? 'border-lic-red focus-within:ring-lic-red/25' : 'border-line-strong focus-within:border-lic-blue focus-within:ring-lic-blue/25'}`}>
				<span className="flex size-9 shrink-0 items-center justify-center rounded-full bg-cool text-navy">
					<Pencil aria-hidden="true" className="size-4" />
				</span>
				<textarea
					ref={ref}
					dir={value ? 'ltr' : 'rtl'}
					rows={1}
					value={value}
					disabled={disabled}
					aria-label="محتوای بسته مجوز"
					aria-invalid={error ? true : undefined}
					aria-describedby={error ? errorId : undefined}
					placeholder="محتوای بسته مجوز را در این قسمت وارد کنید..."
					onChange={(event) => onChange(event.target.value)}
					className="max-h-48 min-h-9 w-full resize-none [field-sizing:content] border-0 bg-transparent py-2 font-mono text-xs leading-6 text-ink outline-none placeholder:font-sans placeholder:text-sm placeholder:text-sub disabled:cursor-not-allowed disabled:opacity-60"
				/>
			</div>
			{error ? (
				<p id={errorId} role="alert" className="mt-2 flex items-start gap-2 text-sm font-semibold text-lic-red">
					<CircleAlert aria-hidden="true" className="mt-0.5 size-4 shrink-0" />
					<span>{error}</span>
				</p>
			) : null}
		</div>
	);
});
