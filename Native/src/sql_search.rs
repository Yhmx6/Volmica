//! A connection-local, read-only SQLite aggregate. No file opens, SQL, or
//! worker threads in the kernel. No SQLite value outlives its step callback.
use crate::{
    FAILED, INVALID,
    directory_order::Directories,
    search::{Builder, MAX_NAME},
};
use std::{
    ffi::{c_char, c_void},
    panic::{AssertUnwindSafe, catch_unwind},
    ptr,
    sync::{Arc, Mutex, OnceLock},
};

type Ptr = *mut c_void;
const INTEGER: i32 = 1;
const TEXT: i32 = 3;
const NULL: i32 = 5;
type Step = unsafe extern "C" fn(Ptr, i32, *mut Ptr);
type Final = unsafe extern "C" fn(Ptr);
type Create = unsafe extern "C" fn(
    Ptr,
    *const c_char,
    i32,
    i32,
    Ptr,
    Option<Step>,
    Option<Step>,
    Option<Final>,
    Option<Final>,
) -> i32;
struct Api {
    module: usize,
    create: Create,
    context: unsafe extern "C" fn(Ptr, i32) -> Ptr,
    kind: unsafe extern "C" fn(Ptr) -> i32,
    number: unsafe extern "C" fn(Ptr) -> i64,
    text: unsafe extern "C" fn(Ptr) -> *const u8,
    bytes: unsafe extern "C" fn(Ptr) -> i32,
    user: unsafe extern "C" fn(Ptr) -> Ptr,
    integer: unsafe extern "C" fn(Ptr, i64),
}
static API: OnceLock<Api> = OnceLock::new();

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetProcAddress(module: Ptr, symbol: *const c_char) -> Ptr;
}

impl Api {
    // Resolve only on the module that owns the provider's sqlite3_libversion.
    unsafe fn load(module: Ptr) -> Option<Self> {
        macro_rules! sym {
            ($name:literal,$ty:ty) => {{
                let p = unsafe { GetProcAddress(module, $name.as_ptr()) };
                if p.is_null() {
                    return None;
                }
                unsafe { std::mem::transmute::<Ptr, $ty>(p) }
            }};
        }
        Some(Self {
            module: module as usize,
            create: sym!(c"sqlite3_create_function_v2", Create),
            context: sym!(
                c"sqlite3_aggregate_context",
                unsafe extern "C" fn(Ptr, i32) -> Ptr
            ),
            kind: sym!(c"sqlite3_value_type", unsafe extern "C" fn(Ptr) -> i32),
            number: sym!(c"sqlite3_value_int64", unsafe extern "C" fn(Ptr) -> i64),
            text: sym!(
                c"sqlite3_value_text",
                unsafe extern "C" fn(Ptr) -> *const u8
            ),
            bytes: sym!(c"sqlite3_value_bytes", unsafe extern "C" fn(Ptr) -> i32),
            user: sym!(c"sqlite3_user_data", unsafe extern "C" fn(Ptr) -> Ptr),
            integer: sym!(c"sqlite3_result_int64", unsafe extern "C" fn(Ptr, i64)),
        })
    }
}

struct State {
    status: i32,
    builder: Builder,
    folders: Directories,
}

// Over budget: never retain the name. Leaving the result NULL lets SQL
// re-evaluate this exact row with the original expression. Arguments are
// valid only for the current callback, including during sqlite3_interrupt.
unsafe extern "C" fn literal(ctx: Ptr, argc: i32, args: *mut Ptr) {
    let Some(api) = API.get() else { return };
    if argc != 2 {
        return;
    }
    let hit = catch_unwind(|| unsafe {
        let (key, value) = (*args, *args.add(1));
        if (api.kind)(key) != TEXT || (api.kind)(value) != TEXT {
            return None;
        }
        let q = (api.text)(key);
        let width = (api.bytes)(key);
        let text = (api.text)(value);
        let n = (api.bytes)(value);
        if q.is_null()
            || text.is_null()
            || width < 1
            || width > MAX_NAME as i32
            || n < 0
            || n > MAX_NAME as i32
        {
            return None;
        }
        let name = std::slice::from_raw_parts(text, n as usize);
        let needle = std::slice::from_raw_parts(q, width as usize);
        if name.contains(&0) || needle.contains(&0) {
            return None;
        }
        Some(crate::search::matches::<true>(name, needle))
    });
    if let Ok(Some(matched)) = hit {
        unsafe { (api.integer)(ctx, i64::from(matched)) };
    }
}
const SAMPLE: u8 = 0;
const DIRS: u8 = 1;
const DIR_HITS: u8 = 2;
const SIDE: u8 = 3;
const SIDE_HITS: u8 = 4;
const FILES: u8 = 5;
const HITS: u8 = 6;

