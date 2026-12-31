import { useCallback, useEffect, useState, type DragEvent } from 'react';
import { ApiError, apiUrl, getJson, sendJson, UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { newUploadId } from '../storage/api';
import { fa } from '../storage/formModel';
import { LinkCombo } from './LinkCombo';
import { combinations } from './variants';
import { goodsErrors, type AttributeOption, type Variants } from './api';

export type GoodsFile = { id: string; name: string; size: number; isImage: boolean; isPrimary: boolean; combination: string };

const maxImages = 5;
const maxFiles = 20;
const maxBytes = 5 * 1024 * 1024;
const maxSide = 1600;
const imageTypes = ['image/png', 'image/jpeg', 'image/webp'];

const base = (goodsId: string) => `/inventory/goods/${encodeURIComponent(goodsId)}/files`;
const filePath = (goodsId: string, fileId: string) => `${base(goodsId)}/${encodeURIComponent(fileId)}`;
/** The address the browser itself fetches, for a picture or a download. */
export const goodsFileUrl = (goodsId: string, fileId: string) => apiUrl(filePath(goodsId, fileId));

function parseFiles(value: unknown): GoodsFile[] {
  if (!Array.isArray(value)) throw new ApiError(500, 'invalid_response');
  return value.map((entry) => {
    const row = entry as Partial<GoodsFile>;
    if (typeof row.id !== 'string' || typeof row.name !== 'string') throw new ApiError(500, 'invalid_response');
    return {
      id: row.id, name: row.name, size: Number(row.size), isImage: row.isImage === true,
      isPrimary: row.isPrimary === true, combination: row.combination ?? '',
    };
  });
}

/** Base64 of the bytes, built in pieces so that a large file does not overflow the call stack. */
async function base64(file: Blob): Promise<string> {
  const bytes = new Uint8Array(await file.arrayBuffer());
  let text = '';
  for (let at = 0; at < bytes.length; at += 0x8000) text += String.fromCharCode(...bytes.subarray(at, at + 0x8000));
  return btoa(text);
}

/** Draws a picture turned or mirrored, no side longer than the limit; null when the browser cannot draw it. */
async function redraw(source: Blob, turns: number, mirror: boolean): Promise<Blob | null> {
  if (typeof createImageBitmap !== 'function') return null;
  const image = await createImageBitmap(source).catch(() => null);
  if (!image) return null;
  const scale = Math.min(1, maxSide / Math.max(image.width, image.height));
  const width = Math.round(image.width * scale);
  const height = Math.round(image.height * scale);
  // A picture that already fits is kept as it is, with its format and transparency.
  if (!turns && !mirror && scale === 1 && source.size <= maxBytes) {
    image.close();
    return null;
  }
  const canvas = document.createElement('canvas');
  canvas.width = turns % 2 ? height : width;
  canvas.height = turns % 2 ? width : height;
  const context = canvas.getContext('2d');
  if (!context) return null;
  // A JPEG has no transparency, so the background is white rather than black.
  context.fillStyle = '#fff';
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.translate(canvas.width / 2, canvas.height / 2);
  context.rotate((turns * Math.PI) / 2);
  if (mirror) context.scale(-1, 1);
  context.drawImage(image, -width / 2, -height / 2, width, height);
  image.close();
  return new Promise((done) => canvas.toBlob(done, 'image/jpeg', 0.9));
}

type Props = {
  goodsId: string;
  periodId: string;
  canEdit: boolean;
  onUnauthenticated: (error: unknown) => boolean;
};

/** The files of one item and the writes on them; every write is read back from the server. */
function useGoodsFiles({ goodsId, periodId, onUnauthenticated }: Omit<Props, 'canEdit'>) {
  const [files, setFiles] = useState<GoodsFile[] | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const failed = useCallback(
    (failure: unknown) => {
      if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, true).join(' '));
    },
    [onUnauthenticated],
  );
  const load = useCallback(
    async (signal?: AbortSignal) => setFiles(parseFiles(await getJson(base(goodsId), signal))),
    [goodsId],
  );
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal).catch((failure: unknown) => {
      if (!controller.signal.aborted) failed(failure);
    });
    return () => controller.abort();
  }, [load, failed]);

  const run = async (write: () => Promise<void>) => {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      await write();
    } catch (failure) {
      failed(failure);
    }
    // Also after a refusal: an earlier file of the same choice may already be saved.
    await load().catch(failed);
    setBusy(false);
  };
  const upload = async (file: Blob, name: string, isImage: boolean, combination: string, replaces?: string) => {
    if (file.size === 0 || file.size > maxBytes) throw new ApiError(413, 'storage_attachment_too_large');
    await sendJson('POST', base(goodsId), {
      periodId, name, content: await base64(file), isImage, uploadId: newUploadId(),
      combination: combination ? combination.split(',') : [], ...(replaces ? { replaces } : {}),
    });
  };
  const act = (fileId: string, action: 'primary' | 'delete') =>
    run(async () => void (await sendJson('POST', `${filePath(goodsId, fileId)}/${action}`, { periodId })));

  return { files, error, setError, busy, run, upload, act };
}

