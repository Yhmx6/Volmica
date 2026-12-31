//! The bounded input holds directories and optionally files from smaller volumes.
//! Merge an already ordered suffix without sorting it again.
use super::search::{Builder, MAX_NAME, matches};
use std::cmp::Reverse;
use std::mem::size_of;

struct Entry {
    id: i64,
    bytes: i64,
    start: u32,
    end: u32,
}
impl Entry {
    fn key(&self) -> (i64, Reverse<i64>) {
        (self.bytes, Reverse(self.id))
    }
}
#[derive(Default)]
pub struct Directories {
    items: Vec<Entry>,
    text: Vec<u8>,
    filter: Vec<u8>,
    prefix: usize,
    suffix: usize,
}
impl Directories {
    // In single-query mode an entry has already passed the same byte match
    // as the main stream. Keep no original names, even during the merge.
    pub fn select(&mut self, key: &[u8]) -> bool {
        if !self.filter.is_empty() {
            return self.filter == key;
        }
        if !self.items.is_empty() || key.is_empty() || key.len() > MAX_NAME || key.contains(&0) {
            return false;
        }
        if self.filter.try_reserve_exact(key.len()).is_err() {
            return false;
        }
        self.filter.extend_from_slice(key);
        true
    }
    pub fn compatible(&self, b: &Builder) -> bool {
        self.filter.is_empty() || b.accepts(&self.filter)
    }
    pub fn push(&mut self, id: i64, bytes: i64, name: &[u8]) -> bool {
        // Account for the two temporary arrays even for enormous directory trees.
        let scratch = 8 * 1024 * 1024 - self.filter.capacity();
        let name = if self.filter.is_empty() {
            name
        } else {
            if id < 2 || name.len() > MAX_NAME || name.contains(&0) {
                return false;
            }
            if !matches::<true>(name, &self.filter) {
                return true;
            }
            &[]
        };
        let start = self.text.len();
        let end = start + name.len();
        let rows = self.items.len() + 1;
        if end + rows * size_of::<Entry>() > scratch {
            return false;
        }
        let enough = end <= self.text.capacity() && rows <= self.items.capacity();
        if !enough {
            // Grow in bounded increments. Account for capacity, including
            // unused space in the other allocation.
            let text_block = if end >= 262144 { 262144 } else { 65536 };
            let item_block = if rows >= 8192 { 16384 } else { 2048 };
            let mut bytes = self.text.capacity().max(end.next_multiple_of(text_block));
            let mut slots = self.items.capacity().max(rows.next_multiple_of(item_block));
            if bytes + slots * size_of::<Entry>() > scratch {
                bytes = self.text.capacity().max(end.next_multiple_of(65536));
                slots = self.items.capacity().max(rows.next_multiple_of(2048));
            }
            if bytes + slots * size_of::<Entry>() > scratch
                || self.text.try_reserve_exact(bytes - start).is_err()
                || self
                    .items
                    .try_reserve_exact(slots - self.items.len())
                    .is_err()
            {
                return false;
            }
        }
        self.text.extend_from_slice(name);
        self.items.push(Entry {
            id,
            bytes,
            start: start as u32,
            end: end as u32,
        });
        true
    }
    // Two file indexes and one directory stream. No names survive a hit filter.
    // Validate the actual order before using the covering index as a sorted run.
    pub fn combine(mut parts: [Self; 3]) -> Option<Vec<u8>> {
        let key = &parts.iter().find(|p| !p.filter.is_empty())?.filter;
        let mut b = Builder::new();
        if !b.filter(key)
            || parts.iter().any(|p| {
                !p.compatible(&b)
                    || !p.text.is_empty()
                    || (p.filter.is_empty() && !p.items.is_empty())
            })
        {
            return None;
        }
        let n: usize = parts.iter().map(|p| p.items.len()).sum();
        if n > 245760 || !b.reserve((n * 4 + 8 + key.len()) as i64) {
            return None;
        }
        for p in &mut parts {
            if !p.items.is_sorted_by(|x, y| x.key() >= y.key()) {
                p.items.sort_unstable_by_key(|e| Reverse(e.key()));
            }
        }
        let [a, bfiles, dirs] = &parts;
        let mut a = a.items.iter().peekable();
        let mut files = bfiles.items.iter().peekable();
        let mut folders = dirs.items.iter().peekable();
        loop {
            let winner = match (a.peek(), files.peek()) {
                (Some(x), Some(y)) if x.key() >= y.key() => &mut a,
                (Some(_), None) => &mut a,
                _ => &mut files,
            };
            let next = match (winner.peek(), folders.peek()) {
                (Some(x), Some(y)) if x.key() >= y.key() => winner.next(),
                (Some(_), None) => winner.next(),
                _ => folders.next(),
            };
            let Some(e) = next else { break };
            if !b.add_match(e.id, e.bytes) {
                return None;
            }
        }
        Some(b.finish())
    }

