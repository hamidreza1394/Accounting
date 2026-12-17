import { useId } from 'react';

/**
 * Decorative artwork of the license activation page, drawn as inline SVG (no network, no image
 * files): the status shields, the blue "security" shield with its golden orbit and the ribbons
 * around the page. Everything is hidden from assistive technology: the text next to it carries
 * the meaning.
 */

export type ShieldTone = 'danger' | 'success' | 'warning' | 'progress';

const shieldPalette: Record<ShieldTone, { from: string; to: string; rim: string; badge: string }> = {
	danger: { from: 'var(--color-lic-red-bright)', to: 'var(--color-lic-red)', rim: 'var(--color-lic-red-rim)', badge: 'var(--color-lic-red)' },
	success: { from: 'var(--color-lic-green-bright)', to: 'var(--color-lic-green)', rim: 'var(--color-lic-green-rim)', badge: 'var(--color-lic-green)' },
	warning: { from: 'var(--color-lic-gold-bright)', to: 'var(--color-lic-amber-deep)', rim: 'var(--color-lic-amber-rim)', badge: 'var(--color-lic-amber-deep)' },
	progress: { from: 'var(--color-lic-blue-bright)', to: 'var(--color-lic-blue)', rim: 'var(--color-lic-blue-rim)', badge: 'var(--color-lic-blue)' },
};

const shieldPath = 'M60 5 L106 22 V60 C106 92 86 112 60 125 C34 112 14 92 14 60 V22 Z';

/** The status shield of the status panel: a lock when there is no valid license, a check when active. */
export function StatusShield({ tone, className }: { tone: ShieldTone; className?: string }) {
	const id = useId();
	const palette = shieldPalette[tone];
	return (
		<svg viewBox="0 0 130 140" className={className} aria-hidden="true" focusable="false">
			<defs>
				<linearGradient id={`${id}-body`} x1="0" y1="0" x2="0" y2="1">
					<stop offset="0" stopColor={palette.from} />
					<stop offset="1" stopColor={palette.to} />
				</linearGradient>
				<linearGradient id={`${id}-shine`} x1="0" y1="0" x2="1" y2="1">
					<stop offset="0" stopColor="white" stopOpacity="0.55" />
					<stop offset="0.5" stopColor="white" stopOpacity="0" />
				</linearGradient>
				<filter id={`${id}-shadow`} x="-20%" y="-10%" width="140%" height="140%">
					<feDropShadow dx="0" dy="5" stdDeviation="4" floodColor={palette.to} floodOpacity="0.35" />
				</filter>
			</defs>
			<g filter={`url(#${id}-shadow)`}>
				<path d={shieldPath} fill={`url(#${id}-body)`} stroke={palette.rim} strokeWidth="3" strokeLinejoin="round" />
				<path d={shieldPath} fill={`url(#${id}-shine)`} />
			</g>
			{tone === 'success' ? (
				<path d="M38 64 L54 80 L84 46" fill="none" stroke="white" strokeWidth="11" strokeLinecap="round" strokeLinejoin="round" />
			) : tone === 'progress' ? (
				<g fill="none" stroke="white" strokeWidth="9" strokeLinecap="round">
					<circle cx="60" cy="62" r="22" strokeOpacity="0.35" />
					<path d="M60 40 A22 22 0 0 1 82 62" />
				</g>
			) : (
				<g>
					<path d="M46 60 V52 A14 14 0 0 1 74 52 V60" fill="none" stroke="white" strokeWidth="7" strokeLinecap="round" />
					<rect x="38" y="58" width="44" height="34" rx="7" fill="white" />
					<circle cx="60" cy="71" r="5" fill={palette.badge} />
					<rect x="57.5" y="73" width="5" height="11" rx="2.5" fill={palette.badge} />
				</g>
			)}
			{tone === 'danger' || tone === 'warning' ? (
				<g>
					<circle cx="104" cy="104" r="19" fill={palette.badge} stroke="white" strokeWidth="4" />
					<rect x="101" y="92" width="6" height="14" rx="3" fill="white" />
					<circle cx="104" cy="113" r="3.4" fill="white" />
				</g>
			) : null}
		</svg>
	);
}

