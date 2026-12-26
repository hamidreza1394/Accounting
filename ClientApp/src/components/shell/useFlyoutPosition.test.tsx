import { render } from '@testing-library/react';
import { useRef } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { useFlyoutPosition } from './useFlyoutPosition';

type FakeObserver = { callback: ResizeObserverCallback; elements: Element[]; disconnect: ReturnType<typeof vi.fn> };

/** Captures the observers the hook creates, in creation order, with every observed element. */
function stubResizeObserver(): FakeObserver[] {
  const observers: FakeObserver[] = [];
  vi.stubGlobal(
    'ResizeObserver',
    class {
      callback: ResizeObserverCallback;
      elements: Element[] = [];
      disconnect = vi.fn();
      constructor(callback: ResizeObserverCallback) {
        this.callback = callback;
        observers.push(this as unknown as FakeObserver);
      }
      observe(element: Element) {
        this.elements.push(element);
      }
    },
  );
  return observers;
}

function Harness({ active }: { active: boolean }) {
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLUListElement>(null);
  useFlyoutPosition(active, trigger, panel);
  return (
    <div className="faranou-sidebar faranou-sidebar--premium">
      <button ref={trigger} type="button">
        گروه
      </button>
      {active ? <ul ref={panel} data-testid="panel" className="faranou-flyout" /> : null}
    </div>
  );
}

/** Same as Harness, but the trigger lives inside a parent flyout column (nested card). */
function NestedHarness({ active }: { active: boolean }) {
  const trigger = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLUListElement>(null);
  useFlyoutPosition(active, trigger, panel);
  return (
    <div className="faranou-sidebar faranou-sidebar--premium">
      <div className="faranou-flyout" data-testid="parent">
        <button ref={trigger} type="button">
          بخش
        </button>
      </div>
      {active ? <ul ref={panel} data-testid="panel" className="faranou-flyout faranou-flyout--child" /> : null}
    </div>
  );
}

/** The sidebar shell sits at 128px and the trigger row at 600px; the panel height is set per test. */
function stubLayout() {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
    if (this.classList.contains('faranou-sidebar')) return { top: 128, left: 0 } as DOMRect;
    return { top: 600, left: 0 } as DOMRect;
  });
  return (height: number) => {
    const panel = document.querySelector('[data-testid="panel"]');
    if (panel) Object.defineProperty(panel, 'offsetHeight', { value: height, configurable: true });
  };
}

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

describe('useFlyoutPosition', () => {
  it('places the flyout under the trigger and inside the viewport when it opens', () => {
    stubResizeObserver();
    stubLayout();
    const { getByTestId } = render(<Harness active />);
    const panel = getByTestId('panel');
    // window.innerHeight 768 − sidebar top 128 − margin 8 = 632.
    expect(panel.style.getPropertyValue('--flyout-max')).toBe('632px');
    // The trigger top 600 still fits (768 − 0 − 8): it is used unchanged.
    expect(panel.style.getPropertyValue('--flyout-top')).toBe('600px');
    expect(panel.style.getPropertyValue('--flyout-right')).toBe('1016px');
  });

  it('re-places the flyout when its content grows (e.g. rows arrive after permissions load)', () => {
    const observers = stubResizeObserver();
    const setPanelHeight = stubLayout();
    const { getByTestId } = render(<Harness active />);
    const panel = getByTestId('panel');
    expect(panel.style.getPropertyValue('--flyout-top')).toBe('600px');

    // The panel grows to 400px: 768 − 400 − 8 = 360, so the top is pulled up.
    setPanelHeight(400);
    // One observer watches both the panel and its column (the sidebar for a top-level flyout).
    expect(observers).toHaveLength(1);
    expect(observers[0]!.elements).toContain(panel);
    for (const o of observers) o.callback([], o as unknown as ResizeObserver);
    expect(panel.style.getPropertyValue('--flyout-top')).toBe('360px');
    expect(panel.style.getPropertyValue('--flyout-max')).toBe('632px');
  });

  it('does not rewrite the variables when nothing changed (no resize loop)', () => {
    const observers = stubResizeObserver();
    const setPanelHeight = stubLayout();
    const setSpy = vi.spyOn(CSSStyleDeclaration.prototype, 'setProperty');
    const { getByTestId } = render(<Harness active />);
    getByTestId('panel');
    const writesAfterPlace = setSpy.mock.calls.length;
    expect(writesAfterPlace).toBeGreaterThan(0);

    // Two callbacks with unchanged geometry must not write anything new.
    setPanelHeight(0);
    observers[0]!.callback([], observers[0] as unknown as ResizeObserver);
    observers[0]!.callback([], observers[0] as unknown as ResizeObserver);
    expect(setSpy.mock.calls.length).toBe(writesAfterPlace);
  });

  it('disconnects the observer when the flyout closes', () => {
    const observers = stubResizeObserver();
    stubLayout();
    const { rerender } = render(<Harness active />);
    expect(observers).toHaveLength(1);
    rerender(<Harness active={false} />);
    expect(observers[0]!.disconnect).toHaveBeenCalledTimes(1);
  });

  it('re-places a nested flyout when its parent column is clamped or shifted', () => {
    const observers = stubResizeObserver();
    // The parent column sits at left 200 initially; its rect moves with the mock below.
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      if (this.classList.contains('faranou-sidebar')) return { top: 128, left: 0 } as DOMRect;
      if (this.classList.contains('faranou-flyout') && !this.classList.contains('faranou-flyout--child')) return { top: 128, left: 200 } as DOMRect;
      return { top: 600, left: 0 } as DOMRect;
    });
    const { getByTestId } = render(<NestedHarness active />);
    const panel = getByTestId('panel');
    // beside = 1024 − 200 + 8 = 832, clamped to innerWidth − width(0) − 8 = 1016 → 832.
    expect(panel.style.getPropertyValue('--flyout-right')).toBe('832px');
    const observedClasses = observers.flatMap((o) => o.elements.map((e) => e.className));
    expect(observedClasses).toContain('faranou-flyout faranou-flyout--child');
    expect(observedClasses).toContain('faranou-flyout');

    // The parent column is observed; when its rect shifts (viewport clamp), the child follows.
    expect(observedClasses).toContain('faranou-flyout');
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      if (this.classList.contains('faranou-sidebar')) return { top: 128, left: 0 } as DOMRect;
      if (this.classList.contains('faranou-flyout') && !this.classList.contains('faranou-flyout--child')) return { top: 128, left: 300 } as DOMRect;
      return { top: 600, left: 0 } as DOMRect;
    });
    for (const o of observers) o.callback([], o as unknown as ResizeObserver);
    // beside = 1024 − 300 + 8 = 732.
    expect(panel.style.getPropertyValue('--flyout-right')).toBe('732px');
  });
});
