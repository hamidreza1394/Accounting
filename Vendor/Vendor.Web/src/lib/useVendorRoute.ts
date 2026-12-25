import { useCallback, useEffect, useRef, useState } from 'react';
import {
  buildVendorHash,
  parseVendorHash,
  type VendorRoute,
  type VendorSection,
} from './vendorRoutes';

export type VendorRouteTarget = { customerId?: string; setupId?: string; form?: 'new' | 'edit'; recordId?: string };
export type VendorNavigateOptions = {
  /**
   * Replace the current history entry instead of adding one. Used when the shell only refines the
   * address of the page already on screen (for example writing back the ids of a setup it just
   * created); Back must not undo that bookkeeping.
   */
  replace?: boolean;
};

/** A location change the shell did not make itself (Back/Forward, a pasted or hand-edited URL). */
export type VendorExternalChange = { route: VendorRoute; hash: string };

export type VendorRouteOptions = {
  /**
   * Asked before a browser-driven location change is rendered. When it returns true the change is
   * parked in `pendingExternal` and the host decides (the unsaved-changes guard); the address bar
   * already points at it, so the host must call `acceptPending` or `rejectPending`. Shell-driven
   * navigation and the initial deep link never ask.
   */
  shouldDeferExternalChange?: () => boolean;
};

export type VendorRouter = {
  route: VendorRoute;
  /** Counts rendered external transitions only; never incremented by the shell's own writes. */
  locationRevision: number;
  navigate: (section: VendorSection, target?: VendorRouteTarget, options?: VendorNavigateOptions) => void;
  pendingExternal: VendorExternalChange | null;
  /** Renders the parked change (the browser is already there). */
  acceptPending: () => void;
  /** Restores the address of the rendered page and drops the parked change. */
  rejectPending: () => void;
};

function currentHash(): string {
  if (typeof window === 'undefined') return '';
  return window.location.hash;
}

function currentHref(): string {
  return typeof window === 'undefined' ? '/' : window.location.href;
}

/**
 * Single source of truth for the Vendor workspace location. The hook keeps the rendered section,
 * the sidebar highlight and the URL in step in both directions:
 *  - navigating (menu, buttons, wizard exits) writes the hash, which becomes a history entry, so
 *    Back/Forward move between the pages the operator actually visited;
 *  - a hash written by the browser is picked up once, even when the browser emits both `popstate`
 *    and `hashchange` for the same transition.
 */
export function useVendorRoute(options: VendorRouteOptions = {}): VendorRouter {
  const shouldDeferRef = useRef(options.shouldDeferExternalChange);
  shouldDeferRef.current = options.shouldDeferExternalChange;

  // The address whose route is currently rendered. Used to deduplicate repeated events for one
  // transition and to restore the address when the operator cancels a guarded move.
  const appliedHrefRef = useRef(currentHref());
  const appliedHashRef = useRef(currentHash());
  const pendingRef = useRef<VendorExternalChange | null>(null);

  const [route, setRoute] = useState<VendorRoute>(() => parseVendorHash(appliedHashRef.current));
  const [locationRevision, setLocationRevision] = useState(0);
  const [pendingExternal, setPendingExternal] = useState<VendorExternalChange | null>(null);

  const apply = useCallback((hash: string, next: VendorRoute) => {
    appliedHashRef.current = hash;
    appliedHrefRef.current = currentHref();
    setRoute(next);
    setLocationRevision(revision => revision + 1);
  }, []);

  const dropPending = useCallback(() => {
    pendingRef.current = null;
    setPendingExternal(null);
  }, []);

  useEffect(() => {
    const sync = () => {
      const hash = currentHash();
      if (hash === appliedHashRef.current) {
        // Either our own write (already rendered) or the second event of a transition we applied,
        // or the browser moved back to the rendered address: nothing new to do.
        if (pendingRef.current) dropPending();
        return;
      }
      if (pendingRef.current?.hash === hash) return;
      const next = parseVendorHash(hash);
      if (shouldDeferRef.current?.() === true) {
        // Park it: the address bar already changed, the decision belongs to the host.
        const change: VendorExternalChange = { route: next, hash };
        pendingRef.current = change;
        setPendingExternal(change);
        return;
      }
      // This clean move supersedes whatever was parked before it; keeping it would let the host
      // apply the old destination while the address already points at this one.
      if (pendingRef.current) dropPending();
      apply(hash, next);
    };
    window.addEventListener('hashchange', sync);
    window.addEventListener('popstate', sync);
    return () => {
      window.removeEventListener('hashchange', sync);
      window.removeEventListener('popstate', sync);
    };
  }, [apply, dropPending]);

  const navigate = useCallback(
    (section: VendorSection, target: VendorRouteTarget = {}, navOptions: VendorNavigateOptions = {}) => {
      const hash = buildVendorHash(section, target);
      const next = parseVendorHash(hash);
      // The shell takes control of the location: any parked browser transition is void.
      pendingRef.current = null;
      setPendingExternal(null);
      // Update first so the new page renders even if the browser defers the event; the event (when
      // it arrives) sees the address already applied and is ignored.
      appliedHashRef.current = hash;
      setRoute(next);
      if (currentHash() === hash) {
        appliedHrefRef.current = currentHref();
        return;
      }
      if (navOptions.replace) {
        window.history.replaceState(null, '', hash);
        appliedHrefRef.current = currentHref();
        return;
      }
      window.location.hash = hash;
      appliedHrefRef.current = currentHref();
    },
    [],
  );

  const acceptPending = useCallback(() => {
    const change = pendingRef.current;
    if (!change) return;
    dropPending();
    apply(change.hash, change.route);
  }, [apply, dropPending]);

  const rejectPending = useCallback(() => {
    if (!pendingRef.current) return;
    dropPending();
    try {
      window.history.replaceState(null, '', appliedHrefRef.current);
    } catch {
      // A restricted environment may refuse history writes; the rendered route is unchanged anyway.
    }
  }, [dropPending]);

  return { route, locationRevision, navigate, pendingExternal, acceptPending, rejectPending };
}