    pub fn sort(&mut self) {
        // SQL does not guarantee the aggregate input order. Use a suffix
        // only after checking every adjacent pair, including ties and NULLs.
        let n = self.items.len();
        let mut split = n;
        if n >= 1024 {
            let at = self
                .items
                .windows(2)
                .rposition(|pair| pair[0].key() < pair[1].key())
                .map_or(0, |i| i + 1);
            if n - at >= 1024 {
                split = at;
            }
        }
        self.items[..split].sort_unstable_by_key(Entry::key);
        self.prefix = split;
        self.suffix = split;
    }

    // Read the prefix backwards and the verified suffix forwards.
    #[inline]
    fn drain(&mut self, b: &mut Builder, until: Option<(i64, Reverse<i64>)>) -> bool {
        loop {
            let next = self.items.get(self.suffix);
            let from_tail = next.is_some_and(|row| {
                self.prefix == 0 || row.key() > self.items[self.prefix - 1].key()
            });
            let d = if from_tail {
                &self.items[self.suffix]
            } else if self.prefix > 0 {
                &self.items[self.prefix - 1]
            } else {
                return true;
            };
            if until.is_some_and(|limit| d.key() <= limit) {
                return true;
            }
            let ok = if self.filter.is_empty() {
                b.add(d.id, d.bytes, &self.text[d.start as usize..d.end as usize])
            } else {
                b.add_match(d.id, d.bytes)
            };
            if !ok {
                return false;
            }
            if from_tail {
                self.suffix += 1;
            } else {
                self.prefix -= 1;
            }
        }
    }
    #[inline]
    pub fn before(&mut self, b: &mut Builder, bytes: i64, id: i64) -> bool {
        self.drain(b, Some((bytes, Reverse(id))))
    }
    pub fn rest(&mut self, b: &mut Builder) -> bool {
        self.drain(b, None)
    }
}

#[test]
fn merge_three_hit_streams() {
    let make = |key: &[u8], items: &[(i64, i64)]| {
        let mut d = Directories::default();
        assert!(d.select(key));
        for &(id, size) in items {
            assert!(d.push(id, size, key));
        }
        d
    };
    let a = || make(b"A", &[(11, 10), (8, 20), (10, 10)]);
    let side = (1_i64 << 48) + 2;
    let b = make(b"A", &[(side, 10)]);
    let d = make(b"A", &[(2, i64::MIN), (3, 30)]);
    let mut expected = Builder::new();
    assert!(expected.filter(b"A"));
    for (id, size) in [
        (3, 30),
        (8, 20),
        (10, 10),
        (11, 10),
        (side, 10),
        (2, i64::MIN),
    ] {
        assert!(expected.add_match(id, size));
    }
    assert_eq!(
        Directories::combine([a(), b, d]).unwrap(),
        expected.finish()
    );
    let empty = Directories::default;
    assert!(Directories::combine([a(), make(b"B", &[(4, 1)]), empty()]).is_none());
    assert!(Directories::combine([a(), make(b"A", &[(11, 10)]), empty()]).is_none());
    assert!(Directories::combine([empty(), empty(), empty()]).is_none());
    assert!(Directories::combine([empty(), a(), empty()]).is_some());
}

