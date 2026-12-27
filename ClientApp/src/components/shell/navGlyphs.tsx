/**
 * آیکون‌های رنگی منوی کناری (طرح تأییدشده). SVG محلی و بدون وابستگی تازه؛
 * sprite یک بار در سایدبار رسم می‌شود و هر ردیف با `<use>` به آن ارجاع می‌دهد.
 */
export type NavGlyphName =
  | 'dash'
  | 'inv'
  | 'store'
  | 'wh'
  | 'base'
  | 'lists'
  | 'newstore'
  | 'newwh'
  | 'regions'
  | 'settings'
  | 'goods'
  | 'ship'
  | 'parties'
  | 'users'
  | 'pack'
  | 'cases'
  | 'proforma'
  | 'tset'
  | 'globe'
  | 'admin'
  | 'key'
  | 'org'
  | 'unit'
  | 'pos'
  | 'help';

export function NavGlyphSprite() {
  return (
    <svg width="0" height="0" className="faranou-glyph-sprite" aria-hidden="true" focusable="false">
      <defs>
        <linearGradient id="fn-gb" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0" stopColor="#5b9cf0"/>
        <stop offset="1" stopColor="#2460bf"/>
        </linearGradient>
        <linearGradient id="fn-gg" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0" stopColor="#4cc07a"/>
        <stop offset="1" stopColor="#17804a"/>
        </linearGradient>
        <linearGradient id="fn-gr" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0" stopColor="#f07070"/>
        <stop offset="1" stopColor="#bf3030"/>
        </linearGradient>
        <linearGradient id="fn-ga" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0" stopColor="#ffd45c"/>
        <stop offset="1" stopColor="#e59a0b"/>
        </linearGradient>
        <linearGradient id="fn-gs" x1="0" y1="0" x2="0" y2="1">
        <stop offset="0" stopColor="#93a4b8"/>
        <stop offset="1" stopColor="#52657a"/>
        </linearGradient>
        <symbol id="fn-ic-dash" viewBox="0 0 24 24">
        <rect x="2.500" y="3" width="8.500" height="11" rx="1.800" fill="url(#fn-gb)"/>
        <rect x="13" y="3" width="8.500" height="7" rx="1.800" fill="url(#fn-ga)"/>
        <rect x="13" y="12" width="8.500" height="9" rx="1.800" fill="url(#fn-gg)"/>
        <rect x="2.500" y="16" width="8.500" height="5" rx="1.800" fill="url(#fn-gr)"/>
        </symbol>
        <symbol id="fn-ic-inv" viewBox="0 0 24 24">
        <path d="M3.5 10h17v11h-17z" fill="url(#fn-gb)" stroke="#1b4a94" strokeWidth=".9"/>
        <path d="M1.8 10.6L12 3l10.2 7.6z" fill="url(#fn-gs)" stroke="#3a4b5e" strokeLinejoin="round"/>
        <rect x="6.5" y="12.5" width="11" height="8.5" fill="#eaf1fb"/>
        <rect x="7.5" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M9.5 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="12.2" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M14.2 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="9.8" y="12.8" width="3.8" height="3.8" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M11.700000000000001 12.8v1.71" stroke="#fff" strokeWidth="1.2"/>
        </symbol>
        <symbol id="fn-ic-store" viewBox="0 0 24 24">
        <path d="M3 9.5h18V21H3z" fill="#fff" stroke="#3a5f8f" strokeWidth="1.1"/>
        <path d="M2 10l2-6h16l2 6z" fill="url(#fn-gr)" stroke="#8f1f1f" strokeWidth=".9" strokeLinejoin="round"/>
        <path d="M5 14h14M5 18.5h14" stroke="#3a5f8f" strokeWidth="1.1"/>
        <rect x="6" y="10.8" width="3.2" height="3.2" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M7.6 10.8v1.4400000000000002" stroke="#fff" strokeWidth="1.2"/>
        <rect x="11" y="10.8" width="3.2" height="3.2" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M12.6 10.8v1.4400000000000002" stroke="#fff" strokeWidth="1.2"/>
        <rect x="8" y="15.2" width="3.3" height="3.3" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M9.65 15.2v1.4849999999999999" stroke="#fff" strokeWidth="1.2"/>
        </symbol>
        <symbol id="fn-ic-wh" viewBox="0 0 24 24">
        <path d="M3.5 10h17v11h-17z" fill="url(#fn-gb)" stroke="#1b4a94" strokeWidth=".9"/>
        <path d="M1.8 10.6L12 3l10.2 7.6z" fill="url(#fn-gs)" stroke="#3a4b5e" strokeLinejoin="round"/>
        <rect x="6.5" y="12.5" width="11" height="8.5" fill="#eaf1fb"/>
        <rect x="7.5" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M9.5 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="12.2" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M14.2 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="9.8" y="12.8" width="3.8" height="3.8" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M11.700000000000001 12.8v1.71" stroke="#fff" strokeWidth="1.2"/>
        </symbol>
        <symbol id="fn-ic-base" viewBox="0 0 24 24">
        <path d="M2.500 6.500h7l2 2.500h10v11.500h-19z" fill="#e59a0b"/>
        <path d="M2.500 10.500h19v10h-19z" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".9"/>
        <circle cx="16.500" cy="15.500" r="6" fill="url(#fn-gb)" stroke="#fff" strokeWidth="1.300"/>
        <path d="M16.500 15v3.500" stroke="#fff" strokeWidth="2" strokeLinecap="round"/>
        <circle cx="16.500" cy="12.400" r="1.200" fill="#fff"/>
        </symbol>
        <symbol id="fn-ic-lists" viewBox="0 0 24 24">
        <rect x="3" y="3" width="18" height="18" rx="2.500" fill="#fff" stroke="#3a5f8f" strokeWidth="1.100"/>
        <circle cx="7.200" cy="8" r="1.800" fill="url(#fn-gr)"/>
        <circle cx="7.200" cy="12.500" r="1.800" fill="url(#fn-ga)"/>
        <circle cx="7.200" cy="17" r="1.800" fill="url(#fn-gg)"/>
        <path d="M11 8h7M11 12.500h7M11 17h7" stroke="#2460bf" strokeWidth="1.800" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-newstore" viewBox="0 0 24 24">
        <path d="M3 9.5h18V21H3z" fill="#fff" stroke="#3a5f8f" strokeWidth="1.1"/>
        <path d="M2 10l2-6h16l2 6z" fill="url(#fn-gr)" stroke="#8f1f1f" strokeWidth=".9" strokeLinejoin="round"/>
        <path d="M5 14h14M5 18.5h14" stroke="#3a5f8f" strokeWidth="1.1"/>
        <rect x="6" y="10.8" width="3.2" height="3.2" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M7.6 10.8v1.4400000000000002" stroke="#fff" strokeWidth="1.2"/>
        <rect x="11" y="10.8" width="3.2" height="3.2" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M12.6 10.8v1.4400000000000002" stroke="#fff" strokeWidth="1.2"/>
        <rect x="8" y="15.2" width="3.3" height="3.3" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M9.65 15.2v1.4849999999999999" stroke="#fff" strokeWidth="1.2"/>
        <circle cx="17.5" cy="17.5" r="5.6" fill="url(#fn-gg)" stroke="#fff" strokeWidth="1.3"/>
        <path d="M17.5 14.6v5.8M14.6 17.5h5.8" stroke="#fff" strokeWidth="1.7" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-newwh" viewBox="0 0 24 24">
        <path d="M3.5 10h17v11h-17z" fill="url(#fn-gb)" stroke="#1b4a94" strokeWidth=".9"/>
        <path d="M1.8 10.6L12 3l10.2 7.6z" fill="url(#fn-gs)" stroke="#3a4b5e" strokeLinejoin="round"/>
        <rect x="6.5" y="12.5" width="11" height="8.5" fill="#eaf1fb"/>
        <rect x="7.5" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M9.5 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="12.2" y="16.5" width="4" height="4" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M14.2 16.5v1.8" stroke="#fff" strokeWidth="1.2"/>
        <rect x="9.8" y="12.8" width="3.8" height="3.8" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M11.700000000000001 12.8v1.71" stroke="#fff" strokeWidth="1.2"/>
        <circle cx="17.5" cy="17.5" r="5.6" fill="url(#fn-gg)" stroke="#fff" strokeWidth="1.3"/>
        <path d="M17.5 14.6v5.8M14.6 17.5h5.8" stroke="#fff" strokeWidth="1.7" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-regions" viewBox="0 0 24 24">
        <path d="M12 8v4M5.500 16v-4h13v4" fill="none" stroke="#52657a" strokeWidth="1.500"/>
        <rect x="8" y="2.500" width="8" height="6" rx="1.500" fill="url(#fn-gb)"/>
        <rect x="2" y="15" width="7" height="6.500" rx="1.500" fill="url(#fn-gg)"/>
        <rect x="15" y="15" width="7" height="6.500" rx="1.500" fill="url(#fn-ga)"/>
        </symbol>
        <symbol id="fn-ic-settings" viewBox="0 0 24 24">
        <rect x="2.500" y="3" width="19" height="18" rx="3" fill="url(#fn-gs)"/>
        <path d="M6 8h12M6 12.500h12M6 17h12" stroke="#fff" strokeWidth="1.600" strokeLinecap="round"/>
        <circle cx="9" cy="8" r="2.300" fill="url(#fn-ga)" stroke="#fff"/>
        <circle cx="15" cy="12.500" r="2.300" fill="url(#fn-gg)" stroke="#fff"/>
        <circle cx="10.500" cy="17" r="2.300" fill="url(#fn-gr)" stroke="#fff"/>
        </symbol>
        <symbol id="fn-ic-goods" viewBox="0 0 24 24">
        <rect x="7" y="2.5" width="9.5" height="9.5" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M11.75 2.5v4.275" stroke="#fff" strokeWidth="1.2"/>
        <rect x="2" y="12.5" width="9.5" height="9.5" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M6.75 12.5v4.275" stroke="#fff" strokeWidth="1.2"/>
        <rect x="12.5" y="12.5" width="9.5" height="9.5" rx=".8" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".8"/>
        <path d="M17.25 12.5v4.275" stroke="#fff" strokeWidth="1.2"/>
        </symbol>
        <symbol id="fn-ic-ship" viewBox="0 0 24 24">
        <path d="M6 11V6h12v5" fill="#fff" stroke="#3a5f8f"/>
        <rect x="8" y="3" width="5" height="4" fill="url(#fn-gr)"/>
        <path d="M3 12l9-3 9 3-2.500 7h-13z" fill="url(#fn-gb)" stroke="#1b4a94"/>
        <path d="M2 20.500q2.500 2 5 0t5 0t5 0t5 0" fill="none" stroke="#19a7b8" strokeWidth="1.800" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-parties" viewBox="0 0 24 24">
        <circle cx="16.5" cy="8" r="3.4" fill="url(#fn-gg)"/>
        <path d="M11 20c0-7.5 11-7.5 11 0z" fill="url(#fn-gg)"/>
        <circle cx="8.5" cy="8.5" r="4" fill="url(#fn-gb)" stroke="#fff"/>
        <path d="M2 21.5c0-9 13-9 13 0z" fill="url(#fn-gb)" stroke="#fff"/>
        </symbol>
        <symbol id="fn-ic-users" viewBox="0 0 24 24">
        <circle cx="16.5" cy="8" r="3.4" fill="url(#fn-gg)"/>
        <path d="M11 20c0-7.5 11-7.5 11 0z" fill="url(#fn-gg)"/>
        <circle cx="8.5" cy="8.5" r="4" fill="url(#fn-gb)" stroke="#fff"/>
        <path d="M2 21.5c0-9 13-9 13 0z" fill="url(#fn-gb)" stroke="#fff"/>
        </symbol>
        <symbol id="fn-ic-pack" viewBox="0 0 24 24">
        <path d="M3 7.5L12 3l9 4.5-9 4.5z" fill="#ffd978" stroke="#9a6204" strokeWidth=".9" strokeLinejoin="round"/>
        <path d="M3 7.5V17l9 4.500V12z" fill="url(#fn-ga)" stroke="#9a6204" strokeWidth=".9" strokeLinejoin="round"/>
        <path d="M21 7.500V17l-9 4.500V12z" fill="#d88c06" stroke="#9a6204" strokeWidth=".9" strokeLinejoin="round"/>
        <path d="M7.500 5.200l9 4.500v3.600" fill="none" stroke="#fff" strokeWidth="1.700"/>
        </symbol>
        <symbol id="fn-ic-cases" viewBox="0 0 24 24">
        <path d="M2.500 5h7l2 2.500h10V20h-19z" fill="#2460bf"/>
        <rect x="6" y="6" width="12" height="9" fill="#fff" stroke="#9fb0c4"/>
        <path d="M2.500 11h19v10h-19z" fill="url(#fn-gb)" stroke="#1b4a94" strokeWidth=".9"/>
        </symbol>
        <symbol id="fn-ic-proforma" viewBox="0 0 24 24">
        <path d="M5 2.5h9l5 5V21.5H5z" fill="#fff" stroke="#5f7590" strokeWidth="1.1"/>
        <path d="M14 2.5v5h5z" fill="#cfdbea" stroke="#5f7590" strokeLinejoin="round"/>
        <path d="M8 9h6M8 12.500h5" stroke="#9fb0c4" strokeWidth="1.300"/>
        <circle cx="16.500" cy="17" r="5.800" fill="url(#fn-ga)" stroke="#fff" strokeWidth="1.300"/>
        <path d="M16.500 14v6M18.200 15.200h-2.400a1.100 1.100 0 0 0 0 2.200h1.400a1.100 1.100 0 0 1 0 2.200h-2.500" stroke="#fff" strokeWidth="1.200" fill="none"/>
        </symbol>
        <symbol id="fn-ic-tset" viewBox="0 0 24 24">
        <path d="M5 2.5h9l5 5V21.5H5z" fill="#fff" stroke="#5f7590" strokeWidth="1.1"/>
        <path d="M14 2.5v5h5z" fill="#cfdbea" stroke="#5f7590" strokeLinejoin="round"/>
        <path d="M8 9h6M8 12.500h5" stroke="#9fb0c4" strokeWidth="1.300"/>
        <circle cx="17.5" cy="17.5" r="5.6" fill="url(#fn-gs)" stroke="#fff" strokeWidth="1.3"/>
        <path d="M17.5 15v5M15 17.5h5M15.8 15.8l3.4 3.4M19.2 15.8l-3.4 3.4" stroke="#fff" strokeWidth="1.7" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-globe" viewBox="0 0 24 24">
        <circle cx="12" cy="12" r="9.500" fill="url(#fn-gb)" stroke="#1b4a94"/>
        <path d="M2.500 12h19M12 2.500c-6 5-6 14 0 19c6-5 6-14 0-19" fill="none" stroke="#fff" strokeWidth="1.300"/>
        </symbol>
        <symbol id="fn-ic-admin" viewBox="0 0 24 24">
        <path d="M12 2l9 3.500v6c0 5.500-4 9-9 10.500c-5-1.500-9-5-9-10.500v-6z" fill="url(#fn-gb)" stroke="#1b4a94"/>
        <path d="M7.500 12l3.200 3.200L17 9" fill="none" stroke="#fff" strokeWidth="2.500" strokeLinecap="round" strokeLinejoin="round"/>
        </symbol>
        <symbol id="fn-ic-key" viewBox="0 0 24 24">
        <circle cx="8" cy="9" r="6" fill="url(#fn-ga)" stroke="#9a6204"/>
        <circle cx="7" cy="8" r="2" fill="#fff"/>
        <path d="M12 13l8.500 8.500h-4v-2.500H14v-2.500h-2.500z" fill="url(#fn-ga)" stroke="#9a6204" strokeLinejoin="round"/>
        </symbol>
        <symbol id="fn-ic-org" viewBox="0 0 24 24">
        <path d="M12 9v4M5 16v-3h14v3M12 13v3" fill="none" stroke="#52657a" strokeWidth="1.400"/>
        <circle cx="12" cy="5.500" r="3.500" fill="url(#fn-gr)"/>
        <circle cx="5" cy="19" r="3" fill="url(#fn-gb)"/>
        <circle cx="12" cy="19" r="3" fill="url(#fn-gg)"/>
        <circle cx="19" cy="19" r="3" fill="url(#fn-ga)"/>
        </symbol>
        <symbol id="fn-ic-unit" viewBox="0 0 24 24">
        <rect x="4" y="3" width="16" height="19" rx="1.500" fill="url(#fn-gs)"/>
        <path d="M7.500 7h3M13.500 7h3M7.500 11h3M13.500 11h3M7.500 15h3M13.500 15h3" stroke="#fff" strokeWidth="2"/>
        <rect x="10" y="17.500" width="4" height="4.500" fill="url(#fn-ga)"/>
        </symbol>
        <symbol id="fn-ic-pos" viewBox="0 0 24 24">
        <rect x="3" y="5" width="18" height="16" rx="2.500" fill="#fff" stroke="#3a5f8f"/>
        <rect x="9" y="2.500" width="6" height="5" rx="1" fill="url(#fn-gs)"/>
        <circle cx="9" cy="12.500" r="2.500" fill="url(#fn-gb)"/>
        <path d="M5.500 18.500c0-4.500 7-4.500 7 0z" fill="url(#fn-gb)"/>
        <path d="M14 12h4.500M14 16h4.500" stroke="#e59a0b" strokeWidth="1.800" strokeLinecap="round"/>
        </symbol>
        <symbol id="fn-ic-help" viewBox="0 0 24 24">
        <circle cx="12" cy="12" r="10" fill="url(#fn-gb)" stroke="#1b4a94"/>
        <path d="M9 9.300a3 3 0 1 1 4.300 2.700c-.9.500-1.300 1-1.300 2.200" fill="none" stroke="#fff" strokeWidth="2.400" strokeLinecap="round"/>
        <circle cx="12" cy="17.800" r="1.400" fill="#fff"/>
        </symbol>
      </defs>
    </svg>
  );
}

export function NavGlyph({ name, size }: { name: NavGlyphName; size: number }) {
  return (
    <svg width={size} height={size} data-glyph={name} focusable="false">
      <use href={`#fn-ic-${name}`} />
    </svg>
  );
}
