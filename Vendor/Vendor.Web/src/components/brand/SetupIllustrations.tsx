import { FaranoLogoGlyph } from './FaranoBrandMark';

/**
 * Decorative vector artwork for the vendor first-run (bootstrap) welcome screen.
 * Everything is inline SVG drawn with the Faranou palette: no raster images, no
 * external assets, no runtime dependencies. All artwork is aria-hidden because it
 * carries no information that is not already present as text.
 */

/** Hero: management console (laptop with the Faranou mark) between a database and a security shield. */
export function SetupHeroIllustration() {
  return (
    <svg
      className="fn-welcome-hero-art"
      viewBox="0 0 640 210"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <linearGradient id="fnHeroGlow" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#dbe7f5" stopOpacity="0.9" />
          <stop offset="1" stopColor="#eef3f9" stopOpacity="0" />
        </linearGradient>
        <linearGradient id="fnHeroScreen" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#ffffff" />
          <stop offset="1" stopColor="#f1f5fb" />
        </linearGradient>
        <linearGradient id="fnHeroBase" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#d6e0ec" />
          <stop offset="1" stopColor="#aebdd0" />
        </linearGradient>
        <linearGradient id="fnHeroDb" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#6f8fbf" />
          <stop offset="0.55" stopColor="#9bb4d8" />
          <stop offset="1" stopColor="#6f8fbf" />
        </linearGradient>
        <linearGradient id="fnHeroShield" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#2c5f9e" />
          <stop offset="1" stopColor="#163554" />
        </linearGradient>
      </defs>

      {/* soft halo and orbit */}
      <ellipse cx="320" cy="112" rx="190" ry="96" fill="url(#fnHeroGlow)" />
      <path
        d="M150 150 C 190 40, 450 40, 490 150"
        fill="none"
        stroke="#c9d6e6"
        strokeWidth="1.2"
        strokeDasharray="3 6"
      />
      <circle cx="196" cy="74" r="3" fill="#b7c8de" />
      <circle cx="452" cy="70" r="2.5" fill="#d9b16a" />
      <circle cx="404" cy="40" r="2" fill="#b7c8de" />

      {/* leaves */}
      <g fill="#dde6f2">
        <path d="M100 196 C 70 160, 82 120, 118 104 C 128 140, 124 172, 100 196 Z" />
        <path d="M128 198 C 126 168, 146 146, 176 144 C 172 172, 156 192, 128 198 Z" opacity="0.8" />
        <path d="M540 196 C 570 160, 558 120, 522 104 C 512 140, 516 172, 540 196 Z" />
        <path d="M512 198 C 514 170, 496 150, 470 148 C 474 174, 488 192, 512 198 Z" opacity="0.8" />
      </g>
      <g stroke="#c6d3e4" strokeWidth="1.2" fill="none">
        <path d="M100 196 C 104 160, 110 130, 118 106" />
        <path d="M540 196 C 536 160, 530 130, 522 106" />
      </g>

      {/* ground line */}
      <path d="M60 198 H 580" stroke="#d5dfeb" strokeWidth="1.5" strokeLinecap="round" />

      {/* database stack */}
      <g transform="translate(196 104)">
        <ellipse cx="26" cy="86" rx="34" ry="7" fill="#c9d6e6" opacity="0.6" />
        {[54, 30, 6].map(y => (
          <g key={y}>
            <path
              d={`M0 ${y + 8} V ${y + 24} C 0 ${y + 31}, 52 ${y + 31}, 52 ${y + 24} V ${y + 8} Z`}
              fill="url(#fnHeroDb)"
            />
            <ellipse cx="26" cy={y + 8} rx="26" ry="7" fill="#c3d3ea" />
            <circle cx="42" cy={y + 18} r="1.8" fill="#e8c27a" />
          </g>
        ))}
      </g>

      {/* laptop */}
      <g transform="translate(250 40)">
        <rect x="0" y="0" width="140" height="102" rx="9" fill="#163554" />
        <rect x="7" y="7" width="126" height="86" rx="4" fill="url(#fnHeroScreen)" />
        <FaranoLogoGlyph x="51" y="20" width="38" height="46" />
        <rect x="22" y="78" width="40" height="4" rx="2" fill="#dbe4ef" />
        <rect x="68" y="78" width="50" height="4" rx="2" fill="#e9d3a8" />
        <path d="M-18 104 H 158 L 150 116 H -10 Z" fill="url(#fnHeroBase)" />
        <rect x="54" y="104" width="32" height="4" rx="2" fill="#9fb0c6" />
      </g>

      {/* security shield */}
      <g transform="translate(398 84)">
        <ellipse cx="30" cy="108" rx="30" ry="6" fill="#c9d6e6" opacity="0.6" />
        <path
          d="M30 0 L 58 10 V 44 C 58 70, 44 88, 30 96 C 16 88, 2 70, 2 44 V 10 Z"
          fill="url(#fnHeroShield)"
        />
        <path
          d="M30 8 L 51 16 V 44 C 51 64, 41 79, 30 86"
          fill="none"
          stroke="#ffffff"
          strokeOpacity="0.18"
          strokeWidth="3"
        />
        <path
          d="M18 48 L 27 57 L 44 38"
          fill="none"
          stroke="#ffffff"
          strokeWidth="6"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </g>
    </svg>
  );
}

