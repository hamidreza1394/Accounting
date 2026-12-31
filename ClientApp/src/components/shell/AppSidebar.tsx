import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import {
  Activity,
  ArrowLeftRight,
  Banknote,
  BookOpen,
  Boxes,
  Building2,
  BriefcaseBusiness,
  ChevronDown,
  ClipboardList,
  FileBarChart,
  FolderTree,
  LayoutTemplate,
  PackageCheck,
  ReceiptText,
  Ruler,
  Tags,
  FileText,
  Gem,
  Handshake,
  Package,
  HardDrive,
  Headphones,
  KeyRound,
  LayoutDashboard,
  LockKeyhole,
  LogOut,
  Network,
  Settings2,
  ShieldCheck,
  ShoppingCart,
  Ship,
  UserCheck,
  Users,
  Wallet,
  type LucideIcon,
  List,
  ListTree,
  Warehouse,
  ChevronsRight,
  ChevronsLeft,
  Search,
  CalendarRange,
} from 'lucide-react';
import { Link, useLocation } from '@/lib/router';
import { isInstallationAdministrator, isModuleEnabled, type AccessSnapshot, type Permission } from '@/lib/permissions';
import { moduleCodes, noModuleCode, type NavModule } from '@/lib/modules';
import { useTradeAccess } from '@/features/trade/access/TradeAccess';
import { NestedNavSections, SubNavIcon } from './NestedNavSections';
import { NavGlyph, NavGlyphSprite, type NavGlyphName } from './navGlyphs';
import { useFlyoutPosition } from './useFlyoutPosition';

type Tone =
  | 'sky'
  | 'emerald'
  | 'amber'
  | 'rose'
  | 'violet'
  | 'cyan'
  | 'indigo'
  | 'teal'
  | 'orange'
  | 'slate'
  | 'blue'
  | 'green';

type NavLeaf = {
  label: string;
  icon: LucideIcon;
  /** Coloured menu icon; `icon` stays the fallback for entries without one. */
  glyph?: NavGlyphName;
  /** Chip colour: only top-level entries and groups carry one; sub-menu leaves are uniform. */
  tone?: Tone;
  to?: string;
  /** Consecutive leaves with the same name form one collapsible section; any of them may carry its icon. */
  section?: string;
  sectionIcon?: LucideIcon;
  sectionGlyph?: NavGlyphName;
  /** A second fold inside a section; consecutive leaves with the same name share it. */
  subsection?: string;
  subsectionIcon?: LucideIcon;
  subsectionGlyph?: NavGlyphName;
  /** Kept for compatibility with menu data authored before the D-174 flyout redesign: every fold opens on demand, so this flag is informational only. */
  sectionFolded?: boolean;
  subsectionFolded?: boolean;
};

type NavGroup = {
  label: string;
  icon: LucideIcon;
  glyph?: NavGlyphName;
  tone: Tone;
  children: NavLeaf[];
  /**
   * The server module backing this group. The group is shown only while that module is effectively enabled for the company
   * AND it still has at least one real, permitted leaf (a placeholder alone never keeps a group); no field means not
   * module-backed (admin, general). Presentation only: the server enforces.
   */
  module?: NavModule;
};

export type NavEntry = { kind: 'item'; leaf: NavLeaf } | { kind: 'group'; group: NavGroup };
export type NavLeafInfo = NavLeaf;
export type NavGroupInfo = NavGroup;

const inventoryBase = { section: 'اطلاعات پایه', sectionIcon: Boxes, sectionGlyph: 'base', sectionFolded: true } as const;
const inventoryLists = { ...inventoryBase, subsection: 'فهرست‌ها', subsectionIcon: List, subsectionGlyph: 'lists', subsectionFolded: true } as const;

