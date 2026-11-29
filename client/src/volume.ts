// Perceptual volume: the slider position p (0..1) maps to the audio gain by a cube, so the quiet end has fine steps.

function clamp(n: number): number {
  return n > 0 ? (n < 1 ? n : 1) : 0
}

/** Slider position to audio.volume. */
export function toGain(p: number): number {
  const c = clamp(p)
  return c * c * c
}

/** audio.volume to slider position, rounded to 1%. */
export function fromGain(g: number): number {
  return Math.round(Math.cbrt(clamp(g)) * 100) / 100
}