type Tower = { x: number; w: number; h: number; tone: 0 | 1 | 2 };

const TOWERS: Tower[] = [
  { x: 0, w: 30, h: 58, tone: 2 },
  { x: 26, w: 34, h: 92, tone: 1 },
  { x: 56, w: 28, h: 70, tone: 2 },
  { x: 80, w: 38, h: 128, tone: 1 },
  { x: 114, w: 30, h: 86, tone: 2 },
  { x: 140, w: 42, h: 150, tone: 0 },
  { x: 178, w: 32, h: 104, tone: 1 },
  { x: 206, w: 48, h: 176, tone: 0 },
  { x: 250, w: 56, h: 206, tone: 0 },
  { x: 302, w: 40, h: 140, tone: 1 },
  { x: 338, w: 34, h: 100, tone: 2 },
  { x: 368, w: 46, h: 166, tone: 0 },
  { x: 410, w: 36, h: 118, tone: 1 },
  { x: 442, w: 30, h: 84, tone: 2 },
  { x: 468, w: 40, h: 132, tone: 1 },
  { x: 504, w: 30, h: 90, tone: 2 },
  { x: 530, w: 34, h: 64, tone: 2 },
];

const TOWER_FILL = ['url(#fnSkyTowerA)', 'url(#fnSkyTowerB)', 'url(#fnSkyTowerC)'] as const;

/** Deterministic pseudo-random lit-window pattern so the render is stable (no CLS, testable). */
function isLit(towerIndex: number, row: number, col: number): boolean {
  return (towerIndex * 7 + row * 3 + col * 5) % 4 !== 0;
}

