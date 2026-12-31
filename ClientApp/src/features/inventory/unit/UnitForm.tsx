import { useCallback, useContext, useEffect, useId, useRef, useState } from 'react';
import { ApiError, UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useFormGuard } from '@/lib/formGuard';
import { StaleChanges } from '../storage/StaleChanges';
import type { CenterStatus } from '../storage/api';
import { DiscardDialog } from '../storage/DiscardDialog';
import { useDocumentTitle, useLocation, useNavigate } from '@/lib/router';
import { contextChangedMessage, newUploadId, statusLabel } from '../storage/api';
import { storageChanged } from '../storage/changes';
import { copiedName, fa, statusChoices } from '../storage/formModel';
import { RelatedGoods, unitRole } from '../goods/RelatedGoods';
import { TabList } from '../storage/formParts';
import { AuditTab, ChatTab, FilesTab, NotesTab, ProcessTab, StatusLogTab, type HistoryState, type PendingFile } from '../storage/FormTabs';
import { PrintDialog } from '../../print/PrintDialog';
import { unitsPrint } from './print';
import { useShortcuts } from '../storage/shortcuts';
import { OpenPicker } from '../storage/OpenPicker';
import { statusActions, Toolbar } from '../storage/Toolbar';
import { LockBar, useSectionLock } from '../storage/sectionLock';
import {
  deleteUnit,
  loadUnit,
  loadUnitHistory,
  loadUnitOptions,
  loadUnits,
  removeUnitAttachment,
  saveUnit,
  unitAttachmentUrl,
  unitErrors,
  unitsRoute,
  uploadUnitAttachment,
  type UnitDetail,
  type UnitDraft,
  type UnitOptions,
} from './api';
import type { Note } from '../storage/api';
import { unitText } from './text';
import '../storage/storage.css';

