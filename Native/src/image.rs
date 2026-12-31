use super::{INVALID, Status, Stop};

// Reverse expansion never overwrites a lower, unread BGR triplet. A group reads
// 16 bytes from the destination slice, but only the first 12 supply channels.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "ssse3")]
unsafe fn expand_blocks(dst: &mut [u8], stop: &Stop) -> Result<usize, i32> {
    use std::arch::x86_64::*;
    let shuffle = _mm_setr_epi8(0, 1, 2, -1, 3, 4, 5, -1, 6, 7, 8, -1, 9, 10, 11, -1);
    let opaque = _mm_set1_epi32(-16777216);
    let pixels = dst.len() / 4;
    let tail = pixels % 4;
    for group in (0..pixels / 4).rev() {
        if group % 1024 == 0 {
            stop.check()?;
        }
        let first = tail + group * 4;
        // SAFETY: both unaligned operations are confined to checked 16-byte
        // slices. The input is loaded into a register before the overlapping store.
        let bgr = unsafe { _mm_loadu_si128(dst[3 * first..][..16].as_ptr().cast()) };
        let bgra = _mm_or_si128(_mm_shuffle_epi8(bgr, shuffle), opaque);
        unsafe { _mm_storeu_si128(dst[4 * first..][..16].as_mut_ptr().cast(), bgra) };
    }
    Ok(tail)
}

// The staging buffer initially contains tightly packed WIC pixels. Expanding
// from the end avoids overwriting source pixels in the three-channel layout.
pub fn thumbnail(fmt: &[u8], dst: &mut [u8], stop: &Stop) -> Status {
    if fmt.len() != 1 || !matches!(fmt[0], 3 | 4) || dst.len() % 4 != 0 {
        return Err(INVALID);
    }
    let pixels = dst.len() / 4;
    if fmt[0] == 3 {
        #[cfg(target_arch = "x86_64")]
        let tail = if pixels >= 16 && std::is_x86_feature_detected!("ssse3") {
            // SAFETY: the runtime feature check guards the entire SSSE3 path.
            unsafe { expand_blocks(dst, stop)? }
        } else {
            pixels
        };
        #[cfg(not(target_arch = "x86_64"))]
        let tail = pixels;
        for i in (0..tail).rev() {
            if i % 4096 == 0 {
                stop.check()?;
            }
            let p = i * 3;
            let bgra = [dst[p], dst[p + 1], dst[p + 2], 255];
            dst[i * 4..i * 4 + 4].copy_from_slice(&bgra);
        }
    } else {
        for chunk in dst.chunks_mut(16384) {
            stop.check()?;
            for p in chunk.chunks_exact_mut(4) {
                p[3] = 255;
            }
        }
    }
    Ok(pixels as i32)
}

pub fn develop(src: &[u8], dst: &mut [u8], dark: i64, protect: i64, stop: &Stop) -> Status {
    if src.len() != 256 * 8 || dst.len() % 4 != 0 {
        return Err(INVALID);
    }
    let mut table = [0.; 256];
    for (v, word) in table.iter_mut().zip(src.chunks_exact(8)) {
        *v = f64::from_le_bytes(word.try_into().unwrap());
    }
    let pivot = if dark == 1 { 0 } else { 255 };
    for chunk in dst.chunks_mut(16384) {
        stop.check()?;
        for p in chunk.chunks_exact_mut(4) {
            let (b, g, r) = (p[0] as i32, p[1] as i32, p[2] as i32);
            let y = (b * 19 + g * 183 + r * 54 + 128) >> 8;
            let light = if protect == 1 {
                pivot as f64 + (y - pivot) as f64 * table[y as usize]
            } else {
                y as f64
            };
            let top = (r.max(g).max(b) - y) as f64;
            let bottom = (y - r.min(g).min(b)) as f64;
            let mut gain = 1.4;
            if gain * top > 255. - light {
                gain = (255. - light) / top;
            }
            if gain * bottom > light {
                gain = light / bottom;
            }
            for channel in &mut p[..3] {
                *channel = (light + (*channel as i32 - y) as f64 * gain + 0.5) as u8;
            }
        }
    }
    Ok((dst.len() / 4) as i32)
}

#[test]
fn unaligned_bgr_and_all_remainders() {
    let flag = std::sync::atomic::AtomicI32::new(0);
    let stop = Stop(&flag);
    for n in (0..=35).chain(4093..=4100) {
        let mut buf = vec![0xa5; 4 * n + 2];
        let dst = &mut buf[1..=4 * n];
        for (i, b) in dst[..3 * n].iter_mut().enumerate() {
            *b = (i * 73 + 19) as u8;
        }
        let expected = dst[..3 * n]
            .chunks_exact(3)
            .flat_map(|p| [p[0], p[1], p[2], 255])
            .collect::<Vec<_>>();
        assert_eq!(thumbnail(&[3], dst, &stop), Ok(n as i32));
        assert_eq!(dst, expected);
        assert_eq!(buf[0], 0xa5);
        assert_eq!(buf[4 * n + 1], 0xa5);
    }
    flag.store(1, std::sync::atomic::Ordering::Release);
    assert_eq!(thumbnail(&[3], &mut [0; 256], &stop), Err(super::CANCELLED));
}

#[test]
fn expand_and_preserve() {
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    let mut p = [3, 4, 5, 6, 7, 8, 0, 0];
    assert_eq!(thumbnail(&[3], &mut p, &stop), Ok(2));
    assert_eq!(p, [3, 4, 5, 255, 6, 7, 8, 255]);
    assert_eq!(thumbnail(&[4], &mut p[..7], &stop), Err(INVALID));
    p[3] = 12;
    assert_eq!(develop(&[0; 2048], &mut p, 0, 0, &stop), Ok(2));
    assert_eq!(p[3], 12);
}
