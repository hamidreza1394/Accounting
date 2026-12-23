import { useCallback, useContext, useEffect, useRef, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { PaneTabKeyContext, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { useFormGuard } from '@/lib/formGuard';
import { loadSettings, saveSettings, toRequest } from '../api';
import { AttributeDialog } from '../components/AttributeDialog';
import { AttributesSection } from '../components/AttributesSection';
import { CodeBand } from '../components/CodeBand';
import { LayersSection } from '../components/LayersSection';
import { RulesSection } from '../components/RulesSection';
import { contextChanged, errorMessages, offlineBeforeSend } from '../errors';
import { faNumber, settingsErrors, type Attribute, type CodingSettings, type SettingsSnapshot } from '../model';
import '@/styles/inventory-settings.css';

export type InventorySettingsPageProps = {
  companyName: string;
  /** Fiscal period the page header shows; another tab may have changed the one the server answers for. */
  periodId: string;
  /** UI hints only; the server authorizes every request again. Creating is the first save of a fiscal period. */
  canCreate: boolean;
  canEdit: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

const shownErrors = 5;

const fingerprint = (settings: CodingSettings): string => JSON.stringify(toRequest(settings, null));

export function InventorySettingsPage({ companyName, periodId, canCreate, canEdit, onUnauthenticated }: InventorySettingsPageProps) {
  const [snapshot, setSnapshot] = useState<SettingsSnapshot | null>(null);
  const [draft, setDraft] = useState<CodingSettings | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [saveErrors, setSaveErrors] = useState<string[]>([]);
  /** A sent save failed: edits hide its message but the form stays in Error until it is saved, reloaded or cancelled. */
  const [unresolved, setUnresolved] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [saving, setSaving] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const errorBox = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState<{ key: string; before: Attribute } | null>(null);
  // Workspace tabs stay mounted while hidden, but a dialog is drawn outside its tab. It is taken down while
  // another tab is active and comes back with the same draft.
  const tabs = useOptionalWorkspaceTabs();
  const paneKey = useContext(PaneTabKeyContext);
  const paneActive = tabs === null || paneKey === null || tabs.state.activeKey === paneKey;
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
        if (controller.signal.aborted) return;
        if (next.periodId.toLowerCase() !== periodId.toLowerCase()) setLoadError(contextChanged);
        else {
          // Only a fresh answer settles an unknown save; the route remounts the page for another period.
          setUnresolved(null);
          show(next);
        }
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && unauthenticated.current(reason))) return;
        setLoadError(errorMessages(reason, 'load')[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, periodId, show]);

  // The save buttons are far from the list of problems, so bring it into view.
  useEffect(() => {
    if (saveErrors.length > 0) errorBox.current?.scrollIntoView?.({ block: 'center' });
  }, [saveErrors]);

  const dirty = snapshot !== null && draft !== null && fingerprint(draft) !== fingerprint(snapshot.settings);
  const guard = useFormGuard({
    dirty,
    saving,
    // Also without edits: the first save of a period may fail with an unknown outcome.
    errorMessage: saveErrors[0] ?? unresolved,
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
  const canRevert = !saving && (dirty || saveErrors.length > 0 || unresolved !== null);
  const canSave = !readOnly && !saving && (dirty || !snapshot.saved);

  const change = (next: CodingSettings) => {
    setDraft(next);
    setSaveErrors([]);
    setSaved(false);
  };

  const revert = () => {
    guard.markClean();
    setUnresolved(null);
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
      setUnresolved(null);
      setSaved(true);
    } catch (reason) {
      if (reason instanceof UnauthenticatedError && unauthenticated.current(reason)) return;
      const messages = errorMessages(reason, 'save');
      setSaveErrors(messages);
      setUnresolved(messages[0] ?? null);
    } finally {
      setSaving(false);
    }
  };

  const openAttribute = open ? draft.attributes.find((item) => item.key === open.key) : undefined;
  const replaceAttribute = (next: Attribute) =>
    change({ ...draft, attributes: draft.attributes.map((item) => (item.key === next.key ? next : item)) });
  const sectionProps = { settings: draft, onChange: change, readOnly: readOnly || saving, locked: snapshot.locked };

  const saveText = saving ? 'در حال ذخیره…' : 'ذخیره تغییرات';
  const actions = readOnly ? null : (
    <>
      <button type="button" className="glassbtn" disabled={!canRevert} onClick={revert}>انصراف</button>
      <button type="button" className="goldbtn" disabled={!canSave} onClick={() => void save()}>{saveText}</button>
    </>
  );
  const structureLocked = snapshot.locked || snapshot.lockedAttributeIds.length > 0;
  let footNote = `تنظیمات برای دوره مالی ${snapshot.periodTitle} ذخیره می‌شود.`;
  if (readOnly) footNote = 'نمایش فقط خواندنی';
  else if (snapshot.locked) footNote = 'ساختار کد قفل است؛ عنوان‌ها و مقادیر قابل ویرایش‌اند.';

  return (
    <div className="inv page">
      <CodeBand settings={draft} companyName={companyName} periodTitle={snapshot.periodTitle} actions={actions} />

      {!snapshot.allowsWrites ? <Alert tone="info">تنظیمات دوره مالی بسته فقط قابل مشاهده است.</Alert> : null}
      {snapshot.allowsWrites && !permitted ? (
        <Alert tone="info">{snapshot.saved ? 'شما اجازه ویرایش تنظیمات انبار را ندارید.' : 'شما اجازه ایجاد تنظیمات انبار را ندارید.'}</Alert>
      ) : null}
      {snapshot.copiedFromPeriodTitle ? (
        <p className="notice">
          این دوره هنوز تنظیمات ندارد؛ تنظیمات دوره «{snapshot.copiedFromPeriodTitle}» نمایش داده شده است. پس از بازبینی، ذخیره کنید.
        </p>
      ) : null}

      <div className="info">
        <nav className="box nav" aria-label="بخش‌های صفحه">
          {[['layers', 'لایه‌های کالا'], ['attrs', 'ویژگی‌ها'], ['rules', 'قواعد']].map(([id, label], i) => (
            <button key={id} type="button" onClick={() => document.getElementById(id ?? '')?.scrollIntoView({ block: 'start' })}>
              <i aria-hidden="true">{faNumber(i + 1)}</i>{label}
            </button>
          ))}
        </nav>
        <div className={`box ${errors.length > 0 ? 'invalid' : 'ready'}`} aria-live="polite">
          <b>{errors.length > 0 ? `${faNumber(errors.length)} مورد باید اصلاح شود` : canSave ? '✓ آماده ذخیره' : '✓ تنظیمات کامل است'}</b>
          {errors.slice(0, shownErrors).map((message, i) => <div key={i} className="problem">{message}</div>)}
          {errors.length === 0 ? <div className="sub">عنوان‌ها و کدها کامل است.</div> : null}
          {errors.length > shownErrors ? <div className="sub">و {faNumber(errors.length - shownErrors)} مورد دیگر</div> : null}
        </div>
        <div className="box">
          <span className={`badge ${structureLocked ? 'locked' : 'open'}`}>{snapshot.locked ? 'دارای کالا · قفل' : structureLocked ? 'برخی ویژگی‌ها · قفل' : 'بدون کالا · باز'}</span>
          <div className="sub">
            {snapshot.locked
              ? 'در این دوره کالا تعریف شده است؛ لایه‌های کدینگ، ردیف کالا و جداکننده قابل تغییر نیست. هر ویژگی پس از استفاده در ترکیب کالا جداگانه قفل می‌شود.'
              : structureLocked
                ? 'ویژگی‌هایی که در ترکیب کالا استفاده شده‌اند قفل هستند؛ بقیهٔ ساختار قابل تغییر است.'
                : 'بعد از تعریف اولین کالا، لایه‌های کدینگ قفل می‌شود و هر ویژگی پس از استفاده در ترکیب کالا.'}{' '}
            تنظیمات {snapshot.periodTitle} به دوره بعد کپی می‌شود.
          </div>
        </div>
      </div>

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

      {saveErrors.length > 0 ? (
        <div ref={errorBox} role="alert" className="alert">
          <div>ذخیره تأیید نشد</div>
          {saveErrors.slice(0, shownErrors).map((message, i) => <div key={i} className="font-normal">{message}</div>)}
          {saveErrors.length > shownErrors ? <div className="font-normal">و {faNumber(saveErrors.length - shownErrors)} مورد دیگر</div> : null}
          <button type="button" className="ghost" onClick={() => setAttempt((value) => value + 1)}>
            بارگذاری اطلاعات تازه (تغییرات ذخیره‌نشده حذف می‌شود)
          </button>
        </div>
      ) : null}

      <div className="savebar">
        <span className="sub">{footNote}</span>
        <span role="status">{saved && !dirty ? 'تنظیمات ذخیره شد.' : ''}</span>
        {readOnly ? null : (
          <>
            <button type="button" className="ghost" disabled={!canRevert} onClick={revert}>انصراف</button>
            <button type="button" className="primary" disabled={!canSave} onClick={() => void save()}>{saveText}</button>
          </>
        )}
      </div>

      {paneActive && open && openAttribute ? (
        <AttributeDialog
          attribute={openAttribute}
          tabKey={paneKey ?? undefined}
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