/** The large blue shield of the "security and peace of mind" card, with its golden orbit rings. */
export function SecurityShield({ className }: { className?: string }) {
	const id = useId();
	return (
		<svg viewBox="0 0 240 200" className={className} aria-hidden="true" focusable="false">
			<defs>
				<linearGradient id={`${id}-body`} x1="0" y1="0" x2="0" y2="1">
					<stop offset="0" stopColor="var(--color-lic-sky)" />
					<stop offset="0.55" stopColor="var(--color-lic-blue-mid)" />
					<stop offset="1" stopColor="var(--color-lic-blue-dark)" />
				</linearGradient>
				<linearGradient id={`${id}-shine`} x1="0" y1="0" x2="1" y2="1">
					<stop offset="0" stopColor="white" stopOpacity="0.6" />
					<stop offset="0.45" stopColor="white" stopOpacity="0" />
				</linearGradient>
				<linearGradient id={`${id}-gold`} x1="0" y1="0" x2="1" y2="0">
					<stop offset="0" stopColor="var(--color-lic-gold-light)" stopOpacity="0.2" />
					<stop offset="0.5" stopColor="var(--color-lic-gold-light)" />
					<stop offset="1" stopColor="var(--color-lic-gold-deep)" stopOpacity="0.4" />
				</linearGradient>
				<radialGradient id={`${id}-glow`} cx="0.5" cy="0.5" r="0.5">
					<stop offset="0" stopColor="var(--color-lic-sky-soft)" stopOpacity="0.7" />
					<stop offset="1" stopColor="var(--color-lic-sky-soft)" stopOpacity="0" />
				</radialGradient>
				<filter id={`${id}-shadow`} x="-20%" y="-10%" width="140%" height="140%">
					<feDropShadow dx="0" dy="8" stdDeviation="6" floodColor="var(--color-lic-blue-dark)" floodOpacity="0.4" />
				</filter>
			</defs>
			<ellipse cx="120" cy="100" rx="105" ry="92" fill={`url(#${id}-glow)`} />
			<ellipse cx="120" cy="108" rx="100" ry="30" fill="none" stroke={`url(#${id}-gold)`} strokeWidth="3.5" transform="rotate(-14 120 108)" />
			<g filter={`url(#${id}-shadow)`}>
				<path d="M120 18 L180 40 V98 C180 138 154 164 120 180 C86 164 60 138 60 98 V40 Z" fill={`url(#${id}-body)`} stroke="var(--color-lic-sky-rim)" strokeWidth="3" strokeLinejoin="round" />
				<path d="M120 18 L180 40 V98 C180 138 154 164 120 180 C86 164 60 138 60 98 V40 Z" fill={`url(#${id}-shine)`} />
			</g>
			<path d="M92 98 L112 118 L150 72" fill="none" stroke="black" strokeOpacity="0.18" strokeWidth="15" strokeLinecap="round" strokeLinejoin="round" transform="translate(0 4)" />
			<path d="M92 98 L112 118 L150 72" fill="none" stroke="white" strokeWidth="14" strokeLinecap="round" strokeLinejoin="round" />
			<path d="M20 112 A100 30 0 0 0 220 96" fill="none" stroke={`url(#${id}-gold)`} strokeWidth="3.5" transform="rotate(-14 120 108)" />
			<circle cx="196" cy="62" r="3.5" fill="var(--color-lic-gold-light)" />
			<circle cx="34" cy="132" r="2.5" fill="var(--color-lic-gold-light)" />
		</svg>
	);
}

