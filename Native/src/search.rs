//! In-memory search blocks. A run shares the bytes before and after the
//! varying part of its names. Cuts may be inside UTF-8: match the full byte
//! sequence across BOTH cuts, never decode individual fragments as text.
use super::{INVALID, Status, Stop};

const LIMIT: usize = 32 * 1024 * 1024;
pub const MAX_NAME: usize = 16384;
const RUN: usize = 256;
const HEADER: usize = 10; // encoded bytes, number of rows, prefix and suffix sizes
// A short-lived result only. Keep every bit of the volume slot and the
// low row id. Any id outside this representation rejects the whole result.
const ROW_BITS: u32 = 27;
const ROW_MASK: i64 = (1 << ROW_BITS) - 1;
const VOLUME_BITS: u32 = 48;

fn unpack_id(code: u32) -> i64 {
    ((code >> ROW_BITS) as i64) << VOLUME_BITS | (code as i64 & ROW_MASK)
}

pub struct Builder {
    data: Vec<u8>,
    first: Vec<u8>,
    literal_end: usize,
    lead: usize,
    tail: usize,
    header: usize,
    current: usize,
    previous: i64,
    amount: i64,
    rows: i32,
}

impl Builder {
    pub fn new() -> Self {
        Self {
            data: vec![0; 4],
            first: Vec::new(),
            literal_end: 0,
            lead: 0,
            tail: 0,
            header: 0,
            current: 0,
            previous: 0,
            amount: i64::MAX,
            rows: 0,
        }
    }
    // Reserve near the sampled compressed length when available. A poor
    // estimate cannot lift the hard cap and is never used for row counts.
    pub fn reserve(&mut self, estimate: i64) -> bool {
        if estimate <= 4 || estimate > LIMIT as i64 {
            return true;
        }
        self.data
            .try_reserve_exact(estimate as usize - self.data.len())
            .is_ok()
    }

    // An incompressible index can still answer later pages of the same
    // literal. Store only its exact UTF-8 key and the ordered matching ids.
    pub fn filter(&mut self, key: &[u8]) -> bool {
        if self.data.len() != 4 || key.is_empty() || key.len() > MAX_NAME || key.contains(&0) {
            return false;
        }
        self.data
            .extend_from_slice(&(key.len() as u32).to_le_bytes());
        self.data.extend_from_slice(key);
        self.literal_end = self.data.len();
        true
    }

