import { FaranoLogoGlyph } from './FaranoBrandMark';

/**
 * Decorative vector artwork for the vendor public / authentication pages.
 * Inline SVG in the Faranou palette: no raster images, no external assets, no runtime
 * dependencies. Everything is aria-hidden; it carries no information beyond the page text.
 * Gradient/filter ids are prefixed per component so several artworks can share a page.
 */

/** Hero: management console (laptop with the Faranou mark) between a database and a security shield. */
export function SetupHeroIllustration() {
  return (
    <svg
      className="fn-welcome-hero-art"
      viewBox="0 0 640 220"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <radialGradient id="fnHeroHalo" cx="0.5" cy="1" r="0.62">
          <stop offset="0" stopColor="#dfe9f7" />
          <stop offset="0.7" stopColor="#e9f0fa" stopOpacity="0.7" />
          <stop offset="1" stopColor="#f3f6fd" stopOpacity="0" />
        </radialGradient>
        <linearGradient id="fnHeroFrame" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#2a5596" />
          <stop offset="1" stopColor="#173f78" />
        </linearGradient>
        <linearGradient id="fnHeroScreen" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor="#ffffff" />
          <stop offset="1" stopColor="#eef3fb" />
        </linearGradient>
        <linearGradient id="fnHeroBase" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#e3eaf4" />
          <stop offset="1" stopColor="#a9b9cf" />
        </linearGradient>
        <linearGradient id="fnHeroDbBody" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#7d9fd2" />
          <stop offset="0.45" stopColor="#c3d6f1" />
          <stop offset="1" stopColor="#7393c7" />
        </linearGradient>
        <linearGradient id="fnHeroDbTop" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor="#eef4fc" />
          <stop offset="1" stopColor="#c6d7ef" />
        </linearGradient>
        <linearGradient id="fnHeroShield" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#3d7bc8" />
          <stop offset="1" stopColor="#174684" />
        </linearGradient>
        <linearGradient id="fnHeroLeaf" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#e8eff9" />
          <stop offset="1" stopColor="#cfdcef" />
        </linearGradient>
        <linearGradient id="fnHeroGround" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#d3deec" stopOpacity="0" />
          <stop offset="0.2" stopColor="#d3deec" />
          <stop offset="0.8" stopColor="#d3deec" />
          <stop offset="1" stopColor="#d3deec" stopOpacity="0" />
        </linearGradient>
        <filter id="fnHeroSoft" x="-20%" y="-20%" width="140%" height="160%">
          <feGaussianBlur in="SourceAlpha" stdDeviation="5" />
          <feOffset dy="6" />
          <feComponentTransfer>
            <feFuncA type="linear" slope="0.16" />
          </feComponentTransfer>
          <feMerge>
            <feMergeNode />
            <feMergeNode in="SourceGraphic" />
          </feMerge>
        </filter>
      </defs>

      {/* halo + orbit arc */}
      <ellipse cx="320" cy="214" rx="230" ry="200" fill="url(#fnHeroHalo)" />
      <path d="M128 214 A 192 192 0 0 1 512 214" fill="none" stroke="#d6e1ef" strokeWidth="1.3" />
      <circle cx="171" cy="96" r="3" fill="#c6d5e9" />
      <circle cx="496" cy="92" r="2.6" fill="#c6d5e9" />
      <circle cx="420" cy="34" r="2" fill="#d9e3f0" />

      {/* floating leaves */}
      <path d="M402 46 C 410 30, 428 26, 436 30 C 432 44, 418 52, 402 46 Z" fill="#dde7f4" />
      <path d="M232 70 C 236 60, 246 56, 252 58 C 250 68, 242 72, 232 70 Z" fill="#e2eaf6" />

      {/* leaf clusters */}
      <g fill="url(#fnHeroLeaf)">
        <path d="M86 210 C 60 186, 52 150, 70 124 C 96 140, 110 178, 86 210 Z" />
        <path d="M106 212 C 104 178, 122 148, 152 138 C 160 170, 140 200, 106 212 Z" />
        <path d="M70 212 C 42 204, 26 186, 22 168 C 46 166, 66 184, 70 212 Z" />
        <path d="M554 210 C 580 186, 588 150, 570 124 C 544 140, 530 178, 554 210 Z" />
        <path d="M534 212 C 536 178, 518 148, 488 138 C 480 170, 500 200, 534 212 Z" />
        <path d="M570 212 C 598 204, 614 186, 618 168 C 594 166, 574 184, 570 212 Z" />
      </g>
      <g stroke="#c4d3e8" strokeWidth="1.1" fill="none" strokeLinecap="round">
        <path d="M86 210 C 80 182, 74 152, 70 126" />
        <path d="M106 212 C 116 186, 132 160, 150 140" />
        <path d="M554 210 C 560 182, 566 152, 570 126" />
        <path d="M534 212 C 524 186, 508 160, 490 140" />
      </g>

      <rect x="40" y="211" width="560" height="2" rx="1" fill="url(#fnHeroGround)" />

      {/* database stack */}
      <g transform="translate(168 104)" filter="url(#fnHeroSoft)">
        {[68, 40, 12].map(y => (
          <g key={y}>
            <path
              d={`M0 ${y} V ${y + 20} C 0 ${y + 29}, 60 ${y + 29}, 60 ${y + 20} V ${y} Z`}
              fill="url(#fnHeroDbBody)"
            />
            <ellipse cx="30" cy={y} rx="30" ry="9" fill="url(#fnHeroDbTop)" />
            <ellipse cx="30" cy={y} rx="30" ry="9" fill="none" stroke="#a9c0e2" strokeWidth="1" />
          </g>
        ))}
      </g>

      {/* laptop */}
      <g filter="url(#fnHeroSoft)">
        <rect x="226" y="30" width="188" height="132" rx="10" fill="url(#fnHeroFrame)" />
        <rect x="234" y="38" width="172" height="116" rx="4" fill="url(#fnHeroScreen)" />
        <FaranoLogoGlyph x="290" y="56" width="62" height="76" />
        <path d="M200 162 H 440 C 440 170, 432 176, 424 176 H 216 C 208 176, 200 170, 200 162 Z" fill="url(#fnHeroBase)" />
        <rect x="298" y="162" width="44" height="5" rx="2.5" fill="#97a8bf" />
      </g>

      {/* security shield */}
      <g transform="translate(424 82)" filter="url(#fnHeroSoft)">
        <path
          d="M36 0 L 70 12 V 50 C 70 80, 54 102, 36 112 C 18 102, 2 80, 2 50 V 12 Z"
          fill="url(#fnHeroShield)"
        />
        <path
          d="M36 9 L 62 18 V 50 C 62 74, 50 92, 36 101 C 22 92, 10 74, 10 50 V 18 Z"
          fill="none"
          stroke="#ffffff"
          strokeOpacity="0.22"
          strokeWidth="2"
        />
        <path
          d="M21 56 L 32 67 L 53 44"
          fill="none"
          stroke="#ffffff"
          strokeWidth="7"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </g>
    </svg>
  );
}

