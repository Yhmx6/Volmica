//! Synchronous operations. Borrowed buffers and SQLite connections never outlive a call.
//! The optional search snapshot owns its Rust allocations via reference-counted handles.
use std::sync::atomic::{AtomicI32, Ordering};
mod account;
mod directory;
#[cfg(windows)]
mod directory_order;
mod image;
mod journal;
mod search;
#[cfg(windows)]
mod sql_search;
type Status = Result<i32, i32>;
const INVALID: i32 = -1;
const CANCELLED: i32 = -2;
const FAILED: i32 = -3;
const MAX: usize = 128 * 1024 * 1024;

#[unsafe(no_mangle)]
pub extern "C" fn volmica_abi() -> u32 {
    0x0001_0003
}

struct Stop<'a>(&'a AtomicI32);
impl Stop<'_> {
    #[inline]
    fn check(&self) -> Result<(), i32> {
        if self.0.load(Ordering::Acquire) == 0 {
            Ok(())
        } else {
            Err(CANCELLED)
        }
    }
}

fn dispatch(op: u32, src: &[u8], dst: &mut [u8], a: i64, b: i64, stop: &Stop) -> Status {
    stop.check()?;
    match op {
        // Startup probe also exercises cancellation without filesystem access.
        1 if a == 0 && b == 0 && dst.len() == 8 => {
            let mut sum = 0u64;
            for part in src.chunks(16384) {
                stop.check()?;
                sum += part.iter().map(|&v| v as u64).sum::<u64>();
            }
            dst.copy_from_slice(&sum.to_le_bytes());
            Ok(1)
        }
        2 => directory::decode(src, dst, stop),
        3 => account::links(src, dst, stop),
        4 => account::totals(src, dst, stop),

        6 => journal::decode(src, dst, a, b, stop),
        7 => image::thumbnail(src, dst, stop),
        8 => image::develop(src, dst, a, b, stop),
        _ => Err(INVALID),
    }
}

/// # Safety
/// The caller pins two disjoint, nonempty buffers for the entire call. The
/// aligned cancellation word is disjoint too and may only be written atomically.
/// Negative return values invalidate the ENTIRE output, even after partial work.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn volmica_run(
    op: u32,
    src: *const u8,
    len: usize,
    dst: *mut u8,
    cap: usize,
    a: i64,
    b: i64,
    flag: *const AtomicI32,
) -> i32 {
    if len == 0
        || cap == 0
        || len > MAX
        || cap > MAX
        || src.is_null()
        || dst.is_null()
        || flag.is_null()
        || !flag.is_aligned()
    {
        return INVALID;
    }
    std::panic::catch_unwind(|| {
        // SAFETY: valid for this stack frame by the ABI contract above.
        let (input, output, stop) = unsafe {
            (
                std::slice::from_raw_parts(src, len),
                std::slice::from_raw_parts_mut(dst, cap),
                Stop(&*flag),
            )
        };
        dispatch(op, input, output, a, b, &stop).unwrap_or_else(|code| code)
    })
    .unwrap_or(FAILED)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn contract() {
        let flag = AtomicI32::new(0);
        let mut out = [0; 8];
        let run = |dst: &mut [u8]| dispatch(1, &[1, 255], dst, 0, 0, &Stop(&flag));
        assert_eq!(run(&mut out), Ok(1));
        assert_eq!(u64::from_le_bytes(out), 256);
        assert_eq!(run(&mut out[..7]), Err(INVALID));
        flag.store(1, Ordering::Release);
        assert_eq!(run(&mut out), Err(CANCELLED));
    }
}
