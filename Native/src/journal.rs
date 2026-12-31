use super::{
    INVALID, Status, Stop,
    directory::{i64_at, u32_at},
};

// READ_USN_JOURNAL page. Collect both rename parents; only 0x100 creates
// a directory. C# verifies new directory ancestry and the ending journal id.
pub fn decode(src: &[u8], out: &mut [u8], cursor: i64, end: i64, stop: &Stop) -> Status {
    if src.len() < 8 || src.len() > 65536 || cursor <= 0 || end <= cursor {
        return Err(INVALID);
    }
    let next = i64_at(src, 0);
    if next <= cursor {
        return Err(INVALID);
    }
    let mut pos = 8;
    let mut n = 0;
    while pos < src.len() {
        stop.check()?;
        let r = &src[pos..];
        if r.len() < 60 {
            return Err(INVALID);
        }
        let len = u32_at(r, 0) as usize;
        let usn = i64_at(r, 24);
        if len < 60
            || len % 8 != 0
            || len > r.len()
            || r[4..6] != [2, 0]
            || usn < cursor
            || usn >= next
        {
            return Err(INVALID);
        }
        if usn < end {
            let pair = out.get_mut(n * 16..n * 16 + 16).ok_or(INVALID)?;
            pair[..8].copy_from_slice(&r[16..24]);
            let made = u32_at(r, 52) & 16 != 0 && u32_at(r, 40) & 256 != 0;
            if made {
                pair[8..].copy_from_slice(&r[8..16]);
            } else {
                pair[8..].fill(0);
            }
            n += 1;
        }
        pos += len;
    }
    Ok(n as i32)
}

#[test]
fn bounds() {
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    let mut page = [0u8; 72];
    page[0] = 50;
    page[8] = 64;
    page[12] = 2;
    page[32] = 22;
    assert_eq!(decode(&page, &mut [0; 16], 20, 40, &stop), Ok(1));
    assert_eq!(decode(&page, &mut [0; 16], 20, 22, &stop), Ok(0));
    assert_eq!(decode(&page, &mut [0; 16], 23, 40, &stop), Err(INVALID));
    for i in 9..72 {
        assert_eq!(
            decode(&page[..i], &mut [0; 16], 20, 40, &stop),
            Err(INVALID)
        );
    }
}