// SQLite zero-initializes the per-aggregate slot. Finalization runs even
// after an interrupted step. Store just a pointer; Rust owns the allocation.
unsafe extern "C" fn step<const MODE: u8>(ctx: Ptr, argc: i32, args: *mut Ptr) {
    let Some(api) = API.get() else { return };
    let slot = unsafe { (api.context)(ctx, std::mem::size_of::<*mut State>() as i32) }
        .cast::<*mut State>();
    if slot.is_null() {
        return;
    } // SQLite reports SQLITE_NOMEM.
    let result = catch_unwind(AssertUnwindSafe(|| unsafe {
        let mut state = slot.read_unaligned();
        if state.is_null() {
            let mut dirs = take_dirs::<MODE>(api, ctx);
            let mut builder = Builder::new();
            let reserved = if matches!(MODE, DIR_HITS | SIDE_HITS | HITS) && argc == 5 {
                let key = *args.add(4);
                let p = (api.text)(key);
                let n = (api.bytes)(key);
                !p.is_null() && n > 0 && n <= MAX_NAME as i32 && {
                    let query = std::slice::from_raw_parts(p, n as usize);
                    if MODE == HITS {
                        builder.filter(query)
                    } else {
                        dirs.as_mut().is_some_and(|d| d.select(query))
                    }
                }
            } else {
                MODE < FILES || (argc == 5 && builder.reserve((api.number)(*args.add(4))))
            };
            let status = if reserved
                && dirs
                    .as_ref()
                    .is_some_and(|d| MODE < FILES || d.compatible(&builder))
            {
                0
            } else {
                INVALID
            };
            state = Box::into_raw(Box::new(State {
                status,
                folders: dirs.unwrap_or_default(),
                builder,
            }));
            slot.write_unaligned(state);
        }
        let s = &mut *state;
        if s.status != 0 {
            return;
        }
        s.status = INVALID;
        if argc
            != (if matches!(MODE, DIR_HITS | SIDE_HITS | FILES | HITS) {
                5
            } else {
                4
            })
        {
            return;
        }
        let (id, size, name, alias) = (*args, *args.add(1), *args.add(2), *args.add(3));
        if (api.kind)(id) != INTEGER || (api.kind)(alias) != TEXT {
            return;
        }
        let value = if (api.bytes)(alias) == 0 { name } else { alias };
        if (api.kind)(value) != TEXT {
            return;
        }
        let amount = match (api.kind)(size) {
            INTEGER => {
                let x = (api.number)(size);
                if x < 0 {
                    return;
                }
                x
            }
            NULL => i64::MIN,
            _ => return,
        };
        let text = (api.text)(value);
        let len = (api.bytes)(value);
        if text.is_null() || len < 0 || len as usize > MAX_NAME {
            return;
        }
        let id = (api.number)(id);
        let bytes = std::slice::from_raw_parts(text, len as usize);
        let ok = if MODE > SAMPLE && MODE < FILES {
            s.folders.push(id, amount, bytes)
        } else {
            s.folders.before(&mut s.builder, amount, id) && s.builder.add(id, amount, bytes)
        };
        if ok {
            s.status = 0
        }
    }));
    if result.is_err() {
        let state = unsafe { slot.read_unaligned() };
        if !state.is_null() {
            unsafe { (*state).status = FAILED }
        }
    }
}
// One snapshot. Optional small file streams append to the bounded directory
// staging area. Each aggregate must transfer it to its successor exactly once.
#[derive(Default)]
struct Cache {
    folders: Mutex<Option<Directories>>,
    data: OnceLock<(bool, Vec<u8>)>,
}
unsafe fn take_dirs<const MODE: u8>(api: &Api, ctx: Ptr) -> Option<Directories> {
    if MODE < SIDE {
        return Some(Directories::default());
    }
    let cache = unsafe { (api.user)(ctx).cast::<Cache>().as_ref() }?;
    let mut rows = cache.folders.lock().ok()?.take()?;
    if MODE >= FILES {
        // Sort once, after the final side stream. Handles an empty main volume too.
        rows.sort();
    }
    Some(rows)
}

