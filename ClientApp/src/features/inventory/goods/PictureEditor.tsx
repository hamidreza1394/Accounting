import { useEffect, useRef, useState, type PointerEvent } from 'react';
import { cropRatios, drawPicture, noEdit, pictureChanged, type PictureEdit } from './pictureEdit';

const clamp = (value: number) => Math.min(100, Math.max(0, Math.round(value)));

/** Turn, mirror, crop and light of one picture, shown as it will be saved. */
export function PictureEditor({ url, busy, onSave, onCancel, onError }: {
  url: string;
  busy: boolean;
  onSave: (picture: Blob) => void;
  onCancel: () => void;
  onError: () => void;
}) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const from = useRef<{ x: number; y: number } | null>(null);
  const [image, setImage] = useState<ImageBitmap | null>(null);
  const [edit, setEdit] = useState<PictureEdit>(noEdit);
  const change = (patch: Partial<PictureEdit>) => setEdit((current) => ({ ...current, ...patch }));

  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      const response = await fetch(url, { credentials: 'same-origin', signal: controller.signal });
      if (!response.ok || typeof createImageBitmap !== 'function') throw new Error('picture');
      setImage(await createImageBitmap(await response.blob()));
    })().catch(() => {
      if (!controller.signal.aborted) onError();
    });
    return () => controller.abort();
    // The picture is read once; a new picture gets a new editor.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [url]);
  useEffect(() => {
    if (image && canvas.current) drawPicture(canvas.current, image, edit, 1600);
  }, [image, edit]);

  const drag = (event: PointerEvent<HTMLCanvasElement>) => {
    if (!from.current) return;
    const box = event.currentTarget.getBoundingClientRect();
    const dx = ((event.clientX - from.current.x) / (box.width || 1)) * 100;
    const dy = ((event.clientY - from.current.y) / (box.height || 1)) * 100;
    from.current = { x: event.clientX, y: event.clientY };
    setEdit((current) => ({ ...current, x: clamp(current.x - dx), y: clamp(current.y - dy) }));
  };
  const slider = (label: string, key: 'zoom' | 'light' | 'x' | 'y', min: number, max: number) => (
    <label className="l">{label}
      <input type="range" min={min} max={max} value={edit[key]} onChange={(event) => change({ [key]: Number(event.target.value) })} />
    </label>
  );
  const save = () =>
    canvas.current?.toBlob((picture) => (picture ? onSave(picture) : onError()), 'image/jpeg', 0.9);

  return (
    <div className="flex flex-col gap-2">
      <div className="photo-frame">
        <canvas ref={canvas} className="photo-canvas" aria-label="پیش‌نمایش تصویر ویرایش‌شده"
          onPointerDown={(event) => {
            from.current = { x: event.clientX, y: event.clientY };
            event.currentTarget.setPointerCapture(event.pointerId);
          }}
          onPointerMove={drag}
          onPointerUp={() => (from.current = null)}
          onPointerCancel={() => (from.current = null)} />
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" className="btn" disabled={busy} onClick={() => change({ turns: (edit.turns + 1) % 4 })}>چرخش</button>
        <button type="button" className="btn" disabled={busy} onClick={() => change({ mirror: !edit.mirror })}>آینه</button>
        <span role="group" aria-label="نسبت برش" className="flex flex-wrap gap-1">
          {cropRatios.map(([ratio, label]) => (
            <button key={label} type="button" className={edit.ratio === ratio ? 'btn pri' : 'btn'} aria-pressed={edit.ratio === ratio} onClick={() => change({ ratio })}>{label}</button>
          ))}
        </span>
        <button type="button" className="btn" onClick={() => setEdit(noEdit)}>بازنشانی</button>
      </div>
      <div className="flex flex-wrap gap-3">
        {slider('بزرگ‌نمایی', 'zoom', 100, 400)}
        {slider('روشنایی', 'light', 60, 140)}
        {slider('جابه‌جایی افقی', 'x', 0, 100)}
        {slider('جابه‌جایی عمودی', 'y', 0, 100)}
      </div>
      <div className="flex flex-wrap gap-2">
        <button type="button" className="btn pri" disabled={busy || !image || !pictureChanged(edit)} onClick={save}>ذخیرهٔ تغییر</button>
        <button type="button" className="btn" onClick={onCancel}>انصراف از ویرایش</button>
      </div>
    </div>
  );
}
