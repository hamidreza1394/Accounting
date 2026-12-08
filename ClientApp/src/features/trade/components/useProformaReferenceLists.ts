import { useEffect, useState } from 'react';
import { isAbortError } from '@/lib/staleGuard';
import { listCurrencies, listIncoterms, listPaymentMethods } from '../api/tradeClient';
import type { CurrencyRef, IncotermRef, PaymentMethodRef } from '../api/tradeTypes';

type ReferenceLists = {
  currencies: readonly CurrencyRef[];
  incoterms: readonly IncotermRef[];
  paymentMethods: readonly PaymentMethodRef[];
};

/**
 * The reference lists the Proforma forms pick from. A failed or empty answer is not a successful load:
 * `failed` stays true until a retry returns all three, and the typed form is never touched.
 */
export function useProformaReferenceLists(onUnauthenticated: (error: unknown) => boolean) {
  const [lists, setLists] = useState<ReferenceLists>({ currencies: [], incoterms: [], paymentMethods: [] });
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setFailed(false);
    const read = async <T,>(request: Promise<readonly T[]>): Promise<readonly T[]> => {
      try {
        const items = await request;
        if (items.length === 0 && !controller.signal.aborted) setFailed(true);
        return items;
      } catch (cause: unknown) {
        if (!controller.signal.aborted && !isAbortError(cause) && !onUnauthenticated(cause)) setFailed(true);
        return [];
      }
    };
    void Promise.all([
      read<CurrencyRef>(listCurrencies(controller.signal)),
      read<IncotermRef>(listIncoterms(controller.signal)),
      read<PaymentMethodRef>(listPaymentMethods(controller.signal)),
    ]).then(([currencies, incoterms, paymentMethods]) => {
      if (!controller.signal.aborted) setLists({ currencies, incoterms, paymentMethods });
    });
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  return { lists, failed, retry: () => setAttempt((value) => value + 1) };
}
