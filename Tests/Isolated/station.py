"""Local simulation only. Reject interactive or unexpected window stations. No switch or input APIs."""
import ctypes as c, os, sys, uuid, subprocess as sp
from pathlib import Path
from ctypes import wintypes as w
u=c.WinDLL('user32',use_last_error=True)
k=c.WinDLL('kernel32',use_last_error=True)
k.SetErrorMode(0x8003)
H=w.HANDLE
D=w.DWORD
B=w.BOOL
S=w.LPWSTR
class STARTUP(c.Structure):
    _fields_=[('cb',D),('reserved',S),('desktop',S),('title',S),('x',D),('y',D),('cx',D),('cy',D),('xchr',D),('ychr',D),('fill',D),('flags',D),('show',w.WORD),('reserved2',w.WORD),('bytes',H),('stdin',H),('stdout',H),('stderr',H)]
class INFO(c.Structure):
    _fields_=[('proc',H),('thread',H),('pid',D),('tid',D)]
class FLAGS(c.Structure):
    _fields_=[('inherit',B),('reserved',B),('flags',D)]
def fn(lib,name,result,*args):
    f=getattr(lib,name)
    f.restype=result;f.argtypes=args
    return f
def require(x):
    if not x:raise c.WinError(c.get_last_error())
    return x
station=fn(u,'GetProcessWindowStation',H)
desktop=fn(u,'GetThreadDesktop',H,D)
thread=fn(k,'GetCurrentThreadId',D)
createStation=fn(u,'CreateWindowStationW',H,S,D,D,H)
setStation=fn(u,'SetProcessWindowStation',B,H)
createDesktop=fn(u,'CreateDesktopW',H,S,S,H,D,D,H)
closeStation=fn(u,'CloseWindowStation',B,H)
closeDesktop=fn(u,'CloseDesktop',B,H)
properties=fn(u,'GetUserObjectInformationW',B,H,c.c_int,H,D,c.POINTER(D))
launch=fn(k,'CreateProcessW',B,S,S,H,H,B,D,H,S,c.POINTER(STARTUP),c.POINTER(INFO))
wait=fn(k,'WaitForSingleObject',D,H,D)
close=fn(k,'CloseHandle',B,H)
result=fn(k,'GetExitCodeProcess',B,H,c.POINTER(D))
end=fn(k,'TerminateProcess',B,H,c.c_uint)
def read(h,idx,buf):
    count=D()
    require(properties(h,idx,c.byref(buf),c.sizeof(buf),c.byref(count)))
    return buf
def name(h):return read(h,2,c.create_unicode_buffer(280)).value
def flags(h):return read(h,1,FLAGS()).flags
def check(st,desk,s,render):
    if name(st)!=s or not s or s.lower()=='winsta0' or name(desk)!=render or flags(st)&1 or not render.startswith('WSM_Visual_'):
        raise RuntimeError('noninteractive station required')
    return f'isolation=verified station={s} desktop={render} WSF_VISIBLE={flags(st)&1}'
def run(exe,args,folder,timeout=120):
    if not __debug__:raise RuntimeError('Checks enabled only')
    here=Path(__file__).resolve().parent
    folder=Path(folder).resolve();exe=Path(exe).resolve()
    if here not in folder.parents:raise ValueError('fixture folder required')
    check_page=(folder.parent==here/'viewchecks' and exe==Path(sys.executable).resolve()
                and args==['-I','-B',str(here/'viewercheck.py'),'verify'] and (folder/'test.json').is_file())
    if not (check_page or exe==Path(sys.executable).resolve() and args==['-I','-B',str(Path(__file__).resolve()),'verify'] or exe==folder/'SpaceManager.Evaluation.exe' and (folder/'guard.cs').is_file()):
        raise ValueError('unexpected program')
    render='WSM_Visual_'+uuid.uuid4().hex
    prev=require(station())
    created=require(createStation(None,0,0x002b,None))
    handle=None
    try:
        private=name(created)
        if not private or private.lower()=='winsta0' or flags(created)&1:raise RuntimeError('visible or unexpected station')
        # Only this transient launcher creates the noninteractive desktop.
        require(setStation(created))
        try:handle=require(createDesktop(render,None,None,0,0xC7,None))
        finally:require(setStation(prev))
        check(created,handle,private,render)
        if station()!=prev:raise RuntimeError('process station not restored')
        info=INFO();start=STARTUP();start.cb=c.sizeof(start)
        start.desktop=private+'\\'+render;start.flags=1;start.show=0
        cmd=c.create_unicode_buffer(sp.list2cmdline([str(exe),*args,private,render]))
        require(launch(str(exe),cmd,None,None,False,0x08000000,None,str(folder),c.byref(start),c.byref(info)))
        try:
            close(info.thread)
            done=wait(info.proc,timeout*1000)
            if done!=0:
                if done==258:require(end(info.proc,111));wait(info.proc,5000)
                raise RuntimeError('isolated program timeout/error '+str(done))
            code=D();require(result(info.proc,c.byref(code)))
            if code.value!=0:raise RuntimeError('fixture exited '+str(code.value))
            proof=(folder/'isolated.log').read_text('utf-8-sig').strip().splitlines()
            if not proof or proof[0]!=check(created,handle,private,render):raise RuntimeError('no station proof from child')
            print("verified unique noninteractive desktop, WSF_VISIBLE=0")
        finally:close(info.proc)
    finally:
        if handle:require(closeDesktop(handle))
        require(closeStation(created))
if __name__=='__main__':
    if sys.argv[1:2]==['verify']:
        proof=check(station(),desktop(thread()),sys.argv[2],sys.argv[3])
        with open('isolated.log','x',encoding='utf8') as f:f.write(proof+'\n')
    elif sys.argv[1:]==['probe']:
        case=Path(__file__).resolve().parent/('probe-'+uuid.uuid4().hex[:6])
        case.mkdir()
        run(sys.executable,['-I','-B',str(Path(__file__).resolve()),'verify'],case,10)
    else:raise ValueError('probe only')
