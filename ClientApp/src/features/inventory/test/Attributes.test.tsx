import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { resetFormsForTests } from '@/lib/formGuard';
import { RouterProvider } from '@/lib/router';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { AttributeForm } from '../attribute/AttributeForm';
import { AttributesPage } from '../attribute/AttributesPage';
import { AttributeTreePage } from '../attribute/AttributeTreePage';
import { nextCode } from '../attribute/tree';

const value = (id: string, parentId: string | null, code: string, title: string, isGroup = false) => ({
  id, parentId, code, title, latinTitle: '', externalCode: '', status: 'active', isGroup, note: '',
});
const data = {
  periodId: 'p1', allowsWrites: true, rowVersion: 'v1',
  attributes: [
    {
      id: 'a1', title: 'رنگ', kind: 'numeric', length: 2, isTree: true,
      levels: [{ title: 'خانواده', kind: 'numeric', length: 2 }, { title: 'طیف', kind: 'numeric', length: 2 }],
      values: [value('g', null, '01', 'تیره', true), value('k', 'g', '01', 'مشکی')],
    },
  ],
};
const list = { 'GET /api/v1/inventory/attributes': { status: 200, body: data } };
const rights = { canCreate: true, canEdit: true, canDeactivate: true, canDelete: true, onUnauthenticated: () => true };
const inRouter = (node: React.ReactNode) => render(<RouterProvider routes={[]}>{node}</RouterProvider>);

afterEach(() => {
  cleanup();
  resetFormsForTests();
  vi.unstubAllGlobals();
  window.localStorage.clear();
  window.history.replaceState(null, '', '/');
});

describe('AttributesPage', () => {
  it('shows the last layer first, in the shared list design', async () => {
    stubApi({ ...antiforgeryRoute, ...list });
    inRouter(<AttributesPage companyId="c1" {...rights} />);

    expect(await screen.findByRole('button', { name: 'مشکی' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'تیره' })).toBeNull();
    expect(screen.getByRole('toolbar', { name: 'ابزار فهرست' })).toBeTruthy();
    expect(screen.getByRole('button', { name: 'نمای تمام درختی' })).toBeTruthy();
  });
});

describe('AttributeForm', () => {
  it('suggests the next code under the chosen parent and sends the new value', async () => {
    window.history.replaceState(null, '', '/inventory/attributes/new?attribute=a1&parent=g');
    let sent: unknown;
    stubApi({
      ...antiforgeryRoute,
      ...list,
      'POST /api/v1/inventory/attributes/values': ({ body }) => {
        sent = body;
        const attribute = data.attributes[0]!;
        return { status: 200, body: { ...data, rowVersion: 'v2', attributes: [{ ...attribute, values: [...attribute.values, value('n', 'g', '02', 'سرمه‌ای')] }] } };
      },
    });
    inRouter(<AttributeForm valueId={null} {...rights} />);

    expect(await screen.findByLabelText('کد ویژگی')).toHaveValue('02');
    await userEvent.type(screen.getByLabelText('عنوان فارسی'), 'سرمه‌ای');
    await userEvent.click(screen.getByRole('button', { name: 'ذخیره' }));

    await waitFor(() => expect(sent).toMatchObject({ periodId: 'p1', rowVersion: 'v1', attributeId: 'a1', parentId: 'g', code: '02', isLastLayer: true }));
  });

  it('keeps a value with children from becoming the last layer', async () => {
    stubApi({ ...antiforgeryRoute, ...list, 'GET /api/v1/inventory/attributes/values/g/history': { status: 200, body: [] } });
    inRouter(<AttributeForm valueId="g" {...rights} />);

    const last = await screen.findByRole('checkbox', { name: /لایهٔ آخر/ });
    expect(last).toBeDisabled();
    expect(last).not.toBeChecked();
  });
});

describe('AttributeTreePage', () => {
  it('shows the layers under their attribute and closes a branch', async () => {
    stubApi({ ...antiforgeryRoute, ...list });
    inRouter(<AttributeTreePage canCreate onUnauthenticated={() => true} />);

    expect(await screen.findByText('مشکی')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'بستن تیره' }));
    expect(screen.queryByText('مشکی')).toBeNull();
  });
});

describe('nextCode', () => {
  it('counts on from the siblings and stops when the length is full', () => {
    expect(nextCode([], 'numeric', 2)).toBe('01');
    expect(nextCode([value('x', null, '99', 'x') as never], 'numeric', 2)).toBe('');
    expect(nextCode([], 'alpha', 2)).toBe('');
  });
});
