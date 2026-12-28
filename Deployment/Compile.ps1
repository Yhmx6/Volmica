param([string]$DotNet,[string]$Payload,[string]$Version,[string]$Out)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
. "$PSScriptRoot\Artifacts.ps1"
Assert-FileList $Payload (Get-CommonFiles)
$map=foreach($name in Get-CommonFiles){"$name "+(Get-FileHash -LiteralPath (Join-Path $Payload $name)).Hash}
$folder=Join-Path $Out 'engine'
New-Item -ItemType Directory -Path $folder | Out-Null
[IO.File]::WriteAllLines("$folder\payload.txt",[string[]]$map,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$folder\version.txt",$Version,[Text.UTF8Encoding]::new($false))
$sdk=Split-Path -Parent (Get-Command $DotNet -CommandType Application).Source
$compiler=Join-Path $sdk 'sdk\8.0.428\Roslyn\bincore\csc.dll'
$cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget\packages'}
$ref=Join-Path $cache 'microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8'
$opt=@('-nologo','-noconfig','-nostdlib','-target:winexe','-platform:x64','-langversion:12','-codepage:65001','-deterministic','-optimize+','-warnaserror',
    "-out:$folder\Volmica.Setup.exe","-resource:$folder\version.txt,version","-resource:$folder\payload.txt,payload",
    "-resource:$PSScriptRoot\LegacyPayloads.txt,legacy")
foreach($a in 'mscorlib','System','System.Core','System.Web.Extensions'){$opt+="-r:$ref\$a.dll"}
foreach($source in 'Files','Entries','Plan','Transaction','Windows'){$opt+="$PSScriptRoot\$source.cs"}
& $DotNet $compiler @opt
if($LASTEXITCODE){throw '安装组件编译失败'}
