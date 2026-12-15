import type { ReactNode } from 'react';
import { FaranouLogo } from '@/components/ui/FaranouLogo';
import { BottomSwoosh, SideWave, TopRibbon } from './illustrations';

type ActivationShellProps = {
	/** The page title; the word «فرانو» is highlighted in gold. */
	title: string;
	subtitle: string;
	/** A link or control for the left side of the navy header (for example sign-in or dashboard). */
	headerAction?: ReactNode;
	children: ReactNode;
};

const brandWord = 'فرانو';

function Title({ text }: { text: string }) {
	const index = text.lastIndexOf(brandWord);
	if (index < 0) return <>{text}</>;
	return (
		<>
			{text.slice(0, index)}
			<span className="text-lic-gold">{brandWord}</span>
			{text.slice(index + brandWord.length)}
		</>
	);
}

/**
 * The frame of the license activation page, rebuilt from the approved reference: navy header with
 * the Faranou logo, the Tehran / Milad Tower banner with the title, the content area that overlaps
 * the banner, golden and blue ribbons around the page and the navy footer.
 *
 * The banner is a fixed, physical composition (title left of the tower, ribbons at the left), like
 * the dashboard banner; every block of text inside it stays right-to-left.
 */
export function ActivationShell({ title, subtitle, headerAction, children }: ActivationShellProps) {
	return (
		<div dir="rtl" className="relative isolate flex min-h-screen flex-col overflow-x-clip bg-lic-page font-sans text-ink">
			{/* Page depth: pale waves at the right, a navy and golden swoosh at the bottom left. */}
			<div aria-hidden="true" className="pointer-events-none absolute inset-0 -z-10 bg-[linear-gradient(115deg,var(--color-lic-wash)_0%,var(--color-lic-page)_45%,#ffffff_100%)]" />
			<SideWave className="pointer-events-none absolute right-0 top-56 -z-10 hidden h-[44rem] w-[26rem] lg:block" />
			<BottomSwoosh className="pointer-events-none absolute bottom-14 start-auto left-0 -z-10 hidden h-64 w-[26rem] lg:block" />

			<header className="relative z-30 bg-lic-navy text-white shadow-[0_2px_10px_rgb(2_28_59/0.35)]">
				<div className="mx-auto flex h-14 w-full max-w-[96rem] items-center justify-between gap-4 px-4 sm:px-8">
					<div className="flex items-center gap-3">
						<span className="inline-flex rounded-lg bg-white p-1">
							<FaranouLogo size={30} label={false} />
						</span>
						<strong className="text-2xl font-extrabold tracking-tight">{brandWord}</strong>
					</div>
					<nav aria-label="دسترسی سریع" className="flex items-center gap-3 text-sm">{headerAction}</nav>
				</div>
			</header>

			<main className="relative flex flex-1 flex-col">
				<section aria-labelledby="license-page-title" className="relative isolate h-[17.5rem] overflow-hidden bg-lic-navy sm:h-[15.5rem]">
					<img
						src="/images/license-activation-hero.webp"
						alt=""
						aria-hidden="true"
						width={1920}
						height={420}
						decoding="async"
						fetchPriority="high"
						className="absolute inset-0 -z-20 h-full w-full object-cover object-[78%_top]"
					/>
					{/* Fixed physical composition: deep blue at the left fading into the sky at the right. */}
					<div aria-hidden="true" className="absolute inset-0 -z-10 bg-[linear-gradient(90deg,rgb(3_40_82/0.96)_0%,rgb(4_52_118/0.85)_28%,rgb(8_72_168/0.5)_46%,rgb(8_72_168/0)_64%),linear-gradient(180deg,rgb(2_28_59/0.3),rgb(2_28_59/0)_45%)] max-sm:bg-[linear-gradient(180deg,rgb(3_40_82/0.88),rgb(3_40_82/0.55))]" />
					<TopRibbon className="pointer-events-none absolute left-0 top-0 -z-10 hidden h-[17rem] w-[32rem] sm:block" />
					{/* A soft curve melts the banner into the page, as in the reference. */}
					<svg aria-hidden="true" focusable="false" viewBox="0 0 1536 64" preserveAspectRatio="none" className="pointer-events-none absolute inset-x-0 bottom-0 -z-10 h-12 w-full">
						<defs>
							<linearGradient id="license-hero-curve" x1="0" y1="0" x2="1" y2="0">
								<stop offset="0" stopColor="var(--color-lic-wash)" />
								<stop offset="1" stopColor="var(--color-lic-page)" />
							</linearGradient>
						</defs>
						<path d="M0 64 V34 C260 6 520 22 780 30 C1040 38 1290 10 1536 26 V64 Z" fill="url(#license-hero-curve)" />
					</svg>

					<div className="relative mx-auto h-full w-full max-w-[96rem] px-4 sm:px-8">
						<div className="flex h-full items-start justify-center pt-8 sm:block sm:pt-0">
							<div className="border-s-[3px] border-lic-gold ps-4 sm:absolute sm:top-9 sm:w-[min(32%,26rem)] sm:[inset-inline-start:53%]">
								<h1 id="license-page-title" className="text-[clamp(1.6rem,2.5vw,2.45rem)] font-extrabold leading-tight text-white [text-shadow:0_2px_14px_rgb(2_28_59/0.55)]">
									<Title text={title} />
								</h1>
								<p className="mt-3 text-sm leading-7 text-white/95 sm:text-[0.95rem]">{subtitle}</p>
							</div>
						</div>
					</div>
				</section>

				<div className="relative z-10 mx-auto -mt-24 w-full max-w-[80rem] flex-1 px-4 pb-6 sm:px-6">{children}</div>
			</main>

			<footer className="relative z-20 bg-lic-navy text-white">
				<div className="mx-auto flex min-h-14 w-full max-w-[96rem] flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-3 text-sm sm:px-8">
					<p className="flex items-center gap-3">
						<span className="inline-flex rounded-md bg-white p-0.5">
							<FaranouLogo size={22} label={false} />
						</span>
						<span>راهکاری مطمئن برای مدیریت هوشمند کسب‌وکار شما</span>
					</p>
					<p className="font-semibold">{brandWord}</p>
				</div>
			</footer>
		</div>
	);
}