/* ---------------------------------------------------------------------------
 * Brand panel skyline
 * ------------------------------------------------------------------------- */

type Tower = {
  /** left edge of the lit front face */
  x: number;
  /** width of the front face */
  front: number;
  /** width of the shaded side face (drawn to the right of the front face) */
  side: number;
  top: number;
  /** window palette: warm (amber office light) or cool (blue glass) */
  warm: 'front' | 'side' | 'both' | 'none';
  antenna?: number;
};

const SKY_BASE = 250;

// Composition traced from the owner's visual reference (centre tower dominant, terraced sides).
const SKY_TOWERS: Tower[] = [
  { x: 36, front: 18, side: 10, top: 210, warm: 'none' },
  { x: 72, front: 24, side: 14, top: 188, warm: 'side' },
  { x: 116, front: 34, side: 22, top: 151, warm: 'side', antenna: 134 },
  { x: 172, front: 34, side: 28, top: 175, warm: 'both' },
  { x: 240, front: 50, side: 38, top: 108, warm: 'both', antenna: 79 },
  { x: 330, front: 26, side: 18, top: 166, warm: 'side' },
  { x: 350, front: 30, side: 28, top: 140, warm: 'side', antenna: 122 },
  { x: 414, front: 20, side: 14, top: 169, warm: 'side' },
];