/** A combination as the server keys it: the value ids sorted and joined by commas. */
const serverKey = (values: readonly string[]) => [...values].sort().join(',');

export function GoodsImages({ attributes, variants, ...props }: Props & { attributes: readonly AttributeOption[]; variants: Variants }) {
  const { files, error, setError, busy, run, upload, act } = useGoodsFiles(props);
  const [combination, setCombination] = useState('');
  const [picked, setPicked] = useState<string | null>(null);
  const [big, setBig] = useState(false);
  const [removing, setRemoving] = useState<GoodsFile | null>(null);
  const [edit, setEdit] = useState<{ turns: number; mirror: boolean } | null>(null);

  const { rows } = combinations(attributes, variants);
  const targets = [
    { id: '', title: 'خود کالا' },
    ...(rows ?? []).map((values) => ({
      id: serverKey(values.map((value) => value.id)),
      title: values.map((value) => value.title).join(' ، '),
    })),
  ];
  const images = (files ?? []).filter((file) => file.isImage && file.combination === combination);
  const current = images.find((file) => file.id === picked) ?? images[0];
  const may = props.canEdit && !busy;

  const add = (list: File[], replaces?: string) => {
    if (!may || list.length === 0) return;
    const wrong = list.find((file) => !imageTypes.includes(file.type));
    if (wrong) return setError(`«${wrong.name}»: فقط PNG، JPG یا WEBP.`);
    const room = replaces ? 1 : maxImages - images.length;
    if (list.length > room) return setError(`حداکثر ${fa(maxImages)} تصویر برای هر کالا یا ترکیب.`);
    void run(async () => {
      for (const file of list) {
        // A large camera picture is made smaller first, so that it is not refused.
        const small = await redraw(file, 0, false);
        await upload(small ?? file, small ? file.name.replace(/\.\w+$/, '.jpg') : file.name, true, combination, replaces);
      }
    });
  };
  const saveEdit = () => {
    if (!current || !edit) return;
    void run(async () => {
      const response = await fetch(goodsFileUrl(props.goodsId, current.id), { credentials: 'same-origin' });
      const turned = response.ok ? await redraw(await response.blob(), edit.turns, edit.mirror) : null;
      if (!turned) throw new ApiError(500, 'invalid_response');
      await upload(turned, current.name.replace(/\.\w+$/, '.jpg'), true, combination, current.id);
      setEdit(null);
    });
  };
  const drop = (event: DragEvent) => {
    event.preventDefault();
    add(Array.from(event.dataTransfer.files));
  };
  const chooser = (label: string, multiple: boolean, replaces?: string) => (
    <label className={may ? 'btn' : 'btn off'}>
      {label}
      <input type="file" className="sr-only" aria-label={label} accept={imageTypes.join(',')} multiple={multiple} disabled={!may}
        onChange={(event) => {
          add(Array.from(event.target.files ?? []), replaces);
          event.target.value = '';
        }} />
    </label>
  );

  if (!files && !error) return <p role="status">در حال دریافت تصاویر…</p>;
  return (
    <div className="flex flex-col gap-3" onDragOver={(event) => event.preventDefault()} onDrop={drop}>
      {targets.length > 1 ? (
        <LinkCombo label="تصاویرِ" items={targets} value={combination} noClear
          onChange={(value) => {
            setCombination(value);
            setPicked(null);
            setEdit(null);
          }} />
      ) : null}
      {error ? <Alert tone="error">{error}</Alert> : null}
      {current ? (
        <>
          <div className="photo-frame">
            <img src={goodsFileUrl(props.goodsId, current.id)} alt={`تصویر ${current.name}`}
              className={edit ? `turn-${edit.turns}${edit.mirror ? ' mirror' : ''}` : undefined} />
            {current.isPrimary ? <span className="tag">تصویر اصلی</span> : null}
          </div>
          <div className="flex flex-wrap gap-2">
            {edit ? (
              <>
                <button type="button" className="btn" disabled={!may} onClick={() => setEdit({ ...edit, turns: (edit.turns + 1) % 4 })}>چرخش</button>
                <button type="button" className="btn" disabled={!may} onClick={() => setEdit({ ...edit, mirror: !edit.mirror })}>آینه</button>
                <button type="button" className="btn pri" disabled={!may || (edit.turns === 0 && !edit.mirror)} onClick={saveEdit}>ذخیرهٔ تغییر</button>
                <button type="button" className="btn" onClick={() => setEdit(null)}>انصراف از ویرایش</button>
              </>
            ) : (
              <>
                <button type="button" className="btn" onClick={() => setBig(true)}>نمایش بزرگ</button>
                <button type="button" className="btn" disabled={!may} onClick={() => setEdit({ turns: 0, mirror: false })}>ویرایش تصویر</button>
                {chooser('تعویض تصویر', false, current.id)}
                <button type="button" className="btn" disabled={!may || current.isPrimary} onClick={() => void act(current.id, 'primary')}>تصویر اصلی شود</button>
                <a className="btn" href={goodsFileUrl(props.goodsId, current.id)} download={current.name}>دانلود</a>
                <button type="button" className="btn text-[var(--sc-danger)]" disabled={!may} onClick={() => setRemoving(current)}>حذف تصویر</button>
              </>
            )}
          </div>
          <div className="thumbs">
            {images.map((image, at) => (
              <button key={image.id} type="button" aria-label={`تصویر ${fa(at + 1)}`} aria-pressed={image.id === current.id}
                onClick={() => {
                  setPicked(image.id);
                  setEdit(null);
                }}>
                <img src={goodsFileUrl(props.goodsId, image.id)} alt="" />
              </button>
            ))}
          </div>
        </>
      ) : (
        <div className="empty">هنوز تصویری ندارد. فایل را اینجا رها کنید یا «افزودن تصویر» را بزنید.</div>
      )}
      <div className="flex flex-wrap items-center gap-2">
        {images.length < maxImages ? chooser('افزودن تصویر', true) : null}
        <span className="muted">{fa(images.length)} از {fa(maxImages)} تصویر · PNG، JPG یا WEBP</span>
        {busy ? <span role="status">در حال انجام…</span> : null}
      </div>
      <ConfirmDialog wide open={big && current !== undefined} title={current?.name ?? ''} confirmLabel="بستن" onCancel={() => setBig(false)} onConfirm={() => setBig(false)}>
        {current ? <img className="photo-big" src={goodsFileUrl(props.goodsId, current.id)} alt={`تصویر ${current.name}`} /> : null}
      </ConfirmDialog>
      <ConfirmDialog open={removing !== null} tone="danger" title="حذف تصویر" description="این کار برگشت ندارد." confirmLabel="حذف"
        onCancel={() => setRemoving(null)}
        onConfirm={() => {
          if (removing) void act(removing.id, 'delete');
          setRemoving(null);
        }} />
    </div>
  );
}