    // The SQL plan normally walks by_search_size forward. Validate the actual
    // order as well: an aggregate must never rely on incidental visit order.
    pub fn add(&mut self, id: i64, amount: i64, name: &[u8]) -> bool {
        if id < 2
            || amount > self.amount
            || (amount == self.amount && id <= self.previous)
            || name.len() > MAX_NAME
            || self.rows == i32::MAX
            || name.contains(&0)
        {
            return false;
        }
        if self.literal_end != 0 {
            self.previous = id;
            self.amount = amount;
            if matches::<true>(name, &self.data[8..self.literal_end]) {
                return self.push_id(id);
            }
            return true;
        }
        // The first two rows can open a run. Reserve their worst case plus
        // header, ids and length fields without letting geometric growth pass
        // the byte budget. Refuse the whole snapshot on allocation failure.
        let next = self.data.len() + self.first.len() + name.len() + 48;
        if next > LIMIT {
            return false;
        }
        if next > self.data.capacity()
            && self
                .data
                .try_reserve_exact(next.next_power_of_two() - self.data.len())
                .is_err()
        {
            return false;
        }
        self.rows += 1;
        if self.current == RUN
            || (self.current >= 2
                && (name.len() < self.lead + self.tail
                    || !name.starts_with(&self.first[..self.lead])
                    || !name.ends_with(&self.first[self.first.len() - self.tail..])))
        {
            self.close();
        }
        if self.current == 0 {
            self.first.clear();
            self.first.extend_from_slice(name);
        } else {
            if self.current == 1 {
                let shared = self
                    .first
                    .iter()
                    .zip(name)
                    .take_while(|(a, b)| a == b)
                    .count();
                // Keep variable counters, dates and versions in the middle.
                // Two adjacent values often share more digits than the next hundred.
                self.lead = shared;
                if name.get(shared).is_some_and(u8::is_ascii_digit) {
                    while self.lead > 0 && name[self.lead - 1].is_ascii_digit() {
                        self.lead -= 1;
                    }
                }
                self.tail = self.first[self.lead..]
                    .iter()
                    .rev()
                    .zip(name[self.lead..].iter().rev())
                    .take_while(|(a, b)| a == b)
                    .count();
                if name.len() > self.tail && name[name.len() - self.tail - 1].is_ascii_digit() {
                    while self.tail > 0 && name[name.len() - self.tail].is_ascii_digit() {
                        self.tail -= 1;
                    }
                }
                self.start();
            }
            let mid = &name[self.lead..name.len() - self.tail];
            put(&mut self.data, id, self.previous, mid);
        }
        self.previous = id;
        self.amount = amount;
        self.current += 1;
        true
    }
    fn start(&mut self) {
        self.header = self.data.len();
        self.data.extend_from_slice(&[0; 6]);
        self.data
            .extend_from_slice(&(self.lead as u16).to_le_bytes());
        self.data
            .extend_from_slice(&(self.tail as u16).to_le_bytes());
        let end = self.first.len() - self.tail;
        upper(&mut self.data, &self.first[..self.lead]);
        upper(&mut self.data, &self.first[end..]);
        put(
            &mut self.data,
            self.previous,
            0,
            &self.first[self.lead..end],
        );
    }
    fn close(&mut self) {
        if self.current == 0 {
            return;
        }
        if self.current == 1 {
            self.lead = 0;
            self.tail = 0;
            self.start();
        }
        let len = self.data.len() - self.header;
        let h = &mut self.data[self.header..];
        h[..4].copy_from_slice(&(len as u32).to_le_bytes());
        h[4..6].copy_from_slice(&(self.current as u16).to_le_bytes());
        self.current = 0;
    }
    pub fn accepts(&self, key: &[u8]) -> bool {
        self.literal_end > 8 && &self.data[8..self.literal_end] == key
    }
    pub fn add_match(&mut self, id: i64, amount: i64) -> bool {
        if self.literal_end == 0
            || id < 2
            || amount > self.amount
            || (amount == self.amount && id <= self.previous)
        {
            return false;
        }
        self.previous = id;
        self.amount = amount;
        self.push_id(id)
    }
    fn push_id(&mut self, id: i64) -> bool {
        let code = ((id >> VOLUME_BITS) << ROW_BITS | (id & ROW_MASK)) as u32;
        let end = self.data.len() + 4;
        if unpack_id(code) != id || end > LIMIT / 4 {
            return false;
        }
        if end > self.data.capacity()
            && self
                .data
                .try_reserve_exact(end.next_power_of_two() - self.data.len())
                .is_err()
        {
            return false;
        }
        self.data.extend_from_slice(&code.to_le_bytes());
        self.rows += 1;
        true
    }
    pub fn finish(mut self) -> Vec<u8> {
        self.close();
        self.data[..4].copy_from_slice(&self.rows.to_le_bytes());
        self.data
    }
}
fn upper(dst: &mut Vec<u8>, bytes: &[u8]) {
    let start = dst.len();
    dst.extend_from_slice(bytes);
    dst[start..].make_ascii_uppercase();
}
fn put(dst: &mut Vec<u8>, id: i64, previous: i64, mid: &[u8]) {
    let delta = id - previous;
    if delta > 0 && delta <= u16::MAX as i64 {
        dst.extend_from_slice(&(delta as u16).to_le_bytes());
    } else {
        dst.extend_from_slice(&[0, 0]);
        dst.extend_from_slice(&id.to_le_bytes());
    }
    // The three-byte literal length and the repeated range are private to
    // this immutable snapshot. Short ordinary names take the one-byte path.
    if mid.len() >= 48 && put_run(dst, mid) {
        return;
    }
    if mid.len() < 254 {
        dst.push(mid.len() as u8)
    } else {
        dst.push(255);
        dst.extend_from_slice(&(mid.len() as u16).to_le_bytes());
    }
    upper(dst, mid);
}