export const navigation: NavEntry[] = [
  { kind: 'item', leaf: { label: 'داشبورد', icon: LayoutDashboard, tone: 'sky', to: '/', glyph: 'dash' } },
  {
    kind: 'group',
    group: {
      label: 'حسابداری',
      module: moduleCodes.finance,
      icon: BookOpen,
      tone: 'emerald',
      children: [{ label: 'اسناد و دفاتر', icon: BookOpen }],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'انبار و حسابداری انبار',
      glyph: 'inv',
      module: moduleCodes.inventory,
      icon: Boxes,
      tone: 'violet',
      children: [
        { label: 'مرکز نگهداری کالا', icon: Warehouse, to: '/inventory/storage-centers', glyph: 'store', ...inventoryLists },
        { label: 'کالا - مرکز نگهداری', icon: PackageCheck, ...inventoryLists },
        { label: 'انبار', icon: Boxes, to: '/inventory/warehouses', glyph: 'wh', ...inventoryLists },
        { label: 'واحد سنجش', icon: Ruler, to: '/inventory/units', ...inventoryLists },
        { label: 'شناسه مالیاتی', icon: ReceiptText, to: '/inventory/tax-ids', ...inventoryLists },
        { label: 'طبقه کالا', icon: FolderTree, ...inventoryLists },
        { label: 'اطلاعات نمایشی کالا', icon: FileText, ...inventoryLists },
        { label: 'اطلاعات سفارش‌گذاری کالا', icon: ClipboardList, ...inventoryLists },
        { label: 'استقرار واحد سنجش خروج کالا', icon: ArrowLeftRight, ...inventoryLists },
        { label: 'کالا', icon: Package, to: '/inventory/goods', ...inventoryLists },
        { label: 'الگوی کالا', icon: LayoutTemplate, ...inventoryLists },
        { label: 'ویژگی کالا', icon: Tags, to: '/inventory/attributes', ...inventoryLists },
        { label: 'معرفی مرکز نگهداری کالا', icon: Warehouse, to: '/inventory/storage-centers/new', glyph: 'newstore', ...inventoryBase },
        { label: 'معرفی انبار', icon: Warehouse, to: '/inventory/warehouses/new', glyph: 'newwh', ...inventoryBase },
        { label: 'معرفی واحد سنجش', icon: Ruler, to: '/inventory/units/new', ...inventoryBase },
        { label: 'معرفی شناسه مالیاتی', icon: ReceiptText, to: '/inventory/tax-ids/new', ...inventoryBase },
        { label: 'معرفی ویژگی کالا', icon: Tags, to: '/inventory/attributes/new', ...inventoryBase },
        { label: 'تعریف طبقه کالا', icon: FolderTree, ...inventoryBase },
        { label: 'تعریف اطلاعات نمایشی کالا', icon: FileText, ...inventoryBase },
        { label: 'تبدیل واحد سنجش کالا', icon: ArrowLeftRight, ...inventoryBase },
        { label: 'استقرار واحد سنجش خروج کالا', icon: ArrowLeftRight, ...inventoryBase },
        { label: 'معرفی کالا', icon: Package, to: '/inventory/goods/new', ...inventoryBase },
        { label: 'تعریف درختی کالا', icon: ListTree, to: '/inventory/goods/tree', ...inventoryBase },
        { label: 'معرفی الگوی کالا', icon: LayoutTemplate, ...inventoryBase },
        { label: 'تعریف ویژگی کالا', icon: Tags, ...inventoryBase },
        { label: 'تعریف بخش‌ها', icon: ListTree, to: '/inventory/regions', glyph: 'regions', ...inventoryBase },
        { label: 'عملیات انبار', icon: Package },
        { label: 'مدیریت انبار', icon: Package },
        { label: 'انبارگردانی', icon: Package },
        { label: 'حسابداری موجودی کالا', icon: FileBarChart },
        { label: 'گزارش‌ها', icon: FileBarChart },
        { label: 'تنظیمات انبار، کالا و ویژگی', icon: Settings2, to: '/inventory/settings', glyph: 'settings' },

      ],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'فروش',
      module: moduleCodes.sales,
      icon: ShoppingCart,
      tone: 'rose',
      children: [{ label: 'مشتریان و فروش', icon: ShoppingCart }],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'خزانه‌داری',
      module: moduleCodes.treasury,
      icon: Wallet,
      tone: 'amber',
      children: [{ label: 'بانک و صندوق', icon: Wallet }],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'حقوق و دستمزد',
      module: noModuleCode,
      icon: Banknote,
      tone: 'teal',
      children: [{ label: 'لیست حقوق و مزایا', icon: Banknote }],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'دارایی ثابت',
      module: noModuleCode,
      icon: Gem,
      tone: 'indigo',
      children: [{ label: 'اموال و دارایی‌ها', icon: Gem }],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'بازرگانی خارجی',
      glyph: 'ship',
      module: moduleCodes.tradeImport,
      icon: Ship,
      tone: 'cyan',
      // The real leaves are shown only for a user whose Trade capabilities allow it; «واردات و صادرات» stays an honest
      // placeholder (no route yet, D-081: an active item appears only together with its real route).
      children: [
        { label: 'طرف‌حساب‌ها', icon: Handshake, to: '/trade/parties', glyph: 'parties' },
        { label: 'کالاها', icon: Package, to: '/trade/products', glyph: 'pack' },
        { label: 'پرونده‌های واردات', icon: ClipboardList, to: '/trade/import-cases', glyph: 'cases' },
        { label: 'پیش‌فاکتورها', icon: FileText, to: '/trade/proformas', glyph: 'proforma' },
        { label: 'تنظیمات بازرگانی', icon: Settings2, to: '/trade/settings/profile', glyph: 'tset' },
        { label: 'واردات و صادرات', glyph: 'globe', icon: Ship },
      ],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'عمومی',
      icon: FileBarChart,
      tone: 'slate',
      children: [
        { label: 'گزارش‌ها', icon: FileBarChart },
        { label: 'اطلاعات پایه', icon: ClipboardList },
      ],
    },
  },
  {
    kind: 'group',
    group: {
      label: 'مدیریت سیستم',
      glyph: 'admin',
      icon: Settings2,
      tone: 'slate',
      children: [
        { label: 'مدیریت کاربران', icon: Users, to: '/admin/users', glyph: 'users' },
        { label: 'مجوزهای دسترسی', icon: LockKeyhole, to: '/admin/access', glyph: 'key' },
        { label: 'ذخیره‌سازی فایل‌ها', icon: HardDrive, to: '/admin/file-storage', glyph: 'settings' },
        { label: 'واحدهای سازمانی', icon: Building2, to: '/hr/org/units', glyph: 'unit', section: 'ساختار سازمانی', sectionGlyph: 'org', sectionIcon: Network },
        { label: 'سمت‌های سازمانی', icon: BriefcaseBusiness, to: '/hr/org/positions', glyph: 'pos', section: 'ساختار سازمانی', sectionGlyph: 'org', sectionIcon: Network },
        { label: 'سال‌های مالی', icon: CalendarRange, to: '/company/fiscal-periods', glyph: 'settings', section: 'شرکت‌ها و عضویت‌ها', sectionGlyph: 'users', sectionIcon: UserCheck },
        { label: 'کاربران شرکت جاری', icon: Users, to: '/company/users', glyph: 'users', section: 'شرکت‌ها و عضویت‌ها', sectionGlyph: 'users', sectionIcon: UserCheck },
        { label: 'درخواست‌های عضویت', icon: UserCheck, to: '/admin/membership-requests', glyph: 'users', section: 'شرکت‌ها و عضویت‌ها', sectionGlyph: 'users', sectionIcon: UserCheck },
        { label: 'درخواست‌های عضویت من', icon: ClipboardList, to: '/account/membership-requests', glyph: 'users', section: 'شرکت‌ها و عضویت‌ها', sectionGlyph: 'users', sectionIcon: UserCheck },
        { label: 'گزارش امنیت و سوابق', icon: Activity, to: '/admin/security/audit', glyph: 'admin', section: 'سوابق امنیتی و مدیریتی', sectionGlyph: 'admin', sectionIcon: Activity },
        { label: 'سیاست‌های امنیتی', glyph: 'settings', icon: Settings2, section: 'سوابق امنیتی و مدیریتی', sectionGlyph: 'admin', sectionIcon: Activity },
        { label: 'فهرست کارکنان', glyph: 'users', icon: Users, section: 'کارکنان', sectionGlyph: 'users', sectionIcon: Users },
        { label: 'گروه‌های دسترسی', glyph: 'key', icon: ShieldCheck, section: 'دسترسی و مجوزها', sectionGlyph: 'key', sectionIcon: KeyRound },
        { label: 'کاتالوگ و جزئیات مجوزها', glyph: 'key', icon: KeyRound, section: 'دسترسی و مجوزها', sectionGlyph: 'key', sectionIcon: KeyRound },
      ],
    },
  },
  { kind: 'item', leaf: { label: 'راهنما و پشتیبانی', glyph: 'help', icon: Headphones, tone: 'orange' } },
];

