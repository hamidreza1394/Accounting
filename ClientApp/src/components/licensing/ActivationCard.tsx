import { useId, type FormEvent, type ReactNode } from 'react';
import { CircleAlert, CircleCheck, LoaderCircle, ShieldCheck } from 'lucide-react';
import { LicenseFileUpload, LicensePasteBox } from './LicenseFileUpload';

type ActivationCardProps = {
	/** The sentence under the navy bar. */
	intro: string;
	onSubmit: (event: FormEvent<HTMLFormElement>) => void;
	file: React.ComponentProps<typeof LicenseFileUpload>;
	paste: React.ComponentProps<typeof LicensePasteBox>;
	/** True while the activation request is running: the button cannot be pressed again. */
	busy: boolean;
	/** True when nothing can be submitted yet (no file or content, or the page is not ready). */
	submitDisabled: boolean;
	/** An error of the whole operation (server answer, connection), shown above the button. */
	formError: string;
	/** A success message shown above the button. */
	success?: string | undefined;
	/** The support reference of a failed request. */
	reference?: string;
	/** Extra controls between the content box and the button (for example a consent checkbox). */
	extra?: ReactNode;
};

/**
 * The main activation card of the reference design: navy title bar, the file chooser, the
 * alternative "paste the package" box and the gold activation button. It owns no logic: the
 * page decides what is submitted, and the server validates the license.
 */
export function ActivationCard({ intro, onSubmit, file, paste, busy, submitDisabled, formError, success, reference, extra }: ActivationCardProps) {
	const titleId = useId();
	return (
		<section aria-labelledby={titleId} className="overflow-hidden rounded-[1.75rem] border border-white bg-white shadow-[0_12px_40px_rgb(8_52_130/0.14)]">
			<div className="flex items-center gap-3 bg-lic-bar px-6 py-2.5 text-white">
				<span className="flex size-9 shrink-0 items-center justify-center rounded-full border-2 border-lic-green-line/80 text-[#7fe0a8]">
					<ShieldCheck aria-hidden="true" className="size-5" strokeWidth={2.2} />
				</span>
				<h2 id={titleId} className="text-lg font-extrabold">فعال‌سازی مجوز</h2>
			</div>

			<form onSubmit={onSubmit} noValidate aria-labelledby={titleId} className="flex flex-col gap-3 px-5 pb-5 pt-3 sm:px-8">
				<p className="text-base font-medium leading-7 text-ink">{intro}</p>

				<LicenseFileUpload {...file} />

				<div className="flex items-center gap-4 text-base font-extrabold text-title" aria-hidden="true">
					<span className="h-px flex-1 bg-line-strong/70" />
					<span>یا</span>
					<span className="h-px flex-1 bg-line-strong/70" />
				</div>

				<LicensePasteBox {...paste} />

				{extra}

				{formError ? (
					<div role="alert" className="flex items-start gap-2 rounded-xl border border-lic-red-line bg-lic-red-soft px-4 py-3 text-sm font-semibold leading-7 text-lic-red">
						<CircleAlert aria-hidden="true" className="mt-1 size-4 shrink-0" />
						<span>{formError}</span>
					</div>
				) : null}
				{reference ? (
					<p className="text-xs text-sub">شناسهٔ پیگیری برای پشتیبانی: <bdi dir="ltr" className="break-all font-mono">{reference}</bdi></p>
				) : null}
				{success ? (
					<div role="status" className="flex items-start gap-2 rounded-xl border border-lic-green-line bg-lic-green-soft px-4 py-3 text-sm font-semibold leading-7 text-lic-green">
						<CircleCheck aria-hidden="true" className="mt-1 size-4 shrink-0" />
						<span>{success}</span>
					</div>
				) : null}

				<button
					type="submit"
					disabled={busy || submitDisabled}
					aria-busy={busy}
					className="inline-flex h-12 w-full items-center justify-center gap-3 rounded-2xl bg-[linear-gradient(180deg,var(--color-lic-gold-light),var(--color-lic-gold))] px-6 text-lg font-extrabold text-lic-navy-deep shadow-[0_6px_16px_rgb(217_154_47/0.4)] transition hover:brightness-105 focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-lic-navy/35 disabled:cursor-not-allowed disabled:opacity-60 disabled:shadow-none"
				>
					<span className="flex size-7 items-center justify-center rounded-full bg-lic-navy-deep text-white">
						{busy ? <LoaderCircle aria-hidden="true" className="size-5 motion-safe:animate-spin" /> : <CircleCheck aria-hidden="true" className="size-5" />}
					</span>
					{busy ? 'در حال فعال‌سازی...' : 'فعال‌سازی مجوز'}
				</button>
			</form>
		</section>
	);
}
