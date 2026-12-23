import { useCallback, useEffect, useState } from 'react';
import { ChevronDown, ChevronLeft, Pencil, Plus, Trash2 } from 'lucide-react';
import { UnauthenticatedError } from '@/api/client';
import { EmptyState, ErrorState, LoadingState } from '@/components/Feedback';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { FormField, Input } from '@/components/ui/FormField';
import { addRegion, deleteRegion, loadOptions, renameRegion, storageErrors, type CenterOptions } from './api';
import { storageChanged, useStorageChanges } from './changes';
import { regionTree, type RegionNode } from './regionTree';

export type RegionsPageProps = {
  canCreate: boolean;
  canEdit: boolean;
  canDelete: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

type Pending = { kind: 'add'; parent: RegionNode | null } | { kind: 'rename' | 'delete'; node: RegionNode };

export function RegionsPage({ canCreate, canEdit, canDelete, onUnauthenticated }: RegionsPageProps) {
  const [data, setData] = useState<CenterOptions | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [collapsed, setCollapsed] = useState<ReadonlySet<string>>(new Set());
  const [pending, setPending] = useState<Pending | null>(null);
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);
  const reload = useCallback(() => setAttempt((value) => value + 1), []);
  useStorageChanges(reload);

  useEffect(() => {
    const controller = new AbortController();
    setLoadError(null);
    loadOptions(controller.signal).then(
      (next) => {
        if (!controller.signal.aborted) setData(next);
      },
      (reason: unknown) => {
        if (controller.signal.aborted || (reason instanceof UnauthenticatedError && onUnauthenticated(reason))) return;
        setLoadError(storageErrors(reason, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

  const nodes = regionTree(data?.regions ?? []);
  const parentOf = new Map(nodes.map((node) => [node.id, node.parentId]));
  const visible = nodes.filter((node) => {
    for (let parent = node.parentId; parent; parent = parentOf.get(parent) ?? null) if (collapsed.has(parent)) return false;
    return true;
  });
  const writes = data?.allowsWrites ?? false;

  const start = (next: Pending) => {
    setErrors([]);
    setName(next.kind === 'rename' ? next.node.name : '');
    setPending(next);
  };

  const submit = async () => {
    if (!pending || !data) return;
    setBusy(true);
    try {
      if (pending.kind === 'add') await addRegion(data.periodId, name, pending.parent?.id ?? null);
      else if (pending.kind === 'rename') await renameRegion(data.periodId, pending.node, name);
      else await deleteRegion(data.periodId, pending.node);
      setPending(null);
      storageChanged();
    } catch (reason) {
      if (!(reason instanceof UnauthenticatedError && onUnauthenticated(reason))) setErrors(storageErrors(reason, true));
    } finally {
      setBusy(false);
    }
  };

  const toggle = (id: string) =>
    setCollapsed((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      return next;
    });

  return (
    <div className="flex flex-col gap-4">
      <header className="flex flex-wrap items-center justify-between gap-3">
        <h1 className="text-xl font-bold text-ink">بخش‌های انبار</h1>
        {canCreate && writes ? (
          <Button type="button" size="lg" onClick={() => start({ kind: 'add', parent: null })}>
            <Plus aria-hidden="true" />
            بخش اصلی جدید
          </Button>
        ) : null}
      </header>
      {loadError ? <ErrorState message={loadError} onRetry={reload} /> : null}
      {!data && !loadError ? <LoadingState label="در حال دریافت بخش‌ها…" /> : null}
      {data && nodes.length === 0 ? <EmptyState title="هنوز بخشی تعریف نشده است">از «بخش اصلی جدید» شروع کنید.</EmptyState> : null}
      {visible.length > 0 ? (
        <ul className="overflow-hidden rounded-xl border border-line bg-white">
          {visible.map((node) => (
            <li
              key={node.id}
              className="flex min-h-11 flex-wrap items-center justify-between gap-2 border-b border-line px-3 py-1.5 last:border-b-0"
              style={{ paddingInlineStart: `${0.75 + node.depth * 1.5}rem` }}
            >
              <span className="flex items-center gap-1">
                {node.hasChildren ? (
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    aria-expanded={!collapsed.has(node.id)}
                    aria-label={`زیربخش‌های ${node.name}`}
                    onClick={() => toggle(node.id)}
                  >
                    {collapsed.has(node.id) ? <ChevronLeft aria-hidden="true" /> : <ChevronDown aria-hidden="true" />}
                  </Button>
                ) : (
                  <span aria-hidden="true" className="inline-block size-8" />
                )}
                <span className="font-medium text-ink">{node.name}</span>
              </span>
              <span className="flex gap-1">
                {canCreate && writes ? (
                  <Button type="button" variant="ghost" size="icon" aria-label={`افزودن زیربخش به ${node.name}`} onClick={() => start({ kind: 'add', parent: node })}>
                    <Plus aria-hidden="true" />
                  </Button>
                ) : null}
                {canEdit && writes ? (
                  <Button type="button" variant="ghost" size="icon" aria-label={`ویرایش ${node.name}`} onClick={() => start({ kind: 'rename', node })}>
                    <Pencil aria-hidden="true" />
                  </Button>
                ) : null}
                {canDelete && writes ? (
                  <Button type="button" variant="ghost" size="icon" aria-label={`حذف ${node.name}`} onClick={() => start({ kind: 'delete', node })}>
                    <Trash2 aria-hidden="true" />
                  </Button>
                ) : null}
              </span>
            </li>
          ))}
        </ul>
      ) : null}
      <ConfirmDialog
        open={pending !== null}
        title={
          pending?.kind === 'delete'
            ? `حذف بخش «${pending.node.name}»`
            : pending?.kind === 'rename'
              ? 'ویرایش بخش'
              : pending?.kind === 'add' && pending.parent
                ? `زیربخش جدید برای «${pending.parent.name}»`
                : 'بخش اصلی جدید'
        }
        description={pending?.kind === 'delete' ? 'این بخش حذف شود؟' : undefined}
        confirmLabel={pending?.kind === 'delete' ? 'حذف' : 'ذخیره'}
        tone={pending?.kind === 'delete' ? 'danger' : 'default'}
        busy={busy}
        onConfirm={submit}
        onCancel={() => setPending(null)}
      >
        {errors.length > 0 ? <Alert tone="error">{errors.join(' ')}</Alert> : null}
        {pending && pending.kind !== 'delete' ? (
          <FormField label="عنوان بخش" required>
            <Input
              value={name}
              maxLength={100}
              onChange={(event) => setName(event.target.value)}
              onKeyDown={(event) => {
                if (event.key === 'Enter') void submit();
              }}
            />
          </FormField>
        ) : null}
      </ConfirmDialog>
    </div>
  );
}