const toneClass: Record<Tone, string> = {
  sky: 'faranou-nav-icon--sky',
  emerald: 'faranou-nav-icon--emerald',
  amber: 'faranou-nav-icon--amber',
  rose: 'faranou-nav-icon--rose',
  violet: 'faranou-nav-icon--violet',
  cyan: 'faranou-nav-icon--cyan',
  indigo: 'faranou-nav-icon--indigo',
  teal: 'faranou-nav-icon--teal',
  orange: 'faranou-nav-icon--orange',
  slate: 'faranou-nav-icon--slate',
  blue: 'faranou-nav-icon--blue',
  green: 'faranou-nav-icon--green',
};

function NavIcon({ icon: Icon, glyph, tone = 'slate' }: { icon: LucideIcon; glyph?: NavGlyphName | undefined; tone?: Tone | undefined }) {
  return (
    <span className={'faranou-nav-icon ' + toneClass[tone]} aria-hidden="true">
      {glyph ? <NavGlyph name={glyph} size={26} /> : <Icon size={16} strokeWidth={2.2} />}
    </span>
  );
}

export function isActivePath(pathname: string, to: string): boolean {
  if (to === '/') return pathname === '/';
  return pathname === to || pathname.startsWith(`${to}/`);
}

const soonTitle = 'این بخش پس از تکمیل مسیر و مجوز مربوط فعال می‌شود.';