export function GoodsAttachments(props: Props) {
  const { files, error, setError, busy, run, upload, act } = useGoodsFiles(props);
  const [removing, setRemoving] = useState<GoodsFile | null>(null);
  const rows = (files ?? []).filter((file) => !file.isImage);
  const may = props.canEdit && !busy;
  const add = (list: File[]) => {
    if (!may || list.length === 0) return;
    if (rows.length + list.length > maxFiles) return setError(`حداکثر ${fa(maxFiles)} پیوست برای هر کالا.`);
    void run(async () => {
      for (const file of list) await upload(file, file.name, false, '');
    });
  };

  if (!files && !error) return <p role="status">در حال دریافت پیوست‌ها…</p>;
  return (
    <div className="flex flex-col gap-3">
      <label className="drop" onDragOver={(event) => event.preventDefault()}
        onDrop={(event) => {
          event.preventDefault();
          add(Array.from(event.dataTransfer.files));
        }}>
        فایل را اینجا رها کنید یا برای انتخاب کلیک کنید
        <input type="file" multiple disabled={!may} className="mx-auto mt-2 block" aria-label="افزودن پیوست"
          onChange={(event) => {
            add(Array.from(event.target.files ?? []));
            event.target.value = '';
          }} />
      </label>
      {error ? <Alert tone="error">{error}</Alert> : null}
      {busy ? <p role="status">در حال انجام…</p> : null}
      {rows.map((row) => (
        <div key={row.id} className="flex items-center gap-2.5 rounded-lg border border-[var(--sc-line)] px-3 py-1.5">
          <b className="min-w-0 flex-1 truncate">
            <a href={goodsFileUrl(props.goodsId, row.id)} download={row.name}>{row.name}</a>
          </b>
          <span className="muted">{fa(Math.max(1, Math.round(row.size / 1024)))} کیلوبایت</span>
          <button type="button" className="tb text-[var(--sc-danger)]" aria-label={`حذف پیوست ${row.name}`} disabled={!may} onClick={() => setRemoving(row)}>
            حذف
          </button>
        </div>
      ))}
      <ConfirmDialog open={removing !== null} tone="danger" title={removing ? `حذف «${removing.name}»` : ''} description="این کار برگشت ندارد." confirmLabel="حذف"
        onCancel={() => setRemoving(null)}
        onConfirm={() => {
          if (removing) void act(removing.id, 'delete');
          setRemoving(null);
        }} />
    </div>
  );
}
