import '@testing-library/jest-dom/vitest';
import { cleanup, configure } from '@testing-library/react';
import { afterEach, vi } from 'vitest';

// Routing tests await real history/hashchange round-trips; the 1s library default is too tight for
// a shared CI runner (it fails with "Unable to find …" that never reproduces locally).
configure({ asyncUtilTimeout: 5000 });

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  // The shell now keeps the visible page in the URL, so a leftover hash would leak one test's
  // route into the next one.
  window.history.replaceState(null, '', '/');
});