/** The navy and golden ribbons at the top-left corner, under the header (a fixed, physical composition). */
export function TopRibbon({ className }: { className?: string }) {
	const id = useId();
	return (
		<svg viewBox="0 0 520 300" className={className} preserveAspectRatio="xMinYMin slice" aria-hidden="true" focusable="false">
			<defs>
				<linearGradient id={`${id}-navy`} x1="0" y1="0" x2="1" y2="1">
					<stop offset="0" stopColor="var(--color-lic-blue-ribbon)" />
					<stop offset="1" stopColor="var(--color-lic-navy)" />
				</linearGradient>
				<linearGradient id={`${id}-blue`} x1="0" y1="1" x2="1" y2="0">
					<stop offset="0" stopColor="var(--color-lic-blue-vivid)" />
					<stop offset="1" stopColor="var(--color-lic-blue-bright)" />
				</linearGradient>
				<linearGradient id={`${id}-gold`} x1="0" y1="1" x2="1" y2="0">
					<stop offset="0" stopColor="var(--color-lic-gold-deep)" />
					<stop offset="0.6" stopColor="var(--color-lic-gold-pale)" />
					<stop offset="1" stopColor="var(--color-lic-gold-warm)" />
				</linearGradient>
			</defs>
			<path d="M0 0 H470 C340 18 160 70 0 175 Z" fill={`url(#${id}-navy)`} />
			<path d="M0 150 C130 52 290 4 470 0 C300 40 150 98 0 205 Z" fill={`url(#${id}-blue)`} opacity="0.9" />
			<path d="M0 205 C150 98 300 40 470 0 L470 9 C316 50 166 112 0 236 Z" fill={`url(#${id}-gold)`} />
			<path d="M0 232 C160 118 316 56 470 14" fill="none" stroke="white" strokeOpacity="0.55" strokeWidth="2" />
		</svg>
	);
}

/** The navy and golden swoosh at the bottom-left corner behind the side card. */
export function BottomSwoosh({ className }: { className?: string }) {
	const id = useId();
	return (
		<svg viewBox="0 0 420 260" className={className} preserveAspectRatio="xMinYMax slice" aria-hidden="true" focusable="false">
			<defs>
				<linearGradient id={`${id}-navy`} x1="0" y1="0" x2="1" y2="1">
					<stop offset="0" stopColor="var(--color-lic-blue)" />
					<stop offset="1" stopColor="var(--color-lic-navy)" />
				</linearGradient>
				<linearGradient id={`${id}-gold`} x1="0" y1="0" x2="1" y2="1">
					<stop offset="0" stopColor="var(--color-lic-gold-pale)" />
					<stop offset="1" stopColor="var(--color-lic-gold-deep)" />
				</linearGradient>
			</defs>
			<path d="M0 60 C90 120 180 200 330 260 H0 Z" fill={`url(#${id}-navy)`} />
			<path d="M0 36 C100 100 200 186 360 260 L330 260 C180 200 90 120 0 60 Z" fill={`url(#${id}-gold)`} />
			<path d="M0 84 C80 138 170 214 290 260" fill="none" stroke="white" strokeOpacity="0.35" strokeWidth="2" />
		</svg>
	);
}

/** The pale blue waves at the right edge of the page. */
export function SideWave({ className }: { className?: string }) {
	const id = useId();
	return (
		<svg viewBox="0 0 400 700" className={className} preserveAspectRatio="xMaxYMin slice" aria-hidden="true" focusable="false">
			<defs>
				<linearGradient id={`${id}-wave`} x1="1" y1="0" x2="0" y2="1">
					<stop offset="0" stopColor="var(--color-lic-wave)" />
					<stop offset="1" stopColor="var(--color-lic-wave-soft)" />
				</linearGradient>
			</defs>
			<path d="M400 0 C330 120 250 220 120 330 C60 380 20 450 0 540 V700 H400 Z" fill={`url(#${id}-wave)`} opacity="0.75" />
			<path d="M400 120 C340 230 260 320 140 420 C90 462 50 520 30 600 V700 H400 Z" fill="white" opacity="0.6" />
		</svg>
	);
}
