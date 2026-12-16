import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  // The shell now keeps the visible page in the URL, so a leftover hash would leak one test's
  // route into the next one.
  window.history.replaceState(null, '', '/');
});