unsafe extern "C" fn finish<const MODE: u8>(ctx: Ptr) {
    let Some(api) = API.get() else { return };
    let result = catch_unwind(|| unsafe {
        let slot = (api.context)(ctx, 0).cast::<*mut State>();
        let state = if slot.is_null() {
            ptr::null_mut()
        } else {
            slot.read_unaligned()
        };
        let mut s = if state.is_null() {
            if MODE == HITS {
                (api.integer)(ctx, INVALID as i64);
                return;
            }
            // SQLite also finalizes the aggregate on an empty input.
            let dirs = take_dirs::<MODE>(api, ctx);
            let Some(folders) = dirs else { return };
            Box::new(State {
                status: 0,
                builder: Builder::new(),
                folders,
            })
        } else {
            slot.write_unaligned(ptr::null_mut());
            Box::from_raw(state)
        };
        if s.status != 0 {
            (api.integer)(ctx, s.status as i64);
            return;
        }
        let Some(cache) = (api.user)(ctx).cast::<Cache>().as_ref() else {
            return;
        };
        if MODE > SAMPLE && MODE < FILES {
            if let Ok(mut dirs) = cache.folders.lock() {
                *dirs = Some(s.folders);
                (api.integer)(ctx, 1);
            }
            return;
        }
        if !s.folders.rest(&mut s.builder) {
            (api.integer)(ctx, INVALID as i64);
            return;
        }
        let mut data = s.builder.finish();
        if MODE == SAMPLE {
            (api.integer)(ctx, data.len() as i64);
            return;
        }
        data.shrink_to_fit();
        // SQL receives only the count and allocation size. No BLOB copy into
        // SQLite or the managed large object heap. The snapshot is immutable.
        let rows = u32::from_le_bytes(data[..4].try_into().unwrap());
        let info = ((rows as i64) << 32) | data.capacity() as i64;
        if cache.data.set((MODE == HITS, data)).is_err() {
            (api.integer)(ctx, INVALID as i64);
            return;
        }
        (api.integer)(ctx, info);
    });
    if result.is_err() {
        unsafe { (api.integer)(ctx, FAILED as i64) }
    }
}

/// # Safety
/// All arguments must be distinct live cache references. Each private read
/// aggregate has finished. The caller holds all three references through return.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn volmica_cache_merge(a: Ptr, b: Ptr, dirs: Ptr) -> i64 {
    catch_unwind(|| {
        let cache = |p: Ptr| unsafe { p.cast::<Cache>().as_ref() };
        let take = |p: Ptr| cache(p)?.folders.lock().ok()?.take();
        let Some(parts) = take(a).zip(take(b)).zip(take(dirs)) else {
            return INVALID as i64;
        };
        let ((first, second), folders) = parts;
        let Some(data) = Directories::combine([first, second, folders]) else {
            return INVALID as i64;
        };
        let rows = u32::from_le_bytes(data[..4].try_into().unwrap());
        let summary = ((rows as i64) << 32) | data.capacity() as i64;
        if cache(dirs).unwrap().data.set((true, data)).is_err() {
            return INVALID as i64;
        }
        summary
    })
    .unwrap_or(FAILED as i64)
}

