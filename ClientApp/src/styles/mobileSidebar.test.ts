import { describe, expect, it } from 'vitest';
// Vitest runs from the ClientApp folder. The project has no @types/node; the test only needs to read the stylesheet source.
// @ts-expect-error -- node:fs types are not installed
import { readFileSync } from 'node:fs';

const workingDirectory = (globalThis as unknown as { process: { cwd: () => string } }).process.cwd();
const read = (name: string): string => (readFileSync as (path: string, encoding: string) => string)(`${workingDirectory}/src/styles/${name}`, 'utf8');
const css: string = read('index.css');
const sidebarCss: string = read('sidebar.css');

// Windows checkouts may use CRLF. Match CSS whitespace rather than requiring LF-only source text.
const closedDrawerRule = css.match(/\.faranou-sidebar\s*\{\s*position:\s*fixed;[\s\S]*?\}/)?.[0] ?? '';
const openDrawerRule = css.match(/\.faranou-sidebar\.is-open\s*\{[^}]*\}/)?.[0] ?? '';

describe('mobile sidebar stylesheet', () => {
  it('hides the closed drawer from focus and assistive technology after the slide-out', () => {
    expect(closedDrawerRule).toContain('visibility: hidden');
    expect(closedDrawerRule).toMatch(/transition:\s*transform 180ms ease, visibility 0s linear 180ms/);
  });

  it('shows the open drawer immediately', () => {
    expect(openDrawerRule).toContain('visibility: visible');
    expect(openDrawerRule).toContain('transition-delay: 0s');
  });

  it('narrows to an icon rail only from tablet width up (the phone drawer is never a rail)', () => {
    const desktop = sidebarCss.slice(sidebarCss.indexOf('@media (min-width: 768px)'), sidebarCss.indexOf('@media (max-width: 767px)'));
    expect(desktop).toMatch(/\.faranou-sidebar--rail\s*\{\s*width:\s*92px/);
    expect(sidebarCss.replace(desktop, '')).not.toContain('faranou-sidebar--rail');
  });

  it('is a 252px frameless panel that never adds spacing to the frame itself', () => {
    const frame = sidebarCss.match(/\.faranou-sidebar\.faranou-sidebar--premium\s*\{[\s\S]*?\n\}/)?.[0] ?? '';
    expect(frame).toMatch(/\bwidth:\s*252px/);
    expect(frame).toMatch(/flex:\s*0 0 252px/);
    expect(frame).toMatch(/\n\s*border:\s*0;/);
    expect(frame).not.toMatch(/\n\s*(?:padding|margin)[^:]*:/);
    expect(frame).toContain('overflow: hidden');
  });

  it('scrolls only inside the menu, never the frame, and never sideways', () => {
    const nav = sidebarCss.match(/\.faranou-sidebar-nav\s*\{[^}]*\}/)?.[0] ?? '';
    expect(nav).toContain('overflow-y: auto');
    expect(nav).toContain('overflow-x: hidden');
    expect(nav).toContain('min-height: 0');
    const footer = sidebarCss.match(/\.faranou-sidebar--premium \.faranou-sidebar-footer\s*\{[^}]*\}/)?.[0] ?? '';
    expect(footer).toContain('flex: 0 0 auto');
  });

  it('gives the active item a start-edge bar, focus-visible outlines and logical spacing', () => {
    expect(sidebarCss).toMatch(/\.faranou-nav-active::before\s*\{[^}]*inset-inline-start:\s*0/);
    expect(sidebarCss).toMatch(/\.faranou-sidebar-nav :is\(a, button\):focus-visible/);
    expect(sidebarCss).not.toMatch(/(?:margin|padding|border)-(?:left|right)/);
    // The one physical property is the flyout position, measured from the real column edge.
    expect(sidebarCss.match(/(?:^|[\s;{])(?:left|right):/gm)).toHaveLength(1);
  });

  it('keeps the drawer narrower than the viewport on phones', () => {
    expect(sidebarCss).toMatch(/@media \(max-width: 767px\)\s*\{\s*\.faranou-sidebar\.faranou-sidebar--premium\s*\{[^}]*width:\s*min\(280px, 86vw\)/);
  });

  it('keeps gold for the hovered or focused row only', () => {
    const rules = sidebarCss.split('}').filter((rule) => rule.includes('var(--fs-hover)'));
    expect(rules.length).toBeGreaterThan(0);
    for (const rule of rules) expect(rule).toMatch(/:is\(:hover, :focus-visible\)/);
  });

  describe('outer frame', () => {
    const baseFrame = css.match(/\.faranou-sidebar\s*\{\s*\/\*[\s\S]*?\*\/\s*position:\s*sticky;[\s\S]*?\n\}/)?.[0] ?? '';

    it('stays fixed under the real header and ends at the bottom of the viewport while the menu scrolls', () => {
      expect(baseFrame).toMatch(/position:\s*sticky/);
      expect(baseFrame).toMatch(/top:\s*var\(--faranou-header-height, 92px\)/);
      expect(baseFrame).toMatch(/height:\s*calc\(100vh - var\(--faranou-header-height, 92px\)\)/);
      expect(baseFrame).toMatch(/height:\s*calc\(100dvh - var\(--faranou-header-height, 92px\)\)/);
      expect(baseFrame).toContain('overflow: hidden');
    });

    it('never hard-codes the header height for the sidebar, drawer or scrim (they follow the measured header)', () => {
      const sidebarOffsets = css.match(/(?:top|inset-block|inset-block-start|inset):\s*(?:\d+px)[^;]*;/g) ?? [];
      const hardCoded = sidebarOffsets.filter((declaration) => /^(?:top|inset-block|inset-block-start):\s*(?:76|92|128|150)px/.test(declaration));
      expect(hardCoded).toEqual([]);
      for (const heightFallback of ['92px', '76px', '128px', '150px']) {
        expect(css).toContain(`var(--faranou-header-height, ${heightFallback})`);
      }
    });
  });
});
