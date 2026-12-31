use super::{INVALID, Status, Stop, directory::i64_at as read};
use std::collections::BTreeMap;

// Each complete identity group starts with the charge chosen by C#.
// Emit one (start, latest, end, charge) per group. Ties go to the later id.
pub fn links(src: &[u8], out: &mut [u8], stop: &Stop) -> Status {
    if src.len() % 32 != 0 || src.len() > 8192 * 32 {
        return Err(INVALID);
    }
    let mut n = 0;
    let mut start = 0;
    let rows = src.len() / 32;
    while start < rows {
        stop.check()?;
        let bill = read(src, start * 32 + 24);
        if bill <= 0 {
            return Err(INVALID);
        }
        let mut last = start;
        let mut end = start + 1;
        while end < rows && read(src, end * 32 + 24) == 0 {
            if read(src, end * 32) <= read(src, (end - 1) * 32) {
                return Err(INVALID);
            }
            if read(src, end * 32 + 8) >= read(src, last * 32 + 8) {
                last = end;
            }
            end += 1;
        }
        let row = out.get_mut(n * 32..n * 32 + 32).ok_or(INVALID)?;
        for (d, v) in row
            .chunks_exact_mut(8)
            .zip([start as i64, last as i64, end as i64, bill])
        {
            d.copy_from_slice(&v.to_le_bytes());
        }
        n += 1;
        start = end;
    }
    Ok(n as i32)
}

// Direct files are already filtered by bill. A child directory contributes its roll.
pub fn totals(src: &[u8], out: &mut [u8], stop: &Stop) -> Status {
    if src.len() % 32 != 0 || src.len() > 16384 * 32 {
        return Err(INVALID);
    }
    let mut map = BTreeMap::<i64, [i64; 3]>::new();
    for (i, row) in src.chunks_exact(32).enumerate() {
        if i % 128 == 0 {
            stop.check()?;
        }
        let t = read(row, 0);
        if t <= 0 {
            return Err(INVALID);
        }
        let sums = map.entry(t).or_default();
        for (j, total) in sums.iter_mut().enumerate() {
            let val = read(row, 8 + j * 8);
            if val < 0 {
                return Err(INVALID);
            }
            *total = total.checked_add(val).ok_or(INVALID)?;
        }
    }
    let count = map.len();
    if count * 32 > out.len() {
        return Err(INVALID);
    }
    for ((t, [bytes, logical, files]), dest) in map.into_iter().zip(out.chunks_exact_mut(32)) {
        for (d, v) in dest.chunks_exact_mut(8).zip([t, bytes, logical, files]) {
            d.copy_from_slice(&v.to_le_bytes());
        }
    }
    Ok(count as i32)
}

#[test]
fn charge_and_overflow() {
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    let mut dst = [0; 96];
    let bytes = |rows: [i64; 12]| {
        rows.into_iter()
            .flat_map(i64::to_le_bytes)
            .collect::<Vec<_>>()
    };
    let a = bytes([1, 4, 1, 3, 2, 4, 2, 0, 6, 7, 2, 1]);
    assert_eq!(links(&a, &mut dst, &stop), Ok(2));
    assert_eq!(read(&dst, 8), 1);
    assert_eq!(read(&dst, 24), 3);
    assert_eq!(read(&dst, 32), 2);
    let a = bytes([1, 4, 1, 1, 2, 4, 2, 1, 1, 7, 2, 1]);
    assert_eq!(totals(&a, &mut dst, &stop), Ok(2));
    assert_eq!(read(&dst, 8), 11);
    assert_eq!(read(&dst, 24), 2);
    let a = bytes([1, 4, 1, 1, 2, 4, 2, 1, 1, i64::MAX, 2, 1]);
    assert_eq!(totals(&a, &mut dst, &stop), Err(INVALID));
}
