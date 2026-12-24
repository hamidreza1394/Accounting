import { useCallback, useEffect, useState, type KeyboardEvent } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { useNavigate } from '@/lib/router';
import { deleteRegion, loadOptions, saveRegion, storageErrors, type CenterOptions, type Region, type RegionFields, type RegionType } from './api';
import { storageChanged, useStorageChanges } from './changes';
import { fa, latinDigits, normalizedName } from './formModel';
import { regionTree } from './regionTree';
import { centersRoute } from './StorageCentersPage';
import './storage.css';

export type RegionsPageProps = {
  canCreate: boolean;
  canEdit: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

const typeLabel: Record<RegionType, string> = { country: 'کشور', province: 'استان', county: 'شهرستان', city: 'شهر' };
const types = Object.keys(typeLabel) as RegionType[];
const childType: Record<RegionType, RegionType> = { country: 'province', province: 'county', county: 'city', city: 'city' };
const NEW = 'new';

/** The region being edited: an existing one, or a new one that lives only here until it is saved. */
/** `base` is the stored region the fields started from; its row version is the one sent back. */
type Editing = { id: string; parentId: string | null; fields: RegionFields; base: Region | null };

const fieldsOf = ({ name, type, code, secondName, abbreviation, phonePrefix, assetCode }: Region): RegionFields => ({
  name,
  type,
  code,
  secondName,
  abbreviation,
  phonePrefix,
  assetCode,
});

export function RegionsPage({ canCreate, canEdit, canDelete, onUnauthenticated }: RegionsPageProps) {
  const navigate = useNavigate();
  const [data, setData] = useState<CenterOptions | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [open, setOpen] = useState<ReadonlySet<string> | null>(null);
  const [query, setQuery] = useState('');
  const [editing, setEditing] = useState<Editing | null>(null);
  const [message, setMessage] = useState('');
  const [errors, setErrors] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  /** What waits for the user to give up unsaved changes. */
  const [discard, setDiscard] = useState<Editing | null>(null);
  const [removing, setRemoving] = useState<Region | null>(null);
  const reload = useCallback(() => setAttempt((value) => value + 1), []);
  useStorageChanges(reload);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    loadOptions(controller.signal).then(
      (next) => {
        if (controller.signal.aborted) return;
        setData(next);
        // The first load opens the roots and selects the first one.
        const roots = next.regions.filter((item) => item.parentId === null);
        setOpen((current) => current ?? new Set(roots.map((item) => item.id)));
        const first = roots[0];
        setEditing((current) => {
          if (!current) return first ? { id: first.id, parentId: null, fields: fieldsOf(first), base: first } : null;
          // An untouched form follows the server; an edited one keeps its old version so saving cannot overwrite.
          if (!current.base || JSON.stringify(current.fields) !== JSON.stringify(fieldsOf(current.base))) return current;
          const fresh = next.regions.find((item) => item.id === current.id);
          return fresh ? { id: fresh.id, parentId: fresh.parentId, fields: fieldsOf(fresh), base: fresh } : null;
        });
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && onUnauthenticated(reason))) return;
        setLoadError(storageErrors(reason, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  const regions = data?.regions ?? [];
  const saved = regions.find((item) => item.id === editing?.id) ?? null;
  const dirty = editing !== null && (editing.id === NEW || (editing.base !== null && JSON.stringify(editing.fields) !== JSON.stringify(fieldsOf(editing.base))));
  const outdated = dirty && saved !== null && editing?.base !== null && saved.rowVersion !== editing?.base?.rowVersion;
  const [failure, setFailure] = useState<string | null>(null);
  /** The server answered with a refusal, so nothing was changed and the error may be dismissed. */
  const [refused, setRefused] = useState(false);
  useFormGuard({ dirty, saving: busy, errorMessage: failure, title: 'تقسیمات جغرافیایی' });

  const writes = data?.allowsWrites ?? false;
  const mayAdd = canCreate && writes;
  const readOnly = !writes || (editing?.id === NEW ? !canCreate : !canEdit);
  const isOpen = (id: string) => open?.has(id) ?? false;

  const show = (next: Editing) => {
    setEditing(next);
    setFailure(null);
    setMessage('');
    setErrors([]);
  };
  const choose = (next: Editing) => (dirty ? setDiscard(next) : show(next));

  const pick = (item: Region) => {
    if (item.id !== editing?.id) choose({ id: item.id, parentId: item.parentId, fields: fieldsOf(item), base: item });
  };
  const add = (parent: Region | null) => {
    if (parent) setOpen((current) => new Set([...(current ?? []), parent.id]));
    setQuery('');
    choose({
      id: NEW,
      base: null,
      parentId: parent?.id ?? null,
      fields: { name: '', type: parent ? childType[parent.type] : 'country', code: '', secondName: '', abbreviation: '', phonePrefix: '', assetCode: '' },
    });
  };

  const change = (patch: Partial<RegionFields>) => {
    setMessage('');
    setEditing((current) => (current ? { ...current, fields: { ...current.fields, ...patch } } : current));
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setRefused(false);
    setErrors([]);
    setFailure(null);
    setMessage('');
    try {
      await action();
    } catch (reason) {
      if (reason instanceof UnauthenticatedError && onUnauthenticated(reason)) return;
      if (reason instanceof ApiError && reason.problemCode === 'inventory_concurrency_conflict') reload();
      setRefused(reason instanceof ApiError && reason.status >= 400 && reason.status < 500);
      setErrors(storageErrors(reason, true));
      setFailure(storageErrors(reason, true)[0] ?? null);
    } finally {
      setBusy(false);
    }
  };

  const canSave = !readOnly && !busy && dirty;
  const save = () =>
    run(async () => {
      if (!editing || !data) return;
      if (!editing.fields.name.trim()) {
        setErrors(['عنوان منطقه الزامی است.']);
        return;
      }
      const result = await saveRegion(data.periodId, editing.parentId, editing.fields, editing.base);
      setData({ ...data, regions: [...data.regions.filter((item) => item.id !== result.id), result] });
      setEditing((current) => (current?.id === editing.id ? { id: result.id, parentId: result.parentId, fields: fieldsOf(result), base: result } : current));
      setMessage('ذخیره شد.');
      storageChanged();
    });

  const askRemove = (item: Region) => {
    setErrors([]);
    if (regions.some((other) => other.parentId === item.id)) {
      setMessage(`ابتدا زیرمجموعه‌های «${item.name}» را حذف کنید.`);
      return;
    }
    setRemoving(item);
  };
  const remove = () =>
    run(async () => {
      if (!removing || !data) return;
      const target = removing;
      setRemoving(null);
      await deleteRegion(data.periodId, target);
      setData({ ...data, regions: data.regions.filter((item) => item.id !== target.id) });
      // Whatever was selected while the request ran stays.
      setEditing((current) => (current?.id === target.id ? null : current));
      setMessage(`«${target.name}» حذف شد.`);
      storageChanged();
    });

  // The unsaved new region is shown in its place in the tree.
  const shown: Region[] =
    editing?.id === NEW ? [...regions, { ...editing.fields, id: NEW, parentId: editing.parentId, rowVersion: '' }] : [...regions];
  const nodes = regionTree(shown);
  const byId = new Map(nodes.map((node) => [node.id, node]));
  const term = normalizedName(query);
  const matching = new Set<string>();
  if (term) {
    for (const node of nodes) {
      if (!normalizedName(node.name).includes(term)) continue;
      for (let item = byId.get(node.id); item; item = byId.get(item.parentId ?? '')) matching.add(item.id);
    }
  }
  const visible = nodes.filter((node) => {
    if (term) return matching.has(node.id);
    for (let parent = node.parentId; parent; parent = byId.get(parent)?.parentId ?? null) if (!isOpen(parent)) return false;
    return true;
  });

  const path: string[] = [];
  for (let item = editing ? byId.get(editing.id) : undefined; item; item = byId.get(item.parentId ?? '')) {
    path.unshift(item.name || 'منطقهٔ جدید');
  }

  const keys = (event: KeyboardEvent) => {
    if ((event.ctrlKey || event.metaKey) && (event.code === 'KeyS' || event.key.toLowerCase() === 's')) {
      event.preventDefault();
      if (canSave) void save();
    }
  };

  return (
    <div className="sc" onKeyDown={keys}>
      <span className="text-xs text-[var(--sc-muted)]">انبار ‹ اطلاعات پایه ‹ معرفی</span>
      <header className="flex flex-wrap items-center gap-2.5">
        <h1 className="min-w-[260px] flex-1 text-xl font-bold">تقسیمات جغرافیایی (بخش‌ها)</h1>
        <button type="button" className="btn" onClick={() => navigate(centersRoute)}>
          بازگشت به فهرست
        </button>
        <button type="button" className="btn" disabled={!mayAdd} onClick={() => add(null)}>
          ＋ جدید در ریشه
        </button>
        <button type="button" className="btn pri" disabled={!canSave} onClick={() => void save()}>
          ذخیره
        </button>
      </header>
      {data && !writes ? (
        <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">
          دورهٔ مالی بسته است. بخش‌ها فقط خواندنی هستند.
        </div>
      ) : null}
      {loadError ? <ErrorState message={loadError} onRetry={reload} /> : null}
      {!data && !loadError ? <LoadingState label="در حال دریافت بخش‌ها…" /> : null}
      {errors.length > 0 ? (
        <Alert
          tone="error"
          action={
            refused ? (
              <button type="button" className="btn" onClick={() => { setErrors([]); setFailure(null); }}>
                متوجه شدم
              </button>
            ) : undefined
          }
        >
          {errors.join(' ')}
        </Alert>
      ) : null}
      {outdated && saved ? (
        <Alert tone="error">
          این منطقه را کاربر دیگری تغییر داده است.{' '}
          <button type="button" className="btn" onClick={() => show({ id: saved.id, parentId: saved.parentId, fields: fieldsOf(saved), base: saved })}>
            بارگذاری نسخهٔ تازه
          </button>
        </Alert>
      ) : null}

      {data ? (
        <div className="flex flex-wrap items-start gap-4">
          <section className="panel flex min-w-0 flex-[1_1_520px] flex-col gap-2.5 p-3.5" aria-label="درخت مناطق">
            <div className="flex flex-wrap gap-2">
              <input
                className="in min-w-[200px] flex-1"
                aria-label="جستجوی منطقه"
                placeholder="جستجوی استان، شهرستان یا شهر…"
                value={query}
                onChange={(event) => setQuery(event.target.value)}
              />
              <button type="button" className="btn" onClick={() => setOpen(new Set(regions.map((item) => item.id)))}>
                باز کردن همه
              </button>
              <button type="button" className="btn" onClick={() => setOpen(new Set())}>
                بستن همه
              </button>
            </div>
            <ul className="m-0 min-h-[500px] list-none p-0">
              {visible.length === 0 ? <li className="empty">{term ? 'منطقه‌ای با این نام پیدا نشد.' : 'هنوز منطقه‌ای تعریف نشده است.'}</li> : null}
              {visible.map((node) => {
                const count = shown.filter((item) => item.parentId === node.id).length;
                const expanded = term !== '' || isOpen(node.id);
                const label = node.name || 'منطقهٔ جدید';
                const real = node.id === NEW ? null : (regions.find((item) => item.id === node.id) ?? null);
                return (
                  <li
                    key={node.id}
                    className={`node${node.depth ? ' child' : ''}${node.id === editing?.id ? ' selected' : ''}`}
                    style={{ marginInlineStart: node.depth * 30 }}
                  >
                    {count > 0 ? (
                      <button
                        type="button"
                        className="sq"
                        aria-expanded={expanded}
                        aria-label={`${expanded ? 'بستن' : 'باز کردن'} ${label}`}
                        onClick={() =>
                          setOpen((current) => {
                            const next = new Set(current);
                            if (!next.delete(node.id)) next.add(node.id);
                            return next;
                          })
                        }
                      >
                        {expanded ? '−' : '+'}
                      </button>
                    ) : (
                      <span aria-hidden="true" className="w-[28px] flex-none text-center text-[#9fb3c4]">
                        ●
                      </span>
                    )}
                    <button
                      type="button"
                      className={`min-h-9 flex-1 border-0 bg-transparent text-start ${count ? 'font-semibold' : ''}`}
                      aria-current={node.id === editing?.id}
                      onClick={() => {
                        if (real) pick(real);
                      }}
                    >
                      {label}
                    </button>
                    <span className={`badge ${node.type}`}>{typeLabel[node.type]}</span>
                    <span className="min-w-[54px] text-center text-xs text-[var(--sc-muted)]">{count ? `${fa(count)} مورد` : ''}</span>
                    <button
                      type="button"
                      className="act text-[var(--sc-ok)]"
                      title="افزودن زیرمجموعه"
                      aria-label={`افزودن زیرمجموعهٔ ${label}`}
                      disabled={!mayAdd || !real}
                      onClick={() => {
                        if (real) add(real);
                      }}
                    >
                      ＋
                    </button>
                    <button
                      type="button"
                      className="act text-[var(--sc-danger)]"
                      title="حذف"
                      aria-label={`حذف ${label}`}
                      disabled={real ? !canDelete || !writes || busy : false}
                      onClick={() => (real ? askRemove(real) : setEditing(null))}
                    >
                      ✕
                    </button>
                  </li>
                );
              })}
            </ul>
          </section>

          <section className="panel grid flex-[1_1_380px] grid-cols-2 content-start gap-3 p-[18px]" aria-label="مشخصات منطقه">
            {editing ? (
              <fieldset className="contents" disabled={readOnly || busy}>
                <div className="col-span-2 rounded-[10px] bg-[#e8f4f5] px-3 py-2">{path.join('  ‹  ')}</div>
                <label className="l col-span-2">
                  عنوان منطقه *
                  <input className="in" maxLength={100} value={editing.fields.name} onChange={(event) => change({ name: event.target.value })} />
                </label>
                <label className="l">
                  نوع منطقه *
                  <select className="in" value={editing.fields.type} onChange={(event) => change({ type: event.target.value as RegionType })}>
                    {types.map((type) => (
                      <option key={type} value={type}>
                        {typeLabel[type]}
                      </option>
                    ))}
                  </select>
                </label>
                <label className="l">
                  کد منطقه
                  <input className="in" dir="ltr" maxLength={20} value={editing.fields.code} onChange={(event) => change({ code: latinDigits(event.target.value) })} />
                </label>
                <label className="l">
                  عنوان به زبان دوم
                  <input className="in" dir="ltr" maxLength={100} value={editing.fields.secondName} onChange={(event) => change({ secondName: event.target.value })} />
                </label>
                <label className="l">
                  مخفف عنوان
                  <input className="in" maxLength={20} value={editing.fields.abbreviation} onChange={(event) => change({ abbreviation: event.target.value })} />
                </label>
                <label className="l">
                  پیش‌شماره
                  <input className="in" dir="ltr" inputMode="tel" maxLength={10} value={editing.fields.phonePrefix} onChange={(event) => change({ phonePrefix: latinDigits(event.target.value) })} />
                </label>
                <label className="l">
                  کد دارایی
                  <input className="in" dir="ltr" maxLength={50} value={editing.fields.assetCode} onChange={(event) => change({ assetCode: latinDigits(event.target.value) })} />
                </label>
              </fieldset>
            ) : (
              <p className="empty col-span-2">یک منطقه را از درخت انتخاب کنید.</p>
            )}
            <div role="status" className="col-span-2 min-h-6 text-[var(--sc-warn)]">
              {message}
            </div>
          </section>
        </div>
      ) : null}

      <ConfirmDialog
        open={removing !== null}
        title={`حذف «${removing?.name ?? ''}»`}
        description="این منطقه حذف شود؟"
        confirmLabel="حذف"
        tone="danger"
        busy={busy}
        onConfirm={remove}
        onCancel={() => setRemoving(null)}
      />
      <ConfirmDialog
        open={discard !== null}
        title="تغییرات ذخیره نشده"
        description="تغییرات این منطقه کنار گذاشته شود؟"
        confirmLabel="کنار گذاشتن"
        tone="danger"
        busy={false}
        onConfirm={() => {
          if (discard) show(discard);
          setDiscard(null);
        }}
        onCancel={() => setDiscard(null)}
      />
    </div>
  );
}
