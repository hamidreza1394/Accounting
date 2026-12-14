import { useCallback, useEffect, useMemo, useState } from 'react';
import { isAbortError } from '@/lib/staleGuard';
import { listIncoterms } from '../api/tradeClient';
import type { IncotermRef } from '../api/tradeTypes';

export type IncotermsState = {
  status: 'loading' | 'ready' | 'error';
  incoterms: readonly IncotermRef[];
  retry: () => void;
};

/**
 * The ICC Incoterms 2020 catalog (`GET /trade/reference/incoterms`) for the profile publish form. A
 * failure leaves the page usable: the publish form falls back to the currently allowed codes and the
 * server validates the list alone.
 */
export function useIncoterms(onUnauthenticated: (error: unknown) => boolean): IncotermsState {
  const [state, setState] = useState<{ status: IncotermsState['status']; incoterms: readonly IncotermRef[] }>({
    status: 'loading',
    incoterms: [],
  });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setState((previous) => ({ status: 'loading', incoterms: previous.incoterms }));
    listIncoterms(controller.signal)
      .then((incoterms) => {
        if (!controller.signal.aborted) setState({ status: 'ready', incoterms });
      })
      .catch((cause: unknown) => {
        if (controller.signal.aborted || isAbortError(cause) || onUnauthenticated(cause)) return;
        setState({ status: 'error', incoterms: [] });
      });
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  const retry = useCallback(() => setAttempt((value) => value + 1), []);

  return useMemo(() => ({ ...state, retry }), [state, retry]);
}
