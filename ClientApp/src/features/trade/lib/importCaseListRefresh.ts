import { createListVersion } from './listVersion';

const listVersion = createListVersion();

export const invalidateImportCaseList = listVersion.invalidate;

/** Changes whenever a case was created or its goods changed; put it in the list's load effect dependencies. */
export const useImportCaseListVersion = listVersion.useVersion;
