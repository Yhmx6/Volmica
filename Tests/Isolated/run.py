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
CASES = 'startup nav empty rapid diagnostics refresh cancel search backup exit accelerate cache stress direct extra paper busyexit busycancel applist burst preference prefowner exitdrive privatepage glass browse onboard legacy skip multidisk boarddetail modalwash personal selection night nightreading sweep'.split()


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


TFM = 'net10.0-windows10.0.19041.0'
SDK = '10.0.405'
HOST = 'SpaceManager.Evaluation'
# Add reviewed partial Screens classes here, never via a command-line path.
PROBE_SOURCES = ('UiProbe.cs','UiProbeNight.cs')
OUTPUT = Path('bin/x64/Release') / TFM


def read_json(path):
    return json.loads(safe(path).read_text('utf-8-sig'))


def write_json(path, content):
    with safe(path).open('x', encoding='utf-8') as stream:
        json.dump(content, stream, indent=2)


def product_files(app):
    # The independent Tests output must contain the same product and managed/native dependencies.
    # Verify the apphost and sidecars against the product output too. ProjectReference can
    # omit these three files when only the managed dependency is copied.
    reference = safe(SOURCE/'SpaceManager'/OUTPUT)
    tests = safe(SOURCE/'Tests'/OUTPUT)
    exact = {'Volmica.exe', 'Volmica.dll', 'Volmica.runtimeconfig.json', 'Volmica.deps.json'}
    deps = read_json(reference/'Volmica.deps.json')
    target = deps['runtimeTarget']['name']
    require(target == '.NETCoreApp,Version=v10.0', 'expected a non-RID .NET 10 build')
    config = read_json(reference/'Volmica.runtimeconfig.json')['runtimeOptions']
    require(config.get('tfm') == 'net10.0' and
            any(f['name'] == 'Microsoft.WindowsDesktop.App' and f['version'].startswith('10.')
                for f in config.get('frameworks', [config.get('framework', {})]) if f),
            'expected framework-dependent Windows Desktop')
    runtime = deps['targets'][target]
    require(sum('Volmica.dll' in lib.get('runtime', {}) for lib in runtime.values()) == 1,
            'missing product dependency')
    binaries = {'Microsoft.Data.Sqlite.dll', 'SQLitePCLRaw.core.dll', 'SQLitePCLRaw.provider.e_sqlite3.dll',
                'WinRT.Runtime.dll', 'Microsoft.Windows.SDK.NET.dll'}
    for lib in runtime.values():
        for kind in ('runtime', 'native'):
            for asset in lib.get(kind, {}):
                if asset.lower().endswith('.dll'):
                    binaries.add(Path(asset).name)
        for asset, entry in lib.get('runtimeTargets', {}).items():
            if entry['rid'] not in ('win', 'win-x64') or not asset.lower().endswith('.dll'):
                continue
            require(asset.startswith('runtimes/'+entry['rid']+'/') and '..' not in Path(asset).parts
                    and ':' not in asset and '\\' not in asset, 'invalid RID asset')
            binaries.add(asset)
    require(any(Path(name).name.lower() == 'e_sqlite3.dll' for name in binaries), 'missing native SQLite')
    actual = {f.name for f in app.glob('*.dll')}
    expected = {name for name in binaries if '/' not in name}
    require(actual == expected, 'unexpected product DLL set: '+str(sorted(actual ^ expected)))
    checksums = {}
    for name in sorted(exact | binaries):
        sha = digest(reference/name)
        require(digest(app/name) == sha, 'different product build: '+name)
        if name in binaries or (tests/name).exists():
            require(digest(tests/name) == sha, 'different test build: '+name)
        checksums[name] = sha
    return checksums