export type UnitFormProps = {
  /** Null for a new unit. */
  unitId: string | null;
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit: boolean;
  canDeactivate: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type After = 'stay' | 'new' | 'close';
type TabId = 'main' | 'log' | 'audit' | 'chat' | 'notes' | 'files' | 'proc' | 'goods';
const maxAttachmentBytes = 5 * 1024 * 1024;
const maxAttachments = 20;

/** The server's limit of a unit title, as the input above enforces it. */
const maxNameLength = 100;

const blankDraft = (): UnitDraft => ({ name: '', shortName: '', dimension: '', status: 'active', statusReason: '', notes: [], messages: [] });
const draftOf = (detail: UnitDetail): UnitDraft => ({
  name: detail.name,
  shortName: detail.shortName,
  dimension: detail.dimension,
  status: detail.status,
  statusReason: detail.statusReason,
  notes: detail.notes,
  messages: detail.messages,
});

/** A title as the server stores it, so what was sent is recognised in what came back. */
const cleaned = (text: string) => text.replace(/[يى]/g, 'ی').replace(/ك/g, 'ک').replace(/\s+/g, ' ').trim();

/**
 * A create that was stored but never answered: the stored record, with only what was typed since that attempt laid
 * over it. What someone else changed meanwhile is kept, never overwritten or removed.
 */
function reconcile(draft: UnitDraft, sent: UnitDraft, stored: UnitDetail): UnitDraft {
  const base = draftOf(stored);
  const field = <K extends 'name' | 'shortName' | 'dimension' | 'status' | 'statusReason'>(key: K): UnitDraft[K] =>
    draft[key] !== sent[key] ? draft[key] : base[key];
  // Each sent note is matched with one stored note at most, so two alike stay two.
  const unmatched = [...base.notes];
  const twin = new Map<string, Note>();
  for (const note of sent.notes) {
    const at = unmatched.findIndex((other) => cleaned(other.title) === cleaned(note.title) && cleaned(other.text) === cleaned(note.text));
    if (at >= 0) twin.set(note.key, unmatched.splice(at, 1)[0]!);
  }
  const notes: Note[] = [...base.notes];
  for (const note of sent.notes) {
    const match = twin.get(note.key);
    if (match && !draft.notes.some((other) => other.key === note.key)) notes.splice(notes.indexOf(match), 1);
  }
  for (const note of draft.notes) {
    const before = sent.notes.find((other) => other.key === note.key);
    const match = twin.get(note.key);
    if (!before) notes.push(note);
    else if (note.title !== before.title || note.text !== before.text || note.isPinned !== before.isPinned) {
      // Changed since the attempt: it goes onto its stored copy, or is kept as a note of its own.
      // Only the fields the user really changed are written, so what a colleague set in between
      // (a pin, say) survives the recovery instead of being overwritten from the stale attempt.
      if (match) {
        notes[notes.indexOf(match)] = {
          ...match,
          ...(note.title !== before.title ? { title: note.title } : {}),
          ...(note.text !== before.text ? { text: note.text } : {}),
          ...(note.isPinned !== before.isPinned ? { isPinned: note.isPinned } : {}),
        };
      } else notes.push(note);
    }
  }
  const later = draft.messages.filter((message) => !sent.messages.some((other) => other.key === message.key));
  return {
    name: field('name'),
    shortName: field('shortName'),
    dimension: field('dimension'),
    status: field('status'),
    statusReason: field('statusReason'),
    notes,
    messages: [...base.messages, ...later],
  };
}

/** What the server would store, so spaces alone are not a change. */
const comparable = (draft: UnitDraft) =>
  JSON.stringify({ ...draft, name: draft.name.trim(), shortName: draft.shortName.trim(), statusReason: draft.statusReason.trim() });

/** Chooses the attempt whose payload most closely matches the record the server actually stored. */
function sentMatchScore(sent: UnitDraft, stored: UnitDetail): number {
  const actual = draftOf(stored);
  let score = 0;
  for (const key of ['name', 'shortName', 'dimension', 'status', 'statusReason'] as const) {
    if (cleaned(String(sent[key])) === cleaned(String(actual[key]))) score += 2;
  }
  // Stored notes are matched by content, one to one: a newly stored note's key is the server's, not the
  // draft key the attempt sent, and two alike stay two instead of scoring one twice.
  const unmatchedNotes = [...actual.notes];
  for (const note of sent.notes) {
    const at = unmatchedNotes.findIndex((other) => cleaned(other.title) === cleaned(note.title) &&
      cleaned(other.text) === cleaned(note.text) && other.isPinned === note.isPinned);
    if (at >= 0) {
      unmatchedNotes.splice(at, 1);
      score += 4;
    }
  }
  // Message IDs are assigned by the server; match persisted messages by content, not draft keys.
  const unmatchedMessages = [...actual.messages];
  for (const message of sent.messages) {
    const at = unmatchedMessages.findIndex((other) => cleaned(other.text) === cleaned(message.text));
    if (at >= 0) {
      unmatchedMessages.splice(at, 1);
      score += 4;
    }
  }
  return score;
}

export function UnitForm({ unitId, canCreate, canEdit, canDeactivate, canDelete, onUnauthenticated }: UnitFormProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const location = useLocation();
  /** Set by the list's delete command: the record opens here and asks before it is removed. */
  const deleteAsked = new URLSearchParams(location.search).has('delete');
  /** The record a new form was asked to copy. */
  const copyFrom = new URLSearchParams(location.search).get('from');
  // A copy is not editable before its source has arrived, or the answer would replace what was typed meanwhile.
  const [copying, setCopying] = useState(copyFrom !== null);
  /** Set once the copied source is in the draft; until then a refused copy has to replace the loading state. */
  const copied = useRef(false);
  const [confirmReload, setConfirmReload] = useState(false);
  const [printing, setPrinting] = useState(false);
  const askDeleteRef = useRef<(() => void) | null>(null);
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);

  const [options, setOptions] = useState<UnitOptions | null>(null);
  const [detail, setDetail] = useState<UnitDetail | null>(null);
  const [draft, setDraft] = useState<UnitDraft>(blankDraft);
  const [baseline, setBaseline] = useState<UnitDraft>(blankDraft);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [errors, setErrors] = useState<string[]>([]);
  const [stale, setStale] = useState<'changed' | 'gone' | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [tab, setTab] = useState<TabId>('main');
  const [picking, setPicking] = useState(false);
  const closePicker = useCallback(() => setPicking(false), []);
  const [attempt, setAttempt] = useState(0);
  /** Bumped when a write that leaves the row version unchanged (attachments) still wrote history. */
  const [historyAttempt, setHistoryAttempt] = useState(0);
  const [history, setHistory] = useState<HistoryState>({ entries: null, error: null });
  const [dialog, setDialog] = useState<'delete' | null>(null);
  const [message, setMessage] = useState('');
  const [pending, setPending] = useState<PendingFile[]>([]);
  const [removed, setRemoved] = useState<string[]>([]);
  /** Counts «ذخیره و جدید», so the editors kept mounted start empty for the next unit. */
  const [generation, setGeneration] = useState(0);
  const { locked, toggle: toggleLock } = useSectionLock(generation);
  const tabsId = useId();
  /** Names the record a create makes, so it can be found again when the answer is lost. */
  const createId = useRef(newUploadId());
  const createSent = useRef(false);
  /** Set when reading the record is refused (a user without the view permission), so recovery knows the read can never succeed. */
  const detailReadForbidden = useRef(false);
  /** Every payload sent with this create id; recovery matches the stored record to the attempt that actually won. */
  const sentDrafts = useRef<UnitDraft[]>([]);
  /** `now`: close this tab; `whenHidden`: close it once the record's own tab is active. */
  const [leaving, setLeaving] = useState<'now' | 'whenHidden' | null>(null);
  const [failure, setFailure] = useState<string | null>(null);

  const dirty = comparable(draft) !== comparable(baseline) || pending.length > 0 || removed.length > 0;
  const title = unitId ? `${unitText.noun} ${detail?.name ?? ''}`.trim() : unitText.newTitle;
  useDocumentTitle(title);
  const [unsentChat, setUnsentChat] = useState(false);
  const [unsentNote, setUnsentNote] = useState(false);
  const [discardFor, setDiscardFor] = useState<After | null>(null);
  // The save lives below the loading states, which hooks must not follow.
  const saveAndClose = useRef<() => void>(() => {});
  const onSaveAndClose = useCallback(() => saveAndClose.current(), []);
  const guard = useFormGuard({ dirty: (dirty || unsentChat || unsentNote) && leaving === null, saving: busy, errorMessage: failure, title, onSaveAndClose });

  const failed = useCallback(
    (error: unknown) => error instanceof UnauthenticatedError && onUnauthenticated(error),
    [onUnauthenticated],
  );
  /** The record a «new» form has already stored, so reloading it does not blank the form. */
  const stored = useRef<string | null>(null);
  stored.current = detail?.id ?? null;
  /** The period this form was opened in; writes never follow another browser tab to a different one. */
  const openedPeriod = useRef<string | null>(null);
  /** The latest draft, so a late refresh can tell that the user typed in the meantime. */
  const latestDraft = useRef(draft);
  latestDraft.current = draft;

  /** Takes over what the server stored; files still waiting to be uploaded or removed are kept. */
  const rebase = useCallback((next: UnitDetail) => {
    const value = draftOf(next);
    setDetail(next);
    setDraft(value);
    setBaseline(value);
  }, []);
  const show = useCallback((next: UnitDetail) => {
    rebase(next);
    setPending([]);
    setRemoved([]);
  }, [rebase]);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    setStale(null);
    setErrors([]);
    setFailure(null);
    const recordId = unitId ?? stored.current;
    const draftAtStart = latestDraft.current;
    loadUnitOptions(controller.signal)
      .then(async (next) => {
        if (controller.signal.aborted) return;
        if (openedPeriod.current !== null && next.periodId !== openedPeriod.current) {
          setErrors([contextChangedMessage]);
          if (copyFrom !== null && !copied.current) {
            // The gate above shows the error only once the loading state is behind it.
            setCopying(false);
            setLoadError(contextChangedMessage);
          }
          return;
        }
        openedPeriod.current = next.periodId;
        const record = recordId ? await loadUnit(recordId, controller.signal) : null;
        if (controller.signal.aborted) return;
        setOptions(next);
        if (!record) {
          if (!copyFrom) return;
          // Until the source arrives the form stays shut, so a retry cannot be edited over and then replaced.
          setCopying(true);
          const source = await loadUnit(copyFrom, controller.signal);
          if (controller.signal.aborted) return;
          if (source.periodId !== openedPeriod.current) {
            // The source was read in another period; its values would be saved into this period's unit.
            setErrors([contextChangedMessage]);
            setCopying(false);
            setLoadError(contextChangedMessage);
            return;
          }
          // Notes and messages belong to the original; the title gives way to the suffix, within the server's limit.
          setDraft({ ...draftOf(source), name: copiedName(source.name, maxNameLength), status: 'active', statusReason: '', notes: [], messages: [] });
          copied.current = true;
          setCopying(false);
          return;
        }
        if (record.periodId !== openedPeriod.current) {
          // Another tab moved the context between the two reads, so the record answers in another
          // period than the form's own: it is not adopted, and the save would be refused anyway.
          setErrors([contextChangedMessage]);
          return;
        }
        if (latestDraft.current !== draftAtStart) setMessage(unitText.refreshKeptEdits);
        else rebase(record);
      })
      .catch((error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        // A copy that never loaded must show why, not keep the loading state forever.
        setCopying(false);
        setLoadError(unitErrors(error, false)[0] ?? null);
        setErrors(unitErrors(error, false));
      });
    return () => controller.abort();
  }, [unitId, attempt, failed, rebase]);

  // History feeds its two tabs and the count on the tab.
  const version = detail?.rowVersion;
  useEffect(() => {
    if (!unitId) return undefined;
    const controller = new AbortController();
    loadUnitHistory(unitId, controller.signal).then(
      (entries) => {
        if (!controller.signal.aborted) setHistory({ entries, error: null });
      },
      (error: unknown) => {
        if (controller.signal.aborted || failed(error)) return;
        setHistory({ entries: null, error: unitErrors(error, false)[0] ?? null });
      },
    );
    return () => controller.abort();
    // historyAttempt: an attachment save writes history without changing the row version, so the
    // version alone would leave the history of a successful attachment sync stale.
  }, [unitId, version, historyAttempt, failed]);

  const closeThisTab = useCallback(() => {
    const own = tabs?.state.tabs.find((entry) => entry.key === tabKey);
    if (tabs && own) tabs.forceClose(own);
    else navigate(unitsRoute);
  }, [tabs, tabKey, navigate]);

  // After a create the record opens in its own tab; the "new" tab closes once it is no longer active.
  const activeKey = tabs?.state.activeKey;
  useEffect(() => {
    if (leaving === null || busy) return;
    if (leaving === 'whenHidden' && tabs && activeKey === tabKey) return;
    setLeaving(null);
    closeThisTab();
  }, [leaving, busy, activeKey, tabKey, tabs, closeThisTab]);

  const loaded = detail !== null;
  useEffect(() => {
    // A hidden tab waits: navigating from it would take the screen back from the one in front.
    if (tabs && tabKey !== null && activeKey !== tabKey) return;
    if (!deleteAsked || !loaded || !askDeleteRef.current) return;
    askDeleteRef.current();
    navigate(location.pathname, { replace: true });
  }, [deleteAsked, loaded, location.pathname, navigate, tabs, tabKey, activeKey]);

  // A failed reload keeps the form, and with it the text not yet sent.
  if (loadError && !detail) return <ErrorState message={loadError} onRetry={() => setAttempt((value) => value + 1)} />;
  if (!options || (unitId ? !detail : copying)) return <LoadingState label={unitText.loading} />;

  const allowsWrites = detail?.allowsWrites ?? options.allowsWrites;
  const periodId = options.periodId;
  const readOnly = !allowsWrites || !(unitId ? canEdit : canCreate) || stale !== null;
  const savedAttachments = (detail?.attachments ?? []).filter((item) => !removed.includes(item.id));
  const change = (patch: Partial<UnitDraft>) => {
    setSaved(false);
    setMessage('');
    setDraft((current) => ({ ...current, ...patch }));
  };

  const report = (error: unknown) => {
    if (failed(error)) return;
    if (error instanceof ApiError && error.problemCode === 'inventory_concurrency_conflict') setStale('changed');
    else if (error instanceof ApiError && error.problemCode === 'storage_not_found') setStale('gone');
    else setErrors(unitErrors(error, true));
    setFailure(unitErrors(error, true)[0] ?? null);
  };

  const run = async (action: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setErrors([]);
    setFailure(null);
    setMessage('');
    setSaved(false);
    try {
      await action();
    } catch (error) {
      report(error);
    } finally {
      setBusy(false);
    }
  };

  /** Uploads and removals run after the record is saved; what fails stays pending. */
  const syncAttachments = async (id: string, periodId: string, deleted: Set<string>) => {
    for (const attachmentId of removed) {
      await removeUnitAttachment(id, periodId, attachmentId);
      deleted.add(attachmentId);
      setRemoved((current) => current.filter((item) => item !== attachmentId));
    }
    for (const item of pending) {
      await uploadUnitAttachment(id, periodId, item.id, item.file);
      setPending((current) => current.filter((entry) => entry.id !== item.id));
    }
  };

  const missing = [
    !draft.name.trim() && unitText.name,
    !draft.dimension && unitText.dimension,
    draft.status !== 'active' && !draft.statusReason.trim() && unitText.statusReason,
  ].filter(Boolean);

  const save = (after: After, discard = false) =>
    run(async () => {
      // Both leave this form: what was typed but not sent goes only if the user says so.
      if (after !== 'stay' && (unsentChat || unsentNote) && !discard) {
        setDiscardFor(after);
        return;
      }
      // A stored record with nothing changed has nothing to write.
      if (unitId && !dirty && !unsentChat && !unsentNote) {
        if (after === 'new') openInNewTab(`${unitsRoute}/new`);
        else if (after === 'close') setLeaving('now');
        else setMessage('تغییری برای ذخیره نیست.');
        return;
      }
      if (missing.length > 0) {
        setTab('main');
        setErrors([unitText.missing(missing as string[])]);
        return;
      }
      // A new record whose files failed is already stored: saving again updates it instead of adding a second one.
      const known = unitId ?? detail?.id ?? null;
      detailReadForbidden.current = false;
      const findCreated = () =>
        loadUnit(createId.current).catch((error: unknown) => {
          if (error instanceof ApiError && (error.status === 404 || error.problemCode === 'storage_not_found')) return null;
          if (error instanceof ApiError && error.status === 403) {
            // Reading needs the view permission; a user without it can never look the record up,
            // and the answers below decide from what the server itself says instead.
            detailReadForbidden.current = true;
            return null;
          }
          throw error;
        });
      /** Takes over the record an unanswered create stored; null when the rest of the save must wait. */
      const recover = (earlier: UnitDetail): UnitDetail | null => {
        // The record is read in the period shared by all tabs; another period's row is not this one.
        if (earlier.periodId !== periodId) {
          setErrors([contextChangedMessage]);
          return null;
        }
        // The exact payload of the attempt whose answer was lost; the record's own id proves which create made it.
        const sent = sentDrafts.current.reduce<UnitDraft | null>((best, candidate) =>
          best === null || sentMatchScore(candidate, earlier) > sentMatchScore(best, earlier) ? candidate : best, null) ?? draft;
        const merged = reconcile(draft, sent, earlier);
        rebase(earlier);
        storageChanged();
        // Anything typed since that attempt stays on screen and is saved only when asked again.
        if (comparable(merged) !== comparable(draftOf(earlier))) {
          setDraft(merged);
          setMessage(unitText.storedEarlier);
          return null;
        }
        return earlier;
      };
      let result: UnitDetail | null = null;
      if (!known && createSent.current) {
        const earlier = await findCreated();
        if (earlier) {
          result = recover(earlier);
          if (!result) return;
        }
      }
      if (!result) {
        createSent.current = !known;
        // The whole payload, notes and messages included: recovery never falls back to another attempt.
        if (!known) sentDrafts.current.push(draft);
        try {
          result = await saveUnit(known, periodId, detail?.rowVersion ?? null, draft, known ? undefined : createId.current);
        } catch (error) {
          if (known || !(error instanceof ApiError && error.problemCode === 'inventory_unit_already_created')) {
            // A 4xx answer proves that nothing was stored, so the next attempt is not recovered against this payload.
            if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
              sentDrafts.current = [];
              createSent.current = false;
            }
            throw error;
          }
          // The first attempt was stored after all; if it is not to be found, it was removed since.
          const earlier = await findCreated();
          if (!earlier) {
            if (detailReadForbidden.current) {
              // A user without the view permission cannot read the stored record, but the server has
              // just confirmed it by this create id: nothing is duplicated, so the form lets the
              // stored unit go and opens blank instead of looping on a refusal it cannot pass.
              storageChanged();
              createId.current = newUploadId();
              createSent.current = false;
              sentDrafts.current = [];
              const value = blankDraft();
              setDraft(value);
              setBaseline(value);
              setPending([]);
              setRemoved([]);
              setGeneration((current) => current + 1);
              setSaved(true);
              setMessage(unitText.storedUnread);
              return;
            }
            setStale('gone');
            return;
          }
          result = recover(earlier);
          if (!result) return;
        }
      }
      storageChanged();
      // Stored: whatever fails from here on, a retry must update this record with its new version.
      rebase(result);
      const hasFiles = pending.length > 0 || removed.length > 0;
      if (hasFiles) {
        const deleted = new Set<string>();
        try {
          await syncAttachments(result.id, periodId, deleted);
        } catch (error) {
          if (failed(error)) return;
          const problems = [unitText.filesIncomplete, ...unitErrors(error, true)];
          // Some changes may have reached the server, so the attachment list is read again.
          await loadUnit(result.id).then(
            (fresh) => {
              rebase({ ...result, attachments: fresh.attachments });
              const uploaded = new Set(fresh.attachments.map((item) => item.id));
              setPending((current) => current.filter((entry) => !uploaded.has(entry.id)));
              // A removal whose answer was lost is done: the file is no longer listed, so it stops blocking the form.
              setRemoved((current) => current.filter((id) => uploaded.has(id)));
            },
            (reloadError: unknown) => {
              if (failed(reloadError)) return;
              rebase({ ...result, attachments: result.attachments.filter((item) => !deleted.has(item.id)) });
              problems.push(unitText.filesNotReread);
            },
          );
          setErrors(problems);
          setFailure(problems[0] ?? null);
          return;
        }
        // The attachments and their history entries are stored without a new row version, so the
        // history is read again even though the version the form already has is still current.
        setHistoryAttempt((current) => current + 1);
      }
      if (unitId) {
        show(hasFiles ? await loadUnit(unitId) : result);
        setSaved(true);
        setMessage('');
        if (after === 'new') openInNewTab(`${unitsRoute}/new`);
        // Closed by the effect above, after the form is registered as clean.
        if (after === 'close') setLeaving('now');
        return;
      }
      if (after === 'new') {
        const next = await loadUnitOptions();
        // The unit is stored; only the empty form is withheld from another period.
        if (next.periodId !== openedPeriod.current) {
          setSaved(true);
          setMessage('');
          setErrors([contextChangedMessage]);
          return;
        }
        createId.current = newUploadId();
        createSent.current = false;
        sentDrafts.current = [];
        const value = blankDraft();
        setOptions(next);
        setDetail(null);
        setDraft(value);
        setBaseline(value);
        setPending([]);
        setRemoved([]);
        setGeneration((current) => current + 1);
        setSaved(true);
        setMessage('');
        setTab('main');
        return;
      }
      // Moving to the record's own page would drop the unsent text, so the form stays where it is.
      if (after === 'stay' && (unsentChat || unsentNote)) {
        show(hasFiles ? await loadUnit(result.id) : result);
        setSaved(true);
        return;
      }
      if (after === 'stay') navigate(`${unitsRoute}/${result.id}`);
      // Without tabs the record page simply replaces this one.
      if (after === 'stay' && !tabs) return;
      setLeaving(after === 'stay' ? 'whenHidden' : 'now');
    });
  saveAndClose.current = () => void save('close');

  const confirmDelete = () =>
    run(async () => {
      if (!detail) return;
      await deleteUnit(detail.id, periodId, detail.rowVersion);
      setDialog(null);
      setBaseline(draft);
      setPending([]);
      setRemoved([]);
      storageChanged();
      closeThisTab();
    });

  const addFiles = (files: File[]) => {
    if (readOnly) return;
    // Uploading needs the edit permission, also for a center that is being created.
    if (!canEdit) {
      setMessage(unitText.filesNeedEdit);
      return;
    }
    if (busy) {
      setMessage(unitText.filesWaitForSave);
      return;
    }
    if (files.some((file) => file.size > maxAttachmentBytes || file.size === 0)) {
      setMessage(unitText.fileSize);
    }
    const accepted = files
      .filter((file) => file.size > 0 && file.size <= maxAttachmentBytes)
      // The id stays with the file, so sending it again after a lost answer stores it once.
      .map((file) => ({ id: newUploadId(), file }));
    if (savedAttachments.length + pending.length + accepted.length > maxAttachments) {
      setMessage(unitText.fileCount(fa(maxAttachments)));
      return;
    }
    setPending((current) => [...current, ...accepted]);
  };
  const removeFile = (id: string) => {
    if (pending.some((item) => item.id === id)) setPending((current) => current.filter((item) => item.id !== id));
    else setRemoved((current) => [...current, id]);
  };

  const canSave = !readOnly && !busy;
  const section = tab === 'notes' || tab === 'files' ? tab : null;
  // Why writing is off, said on the buttons it turns off.
  const noWrite = !allowsWrites
    ? 'دورهٔ مالی بسته است و فقط خواندنی است.'
    : !(unitId ? canEdit : canCreate)
      ? `دسترسی ${unitId ? 'ویرایش' : 'ایجاد'} ندارید.`
      : stale !== null
        ? 'این رکورد در جای دیگری تغییر کرده است.'
        : undefined;
  const stillNew = unitId === null ? 'در حال تعریف رکورد جدید هستید.' : undefined;
  const discardAndReload = () => {
    setConfirmReload(false);
    setDraft(baseline);
    setPending([]);
    setRemoved([]);
    setUnsentChat(false);
    setUnsentNote(false);
    setGeneration((current) => current + 1);
    setAttempt((value) => value + 1);
  };
  const savedStatus = detail?.status ?? 'active';
  const status = statusChoices.find((choice) => choice.value === draft.status) ?? statusChoices[0]!;
  const code = detail?.code ?? options.nextCode;
  const historyCount = history.entries?.reduce((sum, entry) => sum + entry.changes.length, 0) ?? 0;

  const askDelete = () => {
    setErrors([]);
    if (detail && (detail.notes.length || detail.messages.length || detail.attachments.length)) {
      setMessage(unitText.deleteRefused);
      return;
    }
    setDialog('delete');
  };
  askDeleteRef.current = canDelete && allowsWrites ? askDelete : null;

  const tabItems: { id: TabId; label: string; count?: number }[] = [
    { id: 'main', label: unitText.tabs.main },
    { id: 'log', label: unitText.tabs.log },
    { id: 'audit', label: unitText.tabs.audit, ...(historyCount ? { count: historyCount } : {}) },
    { id: 'chat', label: unitText.tabs.chat, ...(draft.messages.length ? { count: draft.messages.length } : {}) },
    { id: 'notes', label: unitText.tabs.notes, ...(draft.notes.length ? { count: draft.notes.length } : {}) },
    { id: 'files', label: unitText.tabs.files, ...(savedAttachments.length + pending.length ? { count: savedAttachments.length + pending.length } : {}) },
    { id: 'proc', label: unitText.tabs.proc },
    { id: 'goods', label: 'کالاهای مرتبط' },
  ];
  // A record that is not stored yet shows only what can be filled in for it.
  const shownTabs = unitId || detail ? tabItems : tabItems.filter((item) => item.id === 'main' || item.id === 'notes');
  const newRecordHistory: HistoryState = unitId ? history : { entries: [], error: null };

  return (
    <div className="sc" ref={root}>
      {!allowsWrites ? (
        <div role="status" className="rounded-[10px] bg-[var(--sc-soft)] px-3.5 py-2">
          {unitText.closedPeriod}
        </div>
      ) : null}
      {stale === 'changed' ? (
        <Alert tone="warning" action={<Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>{unitText.loadFresh}</Button>}>
          {unitText.changedElsewhere}
          <StaleChanges
            mine={draft}
            load={async () => draftOf(await loadUnit(unitId ?? detail?.id ?? ''))}
            fields={[
              ['name', unitText.name],
              ['shortName', 'نام کوتاه'],
              ['dimension', unitText.dimension, (value) => options.dimensions.find((item) => item.key === value)?.title ?? '—'],
              ['status', 'وضعیت', (value) => statusLabel[value as CenterStatus]],
              ['statusReason', 'دلیل وضعیت'],
              ['notes', 'یادداشت‌ها'],
              ['messages', 'پیام‌ها'],
            ]}
          />
        </Alert>
      ) : null}
      {stale === 'gone' ? (
        <Alert tone="error" action={<Button type="button" variant="outline" onClick={() => { guard.markClean(); setBaseline(draft); setPending([]); setRemoved([]); closeThisTab(); }}>{unitText.closeTab}</Button>}>
          {unitText.deletedElsewhere}
        </Alert>
      ) : null}
      {errors.length > 0 && dialog === null ? (
        <Alert tone="error" action={loadError ? <Button type="button" variant="outline" onClick={() => setAttempt((value) => value + 1)}>{unitText.retry}</Button> : undefined}>
          {errors.map((text) => (
            <span key={text} className="block">
              {text}
            </span>
          ))}
        </Alert>
      ) : null}

      <div className="panel">
        <div className="hd">
          <span className="hd-badge" aria-hidden="true">{fa(code)}</span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <h1 className="text-[19px] font-bold">{draft.name || unitText.newTitle}</h1>
            <div className="hd-meta">
              <span>
                {unitText.code} {fa(code)}
              </span>
              <span>{statusLabel[status.value]}</span>
            </div>
          </div>
          <div className="flex-1" />
          {dirty ? <span className="rounded-lg bg-[var(--sc-mark-soft)] px-2.5 py-1 text-xs text-[var(--sc-warn)]">{unitText.unsaved}</span> : null}
        </div>
        <div className="bar anchor">
          {picking ? (
            <OpenPicker
              label={unitText.openList}
              load={async (signal) => (await loadUnits(signal)).items.map((item) => ({ id: item.id, code: String(item.code), name: item.name, status: item.status }))}
              onOpen={(next) => {
                setPicking(false);
                openInNewTab(`${unitsRoute}/${next}`);
              }}
              onNew={canCreate && allowsWrites ? () => openInNewTab(`${unitsRoute}/new`) : undefined}
              onClose={closePicker}
            />
          ) : null}
          <Toolbar
            kind="form"
            label={unitText.formActions}
            actions={{
              open: { run: () => setPicking(true) },
              new: { run: () => openInNewTab(`${unitsRoute}/new`), disabled: unitId === null || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              edit: {
                label: 'ویرایش بخش جاری',
                run: () => section && toggleLock(section),
                pressed: section !== null && !locked(section),
                disabled: section === null || readOnly,
                reason: section === null ? 'این زبانه مورد قفل‌شونده ندارد.' : noWrite,
              },
              save: { run: () => void save('stay'), disabled: !canSave },
              copy: { run: () => openInNewTab(`${unitsRoute}/new?from=${unitId}`), disabled: !unitId || !canCreate || !allowsWrites, reason: stillNew ?? noWrite },
              delete: { run: askDelete, disabled: !unitId || !canDelete || !allowsWrites || busy || stale !== null, reason: stillNew ?? noWrite },
              print: { run: () => setPrinting(true), disabled: !unitId, pressed: printing },
              reload: { run: () => (dirty || unsentChat || unsentNote ? setConfirmReload(true) : setAttempt((value) => value + 1)), disabled: !unitId || busy, reason: stillNew },
              changes: { run: () => setMessage(unitText.noNews) },
              saveNew: { run: () => void save('new'), disabled: !canSave || !canCreate },
              saveClose: { run: () => void save('close'), disabled: !canSave },
              back: { run: () => navigate(unitsRoute) },
              ...statusActions({
                stored: unitId !== null,
                current: draft.status,
                locked: readOnly || busy,
                allowed: (value) => canDeactivate || value === savedStatus,
                choose: (value) => {
                  setTab('main');
                  change({ status: value });
                },
              }),
              help: { run: () => setMessage(unitText.help) },
            }}
          />
        </div>
      </div>

      <section className="panel min-h-[420px] min-w-0">
        <TabList<TabId> idBase={tabsId} label={unitText.formSections} items={shownTabs} value={tab} onSelect={setTab} />
        <div role="tabpanel" id={`${tabsId}-panel`} aria-labelledby={`${tabsId}-tab-${tab}`} className="px-[22px] py-[18px]">
          {section !== null && tab !== 'main' ? <LockBar title={section === 'files' ? 'پیوست‌ها' : 'یادداشت‌ها'} locked={locked(section)} disabled={readOnly} onToggle={() => toggleLock(section)} /> : null}
          {tab === 'goods' && unitId ? (
            <RelatedGoods match={unitRole(unitId)} roleTitle="نقش واحد" name="unit-goods" empty="این واحد هنوز در کالایی به‌کار نرفته است." onUnauthenticated={onUnauthenticated} />
          ) : null}
          <fieldset disabled={(readOnly || busy) && tab !== 'log' && tab !== 'audit'}>
            {tab === 'main' ? (
              <div className="fgrid">
                <div className="fl">
                  <label htmlFor={`${tabsId}-code`}>{unitText.code}</label>
                  <input id={`${tabsId}-code`} className="in" readOnly dir="ltr" value={fa(code)} />
                </div>
                <div className="fl">
                  <label className="req" htmlFor={`${tabsId}-name`}>{unitText.name}</label>
                  <input id={`${tabsId}-name`} className="in" maxLength={100} aria-required value={draft.name} onChange={(event) => change({ name: event.target.value })} />
                </div>
                <div className="fl">
                  <label htmlFor={`${tabsId}-short`}>{unitText.shortName}</label>
                  <input id={`${tabsId}-short`} className="in" maxLength={20} value={draft.shortName} onChange={(event) => change({ shortName: event.target.value })} />
                </div>
                <div className="fl">
                  <label className="req" htmlFor={`${tabsId}-dimension`}>{unitText.dimension}</label>
                  <select id={`${tabsId}-dimension`} className="in" aria-required value={draft.dimension} onChange={(event) => change({ dimension: event.target.value })}>
                    <option value="">{unitText.chooseDimension}</option>
                    {options.dimensions.map((item) => (
                      <option key={item.key} value={item.key}>
                        {item.title}
                      </option>
                    ))}
                  </select>
                </div>
                {draft.status !== 'active' ? (
                  <div className="fl full">
                    <label className="req" htmlFor={`${tabsId}-reason`}>{unitText.statusReason}</label>
                    <input id={`${tabsId}-reason`} className="in" maxLength={500} aria-required value={draft.statusReason} onChange={(event) => change({ statusReason: event.target.value })} />
                  </div>
                ) : null}
              </div>
            ) : null}
            {tab === 'log' ? <StatusLogTab history={newRecordHistory} noun="واحد" /> : null}
            {tab === 'audit' ? <AuditTab history={newRecordHistory} /> : null}
            {/* Kept mounted, so text that was not sent or saved survives a tab switch. */}
            <div key={`chat:${unitId}:${generation}`} hidden={tab !== 'chat'}>
              <ChatTab draft={draft} change={change} onUnsent={setUnsentChat} />
            </div>
            <div key={`notes:${unitId}:${generation}`} hidden={tab !== 'notes'} className="flex flex-col gap-5">
              <NotesTab draft={draft} change={change} notify={setMessage} onUnsent={setUnsentNote} locked={locked('notes')} />
            </div>
            {tab === 'files' ? <FilesTab canUpload={canEdit} locked={locked('files')} recordName={unitText.noun} centerId={unitId ?? detail?.id ?? null} url={unitAttachmentUrl} saved={savedAttachments} pending={pending} onAdd={addFiles} onRemove={removeFile} /> : null}
            {tab === 'proc' ? <ProcessTab noun="واحد" /> : null}
          </fieldset>
        </div>
      </section>

      <p role="status" className={message ? 'text-[var(--sc-danger)]' : saved ? 'font-semibold text-[var(--sc-ok)]' : 'sr-only'}>
        {message || (saved ? unitText.saved : '')}
      </p>

      <DiscardDialog
        open={discardFor !== null}
        onConfirm={() => {
          const after = discardFor;
          setDiscardFor(null);
          if (after) void save(after, true);
        }}
        onCancel={() => setDiscardFor(null)}
      />

      {printing && unitId ? (
        <PrintDialog
          profile={unitsPrint}
          layoutId="card"
          scopes={[
            { id: 'one', label: `همین ${unitsPrint.noun}`, ids: [unitId], recordId: unitId },
            { id: 'all', label: 'همهٔ فهرست', ids: null, recordId: unitId },
          ]}
          onClose={() => setPrinting(false)}
        />
      ) : null}
      <ConfirmDialog
        open={confirmReload}
        title="بارگذاری مجدد"
        description="تغییرات ذخیره‌نشدهٔ این تب از بین می‌رود."
        confirmLabel="بارگذاری مجدد"
        cancelLabel="انصراف"
        tone="danger"
        onConfirm={discardAndReload}
        onCancel={() => setConfirmReload(false)}
      />
      <ConfirmDialog
        open={dialog === 'delete'}
        tone="danger"
        title={unitText.deleteTitle(detail?.name ?? '')}
        description={unitText.deleteNote}
        confirmLabel={unitText.delete}
        busy={busy}
        onConfirm={confirmDelete}
        onCancel={() => setDialog(null)}
      >
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
      </ConfirmDialog>
    </div>
  );
}