const GHOST_TOWERS = [
  { x: 338, w: 36, top: 97 },
  { x: 186, w: 22, top: 134 },
  { x: 208, w: 30, top: 156 },
  { x: 446, w: 22, top: 182 },
];

function towerWindows(tower: Tower, face: 'front' | 'side', towerIndex: number) {
  const x0 = face === 'front' ? tower.x : tower.x + tower.front;
  const width = face === 'front' ? tower.front : tower.side;
  const warm = tower.warm === 'both' || tower.warm === face;
  const cols = Math.max(1, Math.floor((width - 6) / 8));
  const cellW = (width - 6) / cols;
  const rows = Math.floor((SKY_BASE - tower.top - 16) / 9.5);
  const out = [];
  for (let row = 0; row < rows; row += 1) {
    for (let col = 0; col < cols; col += 1) {
      // deterministic pattern: stable render, no layout shift, testable
      const seed = (towerIndex * 13 + row * 7 + col * 5 + (face === 'side' ? 3 : 0)) % 9;
      if (seed === 0 || seed === 4) continue;
      const bright = seed % 3 === 0;
      out.push(
        <rect
          key={`${face}-${row}-${col}`}
          x={x0 + 3 + col * cellW + 0.8}
          y={tower.top + 10 + row * 9.5}
          width={Math.max(1.6, cellW - 3)}
          height="3"
          rx="0.5"
          fill={warm ? (bright ? '#ffe2a0' : '#f3c46e') : bright ? '#cfe6ff' : '#86b4ea'}
          opacity={warm ? (bright ? 1 : 0.78) : bright ? 0.75 : 0.38}
        />,
      );
    }
  }
  return out;
}

