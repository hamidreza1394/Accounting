import { getJson, sendJson } from '@/api/client';

export type CompanyUsage = { companyId: string; name: string; files: number; bytes: number; recycledFiles: number; recycledBytes: number };
export type StorageStatus = { location: string; available: boolean; freeBytes: number | null; pending: number; companies: CompanyUsage[] };
export type StoredFileRow = {
  id: string; company: string; name: string; contentType: string; size: number;
  createdAtUtc: string; deletedAtUtc: string | null; purgeAfterUtc: string | null;
};
export type FilePage = { total: number; page: number; pageSize: number; items: StoredFileRow[] };
export type TransferItem = { kind: string; attachmentId: string; name: string; status: number; reason: string };
export type TransferState = {
  running: boolean; total: number; moved: number; skipped: number; failed: number;
  reportPath: string | null; problems: TransferItem[]; error: string | null; runId: string | null;
};
export type CheckResult = { total: number; problems: { fileId: string; company: string; name: string; problem: string }[] };

const base = '/admin/file-storage';

export const getStatus = async (signal?: AbortSignal) => (await getJson(base, signal)) as StorageStatus;
export const getFiles = async (recycled: boolean, page: number, signal?: AbortSignal) =>
  (await getJson(`${base}/files?recycled=${recycled}&page=${page}`, signal)) as FilePage;
export const getTransfer = async (signal?: AbortSignal) => (await getJson(`${base}/transfer`, signal)) as TransferState;
export const startTransfer = async () => { await sendJson('POST', `${base}/transfer/start`, { backupConfirmed: true }); };
export const stopTransfer = async (runId: string) => { await sendJson('POST', `${base}/transfer/stop`, { runId }); };
export const checkFiles = async () => (await (await sendJson('POST', `${base}/check`)).json()) as CheckResult;
