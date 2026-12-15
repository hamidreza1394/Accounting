import { Headset, ShieldCheck, Zap, type LucideIcon } from 'lucide-react';
import { SecurityShield } from './illustrations';

const features: { label: string; icon: LucideIcon }[] = [
	{ label: 'اعتبارسنجی خودکار', icon: ShieldCheck },
	{ label: 'فعال‌سازی سریع', icon: Zap },
	{ label: 'پشتیبانی مطمئن', icon: Headset },
];

/** The side card "امنیت و آرامش خاطر": the blue shield, a short reassurance and three product promises. */
export function SecurityAssuranceCard() {
	return (
		<aside aria-labelledby="license-security-title" className="relative overflow-hidden rounded-[1.75rem] border border-white bg-white/90 px-5 pb-5 pt-3 shadow-[0_12px_40px_rgb(8_52_130/0.12)]">
			<SecurityShield className="mx-auto h-36 w-auto" />
			<h2 id="license-security-title" className="mt-1 text-center text-xl font-extrabold text-title">امنیت و آرامش خاطر</h2>
			<p className="mt-2 text-center text-sm leading-6 text-sub">
				مجوز شما با امضای دیجیتال معتبر اعتبارسنجی شده و به‌صورت امن روی این نصب فعال می‌شود.
			</p>
			<ul className="mt-4 flex flex-col gap-2 rounded-2xl bg-lic-zone/80 p-2.5">
				{features.map(({ label, icon: Icon }) => (
					<li key={label} className="flex items-center gap-3 text-sm font-semibold text-ink">
						<span className="flex size-9 shrink-0 items-center justify-center rounded-full bg-lic-blue-soft text-lic-blue ring-1 ring-lic-blue-line/60">
							<Icon aria-hidden="true" className="size-5" strokeWidth={2.2} />
						</span>
						{label}
					</li>
				))}
			</ul>
		</aside>
	);
}
