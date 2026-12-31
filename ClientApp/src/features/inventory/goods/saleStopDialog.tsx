import { useEffect, useId, useState } from 'react';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { JalaliDateField, dateToIso } from '@/components/ui/JalaliDateField';
import { storageChanged } from '../storage/changes';
import { fa } from '../storage/formModel';
import { changeSaleStop, goodsErrors, loadGoods, saleStopped, type Goods, type GoodsData } from './api';
import { saleStopReasons } from './saleStop';
import '../storage/storage.css';

const held = (item: Goods, today: string) => saleStopped(item.stock.saleStop, today);

/** Stops new sales of the chosen items, or lifts the stop of those that have one. */
export function SaleStopDialog({ goodsIds, onClose, onUnauthenticated }: {
  goodsIds: readonly string[];
  onClose: () => void;
  onUnauthenticated: (error: unknown) => boolean;
}) {
  const [data, setData] = useState<GoodsData | null>(null);
  const [reason, setReason] = useState('');
  const [until, setUntil] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const reasonId = useId();
  const untilId = useId();
  useEffect(() => {
    const control = new AbortController();
    loadGoods(control.signal).then(setData, (failure: unknown) => {
      if (!control.signal.aborted && !onUnauthenticated(failure)) setError(goodsErrors(failure, false).join(' '));
    });
    return () => control.abort();
  }, [onUnauthenticated]);

  const today = dateToIso(new Date());
  const chosen = data?.items.filter((item) => goodsIds.includes(item.id)) ?? [];
  const sellable = chosen.filter((item) => item.canSell);
  // A stop past its date no longer applies but is still stored, so lifting it stays possible.
  const stopped = chosen.filter((item) => item.stock.saleStop?.on);

  const send = async (items: readonly Goods[], on: boolean) => {
    if (!data || busy) return;
    setBusy(true);
    setError('');
    try {
      await changeSaleStop(data.periodId, items.map((item) => item.id), on ? { reason: reason.trim(), until } : null);
      storageChanged();
      onClose();
    } catch (failure) {
      if (!onUnauthenticated(failure)) setError(goodsErrors(failure, true).join(' '));
      setBusy(false);
    }
  };

  const summary = !data ? 'در حال دریافت…' : `${fa(chosen.length)} کالا انتخاب شده؛ ${fa(sellable.length)} کالا قابل فروش است`
    + `${chosen.some((item) => held(item, today)) ? ` و ${fa(chosen.filter((item) => held(item, today)).length)} کالا هم‌اکنون توقف دارد` : ''}.`;

  return (
    <ConfirmDialog
      open
      title={goodsIds.length > 1 ? 'توقف فروش گروهی' : 'توقف فروش'}
      description={summary}
      confirmLabel="توقف فروش"
      tone="danger"
      busy={busy}
      extraAction={stopped.length > 0 ? { label: 'رفع توقف', onClick: () => void send(stopped, false) } : null}
      onCancel={onClose}
      onConfirm={() => {
        if (!data) return;
        if (sellable.length === 0) setError('کالای قابل فروشی انتخاب نشده است.');
        else if (!reason.trim()) setError('دلیل توقف فروش را بنویسید.');
        else if (until && until < today) setError('«تا تاریخ» را از امروز به بعد وارد کنید.');
        else void send(sellable, true);
      }}
    >
      <div className="sc flex flex-col gap-2">
        {error ? <Alert tone="error">{error}</Alert> : null}
        <label className="l" htmlFor={reasonId}>دلیل توقف</label>
        <input id={reasonId} className="in" aria-required maxLength={80} autoComplete="off" value={reason} onChange={(event) => setReason(event.target.value)} />
        <div className="flex flex-wrap gap-2">
          {saleStopReasons.map((entry) => (
            <button key={entry} type="button" className="btn" aria-pressed={reason === entry} onClick={() => setReason(entry)}>{entry}</button>
          ))}
        </div>
        <label htmlFor={untilId}>تا تاریخ (خالی: تا رفع دستی)</label>
        <JalaliDateField id={untilId} value={until} min={today} disabled={busy} onChange={setUntil} />
        <p className="muted">کل کالا متوقف می‌شود. برای توقف ترکیب‌های خاص، فرم همان کالا را باز کنید.</p>
      </div>
    </ConfirmDialog>
  );
}
