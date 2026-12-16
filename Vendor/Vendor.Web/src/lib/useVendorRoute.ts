import { useCallback, useEffect, useState } from 'react';
import {
  buildVendorHash,
  parseVendorHash,
  type VendorRoute,
  type VendorSection,
} from './vendorRoutes';

export type VendorRouteTarget = { customerId?: string; setupId?: string };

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
 */
export function useVendorRoute(): {
  route: VendorRoute;
  navigate: (section: VendorSection, target?: VendorRouteTarget) => void;
} {
  const [route, setRoute] = useState<VendorRoute>(() => parseVendorHash(currentHash()));

  useEffect(() => {
    const sync = () => setRoute(parseVendorHash(currentHash()));
    window.addEventListener('hashchange', sync);
    window.addEventListener('popstate', sync);
    // The hash may have changed between the first render and this subscription.
    sync();
    return () => {
      window.removeEventListener('hashchange', sync);
      window.removeEventListener('popstate', sync);
    };
  }, []);

  const navigate = useCallback((section: VendorSection, target: VendorRouteTarget = {}) => {
    const hash = buildVendorHash(section, target);
    // Update first so the new page renders even if the browser defers the hashchange event.
    setRoute(parseVendorHash(hash));
    if (currentHash() !== hash) {
      window.location.hash = hash;
    }
  }, []);

  return { route, navigate };
}
