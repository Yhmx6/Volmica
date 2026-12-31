//! FILE_ID_EXTD_DIR_INFO pages from a verified directory handle.
use super::{INVALID, Status, Stop};
pub fn u32_at(s: &[u8], i: usize) -> u32 {
    u32::from_le_bytes(s[i..i + 4].try_into().unwrap())
}
pub fn i64_at(s: &[u8], i: usize) -> i64 {
    i64::from_le_bytes(s[i..i + 8].try_into().unwrap())
}

pub fn decode(src: &[u8], dst: &mut [u8], stop: &Stop) -> Status {
    let mut offset = 0;
    let mut n = 0;
    loop {
        stop.check()?;
        let row = &src[offset..];
        if row.len() < 88 {
            return Err(INVALID);
        }
        let next = u32_at(row, 0) as usize;
        let len = u32_at(row, 60) as usize;
        if !(2..=510).contains(&len)
            || len % 2 != 0
            || 88 + len > row.len()
            || (next != 0 && (next % 8 != 0 || next < 88 + len || next > row.len() - 88))
        {
            return Err(INVALID);
        }
        let name = &row[88..88 + len];
        if name != b".\0" && name != b".\0.\0" {
            let units = name
                .chunks_exact(2)
                .map(|v| u16::from_le_bytes([v[0], v[1]]));
            if char::decode_utf16(units)
                .any(|v| matches!(v, Err(_) | Ok('\0' | '\\' | '/' | ':' | '\u{fffd}')))
            {
                return Err(INVALID);
            }
            let out = dst.get_mut(n * 72..n * 72 + 72).ok_or(INVALID)?;
            out[0..4].copy_from_slice(&((offset + 88) as u32).to_le_bytes());
            out[4..8].copy_from_slice(&(len as u32).to_le_bytes());
            out[8..12].copy_from_slice(&row[56..60]);
            out[12..16].copy_from_slice(&row[68..72]);
            out[16..32].copy_from_slice(&row[72..88]);
            out[32..40].copy_from_slice(&row[8..16]);
            out[40..72].copy_from_slice(&row[24..56]);
            n += 1;
        }
        if next == 0 {
            return Ok(n as i32);
        }
        offset += next;
    }
}
#[test]
fn invalid_after_valid() {
    let mut page = [0; 192];
    page[0] = 96;
    page[60] = 2;
    page[88] = 65;
    page[156] = 2;
    page[184] = 66;
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    let run = |page: &[u8]| decode(page, &mut [0; 144], &stop);
    assert_eq!(run(&page), Ok(2));
    for len in 0..186 {
        assert_eq!(run(&page[..len]), Err(INVALID));
    }
    page[185] = 0xd8;
    assert_eq!(run(&page), Err(INVALID));
}
