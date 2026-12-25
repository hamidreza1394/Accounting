import { useState } from 'react';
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
  Ruler,
  Tags,
  FileText,
  Gem,
  Handshake,
  Package,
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
} from 'lucide-react';
import { Link, useLocation } from '@/lib/router';
import { isModuleEnabled, type AccessSnapshot, type Permission } from '@/lib/permissions';
import { moduleCodes, noModuleCode, type NavModule } from '@/lib/modules';
import { useTradeAccess } from '@/features/trade/access/TradeAccess';
import { NestedNavSections, SubNavIcon } from './NestedNavSections';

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
  /** Chip colour: only top-level entries and groups carry one; sub-menu leaves are uniform. */
  tone?: Tone;
  to?: string;
  /** Consecutive leaves with the same name form one collapsible section; any of them may carry its icon. */
  section?: string;
  sectionIcon?: LucideIcon;
  /** A second fold inside a section; consecutive leaves with the same name share it. */
  subsection?: string;
  subsectionIcon?: LucideIcon;
  sectionFolded?: boolean;
  subsectionFolded?: boolean;
};

type NavGroup = {
  label: string;
  icon: LucideIcon;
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

const inventoryBase = { section: 'اطلاعات پایه', sectionIcon: Boxes, sectionFolded: true } as const;
const inventoryLists = { ...inventoryBase, subsection: 'فهرست‌ها', subsectionIcon: List, subsectionFolded: true } as const;

export const navigation: NavEntry[] = [
  { kind: 'item', leaf: { label: 'داشبورد', icon: LayoutDashboard, tone: 'sky', to: '/' } },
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
      module: moduleCodes.inventory,
      icon: Boxes,
      tone: 'violet',
      children: [
        { label: 'مرکز نگهداری کالا', icon: Warehouse, to: '/inventory/storage-centers', ...inventoryLists },
        { label: 'کالا - مرکز نگهداری', icon: PackageCheck, ...inventoryLists },
        { label: 'انبار', icon: Boxes, to: '/inventory/warehouses', ...inventoryLists },
        { label: 'واحد سنجش', icon: Ruler, to: '/inventory/units', ...inventoryLists },
        { label: 'طبقه کالا', icon: FolderTree, ...inventoryLists },
        { label: 'اطلاعات نمایشی کالا', icon: FileText, ...inventoryLists },
        { label: 'اطلاعات سفارش‌گذاری کالا', icon: ClipboardList, ...inventoryLists },
        { label: 'استقرار واحد سنجش خروج کالا', icon: ArrowLeftRight, ...inventoryLists },
        { label: 'کالا', icon: Package, ...inventoryLists },
        { label: 'الگوی کالا', icon: LayoutTemplate, ...inventoryLists },
        { label: 'ویژگی کالا', icon: Tags, ...inventoryLists },
        { label: 'معرفی مرکز نگهداری کالا', icon: Warehouse, to: '/inventory/storage-centers/new', ...inventoryBase },
        { label: 'معرفی انبار', icon: Boxes, to: '/inventory/warehouses/new', ...inventoryBase },
        { label: 'معرفی واحد سنجش', icon: Ruler, to: '/inventory/units/new', ...inventoryBase },
        { label: 'تعریف طبقه کالا', icon: FolderTree, ...inventoryBase },
        { label: 'تعریف اطلاعات نمایشی کالا', icon: FileText, ...inventoryBase },
        { label: 'تبدیل واحد سنجش کالا', icon: ArrowLeftRight, ...inventoryBase },
        { label: 'استقرار واحد سنجش خروج کالا', icon: ArrowLeftRight, ...inventoryBase },
        { label: 'معرفی کالا', icon: Package, ...inventoryBase },
        { label: 'معرفی الگوی کالا', icon: LayoutTemplate, ...inventoryBase },
        { label: 'تعریف ویژگی کالا', icon: Tags, ...inventoryBase },
        { label: 'تعریف بخش‌ها', icon: ListTree, to: '/inventory/regions', ...inventoryBase },
        { label: 'عملیات انبار', icon: Package },
        { label: 'مدیریت انبار', icon: Package },
        { label: 'انبارگردانی', icon: Package },
        { label: 'حسابداری موجودی کالا', icon: FileBarChart },
        { label: 'گزارش‌ها', icon: FileBarChart },
        { label: 'تنظیمات انبار، کالا و ویژگی', icon: Settings2, to: '/inventory/settings' },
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
      module: moduleCodes.tradeImport,
      icon: Ship,
      tone: 'cyan',
      // The real leaves are shown only for a user whose Trade capabilities allow it; «واردات و صادرات» stays an honest
      // placeholder (no route yet, D-081: an active item appears only together with its real route).
      children: [
        { label: 'طرف‌حساب‌ها', icon: Handshake, to: '/trade/parties' },
        { label: 'کالاها', icon: Package, to: '/trade/products' },
        { label: 'پرونده‌های واردات', icon: ClipboardList, to: '/trade/import-cases' },
        { label: 'پیش‌فاکتورها', icon: FileText, to: '/trade/proformas' },
        { label: 'تنظیمات بازرگانی', icon: Settings2, to: '/trade/settings/profile' },
        { label: 'واردات و صادرات', icon: Ship },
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
      icon: Settings2,
      tone: 'slate',
      children: [
        { label: 'مدیریت کاربران', icon: Users, to: '/admin/users' },
        { label: 'مجوزهای دسترسی', icon: LockKeyhole, to: '/admin/access' },
        { label: 'واحدهای سازمانی', icon: Building2, to: '/hr/org/units', section: 'ساختار سازمانی', sectionIcon: Network },
        { label: 'سمت‌های سازمانی', icon: BriefcaseBusiness, to: '/hr/org/positions', section: 'ساختار سازمانی', sectionIcon: Network },
        { label: 'کاربران شرکت جاری', icon: Users, to: '/company/users', section: 'شرکت‌ها و عضویت‌ها', sectionIcon: UserCheck },
        { label: 'درخواست‌های عضویت', icon: UserCheck, to: '/admin/membership-requests', section: 'شرکت‌ها و عضویت‌ها', sectionIcon: UserCheck },
        { label: 'درخواست‌های عضویت من', icon: ClipboardList, to: '/account/membership-requests', section: 'شرکت‌ها و عضویت‌ها', sectionIcon: UserCheck },
        { label: 'گزارش امنیت و سوابق', icon: Activity, to: '/admin/security/audit', section: 'سوابق امنیتی و مدیریتی', sectionIcon: Activity },
        { label: 'سیاست‌های امنیتی', icon: Settings2, section: 'سوابق امنیتی و مدیریتی', sectionIcon: Activity },
        { label: 'فهرست کارکنان', icon: Users, section: 'کارکنان', sectionIcon: Users },
        { label: 'گروه‌های دسترسی', icon: ShieldCheck, section: 'دسترسی و مجوزها', sectionIcon: KeyRound },
        { label: 'کاتالوگ و جزئیات مجوزها', icon: KeyRound, section: 'دسترسی و مجوزها', sectionIcon: KeyRound },
      ],
    },
  },
  { kind: 'item', leaf: { label: 'راهنما و پشتیبانی', icon: Headphones, tone: 'orange' } },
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

function NavIcon({ icon: Icon, tone = 'slate' }: { icon: LucideIcon; tone?: Tone }) {
  return (
    <span className={'faranou-nav-icon ' + toneClass[tone]} aria-hidden="true">
      <Icon size={16} strokeWidth={2.2} />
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
      {nested ? <SubNavIcon icon={leaf.icon} /> : <NavIcon icon={leaf.icon} {...(leaf.tone ? { tone: leaf.tone } : {})} />}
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

export function AppSidebar({ access, canAccess, onRetryPermissions, onNavigate, mobileOpen, onLogout, loggingOut = false, entries = navigation }: AppSidebarProps) {
  const { pathname } = useLocation();
  // Trade hints come from `/trade/capabilities`, not from the shell permission snapshot; fail-closed by default.
  const tradeAccess = useTradeAccess();

  // Two independent concepts: the ACTIVE ROUTE (which page is open; drives only the highlight,
  // `aria-current` and the dot on a folded group) and the EXPANDED GROUPS (which groups the user
  // opened by an explicit click). Every group starts folded and navigation never opens one.
  const [openGroups, setOpenGroups] = useState<Record<string, boolean>>({});

  const toggleGroup = (label: string) => setOpenGroups((previous) => ({ ...previous, [label]: !previous[label] }));

  const companyCodes = access.status === 'ready' ? access.companyCodes : [];
  const visibleLeaves = (leaves: readonly NavLeaf[]) =>
    leaves.filter((leaf) => {
      switch (leaf.to) {
        case '/admin/users':
          return canAccess('admin.users.view');
        case '/admin/access':
        case '/admin/roles':
          return canAccess('admin.roles.view');
        case '/admin/permissions':
          return canAccess('admin.permissions.view');
        case '/admin/security/audit':
          return canAccess('admin.security.view');
        case '/company/users':
          return companyCodes.includes('users.list');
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

  return (
    <aside
      id="main-navigation"
      className={'faranou-sidebar faranou-sidebar--premium ' + (mobileOpen ? 'is-open' : '')}
      aria-label="ناوبری فرانو"
    >
      <nav className="faranou-sidebar-nav" aria-label="منوی اصلی">
        <p className="faranou-sidebar-title">منوی اصلی</p>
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
                    onClick={onNavigate}
                    className={'faranou-nav-row ' + (active ? 'faranou-nav-active' : 'faranou-nav-link')}
                  >
                    <NavIcon icon={leaf.icon} {...(leaf.tone ? { tone: leaf.tone } : {})} />
                    <span className="min-w-0 flex-1 whitespace-normal leading-snug">{leaf.label}</span>
                  </Link>
                </li>
              );
            }

            const { group } = entry;
            if (group.module !== undefined && (group.module === noModuleCode || !isModuleEnabled(access, group.module))) return null;
            const leaves = visibleLeaves(group.children);
            // A group title appears only with at least one real (routed) leaf that survived the module/permission filter;
            // placeholder-only groups (no `to`) and groups whose real leaves are all filtered out are removed entirely.
            if (!leaves.some((leaf) => leaf.to !== undefined)) return null;
            const open = openGroups[group.label] === true;
            const groupId = `nav-group-${index}`;
            const groupActive = group.children.some((leaf) => leaf.to !== undefined && isActivePath(pathname, leaf.to));
            return (
              <li key={group.label} className={'faranou-nav-group-card' + (open ? ' faranou-nav-group-card--open' : '')}>
                <button
                  type="button"
                  className={'faranou-nav-group faranou-nav-row' + (open ? ' faranou-nav-group--open' : '')}
                  aria-expanded={open}
                  aria-controls={groupId}
                  onClick={() => toggleGroup(group.label)}
                >
                  <NavIcon icon={group.icon} tone={group.tone} />
                  <span className="min-w-0 flex-1 whitespace-normal text-start leading-snug">{group.label}</span>
                  {groupActive && !open ? <span className="faranou-nav-group-dot" aria-hidden="true" /> : null}
                  <ChevronDown size={16} className={'faranou-nav-chevron' + (open ? ' faranou-nav-chevron--open' : '')} aria-hidden="true" />
                </button>
                {open ? (
                  <ul id={groupId} className="faranou-nav-sub">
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
                      onNavigate={onNavigate}
                      DisabledLeaf={({ leaf, nested }) => <DisabledLeaf leaf={leaf as NavLeaf} nested={nested === true} />}
                    />
                  </ul>
                ) : null}
              </li>
            );
          })}
        </ul>
      </nav>
      <div className="faranou-sidebar-footer">
        <div className="faranou-sidebar-secure">
          <ShieldCheck size={17} aria-hidden="true" />
          محیط کاری امن
        </div>
        <p>اطلاعات این محیط بر اساس دسترسی معتبر شما نمایش داده می‌شود.</p>
        {onLogout ? (
          <button type="button" className="faranou-sidebar-logout" onClick={onLogout} disabled={loggingOut}>
            <LogOut size={16} aria-hidden="true" />
            <span>{loggingOut ? 'در حال خروج…' : 'خروج از حساب'}</span>
          </button>
        ) : null}
      </div>
    </aside>
  );
}
