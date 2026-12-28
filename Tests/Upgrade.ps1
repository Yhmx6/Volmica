param(
 [Parameter(Mandatory)][string]$DotNet,
 [Parameter(Mandatory)][string]$Older,
 [Parameter(Mandatory)][string]$BaselineVersion,
 [Parameter(Mandatory)][string]$Current,
 [Parameter(Mandatory)][string]$ExpectedVersion,
 [Parameter(Mandatory)][string]$ExpectedRuntime,
 [string]$Architecture='win-x64'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
. (Join-Path $PSScriptRoot '..\Deployment\Artifacts.ps1')
$baseline=Resolve-Baseline $Older $BaselineVersion $Architecture
$old=$baseline.Root
$version=$baseline.Version
$new=(Resolve-Candidate $Current $ExpectedVersion $Architecture -PayloadOnly).Payload
$newVersion=$ExpectedVersion
if([version]($newVersion.Split('-')[0]) -le [version]($version.Split('-')[0]) -or
   (Get-RuntimeDigest $new 'Volmica.exe') -cne $ExpectedRuntime){throw '拒绝降级、同版本或非预期构建'}
$sameFormat=$version -notin '0.5.1','0.8.5'
$token=[Guid]::NewGuid().ToString('N')
$root=Join-Path (Split-Path -Parent $PSScriptRoot) ('dist\upgrade-'+$token)
if(Test-Path -LiteralPath $root){throw '升级夹具目录不可复用'}
New-Item -Path $root -ItemType Directory|Out-Null
$root=(Resolve-Path -LiteralPath $root).Path
[IO.File]::WriteAllText((Join-Path $root 'fixture.id'),$token)
$sdk=Split-Path -Parent (Resolve-Path -LiteralPath $DotNet).Path
$csc=Join-Path $sdk 'sdk\8.0.428\Roslyn\bincore\csc.dll'
$nuget=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget\packages'}
$refs=Join-Path $nuget 'microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8'
function New-Probe([string]$Payload,[string]$Name){
 $place=Join-Path $root $Name
 $null=New-Item -Path $place -ItemType Directory
 $code=Join-Path $place 'UpgradeProbe.cs'
 Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UpgradeProbe.txt') -Destination $code
 $binary=if($Name -eq 'new'){'Volmica.exe'}else{$baseline.Exe}
 $copy=@($binary,($binary+'.config'),'Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll','e_sqlite3.dll','System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll','VirtualizingWrapPanel.dll')
 foreach($file in $copy){
    Copy-Item -LiteralPath (Join-Path $Payload $file) -Destination $place
 }
 if((Get-RuntimeDigest $place $binary) -cne (Get-RuntimeDigest $Payload $binary)){throw '测试副本不符'}
 $exe=Join-Path $place 'SpaceManager.Evaluation.exe'
 Copy-Item -LiteralPath (Join-Path $place ($binary+'.config')) -Destination ($exe+'.config')
 $argv=@('-nologo','-noconfig','-nostdlib','-target:exe','-platform:x64','-langversion:12','-codepage:65001',"-out:$exe","-r:$place\$binary")
 if($version -ne '0.5.1'){$argv+='-define:SHELVES'}
 if($sameFormat){$argv+='-define:OLDDENSITY'}
 if($Name -eq 'new'){$argv+='-define:CANDIDATE'}
 foreach($ref in @('mscorlib','System','System.Core','System.Web.Extensions','System.Data','WindowsBase','PresentationFramework','PresentationCore')){
    $argv+=("-r:"+ (Join-Path $refs ($ref+'.dll')))
 }
 & $DotNet $csc @argv $code
 if($LASTEXITCODE){throw '兼容性夹具编译失败'}
}
function Invoke-Probe([string]$Build,[string]$Action){
 & (Join-Path $root "$Build\SpaceManager.Evaluation.exe") $Action $token
 if($LASTEXITCODE){throw "升级验证失败 $Build $Action"}
}
Push-Location -LiteralPath $root
try{
 New-Probe $old 'old'
 New-Probe $new 'new'
 Invoke-Probe 'old' 'seed'
 if($sameFormat){
    $source=Join-Path $root 'Data'
    $restore=Join-Path $root 'Restored'
    $null=New-Item -ItemType Directory -Path $restore
    foreach($leaf in @('space.db','space.db-wal','index.db','index.db-wal')){
        $file=Join-Path $source $leaf
        if(Test-Path -LiteralPath $file){Copy-Item -LiteralPath $file -Destination $restore}
    }
 }
 Invoke-Probe 'new' 'upgrade'
 Invoke-Probe 'new' 'reopen'
 $backups=@(Get-ChildItem -LiteralPath (Join-Path $root 'Data') -File -Filter 'before-v4-*.db')
 if($sameFormat){
    if($backups.Count -ne 0){throw '同格式升级不应做库格式迁移'}
    Invoke-Probe 'old' 'rollback'
    "旧版 $version → $newVersion。主库沿用格式 4，核实原偏好、旧标签、合集与关联，旧程序回读独立原库通过。"
    return
 }
 if($backups.Count -ne 1){throw '升级前必须仅备份一次'}
 $hash=(Get-FileHash -LiteralPath $backups[0].FullName).Hash
 Invoke-Probe 'old' 'reject'
 $null=New-Item -Path (Join-Path $root 'Restored') -ItemType Directory
 Copy-Item -LiteralPath $backups[0].FullName -Destination (Join-Path $root 'Restored\space.db')
 Invoke-Probe 'old' 'rollback'
 if((Get-FileHash -LiteralPath $backups[0].FullName).Hash -ne $hash){throw '预留副本发生改变'}
 "旧版 $version → $newVersion。升级前副本数量 1，旧版本回读独立备份成功，SHA-256 $hash"
}finally{Pop-Location}

