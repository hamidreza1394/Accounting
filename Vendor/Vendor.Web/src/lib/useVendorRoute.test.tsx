import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { act, renderHook, waitFor } from '@testing-library/react';
import { useVendorRoute } from './useVendorRoute';

/**
 * The router is the only place that translates a location into a page. These tests pin the two
 * properties the shell depends on: one browser transition is rendered exactly once, and a guarded
 * transition can be parked, accepted or rejected without ever letting the address and the rendered
 * page drift apart.
 */
function reset(url = '/'): void {
  window.history.replaceState(null, '', url);
}

beforeEach(() => reset('/'));
afterEach(() => {
  reset('/');
});

describe('useVendorRoute', () => {
  it('renders one browser transition once even though the browser emits two events', async () => {
    const { result } = renderHook(() => useVendorRoute());
    expect(result.current.route.section).toBe('overview');

    await act(async () => {
      window.location.hash = '#/customers';
    });
    await waitFor(() => expect(result.current.route.section).toBe('customers'));
    expect(result.current.locationRevision).toBe(1);

    // jsdom fires `popstate` for a fragment traversal as well; the second event must not count again
    // (a second revision would remount the customer pages for nothing).
    await act(async () => {
      window.dispatchEvent(new PopStateEvent('popstate'));
    });
    expect(result.current.locationRevision).toBe(1);
    expect(result.current.route.section).toBe('customers');
  });

  it('does not count the shell’s own navigation as an external jump', async () => {
    const { result } = renderHook(() => useVendorRoute());

    act(() => result.current.navigate('installations'));
    await waitFor(() => expect(result.current.route.section).toBe('installations'));
    expect(window.location.hash).toBe('#/installations');
    // No remount trigger for pages the shell itself addressed.
    expect(result.current.locationRevision).toBe(0);
  });

  it('replaces the address without a history entry when only bookkeeping changes', async () => {
    const { result } = renderHook(() => useVendorRoute());
    act(() => result.current.navigate('customerSetup'));
    await waitFor(() => expect(result.current.route.section).toBe('customerSetup'));
    const entriesBefore = window.history.length;

    act(() =>
      result.current.navigate('customerSetup', { customerId: 'c-1', setupId: 's-1' }, { replace: true }),
    );
    expect(window.location.hash).toBe('#/customer-setup?customerId=c-1&setupId=s-1');
    expect(window.history.length).toBe(entriesBefore);
    expect(result.current.route.setupId).toBe('s-1');
    expect(result.current.locationRevision).toBe(0);
  });

  it('parks a guarded browser transition until the host accepts it', async () => {
    let defer = true;
    const { result } = renderHook(() => useVendorRoute({ shouldDeferExternalChange: () => defer }));

    await act(async () => {
      window.location.hash = '#/licenses';
    });
    await waitFor(() => expect(result.current.pendingExternal?.hash).toBe('#/licenses'));
    // The rendered page did not move: the operator is still on the previous one until they confirm.
    expect(result.current.route.section).toBe('overview');
    expect(result.current.locationRevision).toBe(0);

    act(() => result.current.acceptPending());
    expect(result.current.route.section).toBe('licenses');
    expect(result.current.pendingExternal).toBeNull();
    expect(result.current.locationRevision).toBe(1);
  });

  it('restores the address and keeps the page when the guarded transition is rejected', async () => {
    let defer = true;
    const { result } = renderHook(() => useVendorRoute({ shouldDeferExternalChange: () => defer }));
    act(() => result.current.navigate('customers'));
    await waitFor(() => expect(result.current.route.section).toBe('customers'));
    const acceptedAddress = window.location.href;

    await act(async () => {
      window.location.hash = '#/approvals';
    });
    await waitFor(() => expect(result.current.pendingExternal).not.toBeNull());

    act(() => result.current.rejectPending());
    expect(result.current.route.section).toBe('customers');
    expect(window.location.hash).toBe('#/customers');
    expect(window.location.href).toBe(acceptedAddress);
    expect(result.current.pendingExternal).toBeNull();

    // And the next unguarded transition works normally again.
    defer = false;
    await act(async () => {
      window.location.hash = '#/licenses';
    });
    await waitFor(() => expect(result.current.route.section).toBe('licenses'));
  });

  it('does not park a transition that the host does not defer (initial deep link included)', async () => {
    reset('/#/customer-profile?customerId=c-1');
    const { result } = renderHook(() => useVendorRoute({ shouldDeferExternalChange: () => false }));
    expect(result.current.route.section).toBe('customerProfile');
    expect(result.current.route.customerId).toBe('c-1');
    expect(result.current.pendingExternal).toBeNull();
  });

  it('lets a later clean transition supersede a parked one', async () => {
    let defer = true;
    const { result } = renderHook(() => useVendorRoute({ shouldDeferExternalChange: () => defer }));

    await act(async () => {
      window.location.hash = '#/licenses';
    });
    await waitFor(() => expect(result.current.pendingExternal?.hash).toBe('#/licenses'));

    // The form became clean (saved), so this move is applied without asking. The parked destination
    // is older than the address, and accepting it later would render it while the address shows the
    // newer page.
    defer = false;
    await act(async () => {
      // A real browser emits one `hashchange` for this move; the shell must not keep the older
      // parked destination just because a second event happens not to arrive.
      window.history.pushState(null, '', '#/contracts');
      window.dispatchEvent(new HashChangeEvent('hashchange'));
    });
    await waitFor(() => expect(result.current.route.section).toBe('contracts'));
    expect(result.current.pendingExternal).toBeNull();

    act(() => result.current.acceptPending());
    expect(result.current.route.section).toBe('contracts');
    expect(window.location.hash).toBe('#/contracts');
  });

  it('drops a parked transition when the shell navigates on its own', async () => {
    const { result } = renderHook(() => useVendorRoute({ shouldDeferExternalChange: () => true }));

    await act(async () => {
      window.location.hash = '#/licenses';
    });
    await waitFor(() => expect(result.current.pendingExternal).not.toBeNull());

    act(() => result.current.navigate('security'));
    expect(result.current.pendingExternal).toBeNull();
    expect(result.current.route.section).toBe('security');
    expect(window.location.hash).toBe('#/security');
  });
});
