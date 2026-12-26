import { useRef, type KeyboardEvent, type ReactNode } from 'react';
import { ChevronLeft, type LucideIcon } from 'lucide-react';
import { Link } from '@/lib/router';
import { NavGlyph, type NavGlyphName } from './navGlyphs';
import { useFlyoutPosition } from './useFlyoutPosition';

function isActivePath(pathname: string, to: string): boolean {
  if (to === '/') return pathname === '/';
  return pathname === to || pathname.startsWith(`${to}/`);
}

export type NestedNavLeaf = {
  label: string;
  icon: LucideIcon;
  /** Coloured menu icon; `icon` stays the fallback for entries without one. */
  glyph?: NavGlyphName;
  to?: string;
  /** Consecutive leaves with the same section name form one collapsible section. */
  section?: string;
  sectionIcon?: LucideIcon;
  sectionGlyph?: NavGlyphName;
  /** A second fold inside a section; consecutive leaves with the same name share it. */
  subsection?: string;
  subsectionIcon?: LucideIcon;
  subsectionGlyph?: NavGlyphName;
  /** Kept for compatibility with menu data authored before the D-173 flyout redesign: every fold opens on demand, so this flag is informational only. */
  sectionFolded?: boolean;
  subsectionFolded?: boolean;
};

/** Sub-menu icon: one uniform size and tile (no per-item tile colour). */
export function SubNavIcon({ icon: Icon, glyph }: { icon?: LucideIcon | undefined; glyph?: NavGlyphName | undefined }) {
  return (
    <span className="faranou-nav-icon faranou-nav-icon--sub" aria-hidden="true">
      {glyph ? <NavGlyph name={glyph} size={22} /> : Icon ? <Icon size={15} strokeWidth={2} /> : null}
    </span>
  );
}

function SubLink({ leaf, active, onNavigate }: { leaf: NestedNavLeaf & { to: string }; active: boolean; onNavigate: () => void }) {
  return (
    <Link
      to={leaf.to}
      onClick={onNavigate}
      aria-current={active ? 'page' : undefined}
      className={'faranou-nav-leaf faranou-nav-leaf--sub ' + (active ? 'faranou-nav-active' : 'faranou-nav-link')}
    >
      <SubNavIcon icon={leaf.icon} glyph={leaf.glyph} />
      <span className="min-w-0 flex-1 whitespace-normal leading-snug">{leaf.label}</span>
    </Link>
  );
}

type Block = { section?: string; icon?: LucideIcon; glyph?: NavGlyphName; leaves: NestedNavLeaf[] };

/** Splits the leaves into plain leaves and runs of leaves sharing a section name. */
function toBlocks(leaves: readonly NestedNavLeaf[]): Block[] {
  const blocks: Block[] = [];
  for (const leaf of leaves) {
    const last = blocks[blocks.length - 1];
    if (leaf.section && last?.section === leaf.section) {
      last.leaves.push(leaf);
    } else {
      blocks.push(leaf.section ? { section: leaf.section, leaves: [leaf] } : { leaves: [leaf] });
    }
    // Any leaf of the section may carry its icon (the first ones can be hidden by permissions).
    const block = blocks[blocks.length - 1]!;
    if (!block.icon && leaf.sectionIcon) block.icon = leaf.sectionIcon;
    if (!block.glyph && leaf.sectionGlyph) block.glyph = leaf.sectionGlyph;
  }
  return blocks;
}

function NavFold({
  id,
  name,
  icon,
  glyph,
  open,
  active,
  onToggle,
  onClose,
  children,
}: {
  id: string;
  name: string;
  icon: LucideIcon | undefined;
  glyph: NavGlyphName | undefined;
  open: boolean;
  active: boolean;
  onToggle: () => void;
  onClose: () => void;
  children: ReactNode;
}) {
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLUListElement>(null);
  useFlyoutPosition(open, trigger, panel);

  // Escape closes the deepest open flyout only and hands focus back to its button.
  const onKeyDown = (event: KeyboardEvent) => {
    if (!open || event.key !== 'Escape') return;
    event.stopPropagation();
    onClose();
    trigger.current?.focus();
  };

  return (
    <li className="faranou-nav-section-item" onKeyDown={onKeyDown}>
      <button
        ref={trigger}
        type="button"
        className={'faranou-nav-section-toggle' + (open ? ' is-open' : '')}
        aria-expanded={open}
        aria-controls={id}
        onClick={onToggle}
      >
        <SubNavIcon icon={icon} glyph={glyph} />
        <span className="min-w-0 flex-1 text-start">{name}</span>
        {active && !open ? <span className="faranou-nav-group-dot" aria-hidden="true" /> : null}
        <ChevronLeft size={15} className="faranou-nav-chevron faranou-nav-chevron--side" aria-hidden="true" />
      </button>
      {open ? (
        <ul ref={panel} id={id} className="faranou-nav-leaf-list faranou-flyout" aria-label={name}>
          <li className="faranou-flyout-head" aria-hidden="true">
            <SubNavIcon icon={icon} glyph={glyph} />
            <span>{name}</span>
          </li>
          {children}
        </ul>
      ) : null}
    </li>
  );
}

