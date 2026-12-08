import { createListVersion } from './listVersion';

const listVersion = createListVersion();

export const invalidateProformaList = listVersion.invalidate;

/** Changes whenever a Proforma was created or changed; put it in the list's load effect dependencies. */
export const useProformaListVersion = listVersion.useVersion;