function DisabledLeaf({ leaf, nested = false }: { leaf: NavLeaf; nested?: boolean }) {
  return (
    <div
      aria-disabled="true"
      title={soonTitle}
      className={'faranou-nav-disabled ' + (nested ? 'faranou-nav-leaf faranou-nav-leaf--sub' : 'faranou-nav-row')}
    >
      {nested ? <SubNavIcon icon={leaf.icon} glyph={leaf.glyph} /> : <NavIcon icon={leaf.icon} glyph={leaf.glyph} tone={leaf.tone} />}
      <span className="min-w-0 flex-1 whitespace-normal leading-snug">{leaf.label}</span>
      <span className="faranou-nav-soon-badge">به‌زودی</span>
    </div>
  );
}

export type AppSidebarProps = {
  access: AccessSnapshot;
  canAccess: (permission: Permission) => boolean;
  onRetryPermissions: () => void;
  onNavigate: () => void;
  mobileOpen: boolean;
  /** The shell's existing logout flow (dirty-form guard included); the sidebar only triggers it. */
  onLogout?: () => void;
  loggingOut?: boolean;
  /** The menu definition; defaults to the app navigation. Injectable so the generic filtering can be tested with synthetic data. */
  entries?: readonly NavEntry[];
};

const railStorageKey = 'faranou.sidebar.rail';

/** A display preference only (no token, no data). Storage can be unavailable; the menu then starts expanded. */
function readRail(): boolean {
  try {
    return window.localStorage.getItem(railStorageKey) === '1';
  } catch {
    return false;
  }
}

function saveRail(rail: boolean) {
  try {
    window.localStorage.setItem(railStorageKey, rail ? '1' : '0');
  } catch {
    // The preference simply does not survive a reload.
  }
}

/** Persian-aware matching: Arabic «ي/ك» typed by some keyboards must find «ی/ک», and a ZWNJ that the
 * user typed or omitted must not hide a match («پروندههای» finds «پرونده‌های واردات»). */
function normalize(text: string): string {
  return text.replace(/ي/g, 'ی').replace(/ك/g, 'ک').replace(/\u200c/g, '').trim();
}

function SidebarGroup({
  id,
  group,
  open,
  rail,
  containsActive,
  onToggle,
  onClose,
  children,
}: {
  id: string;
  group: NavGroup;
  open: boolean;
  rail: boolean;
  containsActive: boolean;
  onToggle: () => void;
  onClose: () => void;
  children: ReactNode;
}) {
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLUListElement>(null);
  useFlyoutPosition(rail && open, trigger, panel);

  return (
    <li
      className={'faranou-nav-group-card' + (open ? ' faranou-nav-group-card--open' : '')}
      onKeyDown={(event) => {
        if (!rail || !open || event.key !== 'Escape') return;
        onClose();
        trigger.current?.focus();
      }}
    >
      <button
        ref={trigger}
        type="button"
        className={'faranou-nav-group faranou-nav-row' + (open ? ' faranou-nav-group--open' : '')}
        aria-expanded={open}
        aria-controls={id}
        onClick={onToggle}
      >
        <NavIcon icon={group.icon} glyph={group.glyph} tone={group.tone} />
        <span className="faranou-nav-label">{group.label}</span>
        {containsActive && !open ? <span className="faranou-nav-group-dot" aria-hidden="true" /> : null}
        <ChevronDown size={16} className={'faranou-nav-chevron' + (open ? ' faranou-nav-chevron--open' : '')} aria-hidden="true" />
      </button>
      {open ? (
        <ul ref={panel} id={id} className={'faranou-nav-sub' + (rail ? ' faranou-flyout' : '')}>
          {rail ? (
            <li className="faranou-flyout-head" aria-hidden="true">
              <NavIcon icon={group.icon} glyph={group.glyph} tone={group.tone} />
              <span>{group.label}</span>
            </li>
          ) : null}
          {children}
        </ul>
      ) : null}
    </li>
  );
}