/**
 * Renders the leaves of a sidebar group. A section (e.g. «ساختار سازمانی») and a subsection inside it
 * open as flyouts BESIDE the menu; on the phone drawer the same lists stay inline. The open chain is
 * owned by the sidebar (`path`), so only one flyout column per level exists at a time.
 */
export function NestedNavSections({
  groupLabel,
  leaves,
  pathname,
  path,
  onPathChange,
  onNavigate,
  DisabledLeaf,
}: {
  groupLabel: string;
  leaves: readonly NestedNavLeaf[];
  pathname: string;
  /** Keys of the open folds, outermost first. */
  path: readonly string[];
  onPathChange: (next: string[]) => void;
  onNavigate: () => void;
  DisabledLeaf: (props: { leaf: NestedNavLeaf; nested?: boolean }) => ReactNode;
}) {
  // Only the most specific route is highlighted: «…/new» must not also light up the list it lives under.
  const activeTo = leaves
    .flatMap((leaf) => (leaf.to !== undefined && isActivePath(pathname, leaf.to) ? [leaf.to] : []))
    .sort((a, b) => b.length - a.length)[0];

  const renderLeaf = (leaf: NestedNavLeaf) =>
    leaf.to ? (
      <li key={leaf.label}>
        <SubLink leaf={{ ...leaf, to: leaf.to }} active={leaf.to === activeTo} onNavigate={onNavigate} />
      </li>
    ) : (
      <li key={leaf.label}>{DisabledLeaf({ leaf, nested: true })}</li>
    );

  const renderFold = (
    depth: number,
    key: string,
    name: string,
    icon: LucideIcon | undefined,
    glyph: NavGlyphName | undefined,
    inside: NestedNavLeaf[],
    content: () => ReactNode,
  ) => {
    if (inside.every((leaf) => leaf.to === undefined)) {
      return (
        <li key={key} className="faranou-nav-section-item">
          <div aria-disabled="true" className="faranou-nav-disabled faranou-nav-leaf faranou-nav-leaf--sub">
            <SubNavIcon icon={icon} glyph={glyph} />
            <span className="min-w-0 flex-1 text-start">{name}</span>
            <span className="faranou-nav-soon-badge">به‌زودی</span>
          </div>
        </li>
      );
    }
    const open = path[depth] === key;
    const close = () => onPathChange(path.slice(0, depth));
    return (
      <NavFold
        key={key}
        id={`nav-section-${key.replace(/[^\w؀-ۿ]+/g, '-')}`}
        name={name}
        icon={icon}
        glyph={glyph}
        open={open}
        active={inside.some((leaf) => leaf.to !== undefined && leaf.to === activeTo)}
        onToggle={() => (open ? close() : onPathChange([...path.slice(0, depth), key]))}
        onClose={close}
      >
        {content()}
      </NavFold>
    );
  };

  /** A section's content: its own leaves, with each run sharing a subsection folded one level deeper. */
  const renderSection = (sectionKey: string, inside: NestedNavLeaf[]) => {
    const nodes: ReactNode[] = [];
    for (let i = 0; i < inside.length; ) {
      const leaf = inside[i]!;
      if (!leaf.subsection) {
        nodes.push(renderLeaf(leaf));
        i += 1;
        continue;
      }
      let end = i + 1;
      while (inside[end]?.subsection === leaf.subsection) end += 1;
      const run = inside.slice(i, end);
      nodes.push(
        renderFold(
          1,
          `${sectionKey}::${leaf.subsection}`,
          leaf.subsection,
          run.find((item) => item.subsectionIcon)?.subsectionIcon,
          run.find((item) => item.subsectionGlyph)?.subsectionGlyph,
          run,
          () => run.map(renderLeaf),
        ),
      );
      i = end;
    }
    return nodes;
  };

  return (
    <>
      {toBlocks(leaves).map((block) => {
        if (!block.section) return block.leaves.map(renderLeaf);
        const key = `${groupLabel}::${block.section}`;
        return renderFold(0, key, block.section, block.icon, block.glyph, block.leaves, () => renderSection(key, block.leaves));
      })}
    </>
  );
}
