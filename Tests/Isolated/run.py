"""Run reviewed synthetic WPF scenes only in a fresh, invisible window station."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import uuid

HERE = Path(__file__).resolve().parent
SOURCE = HERE.parents[1]
CASES = 'startup nav empty rapid diagnostics refresh cancel search backup exit accelerate cache stress direct extra paper busyexit busycancel applist burst preference prefowner exitdrive privatepage'.split()


def require(value, reason):
    if not value:
        raise RuntimeError(reason)


def safe(path):
    require(path.resolve() == path and
            not any(p.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT
                    for p in (path, *path.parents) if os.path.lexists(p)), 'redirected test path')
    return path


def digest(path):
    return hashlib.sha256(safe(path).read_bytes()).hexdigest().upper()


def copy(source, directory):
    dest = safe(directory / source.name)
    require(not dest.exists(), 'existing fixture')
    shutil.copyfile(safe(source), dest)
    require(digest(dest) == digest(source), 'fixture mismatch')


def run():
    require(__debug__ and sys.flags.isolated and sys.dont_write_bytecode, 'use python -I -B')
    parser = argparse.ArgumentParser()
    parser.add_argument('dotnet', type=Path)
    parser.add_argument('payload', type=Path)
    parser.add_argument('version')
    parser.add_argument('cases', nargs='+', choices=CASES)
    parser.add_argument('--rounds', type=int, default=1)
    args = parser.parse_args()
    require(1 <= args.rounds <= 20 and len(args.cases) == len(set(args.cases)), 'invalid test selection')
    require(digest(HERE/'station.py') == '8249D11A095C593B3BB14FDD3B348D87D8DC4A86D04BCD657B68679082E9CA4F' and
            digest(HERE/'guard.cs') == 'D567BBFC81A02CC2D014209EF65CF8FBB0EC79777053D32CE1CA65476C6E304C',
            'unreviewed station or guard')
    sys.path.insert(0, str(HERE))
    import station
    require(Path(station.__file__).resolve() == HERE/'station.py', 'unexpected station')
    probe = safe(HERE/'UiProbe.cs').read_text('utf-8-sig')
    for item in ['Guard.Verify();win.Show();', 'win.IsTest', 'new MainWindow(db,true)', 'testRoot:tree',
                 'ShowInTaskbar=false', 'ShowActivated=false', 'win.IsolateIndex(']:
        require(item in probe, 'missing guard: '+item)
    for item in ['.ShowDialog(', 'SendInput', 'SendKeys', 'SetForegroundWindow', 'SwitchDesktop', 'SetCursorPos',
                 'keybd_event', 'Process.Start', 'mouse_event', 'Shell.', 'win.Scan(', '.Activate(', 'SetFocus(',
                 'Info.DefaultData', 'new App(', 'Ntfs.Drives(']:
        require(item not in probe, 'unsafe action')
    root = safe(HERE/'dist'/uuid.uuid4().hex)
    root.mkdir(parents=True)
    print('Isolated', root, flush=True)
    app = safe(args.payload)
    source = [app/'Volmica.exe', app/'Volmica.exe.config', *app.glob('*.dll')]
    require(len(source) == 11, 'runtime count')
    for f in source:
        require(digest(f) == digest(SOURCE/'Tests/bin/x64/Release/net48'/f.name), 'different build')
        copy(f, root)
    for f in (SOURCE/'SpaceManager/app.manifest', HERE/'guard.cs', HERE/'UiProbe.cs'):
        copy(f, root)
    sdk = args.dotnet.resolve().parent
    cache = Path(os.environ.get('NUGET_PACKAGES', str(Path.home()/'.nuget/packages')))
    ref = cache/'microsoft.netframework.referenceassemblies.net48/1.0.3/build/.NETFramework/v4.8'
    refs = ('mscorlib System System.Core System.Xml System.Xaml WindowsBase PresentationCore PresentationFramework '
            'System.Runtime.Serialization UIAutomationClient UIAutomationTypes UIAutomationProvider System.Windows.Forms '
            'System.Drawing System.Web.Extensions System.Data Facades/netstandard').split()
    host = 'SpaceManager.Evaluation.exe'
    subprocess.run([sdk/'dotnet.exe', sdk/'sdk/8.0.428/Roslyn/bincore/csc.dll', '/nologo', '/utf8output',
                    '/win32manifest:app.manifest', '/langversion:12', '/platform:x64', '/target:exe', '/main:Guard',
                    '/out:'+host, '/reference:Volmica.exe', '/reference:Microsoft.Data.Sqlite.dll',
                    *['/reference:'+str(ref/(r+'.dll')) for r in refs], 'guard.cs', 'UiProbe.cs'],
                   cwd=root, check=True, timeout=90, creationflags=subprocess.CREATE_NO_WINDOW)
    shutil.copyfile(root/'Volmica.exe.config', root/(host+'.config'))
    manifest = (root/'app.manifest').read_bytes()
    require(all(manifest in (root/f).read_bytes() for f in ('Volmica.exe',host)), 'manifest mismatch')
    results = {'version':args.version, 'program':digest(app/'Volmica.exe'), 'proof':{}}
    for i in range(args.rounds):
        for scene in args.cases:
            folder = safe(root/(scene+'-'+str(i)))
            folder.mkdir()
            for f in root.iterdir():
                if f.is_file() and f.suffix in ('.exe','.dll','.config','.cs','.manifest'):
                    copy(f, folder)
            for part, name in [('prepare-'+scene,'prepared.log')] + ([('startup','cold.log')] if scene=='startup' else []) + [(scene,None)]:
                require(digest(folder/'Volmica.exe') == results['program'] and digest(folder/'guard.cs') == digest(HERE/'guard.cs')
                        and digest(folder/host) == digest(root/host), 'different test input')
                station.run(folder/host, [part], folder, 360 if scene=='stress' else 120)
                log = folder/'isolated.log'
                lines = log.read_text('utf-8').splitlines()
                require('WSF_VISIBLE=0' in lines[0] and 'IsTest=True' in '\n'.join(lines) and
                        any(row.startswith('VERSION '+args.version+' ') for row in lines) and lines[-1]=='PASS isolated fixture',
                        'incomplete isolation proof')
                if name:
                    log = log.rename(folder/name)
                results['proof'][str(log.relative_to(root))] = digest(log)
            print('PASS', scene, i, flush=True)
    with (root/'results.json').open('x', encoding='utf-8') as stream:
        json.dump(results, stream, indent=2)


if __name__ == '__main__':
    run()