// Store one long repeated byte range between literals. Testing full groups
// of eight skips ordinary text cheaply. A missed range just stays literal.
#[inline(never)]
fn put_run(dst: &mut Vec<u8>, mid: &[u8]) -> bool {
    for (i, chunk) in mid.chunks_exact(8).enumerate() {
        let c = chunk[0];
        if chunk != [c; 8] {
            continue;
        }
        let mut start = i * 8;
        let mut end = start + 8;
        while start > 0 && mid[start - 1] == c {
            start -= 1;
        }
        while end < mid.len() && mid[end] == c {
            end += 1;
        }
        if end - start < 16 {
            continue;
        }
        dst.push(254);
        for n in [start, end - start, mid.len() - end] {
            dst.extend_from_slice(&(n as u16).to_le_bytes());
        }
        dst.push(c.to_ascii_uppercase());
        upper(dst, &mid[..start]);
        upper(dst, &mid[end..]);
        return true;
    }
    false
}

fn word(src: &[u8], p: usize) -> usize {
    u16::from_le_bytes([src[p], src[p + 1]]) as usize
}
// Eight possible starting offsets per iteration. A zero byte in the
// combined XOR means both endpoints may match. Every candidate still
// receives a full literal comparison (including any borrow false positives).
#[inline]
pub fn matches<const FOLD: bool>(text: &[u8], needle: &[u8]) -> bool {
    if text.len() < needle.len() || needle.is_empty() {
        return false;
    }
    let first = if FOLD {
        needle[0].to_ascii_uppercase()
    } else {
        needle[0]
    };
    let last = needle.len() - 1;
    if last == 0 {
        return text.contains(&first)
            || (FOLD && first.is_ascii_uppercase() && text.contains(&first.to_ascii_lowercase()));
    }
    let n = text.len() - last;
    if FOLD && n >= 32 && !first.is_ascii_uppercase() && !text[..n].contains(&first) {
        return false;
    }
    let equal = |i: usize| {
        let part = &text[i..i + needle.len()];
        if FOLD {
            part.eq_ignore_ascii_case(needle)
        } else {
            part == needle
        }
    };
    let mut i = 0;
    if n >= 8 {
        let load = |i: usize| u64::from_le_bytes(text[i..i + 8].try_into().unwrap());
        let splat = |c| u64::from_ne_bytes([c; 8]);
        let one = splat(1);
        let mask = |c: u8| {
            if FOLD && c.is_ascii_alphabetic() {
                splat(!32)
            } else {
                u64::MAX
            }
        };
        let (a, b) = (splat(first), splat(needle[last]));
        let (ma, mb) = (mask(first), mask(needle[last]));
        while i <= n - 8 {
            let x = ((load(i) ^ a) & ma) | ((load(i + last) ^ b) & mb);
            let mut candidates = x.wrapping_sub(one) & !x & splat(128);
            while candidates != 0 {
                let offset = candidates.trailing_zeros() as usize / 8;
                if equal(i + offset) {
                    return true;
                }
                candidates &= candidates - 1;
            }
            i += 8;
        }
    }
    (i..n).any(|j| {
        let c = text[j];
        (c == first || FOLD && c.eq_ignore_ascii_case(&first)) && equal(j)
    })
}
#[inline]
fn has(s: &[u8], q: &[u8]) -> bool {
    matches::<false>(s, q)
}
fn part<'a>(s: &mut &'a [u8], n: usize) -> Result<&'a [u8], i32> {
    let (value, rest) = s.split_at_checked(n).ok_or(INVALID)?;
    *s = rest;
    Ok(value)
}