#[test]
fn filter_before_merge() {
    let mut d = Directories::default();
    assert!(d.select(b"ABC"));
    assert!(!d.select(b"ABD"));
    assert!(d.push(12, 2, b"abC"));
    assert!(d.push(13, 3, b"xy"));
    assert!(d.push(10, 4, b"abcde"));
    assert!(d.push(17, i64::MIN, b"xabc"));
    assert!(!d.push(19, 12, b"xy\0"));
    assert_eq!(d.text.capacity(), 0);
    assert_eq!(d.items.len(), 3);
    let mut b = Builder::new();
    assert!(!d.compatible(&b));
    assert!(b.filter(b"ABC") && d.compatible(&b));
    d.sort();
    assert!(d.before(&mut b, 2, 11) && b.add(11, 2, b"abc"));
    assert!(d.rest(&mut b));
    let mut reference = Builder::new();
    assert!(reference.filter(b"ABC"));
    for (id, amount) in [(10, 4), (11, 2), (12, 2), (17, i64::MIN)] {
        assert!(reference.add(id, amount, b"abc"));
    }
    assert_eq!(b.finish(), reference.finish());
}

#[test]
fn merge() {
    let mut d = Directories::default();
    let mut b = Builder::new();
    for (id, bytes) in [
        (99, i64::MIN),
        (40, 80),
        (30, 80),
        (9, 200),
        (i64::MAX, i64::MIN),
    ] {
        assert!(d.push(id, bytes, b"dir"));
    }
    d.sort();
    for (id, bytes) in [(5, 200), (35, 80), (3, 0)] {
        assert!(d.before(&mut b, bytes, id) && b.add(id, bytes, b"file"));
    }
    assert!(d.rest(&mut b));
    let data = b.finish();
    let stop = super::Stop(&std::sync::atomic::AtomicI32::new(0));
    let mut result = [0u8; 1 + 8 * 8];
    result[0] = b'I';
    assert_eq!(super::search::find(&data, &mut result, 1, 0, &stop), Ok(8));
    let ids = result[1..]
        .chunks_exact(8)
        .map(|s| i64::from_le_bytes(s.try_into().unwrap()))
        .collect::<Vec<_>>();
    assert_eq!(ids, [5, 9, 30, 35, 40, 3, 99, i64::MAX]);
}

#[test]
fn scratch_budget() {
    for width in [0, 16, 79, 1024, 16384] {
        let mut d = Directories::default();
        let name = vec![b'a'; width];
        let mut n = 2;
        while d.push(n, 1, &name) {
            n += 1;
        }
        assert!(n > 2);
        assert!(d.items.capacity() * size_of::<Entry>() + d.text.capacity() <= 8 * 1024 * 1024);
        assert_eq!(d.items.len(), (n - 2) as usize);
        assert_eq!(d.text.len(), (n - 2) as usize * width);
    }
}

#[test]
fn ordered_suffix() {
    // Prefix, sorted or partly disordered suffix, and the main stream.
    for split in [0, 7, 999, 1024, 1100, 2199] {
        let mut d = Directories::default();
        let mut rows = (2i64..=2201)
            .map(|id| (400 - id / 6, id))
            .collect::<Vec<_>>();
        rows[..split].reverse();
        let mut reference = rows.clone();
        let mut b = Builder::new();
        for (amount, id) in rows {
            assert!(d.push(id, amount, b"dir"));
        }
        d.sort();
        for id in 3000..=3400 {
            let amount = 3400 - id;
            assert!(d.before(&mut b, amount, id) && b.add(id, amount, b"dir"));
            reference.push((amount, id));
        }
        assert!(d.rest(&mut b));
        reference.sort_unstable_by_key(|&(amount, id)| (Reverse(amount), id));
        let mut ordered = Builder::new();
        for (amount, id) in reference {
            assert!(ordered.add(id, amount, b"dir"));
        }
        assert_eq!(ordered.finish(), b.finish());
    }
}
