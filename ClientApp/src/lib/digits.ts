/** Persian (U+06F0–U+06F9) and Arabic-Indic (U+0660–U+0669) digits as ASCII; everything else is untouched. */
export function toAsciiDigits(text: string): string {
  return text.replace(/[\u06F0-\u06F9\u0660-\u0669]/g, (digit) => String(digit.charCodeAt(0) & 0xf));
}