pub fn page(data: &[u8], out: &mut [u8], width: i64, skip: i64, stop: &Stop) -> Status {
    stop.check()?;
    if data.len() < 8 || width <= 0 || width as usize > out.len() || skip < 0 {
        return Err(INVALID);
    }
    let rows = u32::from_le_bytes(data[..4].try_into().unwrap()) as usize;
    let n = u32::from_le_bytes(data[4..8].try_into().unwrap()) as usize;
    let (key, slots) = out.split_at_mut(width as usize);
    if n != key.len()
        || n > MAX_NAME
        || data.len() != 8 + n + rows * 4
        || data[8..8 + n] != *key
        || slots.len() % 8 != 0
    {
        return Err(INVALID);
    }
    let rest = &data[8 + n + rows.min(skip as usize) * 4..];
    for (slot, code) in slots.chunks_exact_mut(8).zip(rest.chunks_exact(4)) {
        let id = unpack_id(u32::from_le_bytes(code.try_into().unwrap()));
        slot.copy_from_slice(&id.to_le_bytes());
    }
    Ok(rows as i32)
}

#[test]
fn selected_volume_ids() {
    let mut b = Builder::new();
    assert!(b.filter(b"A"));
    for v in 0..32 {
        for n in [2, ROW_MASK] {
            assert!(b.add(v << VOLUME_BITS | n, 1, b"a"));
        }
    }
    let data = b.finish();
    assert_eq!(data.len(), 9 + 64 * 4);
    let mut out = vec![0; 1 + 64 * 8];
    out[0] = b'A';
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    assert_eq!(page(&data, &mut out, 1, 0, &stop), Ok(64));
    for (i, id) in out[1..].chunks_exact(8).enumerate() {
        let n = if i % 2 == 0 { 2 } else { ROW_MASK };
        assert_eq!(
            i64::from_le_bytes(id.try_into().unwrap()),
            ((i as i64 / 2) << VOLUME_BITS) | n
        );
    }
    for invalid in [ROW_MASK + 1, (32 << VOLUME_BITS) + 2, i64::MAX] {
        let mut bad = Builder::new();
        assert!(bad.filter(b"A"));
        assert!(!bad.add(invalid, 5, b"a"));
    }
}

#[test]
fn selected_pages() {
    let mut b = Builder::new();
    assert!(b.filter(b"XYZ"));
    for id in 2..1000 {
        assert!(b.add(id, 7, if id % 2 == 0 { b"axyz" } else { b"abc" }));
    }
    assert!(!b.add(8, 7, b"xyz"));
    let data = b.finish();
    let mut out = [0u8; 11];
    out[..3].copy_from_slice(b"XYZ");
    let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
    assert_eq!(page(&data, &mut out, 3, 498, &stop), Ok(499));
    assert_eq!(i64::from_le_bytes(out[3..].try_into().unwrap()), 998);
    assert_eq!(page(&data, &mut out, 3, i64::MAX, &stop), Ok(499));
    assert!(page(&data[..20], &mut out, 3, 1, &stop).is_err());
    out[1] = b'B';
    assert!(page(&data, &mut out, 3, 0, &stop).is_err());
}

