import { describe, expect, it } from 'vitest';
import { cropRect, noEdit, pictureChanged } from '../goods/pictureEdit';

describe('picture edit', () => {
  it('crops by ratio and zoom and stays inside the picture', () => {
    expect(cropRect(400, 200, noEdit)).toEqual({ x: 0, y: 0, width: 400, height: 200 });
    expect(cropRect(400, 200, { ...noEdit, ratio: 1 })).toEqual({ x: 100, y: 0, width: 200, height: 200 });
    expect(cropRect(400, 200, { ...noEdit, ratio: 1, zoom: 200, x: 100, y: 100 })).toEqual({ x: 300, y: 100, width: 100, height: 100 });
  });

  it('counts a move alone as no change', () => {
    expect(pictureChanged({ ...noEdit, x: 0 })).toBe(false);
    expect(pictureChanged({ ...noEdit, light: 120 })).toBe(true);
  });
});
