/** QR (byte mode, level M, versions 1–6) and Code 128 B, drawn locally: no library, no network. */

// Code 128 bar/space widths, symbols 0–106.
const bars = (
  '212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 123122 123221 223211 221132 ' +
  '221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 232121 111323 131123 131321 112313 132113 132311 211313 ' +
  '231113 231311 112133 112331 132131 113123 113321 133121 313121 211331 231131 213113 213311 213131 311123 311321 331121 312113 312311 332111 ' +
  '314111 221411 431111 111224 111422 121124 121421 141122 141221 112214 112412 122114 122411 142112 142211 241211 221114 413111 241112 134111 ' +
  '111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 214121 412121 111143 111341 131141 114113 114311 411113 411311 113141 ' +
  '114131 311141 411131 211412 211214 211232 2331112'
).split(' ');

/** Alternating bar and space widths, starting with a bar; null when the text is not printable ASCII. */
export function code128(text: string): number[] | null {
  if (!text || text.length > 48 || !/^[ -~]+$/.test(text)) return null;
  const values = [104, ...Array.from(text, (char) => char.charCodeAt(0) - 32)];
  const check = values.reduce((sum, value, index) => sum + value * Math.max(1, index), 0) % 103;
  return [...values, check, 106].flatMap((value) => Array.from(bars[value] ?? '', Number));
}

// Per version 1–6 at level M: error bytes per block, then blocks as data lengths.
const layout: readonly [number, number[]][] = [
  [10, [16]],
  [16, [28]],
  [26, [44]],
  [18, [32, 32]],
  [24, [43, 43]],
  [16, [27, 27, 27, 27]],
];

const exp: number[] = [];
const log: number[] = [];
for (let i = 0, x = 1; i < 255; i += 1) {
  exp[i] = x;
  log[x] = i;
  x <<= 1;
  if (x & 256) x ^= 0x11d;
}
const times = (a: number, b: number) => (a && b ? exp[(log[a]! + log[b]!) % 255]! : 0);

function errorBytes(data: number[], count: number): number[] {
  let generator = [1];
  for (let i = 0; i < count; i += 1) {
    const next = [...generator, 0];
    for (let j = 0; j < generator.length; j += 1) next[j + 1] = next[j + 1]! ^ times(generator[j]!, exp[i]!);
    generator = next;
  }
  const rest = new Array<number>(count).fill(0);
  for (const byte of data) {
    const factor = byte ^ rest.shift()!;
    rest.push(0);
    for (let i = 0; i < count; i += 1) rest[i] = rest[i]! ^ times(generator[i + 1]!, factor);
  }
  return rest;
}

/** The dark modules of the symbol, or null when the text does not fit version 6. */
export function qrCode(text: string): boolean[][] | null {
  const bytes = [...new TextEncoder().encode(text)];
  const version = layout.findIndex(([, blocks]) => bytes.length + 2 <= blocks.reduce((a, b) => a + b, 0)) + 1;
  if (!bytes.length || !version) return null;
  const [errorCount, blockSizes] = layout[version - 1]!;
  const capacity = blockSizes.reduce((a, b) => a + b, 0);

  const bits: number[] = [];
  const push = (value: number, length: number) => {
    for (let i = length - 1; i >= 0; i -= 1) bits.push((value >>> i) & 1);
  };
  push(4, 4);
  push(bytes.length, 8);
  for (const byte of bytes) push(byte, 8);
  push(0, Math.min(4, capacity * 8 - bits.length));
  while (bits.length % 8) bits.push(0);
  for (let pad = 0xec; bits.length < capacity * 8; pad ^= 0xec ^ 0x11) push(pad, 8);
  const data: number[] = [];
  for (let i = 0; i < bits.length; i += 8) data.push(Number.parseInt(bits.slice(i, i + 8).join(''), 2));

  let offset = 0;
  const blocks = blockSizes.map((length) => data.slice(offset, (offset += length)));
  const checks = blocks.map((block) => errorBytes(block, errorCount));
  const stream: number[] = [];
  for (let i = 0; i < Math.max(...blockSizes); i += 1) for (const block of blocks) if (i < block.length) stream.push(block[i]!);
  for (let i = 0; i < errorCount; i += 1) for (const block of checks) stream.push(block[i]!);

  const size = version * 4 + 17;
  const grid = Array.from({ length: size }, () => new Array<boolean>(size).fill(false));
  const used = Array.from({ length: size }, () => new Array<boolean>(size).fill(false));
  const set = (row: number, column: number, dark: boolean) => {
    grid[row]![column] = dark;
    used[row]![column] = true;
  };
  for (let i = 0; i < size; i += 1) {
    set(6, i, i % 2 === 0);
    set(i, 6, i % 2 === 0);
  }
  for (const [top, left] of [[0, 0], [0, size - 7], [size - 7, 0]] as const) {
    for (let r = -1; r <= 7; r += 1) {
      for (let c = -1; c <= 7; c += 1) {
        const ring = Math.max(Math.abs(r - 3), Math.abs(c - 3));
        if (top + r >= 0 && top + r < size && left + c >= 0 && left + c < size) set(top + r, left + c, ring !== 2 && ring !== 4);
      }
    }
  }
  if (version > 1) {
    const at = size - 7;
    for (let r = -2; r <= 2; r += 1) for (let c = -2; c <= 2; c += 1) set(at + r, at + c, Math.max(Math.abs(r), Math.abs(c)) !== 1);
  }

  // Level M with mask 0: the 15 format bits with their BCH check, written twice.
  const format = 0x5412;
  const bit = (i: number) => ((format >>> i) & 1) === 1;
  for (let i = 0; i < 15; i += 1) {
    set(i < 6 ? i : i < 8 ? i + 1 : size - 15 + i, 8, bit(i));
    set(8, i < 8 ? size - 1 - i : i < 9 ? 15 - i : 14 - i, bit(i));
  }
  set(size - 8, 8, true);

  let index = 0;
  let upward = true;
  for (let right = size - 1; right > 0; right -= 2) {
    if (right === 6) right -= 1;
    for (let step = 0; step < size; step += 1) {
      const row = upward ? size - 1 - step : step;
      for (const column of [right, right - 1]) {
        if (used[row]![column]) continue;
        const dark = (((stream[index >> 3] ?? 0) >>> (7 - (index & 7))) & 1) === 1;
        grid[row]![column] = dark !== ((row + column) % 2 === 0);
        index += 1;
      }
    }
    upward = !upward;
  }
  return grid;
}
