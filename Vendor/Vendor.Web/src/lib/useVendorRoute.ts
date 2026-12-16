import { useCallback, useEffect, useRef, useState } from 'react';
import {
  buildVendorHash,
  parseVendorHash,
  type VendorRoute,
  type VendorSection,
} from './vendorRoutes';

export type VendorRouteTarget = { customerId?: string; setupId?: string };
export type VendorNavigateOptions = {
  /**
   * Replace the current history entry instead of adding one. Used when the shell only refines the
   * address of the page already on screen (for example writing back the ids of a setup it just
   * created); Back must not undo that bookkeeping.
   */
  replace?: boolean;
};

function currentHash(): string {
  if (typeof window === 'undefined') return '';
  return window.location.hash;
}

/**
 * Single source of truth for the Vendor workspace location. The hook keeps the rendered section,
 * the sidebar highlight and the URL in step in both directions:
 *  - navigating (menu, buttons, wizard exits) writes the hash, which becomes a history entry, so
 *    Back/Forward move between the pages the operator actually visited;
 *  - a hash written by the browser (Back/Forward, a pasted deep link, F5) is picked up and rendered.
 *
 * `locationRevision` counts only location changes the shell did not make itself. Pages keyed on it
 * are therefore remounted when the operator jumps to another customer, but not when the shell
 * writes back the ids of the record already on screen.
 */
export function useVendorRoute(): {
  route: VendorRoute;
  locationRevision: number;
  navigate: (section: VendorSection, target?: VendorRouteTarget, options?: VendorNavigateOptions) => void;
} {
  const [route, setRoute] = useState<VendorRoute>(() => parseVendorHash(currentHash()));
  const [locationRevision, setLocationRevision] = useState(0);
  const writtenHashRef = useRef<string | null>(null);

  useEffect(() => {
    const sync = () => {
      const hash = currentHash();
      // Our own writes are already rendered; they must not count as an external jump.
      if (writtenHashRef.current !== null && hash === writtenHashRef.current) {
        writtenHashRef.current = null;
        return;
      }
      writtenHashRef.current = null;
      setRoute(parseVendorHash(hash));
      setLocationRevision(revision => revision + 1);
    };
    window.addEventListener('hashchange', sync);
    window.addEventListener('popstate', sync);
    return () => {
      window.removeEventListener('hashchange', sync);
      window.removeEventListener('popstate', sync);
    };
  }, []);

  const navigate = useCallback(
    (section: VendorSection, target: VendorRouteTarget = {}, options: VendorNavigateOptions = {}) => {
      const hash = buildVendorHash(section, target);
      // Update first so the new page renders even if the browser defers the hashchange event.
      setRoute(parseVendorHash(hash));
      if (currentHash() === hash) return;
      if (options.replace) {
        window.history.replaceState(null, '', hash);
        return;
      }
      writtenHashRef.current = hash;
      window.location.hash = hash;
    },
    [],
  );

  return { route, locationRevision, navigate };
}
