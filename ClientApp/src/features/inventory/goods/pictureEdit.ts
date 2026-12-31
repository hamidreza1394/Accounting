/** The changes of one editing of a picture: quarter turns, mirror, then a crop of the turned picture and its light. */
export type PictureEdit = { turns: number; mirror: boolean; ratio: number; zoom: number; x: number; y: number; light: number };

export const noEdit: PictureEdit = { turns: 0, mirror: false, ratio: 0, zoom: 100, x: 50, y: 50, light: 100 };

export const cropRatios = [[0, 'اصلی'], [1, 'مربع'], [4 / 5, '۴:۵'], [4 / 3, '۴:۳']] as const;

/** Whether saving would change the picture; a position alone changes nothing while the whole picture is kept. */
export const pictureChanged = (edit: PictureEdit) =>
  edit.turns !== 0 || edit.mirror || edit.ratio !== 0 || edit.zoom !== 100 || edit.light !== 100;

/** The part kept of a picture of this size: the ratio (0 keeps its own), made smaller by the zoom, placed by x and y (0–100). */
export function cropRect(width: number, height: number, edit: Pick<PictureEdit, 'ratio' | 'zoom' | 'x' | 'y'>) {
  const ratio = edit.ratio || width / height;
  const full = Math.min(width, height * ratio);
  const w = Math.max(1, Math.round((full * 100) / edit.zoom));
  const h = Math.max(1, Math.round(w / ratio));
  return { x: Math.round(((width - w) * edit.x) / 100), y: Math.round(((height - h) * edit.y) / 100), width: w, height: Math.min(h, height) };
}

/** Draws the edited picture on the canvas, no side longer than the limit; false when the browser cannot draw. */
export function drawPicture(canvas: HTMLCanvasElement, image: ImageBitmap, edit: PictureEdit, maxSide: number): boolean {
  const turned = edit.turns % 2 === 1;
  const width = turned ? image.height : image.width;
  const height = turned ? image.width : image.height;
  const part = cropRect(width, height, edit);
  const scale = Math.min(1, maxSide / Math.max(part.width, part.height));
  canvas.width = Math.max(1, Math.round(part.width * scale));
  canvas.height = Math.max(1, Math.round(part.height * scale));
  const context = canvas.getContext('2d');
  if (!context) return false;
  // A JPEG has no transparency, so the background is white rather than black.
  context.fillStyle = '#fff';
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.filter = `brightness(${edit.light}%)`;
  context.scale(scale, scale);
  context.translate(width / 2 - part.x, height / 2 - part.y);
  context.rotate((edit.turns * Math.PI) / 2);
  if (edit.mirror) context.scale(-1, 1);
  context.drawImage(image, -image.width / 2, -image.height / 2);
  return true;
}
