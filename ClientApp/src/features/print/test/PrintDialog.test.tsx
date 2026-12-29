import { fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { standardDoc, type PrintProfile } from '../printModel';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { RouterProvider } from '@/lib/router';
import { PrintDialog } from '../PrintDialog';

const profile: PrintProfile = {
  ...centersPrint,
  loadRecords: async () => [{ id: 'a', statusId: 'active', code: '۱', name: 'مرکز الف', status: 'فعال', region: '—', phone: '—', address: '—' }],
};
const layouts = [{ id: 't1', name: 'قالب شرکت', doc: standardDoc(centersPrint) }];

function open(onClose = vi.fn(), answeredFor = 'company-1') {
  vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ companyId: answeredFor, content: { layouts, defaultId: 't1', logo: '' }, rowVersion: null }), { status: 200, headers: { 'Content-Type': 'application/json' } })));
  render(<RouterProvider routes={[]}><PrintDialog profile={profile} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={onClose} /></RouterProvider>);
  return onClose;
}

afterEach(() => vi.unstubAllGlobals());

describe('PrintDialog', () => {
  it('shows the overview first and then «چاپ و خروجی» with every format', async () => {
    open();
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('button', { name: /قالب شرکت/ })).toHaveAttribute('aria-pressed', 'true');
    expect(within(dialog).getByRole('button', { name: '+ چاپ جدید' })).toBeEnabled();
    fireEvent.click(within(dialog).getByRole('button', { name: 'چاپ و خروجی' }));
    const out = screen.getByRole('dialog', { name: 'چاپ و خروجی' });
    for (const format of ['PDF', 'Excel', 'Word', 'CSV', 'HTML']) expect(within(out).getByRole('button', { name: format })).toBeEnabled();
    expect(within(out).getByRole('button', { name: '✕ بستن و خروج' })).toBeInTheDocument();
  });

  it('offers no layout of another company', async () => {
    open(vi.fn(), 'company-2');
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('شرکت فعال تغییر کرده است');
    expect(within(dialog).queryByRole('button', { name: /قالب شرکت/ })).not.toBeInTheDocument();
  });

  it('keeps Tab inside the dialog', async () => {
    open();
    const dialog = screen.getByRole('dialog', { name: 'چاپ' });
    await within(dialog).findByRole('button', { name: /قالب شرکت/ });
    const stops = within(dialog).getAllByRole('button').filter((b) => !(b as HTMLButtonElement).disabled);
    dialog.focus();
    fireEvent.keyDown(window, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(stops[stops.length - 1]);
    fireEvent.keyDown(window, { key: 'Tab' });
    expect(document.activeElement).toBe(stops[0]);
  });

  it('says there is nothing to print for a card of an empty list', async () => {
    const card = [{ id: 'c1', name: 'کارت', doc: { ...standardDoc(centersPrint), kind: 'card' as const } }];
    vi.stubGlobal('fetch', vi.fn(async () => new Response(JSON.stringify({ companyId: 'company-1', content: { layouts: card, defaultId: 'c1', logo: '' }, rowVersion: null }), { status: 200, headers: { 'Content-Type': 'application/json' } })));
    render(<RouterProvider routes={[]}><PrintDialog profile={{ ...profile, loadRecords: async () => [] }} companyId="company-1" scopes={[{ id: 'all', label: 'همهٔ فهرست', ids: null, recordId: null }]} onClose={vi.fn()} /></RouterProvider>);
    expect(await screen.findByText('موردی برای چاپ وجود ندارد.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'چاپ و خروجی' })).toBeDisabled();
  });

  it('closes with Escape', () => {
    const onClose = open();
    fireEvent.keyDown(window, { key: 'Escape' });
    expect(onClose).toHaveBeenCalled();
  });
});