export function AppSidebar({ access, canAccess, onRetryPermissions, onNavigate, mobileOpen, onLogout, loggingOut = false, entries = navigation }: AppSidebarProps) {
  const { pathname } = useLocation();
  // Trade hints come from `/trade/capabilities`, not from the shell permission snapshot; fail-closed by default.
  const tradeAccess = useTradeAccess();

  // Two independent concepts: the ACTIVE ROUTE (which page is open; drives only the highlight,
  // `aria-current` and the dot on a folded group) and what the user EXPANDED by an explicit click
  // (`openGroups` inline, `foldPath` the chain of side flyouts). Navigation never opens anything.
  const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({});
  const [foldPath, setFoldPath] = useState<string[]>([]);
  const [rail, setRail] = useState(readRail);
  const [query, setQuery] = useState('');
  const asideRef = useRef<HTMLElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const focusSearch = useRef(false);

  // In the narrow rail a group opens as a flyout too, so only one group can be open and it closes with the folds.
  const closeFlyouts = useCallback(() => {
    setFoldPath([]);
    if (rail) setOpenGroups({});
  }, [rail]);

  const toggleGroup = (label: string) => {
    setFoldPath([]);
    setOpenGroups((previous) => (rail ? { [label]: !previous[label] } : { ...previous, [label]: !previous[label] }));
  };

  const changeRail = (next: boolean) => {
    setRail(next);
    setOpenGroups({});
    setFoldPath([]);
    setQuery('');
    saveRail(next);
  };

  const navigate = () => {
    closeFlyouts();
    setQuery('');
    onNavigate();
  };

  useEffect(() => {
    closeFlyouts();
  }, [pathname, closeFlyouts]);

  useEffect(() => {
    const onPointerDown = (event: Event) => {
      if (!asideRef.current?.contains(event.target as Node)) closeFlyouts();
    };
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [closeFlyouts]);

  // Escape pressed outside the menu (focus stayed on the page, e.g. Safari does not focus a clicked button).
  useEffect(() => {
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      if (event.key !== 'Escape' || asideRef.current?.contains(event.target as Node)) return;
      closeFlyouts();
    };
    document.addEventListener('keydown', onKeyDown);
    return () => document.removeEventListener('keydown', onKeyDown);
  }, [closeFlyouts]);

  useEffect(() => {
    if (rail || !focusSearch.current) return;
    focusSearch.current = false;
    searchRef.current?.focus();
  }, [rail]);

  const companyCodes = access.status === 'ready' ? access.companyCodes : [];
  const visibleLeaves = (leaves: readonly NavLeaf[]) =>
    leaves.filter((leaf) => {
      switch (leaf.to) {
        case '/admin/users':
          return canAccess('admin.users.view');
        case '/admin/access':
        case '/admin/roles':
          return canAccess('admin.roles.view');
        case '/admin/file-storage':
          return isInstallationAdministrator(access);
        case '/admin/permissions':
          return canAccess('admin.permissions.view');
        case '/admin/security/audit':
          return canAccess('admin.security.view');
        case '/company/users':
          return companyCodes.includes('users.list');
        case '/company/fiscal-periods':
          return isInstallationAdministrator(access) || companyCodes.includes('fiscal.periods.view');
        case '/admin/membership-requests':
          return companyCodes.includes('users.membership.approve');
        case '/hr/org/units':
          return canAccess('hr.units.view');
        case '/hr/org/positions':
          return canAccess('hr.positions.view');
        case '/hr/org/employees':
          return canAccess('hr.employees.view');
        case '/inventory/settings':
          return canAccess('inventory.settings.view');
        case '/inventory/storage-centers/new':
          return canAccess('inventory.storage-centers.create');
        case '/inventory/storage-centers':
        case '/inventory/regions':
          return canAccess('inventory.storage-centers.view');
        case '/inventory/attributes/new':
          return canAccess('inventory.attributes.create');
        case '/inventory/attributes':
          return canAccess('inventory.attributes.view');
        case '/inventory/goods/new':
          return canAccess('inventory.goods.create');
        case '/inventory/goods':
        case '/inventory/goods/tree':
          return canAccess('inventory.goods.view');
        case '/inventory/tax-ids/new':
          return canAccess('inventory.tax-ids.create');
        case '/inventory/tax-ids':
          return canAccess('inventory.tax-ids.view');
        case '/inventory/units/new':
          return canAccess('inventory.units.create');
        case '/inventory/units':
          return canAccess('inventory.units.view');
        case '/inventory/warehouses/new':
          return canAccess('inventory.warehouses.create');
        case '/inventory/warehouses':
          return canAccess('inventory.warehouses.view');
        case '/trade/parties':
          return tradeAccess.status === 'ready' && tradeAccess.can('party.view');
        case '/trade/products':
          return tradeAccess.status === 'ready' && tradeAccess.can('product.view');
        case '/trade/import-cases':
          return tradeAccess.status === 'ready' && tradeAccess.can('import-case.view');
        case '/trade/proformas':
          return tradeAccess.status === 'ready' && tradeAccess.can('proforma.view');
        case '/trade/settings/profile':
          return tradeAccess.status === 'ready' && tradeAccess.can('business-profile.view');
        default:
          return true;
      }
    });

  const visibleGroupLeaves = (group: NavGroup): NavLeaf[] | null => {
    if (group.module !== undefined && (group.module === noModuleCode || !isModuleEnabled(access, group.module))) return null;
    const leaves = visibleLeaves(group.children);
    // A group title appears only with at least one real (routed) leaf that survived the module/permission filter;
    // placeholder-only groups (no `to`) and groups whose real leaves are all filtered out are removed entirely.
    return leaves.some((leaf) => leaf.to !== undefined) ? leaves : null;
  };

  const needle = normalize(query);
  const results = needle
    ? entries
        .flatMap((entry) => (entry.kind === 'item' ? [entry.leaf] : (visibleGroupLeaves(entry.group) ?? [])))
        .filter((leaf): leaf is NavLeaf & { to: string } => leaf.to !== undefined && normalize(leaf.label).includes(needle))
    : [];

  // The same most-specific route-prefix match as the normal menu: a detail route (/admin/users/123)
  // keeps its parent entry highlighted in the results, and «…/new» never also lights up the list it lives under.
  const activeResultTo = entries
    .flatMap((entry) => (entry.kind === 'item' ? [entry.leaf] : (visibleGroupLeaves(entry.group) ?? [])))
    .flatMap((leaf) => (leaf.to !== undefined && isActivePath(pathname, leaf.to) ? [leaf.to] : []))
    .sort((a, b) => b.length - a.length)[0];

  return (
    <aside
      ref={asideRef}
      // Tabbing out of the menu must not leave a flyout covering the content that now has the focus.
      onBlur={(event) => {
        if (event.relatedTarget && !event.currentTarget.contains(event.relatedTarget)) closeFlyouts();
      }}
      onKeyDown={(event) => {
        // An Escape that a nested flyout did not consume (search box, group rows, plain links) still
        // dismisses the open card; NavFold's stopPropagation keeps the deepest-flyout-first rule.
        if (event.key === 'Escape') closeFlyouts();
      }}
      id="main-navigation"
      className={'faranou-sidebar faranou-sidebar--premium ' + (rail ? 'faranou-sidebar--rail ' : '') + (mobileOpen ? 'is-open' : '')}
      aria-label="ناوبری فرانو"
    >
      <nav className="faranou-sidebar-nav" aria-label="منوی اصلی">
        <NavGlyphSprite />
        <div className="faranou-sidebar-head">
          <p className="faranou-sidebar-title">منوی اصلی</p>
          <button
            type="button"
            className="faranou-sidebar-toggle"
            onClick={() => changeRail(!rail)}
            aria-label={rail ? 'باز کردن کامل منو' : 'جمع‌کردن منو'}
            title={rail ? 'باز کردن کامل منو' : 'جمع‌کردن منو'}
          >
            {rail ? <ChevronsLeft size={19} aria-hidden="true" /> : <ChevronsRight size={19} aria-hidden="true" />}
          </button>
        </div>
        <div className="faranou-sidebar-search">
          <input
            ref={searchRef}
            type="search"
            value={query}
            onChange={(event) => setQuery(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Escape') setQuery('');
            }}
            aria-label="جستجو در منو"
            placeholder="جستجو در منو…"
          />
          {rail ? (
            <button
              type="button"
              className="faranou-sidebar-search-button"
              aria-label="باز کردن جستجوی منو"
              title="جستجو در منو"
              onClick={() => {
                focusSearch.current = true;
                changeRail(false);
              }}
            >
              <Search size={18} aria-hidden="true" />
            </button>
          ) : null}
        </div>
        {needle ? (
          <ul className="faranou-nav-list" aria-label="نتیجهٔ جستجو">
            {results.length === 0 ? <li role="status">موردی پیدا نشد.</li> : null}
            {results.map((leaf) => (
              <li key={leaf.to}>
                <Link
                  to={leaf.to}
                  onClick={navigate}
                  aria-current={leaf.to === activeResultTo ? 'page' : undefined}
                  className={'faranou-nav-row ' + (leaf.to === activeResultTo ? 'faranou-nav-active' : 'faranou-nav-link')}
                >
                  <NavIcon icon={leaf.icon} glyph={leaf.glyph} tone={leaf.tone} />
                  <span className="faranou-nav-label">{leaf.label}</span>
                </Link>
              </li>
            ))}
          </ul>
        ) : (
          <ul className="faranou-nav-list">
            {entries.map((entry, index) => {
              if (entry.kind === 'item') {
                const { leaf } = entry;
                if (!leaf.to) {
                  return (
                    <li key={`leaf-${index}`}>
                      <DisabledLeaf leaf={leaf} />
                    </li>
                  );
                }
                const active = isActivePath(pathname, leaf.to);
                return (
                  <li key={`leaf-${index}`}>
                    <Link
                      to={leaf.to}
                      aria-current={active ? 'page' : undefined}
                      onClick={navigate}
                      className={'faranou-nav-row ' + (active ? 'faranou-nav-active' : 'faranou-nav-link')}
                    >
                      <NavIcon icon={leaf.icon} glyph={leaf.glyph} tone={leaf.tone} />
                      <span className="faranou-nav-label">{leaf.label}</span>
                    </Link>
                  </li>
                );
              }

              const { group } = entry;
              const leaves = visibleGroupLeaves(group);
              if (!leaves) return null;
              return (
                <SidebarGroup
                  key={group.label}
                  id={`nav-group-${index}`}
                  group={group}
                  open={openGroups[group.label] === true}
                  rail={rail}
                  containsActive={group.children.some((leaf) => leaf.to !== undefined && isActivePath(pathname, leaf.to))}
                  onToggle={() => toggleGroup(group.label)}
                  onClose={closeFlyouts}
                >
                  {group.label === 'مدیریت سیستم' && access.status === 'loading' ? (
                    <li><span role="status">در حال دریافت مجوزهای شرکت…</span></li>
                  ) : null}
                  {group.label === 'مدیریت سیستم' && access.status === 'error' ? (
                    <li>
                      <span role="alert">دریافت مجوزهای شرکت انجام نشد.</span>{' '}
                      <button type="button" onClick={onRetryPermissions}>تلاش دوباره</button>
                    </li>
                  ) : null}
                  <NestedNavSections
                    groupLabel={group.label}
                    leaves={leaves}
                    pathname={pathname}
                    path={foldPath}
                    onPathChange={setFoldPath}
                    onNavigate={navigate}
                    DisabledLeaf={({ leaf, nested }) => <DisabledLeaf leaf={leaf as NavLeaf} nested={nested === true} />}
                  />
                </SidebarGroup>
              );
            })}
          </ul>
        )}
      </nav>
      <div className="faranou-sidebar-footer">
        <div className="faranou-sidebar-secure">
          <ShieldCheck size={17} aria-hidden="true" />
          <span>محیط کاری امن</span>
        </div>
        <p>اطلاعات این محیط بر اساس دسترسی معتبر شما نمایش داده می‌شود.</p>
        {onLogout ? (
          <button type="button" className="faranou-sidebar-logout" onClick={onLogout} disabled={loggingOut} title="خروج از حساب">
            <LogOut size={16} aria-hidden="true" />
            <span>{loggingOut ? 'در حال خروج…' : 'خروج از حساب'}</span>
          </button>
        ) : null}
      </div>
    </aside>
  );
}