/** Brand panel art: night skyline with lit offices and a golden light ribbon (infrastructure + connectivity). */
export function EnterpriseSkylineGraphic() {
  return (
    <svg
      className="fn-welcome-skyline"
      viewBox="0 0 600 300"
      preserveAspectRatio="xMaxYMax slice"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <linearGradient id="fnSkyFront" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#5d97df" />
          <stop offset="0.35" stopColor="#2f639f" />
          <stop offset="1" stopColor="#173966" />
        </linearGradient>
        <linearGradient id="fnSkySide" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#24497c" />
          <stop offset="1" stopColor="#0e2546" />
        </linearGradient>
        <linearGradient id="fnSkyGhost" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#6fa6ea" stopOpacity="0.35" />
          <stop offset="1" stopColor="#3b6fae" stopOpacity="0.06" />
        </linearGradient>
        <radialGradient id="fnSkyHaze" cx="0.45" cy="0.72" r="0.6">
          <stop offset="0" stopColor="#3f86d8" stopOpacity="0.45" />
          <stop offset="0.6" stopColor="#2b62a8" stopOpacity="0.12" />
          <stop offset="1" stopColor="#2b62a8" stopOpacity="0" />
        </radialGradient>
        <linearGradient id="fnSkyGround" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#123864" />
          <stop offset="1" stopColor="#0c2a4b" />
        </linearGradient>
        <linearGradient id="fnSkyRibbon" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#f6c56b" stopOpacity="0.15" />
          <stop offset="0.25" stopColor="#ffd88a" />
          <stop offset="0.55" stopColor="#ffbf55" />
          <stop offset="0.8" stopColor="#f7d79a" />
          <stop offset="1" stopColor="#f7d79a" stopOpacity="0.5" />
        </linearGradient>
        <linearGradient id="fnSkySilk" x1="0" y1="1" x2="0.4" y2="0">
          <stop offset="0" stopColor="#f3cf8f" stopOpacity="0.32" />
          <stop offset="1" stopColor="#f3cf8f" stopOpacity="0" />
        </linearGradient>
        <filter id="fnSkyGlow" x="-50%" y="-50%" width="200%" height="200%">
          <feGaussianBlur stdDeviation="3.2" />
        </filter>
        <filter id="fnSkyWin" x="-10%" y="-10%" width="120%" height="120%">
          <feGaussianBlur in="SourceGraphic" stdDeviation="1.3" result="blur" />
          <feMerge>
            <feMergeNode in="blur" />
            <feMergeNode in="SourceGraphic" />
          </feMerge>
        </filter>
        <linearGradient id="fnSkyBaseHaze" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#3f86d8" stopOpacity="0" />
          <stop offset="1" stopColor="#4a92e6" stopOpacity="0.42" />
        </linearGradient>
        <filter id="fnSkyBloom" x="-20%" y="-200%" width="140%" height="500%">
          <feGaussianBlur stdDeviation="6" />
        </filter>
      </defs>

      <rect x="0" y="40" width="600" height="260" fill="url(#fnSkyHaze)" />

      {GHOST_TOWERS.map(ghost => (
        <g key={ghost.x}>
          <rect
            x={ghost.x}
            y={ghost.top}
            width={ghost.w}
            height={SKY_BASE - ghost.top}
            fill="url(#fnSkyGhost)"
          />
          <rect x={ghost.x} y={ghost.top} width={ghost.w} height="1" fill="#9cc6f5" opacity="0.5" />
        </g>
      ))}

      {SKY_TOWERS.map((tower, index) => (
        <g key={tower.x}>
          <rect
            x={tower.x}
            y={tower.top}
            width={tower.front}
            height={SKY_BASE - tower.top}
            fill="url(#fnSkyFront)"
          />
          <rect
            x={tower.x + tower.front}
            y={tower.top + 2}
            width={tower.side}
            height={SKY_BASE - tower.top - 2}
            fill="url(#fnSkySide)"
          />
          <rect x={tower.x} y={tower.top} width={tower.front + tower.side} height="1.4" fill="#a9d0ff" opacity="0.8" />
          <rect
            x={tower.x - 2}
            y={tower.top - 3}
            width={tower.front + tower.side + 4}
            height="8"
            fill="#6fb2ff"
            opacity="0.55"
            filter="url(#fnSkyGlow)"
          />
          <g filter="url(#fnSkyWin)">
            {towerWindows(tower, 'front', index)}
            {towerWindows(tower, 'side', index)}
          </g>
          {/* rooftop beacon */}
          <circle cx={tower.x + tower.front} cy={tower.top} r="4" fill="#8cc4ff" filter="url(#fnSkyGlow)" />
          {tower.antenna !== undefined ? (
            <>
              <path
                d={`M${tower.x + tower.front} ${tower.top} V ${tower.antenna}`}
                stroke="#a9d0ff"
                strokeWidth="1.2"
              />
              <circle cx={tower.x + tower.front} cy={tower.antenna} r="5" fill="#9fd0ff" filter="url(#fnSkyGlow)" />
              <circle cx={tower.x + tower.front} cy={tower.antenna} r="1.4" fill="#ffffff" />
            </>
          ) : null}
        </g>
      ))}

      <rect x="0" y="150" width="600" height="100" fill="url(#fnSkyBaseHaze)" />

      {/* golden ribbon and silk band rising to the right; everything below it is panel navy */}
      <path
        d="M0 232 C 120 222, 230 212, 320 196 C 410 180, 470 160, 520 118 C 548 94, 572 76, 600 66 V 300 H 0 Z"
        fill="url(#fnSkyGround)"
      />
      <path
        d="M330 194 C 420 170, 476 150, 524 108 C 552 84, 578 66, 600 56 V 92 C 572 100, 548 116, 524 132 C 470 168, 410 186, 330 194 Z"
        fill="url(#fnSkySilk)"
      />
      <path
        d="M0 232 C 120 222, 230 212, 320 196 C 410 180, 470 160, 520 118 C 548 94, 572 76, 600 66"
        fill="none"
        stroke="#ffc35c"
        strokeWidth="14"
        opacity="0.7"
        filter="url(#fnSkyBloom)"
      />
      <path
        d="M0 232 C 120 222, 230 212, 320 196 C 410 180, 470 160, 520 118 C 548 94, 572 76, 600 66"
        fill="none"
        stroke="url(#fnSkyRibbon)"
        strokeWidth="3.2"
        strokeLinecap="round"
      />
      <path
        d="M0 240 C 140 230, 250 222, 340 206 C 430 190, 490 168, 540 132 C 566 112, 584 100, 600 94"
        fill="none"
        stroke="url(#fnSkyRibbon)"
        strokeWidth="1"
        opacity="0.55"
      />
    </svg>
  );
}

