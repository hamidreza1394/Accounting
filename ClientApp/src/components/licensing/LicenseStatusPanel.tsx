import { Building2, CircleCheck, CircleX, Info, LoaderCircle, Monitor, Power, RefreshCw, TriangleAlert, type LucideIcon } from 'lucide-react';
import { StatusShield, type ShieldTone } from './illustrations';
import { deploymentLabel, type LicenseStateView, type LicenseTone } from './licenseMessages';

export type StatusTile = { label: string; value: string; /** Isolates a date or number from the right-to-left text around it. */ ltr?: boolean };
export type StatusDetail = { label: string; value: string };

type LicenseStatusPanelProps = {
	view: LicenseStateView;
	deploymentMode?: string | undefined;
	/** The third tile of the summary strip (the reason when there is no license, the expiry when active). */
	third: StatusTile;
	/** Extra facts about an active license (company limit, subsystems). */
	details: StatusDetail[];
	/** An explanatory line under the description (for example why details are not shown). */
	note?: string | undefined;
	refreshing: boolean;
	onRefresh: () => void;
	/** A failure to read the status, shown next to the panel. */
	error?: string;
};

type ToneStyle = {
	panel: string;
	title: string;
	icon: LucideIcon;
	iconWrap: string;
	value: string;
	shield: ShieldTone;
};

const toneStyles: Record<LicenseTone, ToneStyle> = {
	'danger-soft': {
		panel: 'border-lic-red-line bg-[linear-gradient(100deg,#fff3f2,var(--color-lic-red-soft))]',
		title: 'text-lic-red',
		icon: CircleX,
		iconWrap: 'bg-lic-red-soft text-lic-red',
		value: 'text-lic-red',
		shield: 'danger',
	},
	danger: {
		panel: 'border-lic-red-line bg-[linear-gradient(100deg,#fff3f2,var(--color-lic-red-soft))]',
		title: 'text-lic-red',
		icon: CircleX,
		iconWrap: 'bg-lic-red-soft text-lic-red',
		value: 'text-lic-red',
		shield: 'danger',
	},
	warning: {
		panel: 'border-lic-amber-line bg-[linear-gradient(100deg,#fffaf0,var(--color-lic-amber-soft))]',
		title: 'text-lic-amber',
		icon: TriangleAlert,
		iconWrap: 'bg-lic-amber-soft text-lic-amber',
		value: 'text-lic-amber',
		shield: 'warning',
	},
	success: {
		panel: 'border-lic-green-line bg-[linear-gradient(100deg,#f3fbf6,var(--color-lic-green-soft))]',
		title: 'text-lic-green',
		icon: CircleCheck,
		iconWrap: 'bg-lic-green-soft text-lic-green',
		value: 'text-lic-green',
		shield: 'success',
	},
	progress: {
		panel: 'border-lic-blue-line bg-[linear-gradient(100deg,#f5f9ff,var(--color-lic-blue-soft))]',
		title: 'text-lic-blue-deep',
		icon: LoaderCircle,
		iconWrap: 'bg-lic-blue-soft text-lic-blue',
		value: 'text-lic-blue-deep',
		shield: 'progress',
	},
};

function Tile({ icon: Icon, wrap, label, children, spin = false }: { icon: LucideIcon; wrap: string; label: string; children: React.ReactNode; spin?: boolean }) {
	return (
		<div className="flex min-w-0 flex-1 items-center gap-3 px-4 py-1">
			<span className={`flex size-10 shrink-0 items-center justify-center rounded-full ${wrap}`}>
				<Icon aria-hidden="true" className={`size-5 ${spin ? 'motion-safe:animate-spin' : ''}`} strokeWidth={2.2} />
			</span>
			<div className="min-w-0">
				<p className="text-xs text-sub">{label}</p>
				{children}
			</div>
		</div>
	);
}

/**
 * The status card of the activation page: the installation kind, the current license state with a
 * shield, and a summary strip (license state, activation state and a third fact) with a status
 * refresh button. State is always conveyed by an icon and text, never by colour alone.
 */