def configure_sdk(dotnet, directory):
    require(dotnet.name.lower() == 'dotnet.exe' and safe(dotnet).is_file(), 'expected the x64 dotnet.exe')
    sdk = dotnet.parent
    require(safe(sdk/'sdk'/SDK/'dotnet.dll').is_file(), 'missing .NET SDK '+SDK)
    for key in ('DOTNET_ADDITIONAL_DEPS', 'DOTNET_SHARED_STORE', 'DOTNET_STARTUP_HOOKS',
                'DOTNET_ROLL_FORWARD', 'DOTNET_ROOT_X86', 'MSBuildSDKsPath'):
        os.environ.pop(key, None)
    os.environ.update(DOTNET_ROOT_X64=str(sdk), DOTNET_ROOT=str(sdk), DOTNET_HOST_PATH=str(dotnet),
                      DOTNET_MULTILEVEL_LOOKUP='0', DOTNET_CLI_TELEMETRY_OPTOUT='1',
                      DOTNET_NOLOGO='1', DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1')
    write_json(directory/'global.json', {'sdk': {'version': SDK, 'rollForward': 'disable'}})


def compile_probe(dotnet, root):
    # Build only the reviewed guard and screens. The SDK generates a real PE apphost
    # for station.py and embeds the exact product manifest in the apphost and assembly.
    build = safe(root/'build')
    build.mkdir()
    configure_sdk(dotnet, build)
    for name in ('guard.cs', *PROBE_SOURCES, 'app.manifest', 'Volmica.dll', 'Microsoft.Data.Sqlite.dll'):
        copy(root/name, build)
    copy(HERE/'Probe.csproj', build)
    source = safe(build/'offline')
    source.mkdir()
    out = safe(build/'out')
    subprocess.run([dotnet, 'build', 'Probe.csproj', '--configuration', 'Release', '--output', out,
                    '--source', source, '--disable-build-servers', '-p:NuGetAudit=false',
                    '-p:ImportDirectoryBuildProps=false', '-p:ImportDirectoryBuildTargets=false'],
                   cwd=build, check=True, timeout=90, creationflags=subprocess.CREATE_NO_WINDOW)
    for ext in ('.exe', '.dll'):
        copy(out/(HOST+ext), root)
    # Keep every runtime asset and RID path from the verified product. Only the
    # entry assembly changes. Do not flatten WinRT or SQLite runtime dependencies.
    deps = read_json(root/'Volmica.deps.json')
    key = HOST+'/1.0.0'
    target = deps['targets'][deps['runtimeTarget']['name']]
    require(key not in target and key not in deps['libraries'], 'unexpected probe dependency')
    target[key] = {'runtime': {HOST+'.dll': {}}}
    deps['libraries'][key] = {'type': 'project', 'serviceable': False, 'sha512': ''}
    write_json(root/(HOST+'.deps.json'), deps)
    write_json(root/(HOST+'.runtimeconfig.json'), read_json(root/'Volmica.runtimeconfig.json'))
    manifest = (root/'app.manifest').read_bytes()
    require(manifest and all(manifest in safe(root/name).read_bytes() for name in
                ('Volmica.exe', 'Volmica.dll', HOST+'.exe', HOST+'.dll')), 'manifest mismatch')


def copy_tree_file(source, dest, name):
    parent = safe((dest/name).parent)
    require(parent == dest or dest in parent.parents, 'asset outside fixture')
    parent.mkdir(parents=True, exist_ok=True)
    copy(source/name, parent)


def verify_files(folder, files):
    for name, sha in files.items():
        require(digest(folder/name) == sha, 'different test input: '+name)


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
    probe = '\n'.join(safe(HERE/name).read_text('utf-8-sig') for name in PROBE_SOURCES)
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
    inputs = product_files(app)
    for name in inputs:
        copy_tree_file(app, root, name)
    for f in (SOURCE/'SpaceManager/app.manifest', HERE/'guard.cs', *(HERE/name for name in PROBE_SOURCES)):
        copy(f, root)
        inputs[f.name] = digest(f)
    verify_files(root, inputs)
    compile_probe(args.dotnet, root)
    verify_files(root, inputs)
    for suffix in ('.exe', '.dll', '.runtimeconfig.json', '.deps.json'):
        inputs[HOST+suffix] = digest(root/(HOST+suffix))
    os.environ['VOLMICA_PROBE_SHA256'] = inputs['Volmica.dll']
    results = {'version': args.version, 'program': inputs['Volmica.exe'], 'assembly': inputs['Volmica.dll'],
               'sdk': SDK, 'target': TFM, 'inputs': inputs, 'proof': {}}
    for i in range(args.rounds):
        for scene in args.cases:
            folder = safe(root/(scene+'-'+str(i)))
            folder.mkdir()
            for name in inputs:
                copy_tree_file(root, folder, name)
            for part, name in [('prepare-'+scene,'prepared.log')] + ([('startup','cold.log')] if scene=='startup' else []) + [(scene,None)]:
                verify_files(folder, inputs)
                require(digest(folder/'guard.cs') == digest(HERE/'guard.cs'), 'different guard')
                station.run(folder/(HOST+'.exe'), [part], folder, 360 if scene=='stress' else 120)
                log = folder/'isolated.log'
                lines = log.read_text('utf-8').splitlines()
                require('WSF_VISIBLE=0' in lines[0] and 'IsTest=True' in '\n'.join(lines) and
                        'NET10 x64 Volmica.dll SHA256='+results['assembly'] in lines and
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
