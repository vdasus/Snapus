//! Geometry and pixel operations. Pure logic, no Win32 calls.

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub struct Pt {
    pub x: f32,
    pub y: f32,
}

impl Pt {
    pub fn new(x: f32, y: f32) -> Self {
        Self { x, y }
    }
}

/// Pixel rectangle, right and bottom exclusive.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Default)]
pub struct Rc {
    pub l: i32,
    pub t: i32,
    pub r: i32,
    pub b: i32,
}

impl Rc {
    /// Normalised rectangle spanning two corner points.
    pub fn span(x0: i32, y0: i32, x1: i32, y1: i32) -> Self {
        Self { l: x0.min(x1), t: y0.min(y1), r: x0.max(x1), b: y0.max(y1) }
    }
    pub fn w(&self) -> i32 {
        self.r - self.l
    }
    pub fn h(&self) -> i32 {
        self.b - self.t
    }
    pub fn contains(&self, x: i32, y: i32) -> bool {
        x >= self.l && x < self.r && y >= self.t && y < self.b
    }
    pub fn clamp_pt(&self, x: i32, y: i32) -> (i32, i32) {
        (x.clamp(self.l, self.r), y.clamp(self.t, self.b))
    }
}

/// The two back corners of an arrow head at `to`; None when the line has no length.
pub fn arrow_head(from: Pt, to: Pt, width: f32) -> Option<(Pt, Pt)> {
    let (dx, dy) = (to.x - from.x, to.y - from.y);
    let len = dx.hypot(dy);
    if len < 1.0 {
        return None;
    }
    let size = (width * 4.0).max(12.0).min(len);
    let (ux, uy) = (dx / len, dy / len);
    let (bx, by) = (to.x - ux * size, to.y - uy * size);
    let (px, py) = (-uy * size * 0.5, ux * size * 0.5);
    Some((Pt::new(bx + px, by + py), Pt::new(bx - px, by - py)))
}

/// Pixelation block: at least 12 px, larger for larger areas so text cannot be recovered.
pub fn block_size(w: i32, h: i32) -> i32 {
    (w.min(h) / 4).max(12)
}

/// Size of the exported image with a border of `border` px on each side.
pub fn with_border(w: i32, h: i32, border: i32) -> (i32, i32) {
    (w + 2 * border, h + 2 * border)
}

/// Pixelate a whole BGRA buffer of `w` x `h` in place: block averages plus per-block noise.
pub fn pixelate(px: &mut [u8], w: i32, h: i32, seed: u32) {
    let bs = block_size(w, h);
    let mut rng = seed | 1;
    let mut next = || {
        rng ^= rng << 13;
        rng ^= rng >> 17;
        rng ^= rng << 5;
        rng
    };
    for by in (0..h).step_by(bs as usize) {
        for bx in (0..w).step_by(bs as usize) {
            let (ex, ey) = ((bx + bs).min(w), (by + bs).min(h));
            let mut sum = [0u64; 3];
            for y in by..ey {
                for x in bx..ex {
                    let i = ((y * w + x) * 4) as usize;
                    for c in 0..3 {
                        sum[c] += px[i + c] as u64;
                    }
                }
            }
            let n = ((ex - bx) * (ey - by)) as u64;
            let mut avg = [0u8; 3];
            for c in 0..3 {
                let noise = (next() % 33) as i64 - 16;
                avg[c] = ((sum[c] / n) as i64 + noise).clamp(0, 255) as u8;
            }
            for y in by..ey {
                for x in bx..ex {
                    let i = ((y * w + x) * 4) as usize;
                    px[i..i + 3].copy_from_slice(&avg);
                    px[i + 3] = 255;
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn span_normalises_corners() {
        assert_eq!(Rc::span(10, 20, 5, 2), Rc { l: 5, t: 2, r: 10, b: 20 });
        assert_eq!(Rc::span(-5, -5, 3, 4).w(), 8);
    }

    #[test]
    fn arrow_head_is_symmetric_behind_tip() {
        let (a, b) = arrow_head(Pt::new(0.0, 0.0), Pt::new(100.0, 0.0), 4.0).unwrap();
        // size = max(16, 12) = 16: base at x = 84, half-width 8.
        assert_eq!(a, Pt::new(84.0, 8.0));
        assert_eq!(b, Pt::new(84.0, -8.0));
        assert!(arrow_head(Pt::new(5.0, 5.0), Pt::new(5.0, 5.0), 4.0).is_none());
    }

    #[test]
    fn arrow_head_never_longer_than_line() {
        let (a, _) = arrow_head(Pt::new(0.0, 0.0), Pt::new(0.0, 6.0), 8.0).unwrap();
        assert_eq!(a.y, 0.0);
    }

    #[test]
    fn border_adds_both_sides() {
        assert_eq!(with_border(100, 50, 3), (106, 56));
    }

    #[test]
    fn block_size_grows_with_area() {
        assert_eq!(block_size(30, 20), 12);
        assert_eq!(block_size(400, 200), 50);
    }

    #[test]
    fn pixelate_flattens_blocks_and_destroys_detail() {
        let (w, h) = (24, 12);
        // Alternating black and white columns: text-like detail.
        let mut px: Vec<u8> = (0..w * h).flat_map(|i| if i % 2 == 0 { [0, 0, 0, 255] } else { [255, 255, 255, 255] }).collect();
        pixelate(&mut px, w, h, 7);
        let block = |x: i32, y: i32| &px[((y * w + x) * 4) as usize..((y * w + x) * 4 + 3) as usize];
        // Every pixel in one 12x12 block is identical, near mid-grey.
        for (x, y) in [(0, 0), (11, 11), (5, 7)] {
            assert_eq!(block(x, y), block(0, 0));
        }
        assert!(block(0, 0).iter().all(|&c| (111..=144).contains(&c)));
    }
}