/// # Safety
/// Release exactly one live reference returned by volmica_cache_open or
/// retained by sqlite3_create_function_v2, after its last use.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn volmica_cache_close(cache: Ptr) {
    if !cache.is_null() {
        drop(unsafe { Arc::from_raw(cache.cast::<Cache>()) });
    }
}

/// # Safety
/// db is an open, private read-only connection. The process holds both DLLs
/// for the lifetime of its SQLite provider. module must be that provider.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn volmica_cache_open(db: Ptr, module: Ptr) -> Ptr {
    if db.is_null() || module.is_null() {
        return ptr::null_mut();
    }
    catch_unwind(|| {
        if API.get().is_none() {
            let Some(api) = (unsafe { Api::load(module) }) else {
                return ptr::null_mut();
            };
            let _ = API.set(api);
        }
        let api = API.get().unwrap();
        if api.module != module as usize {
            return ptr::null_mut();
        }
        let cache = Arc::new(Cache::default());
        const UTF8_DIRECT_ONLY: i32 = 1 | 0x80000;
        if unsafe {
            (api.create)(
                db,
                c"vm_literal".as_ptr(),
                2,
                UTF8_DIRECT_ONLY,
                ptr::null_mut(),
                Some(literal),
                None,
                None,
                None,
            )
        } != 0
        {
            return ptr::null_mut();
        }
        for (name, argc, step_fn, finish_fn) in [
            (
                c"vm_estimate",
                4,
                step::<SAMPLE> as Step,
                finish::<SAMPLE> as Final,
            ),
            (c"vm_hits", 5, step::<HITS> as Step, finish::<HITS> as Final),
            (c"vm_dirs", 4, step::<DIRS> as Step, finish::<DIRS> as Final),
            (c"vm_side", 4, step::<SIDE> as Step, finish::<SIDE> as Final),
            (
                c"vm_dir_hits",
                5,
                step::<DIR_HITS> as Step,
                finish::<DIR_HITS> as Final,
            ),
            (
                c"vm_side_hits",
                5,
                step::<SIDE_HITS> as Step,
                finish::<SIDE_HITS> as Final,
            ),
            (
                c"vm_names",
                5,
                step::<FILES> as Step,
                finish::<FILES> as Final,
            ),
        ] {
            // SQLite invokes xDestroy even if registration fails.
            let sqlite_ref = Arc::into_raw(Arc::clone(&cache)).cast_mut().cast();
            let rc = unsafe {
                (api.create)(
                    db,
                    name.as_ptr(),
                    argc,
                    UTF8_DIRECT_ONLY,
                    sqlite_ref,
                    None,
                    Some(step_fn),
                    Some(finish_fn),
                    Some(volmica_cache_close),
                )
            };
            if rc != 0 {
                return ptr::null_mut();
            }
        }
        Arc::into_raw(cache).cast_mut().cast()
    })
    .unwrap_or(ptr::null_mut())
}

/// # Safety
/// The SafeHandle owns a reference for the entire call. dst and flag are
/// non-overlapping pinned memory, as for volmica_run.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn volmica_cache_find(
    cache: Ptr,
    dst: *mut u8,
    cap: usize,
    width: i64,
    skip: i64,
    flag: *const std::sync::atomic::AtomicI32,
) -> i32 {
    if cache.is_null()
        || dst.is_null()
        || flag.is_null()
        || !flag.is_aligned()
        || cap == 0
        || cap > MAX_NAME + 512 * 8
    {
        return INVALID;
    }
    catch_unwind(|| unsafe {
        let Some((hits, data)) = (*cache.cast::<Cache>()).data.get() else {
            return INVALID;
        };
        let output = std::slice::from_raw_parts_mut(dst, cap);
        let stop = crate::Stop(&*flag);
        let lookup = if *hits {
            crate::search::page
        } else {
            crate::search::find
        };
        lookup(data, output, width, skip, &stop).unwrap_or_else(|code| code)
    })
    .unwrap_or(FAILED)
}