// The caller writes the literal uppercase needle into a temporary output
// prefix. Remaining slots are little-endian i64 entry ids for the page.
pub fn find(src: &[u8], out: &mut [u8], width: i64, skip: i64, stop: &Stop) -> Status {
    if width < 1
        || width as usize > MAX_NAME
        || width as usize > out.len()
        || skip < 0
        || src.len() < 4
        || src.len() > LIMIT
    {
        return Err(INVALID);
    }
    let (q, slots) = out.split_at_mut(width as usize);
    if q.contains(&0) || slots.len() % 8 != 0 {
        return Err(INVALID);
    }
    let expected = u32::from_le_bytes(src[..4].try_into().unwrap()) as usize;
    let mut rest = &src[4..];
    let mut count = 0usize;
    let mut rows = 0;
    let mut dest = slots.chunks_exact_mut(8);
    let mut scratch = Vec::new();
    while !rest.is_empty() {
        stop.check()?;
        let h = part(&mut rest, HEADER)?;
        let len = u32::from_le_bytes(h[..4].try_into().unwrap()) as usize;
        let n = word(h, 4);
        let (lead, tail) = (word(h, 6), word(h, 8));
        if n == 0 || n > RUN || lead + tail > MAX_NAME || len < HEADER + lead + tail + n * 3 {
            return Err(INVALID);
        }
        rows += n;
        let mut block = part(&mut rest, len - HEADER)?;
        let prefix = part(&mut block, lead)?;
        let suffix = part(&mut block, tail)?;
        let all = has(prefix, q) || has(suffix, q);
        if all && (count + n <= skip as usize || dest.len() == 0) {
            count += n;
            continue;
        }
        // Only keep boundary bytes that could start or end a cross-cut
        // match. The variable part is often the entire search region.
        let a = &prefix[lead.saturating_sub(q.len() - 1)..];
        let b = &suffix[..tail.min(q.len() - 1)];
        let a = if a.contains(&q[0]) { a } else { &[] };
        let b = if b.contains(&q[q.len() - 1]) { b } else { &[] };
        let mut previous = 0i64;
        for row in 0..n {
            if q.len() > 128 && row % 8 == 0 {
                stop.check()?;
            }
            let delta = word(part(&mut block, 2)?, 0) as i64;
            let id = if delta == 0 {
                i64::from_le_bytes(part(&mut block, 8)?.try_into().unwrap())
            } else {
                previous.checked_add(delta).ok_or(INVALID)?
            };
            if id < 2 {
                return Err(INVALID);
            }
            previous = id;
            let size = part(&mut block, 1)?[0] as usize;
            let hit = if size == 254 {
                let enc = part(&mut block, 7)?;
                let (left, repeat, right, c) = (word(enc, 0), word(enc, 2), word(enc, 4), enc[6]);
                if repeat < 16 || left + repeat + right + lead + tail > MAX_NAME {
                    return Err(INVALID);
                }
                let before = part(&mut block, left)?;
                let after = part(&mut block, right)?;
                if all {
                    true
                } else if q.len() == 1 {
                    c == q[0] || before.contains(&q[0]) || after.contains(&q[0])
                } else {
                    // A match of length L can touch at most L equal bytes.
                    // Retain both boundaries, even when the query spans them.
                    scratch.clear();
                    scratch.extend_from_slice(a);
                    scratch.extend_from_slice(before);
                    scratch.resize(scratch.len() + repeat.min(q.len()), c);
                    scratch.extend_from_slice(after);
                    scratch.extend_from_slice(b);
                    has(&scratch, q)
                }
            } else {
                let size = if size == 255 {
                    word(part(&mut block, 2)?, 0)
                } else {
                    size
                };
                if size + lead + tail > MAX_NAME {
                    return Err(INVALID);
                }
                let mid = part(&mut block, size)?;
                if all {
                    true
                } else if a.len() + size + b.len() < q.len() {
                    false
                } else if a.is_empty() && b.is_empty() {
                    has(mid, q)
                } else {
                    scratch.clear();
                    scratch.extend_from_slice(a);
                    scratch.extend_from_slice(mid);
                    scratch.extend_from_slice(b);
                    has(&scratch, q)
                }
            };
            if hit {
                if count >= skip as usize
                    && let Some(d) = dest.next()
                {
                    d.copy_from_slice(&id.to_le_bytes());
                }
                count += 1;
            }
        }
        if !block.is_empty() {
            return Err(INVALID);
        }
    }
    if rows != expected || rows > i32::MAX as usize {
        return Err(INVALID);
    }
    Ok(count as i32)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn check(rows: &[(i64, Vec<u8>)], words: &[&str]) {
        let mut cache = Builder::new();
        for (i, (id, name)) in rows.iter().enumerate() {
            assert!(cache.add(*id, rows.len() as i64 - i as i64, name));
        }
        let cache = cache.finish();
        let flag = std::sync::atomic::AtomicI32::new(0);
        let stop = Stop(&flag);
        for text in words {
            let q = text.as_bytes();
            let matches: Vec<_> = rows
                .iter()
                .filter(|r| r.1.to_ascii_uppercase().windows(q.len()).any(|w| w == q))
                .map(|r| r.0)
                .collect();
            for skip in [0, 1, 10, 255, 256, 257, 511, rows.len() + 1] {
                for take in [0, 1, 64, 512] {
                    let mut result = vec![0; q.len() + take * 8];
                    result[..q.len()].copy_from_slice(q);
                    assert_eq!(
                        find(&cache, &mut result, q.len() as i64, skip as i64, &stop),
                        Ok(matches.len() as i32)
                    );
                    let expect = matches.iter().skip(skip).take(take);
                    for (dest, &id) in result[q.len()..].chunks_exact(8).zip(expect) {
                        assert_eq!(i64::from_le_bytes(dest.try_into().unwrap()), id);
                    }
                }
            }
        }
    }
    #[test]
    fn lookup() {
        let mut rows: Vec<_> = (2..820)
            .map(|i| (i, format!("文件-ABCproject-{:06}.txt", i).into_bytes()))
            .collect();
        rows.extend([
            (i64::MAX, b"Case".to_vec()),
            (2, b"".to_vec()),
            (9876543210, vec![b'x'; 1024]),
        ]);
        check(
            &rows,
            &[
                "文件",
                "PROJECT",
                "T-0000",
                "0.T",
                "TXT",
                "000257",
                "-000256.TXT",
                "XX",
                "CASE",
                "Y",
            ],
        );
    }
    #[test]
    fn varied_runs() {
        let mut rows = Vec::new();
        let mut seed = 27u32;
        for i in 0..1536 {
            seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            let word = match seed % 7 {
                0 => format!("001-样本-{i:07}.txt"),
                1 => format!("{seed:08x}-项目.PDF"),
                2 => format!("音乐🌱_%.{i}"),
                3 => format!("aBc{seed}"),
                4 => String::new(),
                _ => format!("文件-2026-{i:04}.txt"),
            };
            rows.push((i64::from(seed) + 2, word.into_bytes()));
        }
        check(
            &rows,
            &[
                "A", "00", "样本", "26-", "🌱_", ".PDF", "%", "XT", "B", "ZZ", "2026-0", "-项目.",
            ],
        );
    }

    #[test]
    fn literal_offsets() {
        // Include zero and one next to matches to exercise borrow bits.
        let mut stream = 0x23af1421u32;
        let mut byte = || {
            stream ^= stream << 13;
            stream ^= stream >> 17;
            stream ^= stream << 5;
            [
                0, 1, b'a', b'A', b'B', b'b', b'@', b'\x60', b'Z', b'z', b'%', b'_', 128, 255,
            ][(stream % 14) as usize]
        };
        for len in 0..150 {
            let text: Vec<_> = (0..len).map(|_| byte()).collect();
            for n in 1..=18 {
                let random: Vec<_> = (0..n).map(|_| byte()).collect();
                for needle in [
                    &random[..],
                    &text[..n.min(len)],
                    &text[len.saturating_sub(n)..],
                ] {
                    if needle.is_empty() {
                        continue;
                    }
                    let upper = needle.to_ascii_uppercase();
                    for q in [needle, &upper[..]] {
                        assert_eq!(
                            matches::<false>(&text, q),
                            text.windows(q.len()).any(|w| w == q)
                        );
                        assert_eq!(
                            matches::<true>(&text, q),
                            text.windows(q.len()).any(|w| w.eq_ignore_ascii_case(q))
                        );
                    }
                }
            }
        }
    }

    #[test]
    fn compact_literal_ranges() {
        let mut rows = Vec::new();
        for i in 0..49 {
            let repeat = if i % 3 == 0 { 123 } else { 16 + i };
            let name = format!(
                "{i:04}-汉{}{}🌱-{:04}.doc",
                "x".repeat(repeat),
                "1".repeat(120),
                99 - i
            );
            rows.push((i as i64 + 3, name.into_bytes()));
        }
        // Check both escape tags and lengths at the literal boundary.
        for i in [47, 48, 253, 254, 255, 256, 16384] {
            rows.push((
                i as i64 + 100,
                (0..i).map(|v| b'a' + (v % 26) as u8).collect(),
            ));
        }
        let mut encoded = Vec::new();
        put(&mut encoded, 41, 30, &rows[0].1);
        assert_eq!(encoded[2], 254);
        assert!(encoded.len() < rows[0].1.len());
        check(
            &rows,
            &[
                "汉X",
                "1🌱",
                "X111",
                "X",
                "1",
                "ZAB",
                "0-汉",
                "-汉XX",
                ".DOC",
                &"X".repeat(124),
                &"X".repeat(123),
                &format!("汉{}111", "X".repeat(17)),
                &format!("X{}🌱-00", "1".repeat(120)),
                &format!("汉{}{}🌱", "X".repeat(34), "1".repeat(120)),
            ],
        );
        let mut b = Builder::new();
        assert!(b.add(2, 1, &[b'a'; 512]));
        let data = b.finish();
        let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
        for n in 0..data.len() {
            let mut out = [b'A'; 9];
            assert_eq!(find(&data[..n], &mut out, 1, 0, &stop), Err(INVALID));
        }
        let mut bad = data;
        let offset = 4 + HEADER + 2 + 1 + 2;
        bad[offset..offset + 2].fill(0);
        assert_eq!(find(&bad, &mut [b'A'; 9], 1, 0, &stop), Err(INVALID));
    }

    #[test]
    fn refuse_oversized_and_corrupt() {
        let mut b = Builder::new();
        assert!(b.reserve(9_000_000));
        assert!(b.data.capacity() >= 9_000_000);
        assert!(!b.add(2, 1, &vec![b'a'; MAX_NAME + 1]));
        assert!(b.add(2, 1, b"abc"));
        let cache = b.finish();
        let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
        for pos in 0..cache.len() {
            let mut damaged = cache.clone();
            damaged[pos] ^= 255;
            let _ = find(&damaged, &mut [1; 9], 1, 0, &stop);
        }
        assert_eq!(find(&cache, &mut [1; 8], 1, 0, &stop), Err(INVALID));
        assert_eq!(find(&cache, &mut [1; 9], 1, -1, &stop), Err(INVALID));
        let cancelled = Stop(&std::sync::atomic::AtomicI32::new(1));
        assert_eq!(
            find(&cache, &mut [1; 9], 1, 0, &cancelled),
            Err(super::super::CANCELLED)
        );
    }

    #[test]
    fn edges() {
        let words = [
            "甲🙂%__\u{4e00}",
            "申🙂%__\u{4e01}",
            "甲🙂%__\u{4e00}",
            "x",
            "",
            "A",
            "x",
            "abc",
            "abc",
            "abc",
            "",
            "末",
        ];
        let rows: Vec<_> = words
            .iter()
            .enumerate()
            .map(|(i, s)| (2 + i as i64, s.as_bytes().to_vec()))
            .collect();
        check(
            &rows,
            &["甲🙂", "申🙂", "%_", "__一", "X", "ABC", "末", "丁"],
        );
        let mut b = Builder::new();
        assert!(b.add(2, 15, b"word"));
        assert!(!b.add(2, 15, b"same id"));
        assert!(!b.add(4, 16, b"unordered"));
        assert!(!b.add(3, 15, b"nul\0name"));
        let bytes = b.finish();
        let stop = Stop(&std::sync::atomic::AtomicI32::new(0));
        for n in 0..bytes.len() {
            assert_eq!(find(&bytes[..n], &mut [1; 9], 1, 0, &stop), Err(INVALID));
        }
    }
}