/** Brand panel: an abstract enterprise skyline with a golden light trail (infrastructure + connectivity). */
export function EnterpriseSkylineGraphic() {
  const baseY = 230;
  return (
    <svg
      className="fn-welcome-skyline"
      viewBox="0 0 560 260"
      preserveAspectRatio="xMidYMax meet"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <linearGradient id="fnSkyTowerA" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#3a6fb0" />
          <stop offset="1" stopColor="#14335a" />
        </linearGradient>
        <linearGradient id="fnSkyTowerB" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#2b5a94" />
          <stop offset="1" stopColor="#102a4a" />
        </linearGradient>
        <linearGradient id="fnSkyTowerC" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#21497a" />
          <stop offset="1" stopColor="#0d2340" />
        </linearGradient>
        <linearGradient id="fnSkyTrail" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#e5b962" stopOpacity="0" />
          <stop offset="0.35" stopColor="#f3d491" />
          <stop offset="0.7" stopColor="#e5b962" />
          <stop offset="1" stopColor="#e5b962" stopOpacity="0.2" />
        </linearGradient>
        <radialGradient id="fnSkyGlow" cx="0.5" cy="1" r="0.7">
          <stop offset="0" stopColor="#3f7cc4" stopOpacity="0.45" />
          <stop offset="1" stopColor="#3f7cc4" stopOpacity="0" />
        </radialGradient>
      </defs>

      <rect x="0" y="40" width="560" height="220" fill="url(#fnSkyGlow)" />

      {TOWERS.map((tower, towerIndex) => {
        const top = baseY - tower.h;
        const cols = Math.max(2, Math.floor((tower.w - 8) / 8));
        const rows = Math.floor((tower.h - 18) / 11);
        const cellW = (tower.w - 8) / cols;
        return (
          <g key={tower.x}>
            <rect x={tower.x} y={top} width={tower.w} height={tower.h} fill={TOWER_FILL[tower.tone]} />
            <rect x={tower.x} y={top} width={tower.w} height="2" fill="#6f9bd3" opacity="0.55" />
            {Array.from({ length: rows }, (_, row) =>
              Array.from({ length: cols }, (_, col) =>
                isLit(towerIndex, row, col) ? (
                  <rect
                    key={`${row}-${col}`}
                    x={tower.x + 4 + col * cellW + 1}
                    y={top + 10 + row * 11}
                    width={Math.max(2, cellW - 3)}
                    height="5"
                    rx="0.6"
                    fill={(row + col + towerIndex) % 6 === 0 ? '#f0cf86' : '#9cc3f0'}
                    opacity={(row + col) % 3 === 0 ? 0.95 : 0.6}
                  />
                ) : null,
              ),
            )}
          </g>
        );
      })}

      {/* antenna on the tallest tower */}
      <path d="M278 24 V 8" stroke="#9cc3f0" strokeWidth="2" strokeLinecap="round" />
      <circle cx="278" cy="6" r="2.5" fill="#f0cf86" />

      {/* golden connectivity trail */}
      <path
        d="M-10 252 C 130 222, 260 248, 370 220 S 500 184, 570 172"
        fill="none"
        stroke="url(#fnSkyTrail)"
        strokeWidth="3"
        strokeLinecap="round"
      />
      <path
        d="M-10 258 C 150 236, 290 256, 400 232 S 520 202, 570 194"
        fill="none"
        stroke="url(#fnSkyTrail)"
        strokeWidth="1.2"
        strokeLinecap="round"
        opacity="0.7"
      />
      <rect x="0" y={baseY} width="560" height="30" fill="#0b1f38" opacity="0.55" />
    </svg>
  );
}

/** Curved, gold-edged seam between the brand panel and the setup area. Stretches to any height. */
export function BrandPanelSeam() {
  return (
    <svg
      className="fn-welcome-seam"
      viewBox="0 0 100 1000"
      preserveAspectRatio="none"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        {/* must match the vertical gradient of .fn-welcome-brand so the seam blends in */}
        <linearGradient id="fnSeamFill" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#13325a" />
          <stop offset="1" stopColor="#0a1f3d" />
        </linearGradient>
      </defs>
      <path d="M100 0 H 0 C 14 380, 44 760, 100 1000 Z" fill="url(#fnSeamFill)" />
      <path
        d="M0 0 C 14 380, 44 760, 100 1000"
        className="fn-welcome-seam-glow"
        vectorEffect="non-scaling-stroke"
      />
      <path
        d="M0 0 C 14 380, 44 760, 100 1000"
        className="fn-welcome-seam-gold"
        vectorEffect="non-scaling-stroke"
      />
      <path
        d="M12 0 C 26 390, 56 760, 100 960"
        className="fn-welcome-seam-light"
        vectorEffect="non-scaling-stroke"
      />
    </svg>
  );
}