/* ---------------------------------------------------------------------------
 * Seam between the light stage and the navy brand panel
 * ------------------------------------------------------------------------- */

/** White edge (traced from the reference): bulges into the panel, deepest around mid-height. */
const SEAM_EDGE = 'M2 0 C 30 120, 80 300, 89 480 C 97 650, 72 860, 44 1000';
const SEAM_GOLD_OUTER = 'M17 0 C 44 120, 88 300, 93 480 C 100 650, 75 860, 47 1000';

/** Drawn inside the brand panel at its inline-end edge (left in RTL). Stretches to any height. */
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
        <linearGradient id="fnSeamGold" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#efd3a3" />
          <stop offset="0.12" stopColor="#f3c983" />
          <stop offset="0.45" stopColor="#d7a24f" />
          <stop offset="0.8" stopColor="#e5b56f" />
          <stop offset="1" stopColor="#efc88c" />
        </linearGradient>
        {/* matches the stage lighting (StageBackdrop) along the boundary */}
        <linearGradient id="fnSeamStage" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stopColor="#f7f9fd" />
          <stop offset="0.65" stopColor="#f3f6fd" />
        </linearGradient>
        <linearGradient id="fnSeamLight" x1="0" y1="0" x2="1" y2="0">
          <stop offset="0" stopColor="#ffffff" stopOpacity="0" />
          <stop offset="1" stopColor="#ffffff" stopOpacity="0.85" />
        </linearGradient>
      </defs>
      {/* light stage continues into the panel */}
      <path d={`${SEAM_EDGE} H 0 V 0 Z`} fill="url(#fnSeamStage)" />
      {/* soft parallel light bands on the light side */}
      <path
        d="M0 60 C 26 170, 66 330, 74 480 C 80 640, 60 840, 34 1000 H 0 Z"
        fill="url(#fnSeamLight)"
        opacity="0.55"
      />
      {/* gold band: thick at the top, tapering towards the bottom */}
      <path
        d={`${SEAM_EDGE} L 47 1000 C 75 860, 100 650, 93 480 C 88 300, 44 120, 17 0 Z`}
        fill="url(#fnSeamGold)"
      />
      <path d={SEAM_GOLD_OUTER} className="fn-welcome-seam-glow" vectorEffect="non-scaling-stroke" />
    </svg>
  );
}

/** Soft white swooshes and light on the stage side (matches the reference lighting). */
export function StageBackdrop() {
  return (
    <svg
      className="fn-vstage-backdrop"
      viewBox="0 0 1000 1000"
      preserveAspectRatio="none"
      xmlns="http://www.w3.org/2000/svg"
      aria-hidden="true"
      focusable="false"
    >
      <defs>
        <radialGradient id="fnStageLight" cx="0.55" cy="0.12" r="0.75">
          <stop offset="0" stopColor="#ffffff" stopOpacity="0.95" />
          <stop offset="1" stopColor="#ffffff" stopOpacity="0" />
        </radialGradient>
      </defs>
      <rect width="1000" height="1000" fill="url(#fnStageLight)" />
      {/* soft crescent swooshes; they never touch the right edge so the seam colour matches */}
      <path d="M430 0 C 640 120, 830 330, 930 620 C 860 360, 700 150, 560 0 Z" fill="#ffffff" opacity="0.7" />
      <path d="M610 0 C 760 110, 880 260, 960 420 C 900 250, 800 110, 700 0 Z" fill="#ffffff" opacity="0.55" />
      <path d="M0 720 C 240 660, 520 720, 760 1000 H 0 Z" fill="#ffffff" opacity="0.4" />
      <path d="M0 860 C 210 810, 420 860, 560 1000 H 0 Z" fill="#edf2fb" opacity="0.75" />
    </svg>
  );
}
