import { useCallback, useEffect, useRef, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { useFormGuard } from '@/lib/formGuard';
import { loadSettings, saveSettings, toRequest } from '../api';
import { AttributeDialog } from '../components/AttributeDialog';
import { AttributesSection } from '../components/AttributesSection';
import { CodeBand } from '../components/CodeBand';
import { LayersSection } from '../components/LayersSection';
import { RulesSection } from '../components/RulesSection';
import { errorMessages, offlineBeforeSend } from '../errors';
import { faNumber, settingsErrors, type Attribute, type CodingSettings, type SettingsSnapshot } from '../model';

export type InventorySettingsPageProps = {
  /** UI hints only; the server authorizes every request again. Creating is the first save of a fiscal period. */
  canCreate: boolean;
  canEdit: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

const fingerprint = (settings: CodingSettings): string => JSON.stringify(toRequest(settings, null));

export function InventorySettingsPage({ canCreate, canEdit, onUnauthenticated }: InventorySettingsPageProps) {
  const [snapshot, setSnapshot] = useState<SettingsSnapshot | null>(null);
  const [draft, setDraft] = useState<CodingSettings | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [saveErrors, setSaveErrors] = useState<string[]>([]);
  const [saved, setSaved] = useState(false);
  const [saving, setSaving] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const errorBox = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState<{ key: string; before: Attribute } | null>(null);
  const unauthenticated = useRef(onUnauthenticated);
  unauthenticated.current = onUnauthenticated;

  const show = useCallback((next: SettingsSnapshot) => {
    setSnapshot(next);
    setDraft(next.settings);
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    setSnapshot(null);
    setDraft(null);
    setLoadError(null);
    setSaveErrors([]);
    loadSettings(controller.signal).then(
      (next) => {
        if (!controller.signal.aborted) show(next);
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && unauthenticated.current(reason))) return;
        setLoadError(errorMessages(reason, 'load')[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, show]);

  // The save buttons are far from the list of problems, so bring it into view.
  useEffect(() => {
    if (saveErrors.length > 0) errorBox.current?.scrollIntoView?.({ block: 'nearest' });
  }, [saveErrors]);

  const dirty = snapshot !== null && draft !== null && fingerprint(draft) !== fingerprint(snapshot.settings);
  const guard = useFormGuard({
    dirty,
    saving,
    errorMessage: dirty ? (saveErrors[0] ?? null) : null,
    title: 'تنظیمات انبار، کالا و ویژگی',
  });

  if (loadError) {
    return (
      <div className="flex flex-col items-start gap-3">
        <Alert tone="error">{loadError}</Alert>
        <Button type="button" variant="outline" size="lg" onClick={() => setAttempt((value) => value + 1)}>تلاش دوباره</Button>
      </div>
    );
  }
  if (!snapshot || !draft) {
    return <p role="status" className="p-6 text-sub">در حال دریافت تنظیمات…</p>;
  }

  const permitted = snapshot.saved ? canEdit : canCreate;
  const readOnly = !permitted || !snapshot.allowsWrites;
  const errors = settingsErrors(draft);
  // A period that has nothing saved yet can be saved unchanged (defaults or the copy of the previous period).
  const canSave = !readOnly && !saving && (dirty || !snapshot.saved);

  const change = (next: CodingSettings) => {
    setDraft(next);
    setSaveErrors([]);
    setSaved(false);
  };

  const revert = () => {
    guard.markClean();
    change(snapshot.settings);
  };

  const save = async () => {
    if (!canSave) return;
    setSaved(false);
    if (errors.length > 0) {
      setSaveErrors(errors);
      return;
    }
    if (navigator.onLine === false) {
      setSaveErrors([offlineBeforeSend]);
      return;
    }
    setSaving(true);
    setSaveErrors([]);
    try {
      show(await saveSettings(draft, snapshot));
      setSaved(true);
    } catch (reason) {
      if (reason instanceof UnauthenticatedError && unauthenticated.current(reason)) return;
      setSaveErrors(errorMessages(reason, 'save'));
    } finally {
      setSaving(false);
    }
  };

  const openAttribute = open ? draft.attributes.find((item) => item.key === open.key) : undefined;
  const replaceAttribute = (next: Attribute) =>
    change({ ...draft, attributes: draft.attributes.map((item) => (item.key === next.key ? next : item)) });
  const sectionProps = { settings: draft, onChange: change, readOnly: readOnly || saving, locked: snapshot.locked };

  const actions = readOnly ? null : (
    <>
      <Button type="button" variant="outline" size="lg" className="border-white/40 bg-white/10 text-white hover:bg-white/20 hover:text-white" disabled={!dirty || saving} onClick={revert}>
        انصراف
      </Button>
      <Button type="button" variant="lic-gold" size="lg" disabled={!canSave} onClick={() => void save()}>
        {saving ? 'در حال ذخیره…' : 'ذخیره تغییرات'}
      </Button>
    </>
  );

  return (
    <div className="flex flex-col gap-4">
      <CodeBand settings={draft} periodTitle={snapshot.periodTitle} actions={actions} />

      {saveErrors.length > 0 ? (
        <div ref={errorBox} role="alert" className="rounded-2xl border border-danger/30 bg-danger-soft px-4 py-3 text-danger">
          <b className="block">ذخیره انجام نشد</b>
          <ul className="text-sm">
            {saveErrors.slice(0, 5).map((message, i) => (
              <li key={i}>{message}</li>
            ))}
          </ul>
          {saveErrors.length > 5 ? <p className="text-sm">و {faNumber(saveErrors.length - 5)} مورد دیگر</p> : null}
          <Button type="button" variant="outline" size="lg" className="mt-2" onClick={() => setAttempt((value) => value + 1)}>
            بارگذاری اطلاعات تازه (تغییرات ذخیره‌نشده حذف می‌شود)
          </Button>
        </div>
      ) : null}

      {!snapshot.allowsWrites ? <Alert tone="info">تنظیمات دوره مالی بسته فقط قابل مشاهده است.</Alert> : null}
      {snapshot.allowsWrites && !permitted ? (
        <Alert tone="info">{snapshot.saved ? 'شما اجازه ویرایش تنظیمات انبار را ندارید.' : 'شما اجازه ایجاد تنظیمات انبار را ندارید.'}</Alert>
      ) : null}
      {snapshot.copiedFromPeriodTitle ? (
        <p className="rounded-2xl border border-line bg-warning-soft px-4 py-3 text-sm font-bold text-warning">
          این دوره هنوز تنظیمات ندارد؛ تنظیمات دوره «{snapshot.copiedFromPeriodTitle}» نمایش داده شده است. پس از بازبینی، ذخیره کنید.
        </p>
      ) : null}
      {snapshot.locked ? (
        <p className="rounded-2xl border border-line bg-warning-soft px-4 py-3 text-sm font-bold text-warning">
          در این دوره کالا تعریف شده است؛ لایه‌های کدینگ، ردیف کالا و جداکننده قابل تغییر نیست. ویژگی‌ای که در ترکیب کالا استفاده شده نیز جداگانه قفل است.
        </p>
      ) : null}

      <nav aria-label="بخش‌های صفحه" className="flex flex-wrap gap-2">
        {[['layers', 'لایه‌های کالا'], ['attrs', 'ویژگی‌ها'], ['rules', 'قواعد']].map(([id, label]) => (
          <button
            key={id}
            type="button"
            className="h-11 rounded-xl border border-line bg-white px-5 font-bold text-title outline-none hover:border-teal-deep focus-visible:ring-3 focus-visible:ring-teal-deep"
            onClick={() => document.getElementById(id ?? '')?.scrollIntoView({ block: 'start' })}
          >
            {label}
          </button>
        ))}
      </nav>

      <LayersSection {...sectionProps} />
      <AttributesSection
        {...sectionProps}
        lockedIds={snapshot.lockedAttributeIds}
        onOpen={(key) => {
          const before = draft.attributes.find((item) => item.key === key);
          if (before) setOpen({ key, before });
        }}
      />
      <RulesSection {...sectionProps} />

      <div className="sticky bottom-3 z-10 flex flex-wrap items-center gap-2 rounded-2xl border border-line bg-white px-4 py-2.5 shadow-lg">
        <p className="me-auto text-sm text-sub">
          {readOnly ? 'نمایش فقط خواندنی' : `تنظیمات برای دوره مالی ${snapshot.periodTitle} ذخیره می‌شود.`}
        </p>
        <p role="status" className="font-bold text-teal-deep">{saved && !dirty ? 'تنظیمات ذخیره شد.' : ''}</p>
        {readOnly ? null : (
          <>
            {errors.length > 0 ? <span className="text-sm font-bold text-danger">{faNumber(errors.length)} مورد باید اصلاح شود</span> : null}
            <Button type="button" variant="outline" size="lg" disabled={!dirty || saving} onClick={revert}>انصراف</Button>
            <Button type="button" size="lg" disabled={!canSave} onClick={() => void save()}>
              {saving ? 'در حال ذخیره…' : 'ذخیره تغییرات'}
            </Button>
          </>
        )}
      </div>

      {open && openAttribute ? (
        <AttributeDialog
          attribute={openAttribute}
          autoCode={draft.autoCode}
          readOnly={readOnly || saving}
          locked={openAttribute.id !== null && snapshot.lockedAttributeIds.includes(openAttribute.id)}
          onChange={replaceAttribute}
          onConfirm={() => setOpen(null)}
          onCancel={() => {
            replaceAttribute(open.before);
            setOpen(null);
          }}
        />
      ) : null}
    </div>
  );
}