export function LicenseStatusPanel({ view, deploymentMode, third, details, note, refreshing, onRefresh, error }: LicenseStatusPanelProps) {
	const style = toneStyles[view.tone];
	const progress = view.tone === 'progress';
	const okTile = view.ok ? 'bg-lic-green-soft text-lic-green' : style.iconWrap;
	const okValue = view.ok ? 'text-lic-green' : style.value;
	const ActivationIcon = progress ? LoaderCircle : Power;

	return (
		<section aria-label="وضعیت مجوز" data-tone={view.tone} className="rounded-[1.75rem] border border-white bg-white/95 p-3 shadow-[0_12px_40px_rgb(8_52_130/0.12)]">
			<div className={`flex flex-col items-stretch gap-4 rounded-2xl border px-4 py-3 sm:flex-row sm:items-center sm:gap-0 sm:px-6 ${style.panel}`}>
				<div className="flex items-center gap-3 sm:w-64 sm:shrink-0 sm:border-e sm:border-lic-red-line/70 sm:pe-6">
					<span className="flex size-14 shrink-0 items-center justify-center rounded-2xl bg-lic-blue-soft text-lic-blue">
						<Monitor aria-hidden="true" className="size-8" strokeWidth={1.8} />
					</span>
					<div>
						<p className="text-lg font-extrabold text-title">وضعیت نصب</p>
						<p className="mt-1 inline-flex items-center gap-1.5 rounded-lg bg-lic-blue-soft px-3 py-1 text-sm font-semibold text-lic-blue-deep">
							<Building2 aria-hidden="true" className="size-4" />
							{deploymentLabel(deploymentMode)}
						</p>
					</div>
				</div>

				<div aria-live="polite" className="min-w-0 flex-1 sm:px-8">
					<h2 className={`text-[clamp(1.5rem,2.2vw,2rem)] font-extrabold leading-tight ${style.title}`}>{view.title}</h2>
					<p className="mt-2 text-sm leading-7 text-ink">{view.description}</p>
					{note ? <p className="mt-1 text-xs leading-6 text-sub">{note}</p> : null}
					{details.length > 0 ? (
						<dl className="mt-3 flex flex-wrap gap-2 text-xs">
							{details.map((detail) => (
								<div key={detail.label} className="rounded-lg bg-white/80 px-3 py-1.5 ring-1 ring-lic-green-line">
									<dt className="inline text-sub after:content-[':_']">{detail.label}</dt>
									<dd className="inline font-semibold text-ink">{detail.value}</dd>
								</div>
							))}
						</dl>
					) : null}
				</div>

				<StatusShield tone={style.shield} className="mx-auto h-24 w-auto shrink-0 sm:mx-0 sm:h-[6.5rem]" />
			</div>

			<div className="mt-3 flex flex-col gap-2 rounded-2xl border border-line bg-lic-zone/60 p-2 lg:flex-row lg:items-center">
				<div className="flex flex-1 flex-col divide-line sm:flex-row sm:divide-x sm:divide-x-reverse">
					<Tile icon={view.ok ? CircleCheck : CircleX} wrap={okTile} label="وضعیت مجوز">
						<p className={`font-bold ${okValue}`}>{view.licenseStatusLabel}</p>
					</Tile>
					<Tile icon={ActivationIcon} wrap={okTile} label="وضعیت فعال‌سازی" spin={progress}>
						<p className={`font-bold ${okValue}`}>{view.activationLabel}</p>
					</Tile>
					<Tile icon={Info} wrap="bg-lic-blue-soft text-lic-blue" label={third.label}>
						<p className="font-bold text-title">{third.ltr ? <bdi dir="ltr">{third.value}</bdi> : third.value}</p>
					</Tile>
				</div>
				<button
					type="button"
					onClick={onRefresh}
					disabled={refreshing}
					aria-busy={refreshing}
					className="inline-flex h-11 min-w-48 items-center justify-center gap-2 rounded-xl border-2 border-lic-blue bg-white px-5 text-base font-bold text-lic-blue transition-colors hover:bg-lic-blue-soft focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-lic-blue/30 disabled:cursor-not-allowed disabled:opacity-60"
				>
					<RefreshCw aria-hidden="true" className={`size-5 ${refreshing ? 'motion-safe:animate-spin' : ''}`} />
					به‌روزرسانی وضعیت
				</button>
			</div>
			{error ? (
				<p role="alert" className="mt-3 flex items-start gap-2 rounded-xl border border-lic-red-line bg-lic-red-soft px-4 py-3 text-sm font-medium text-lic-red">
					<TriangleAlert aria-hidden="true" className="mt-0.5 size-4 shrink-0" />
					{error}
				</p>
			) : null}
		</section>
	);
}
