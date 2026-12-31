param(
  [string]$DotNet="dotnet",
  [string]$MakeNSIS="makensis.exe",
  [ValidatePattern('^\d+\.\d+\.\d+-ui\.preview\.[1-9][0-9]*$')][string]$PreviewVersion,
  [ValidateSet('win-x64')][string]$Architecture='win-x64',
  [string]$OfflineSource,
  [string]$VolmicaKernel,
  [string]$RustNotices,
  [string]$FrameworkReferences,
  [string]$VerifiedLocalPredecessor,
  [switch]$SkipTests,
  [switch]$PortableOnly,
  [switch]$ReadyToRun,
  [switch]$NoRestore
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
Push-Location -LiteralPath $PSScriptRoot
try {
 $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
 $env:DOTNET_NOLOGO='1'
 . (Join-Path $PSScriptRoot 'Deployment\Artifacts.ps1')
 $version=([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
 $tfm=([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup.TargetFramework
 if($tfm -like 'net10.0-windows*'){
   $modern=@{DotNet=$DotNet;Architecture=$Architecture;PreviewVersion=$PreviewVersion;OfflineSource=$OfflineSource;
     SkipTests=$SkipTests;NoRestore=$NoRestore;ReadyToRun=$ReadyToRun;VolmicaKernel=$VolmicaKernel;RustNotices=$RustNotices}
   if($PSBoundParameters.ContainsKey('MakeNSIS') -and !$PortableOnly){
     $modern.MakeNSIS=$MakeNSIS
     $modern.FrameworkReferences=$FrameworkReferences
     $modern.VerifiedLocalPredecessor=$VerifiedLocalPredecessor
   }elseif($VerifiedLocalPredecessor){throw '旧版配对指纹仅可用于明确指定的本机安装包。'}
   & (Join-Path $PSScriptRoot 'Deployment\Modern.ps1') @modern
   return
 }
 if($ReadyToRun){throw 'ReadyToRun 仅适用于现代 .NET 便携包。'}
 if($PreviewVersion){
   if(!$PreviewVersion.StartsWith("$version-ui.preview.",[StringComparison]::Ordinal)){throw '不能把本版程序打成其他版本'}
   $version=$PreviewVersion
 }
 $platform=$Architecture.ToLowerInvariant()
 $relative=Join-Path 'dist' $version
 if(Test-Path -LiteralPath 'dist'){Assert-OrdinaryPath (Join-Path $PSScriptRoot 'dist')}
 if(Test-Path -LiteralPath $relative){throw '版本目录已存在，请在全新源码目录重建以保留原版。'}
 & (Join-Path $PSScriptRoot 'Docs\MakeGuide.ps1')
 if(-not $NoRestore){
   $options=if($OfflineSource){@('--source',(Resolve-Path -LiteralPath $OfflineSource).Path,'-p:NuGetAudit=false')}else{@('--configfile','NuGet.Config')}
   & $DotNet restore 'Tests\Tests.csproj' @options --locked-mode
   if($LASTEXITCODE -ne 0){throw 'NuGet restore failed'}
 }
 # WPF 增量构建可能沿用上一轮的 GeneratedInternalTypeHelper，发布时强制两遍标记编译。
 & $DotNet build 'Tests\Tests.csproj' --no-restore --no-incremental -c Release --nologo -v minimal "-p:Version=$version" -p:UseSharedCompilation=false
 if($LASTEXITCODE -ne 0){throw 'Release build failed'}
 $bin=Join-Path $PSScriptRoot 'SpaceManager\bin\x64\Release\net48'
 $dist=Join-Path $PSScriptRoot 'dist'
 $out=Join-Path $PSScriptRoot $relative
 $payload=Join-Path $out 'volmica-payload'
 $stage=Join-Path $out 'volmica-portable'
 foreach($path in @($dist,$out,$payload,$stage)){
   if(-not(Test-Path -LiteralPath $path)){New-Item -ItemType Directory -Path $path|Out-Null}
   $item=Get-Item -LiteralPath $path -Force
   if(($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Output cannot be a junction'}
 }
 if(-not $SkipTests){
   Push-Location -LiteralPath $out
   try{
     $tests=Join-Path $PSScriptRoot 'Tests\bin\x64\Release\net48\SpaceManager.Tests.exe'
     foreach($suite in @('map-data-only','reliability-only','compatibility-only','performance-only','recovery-only','index','index-speed')){
       & $tests $suite
       if($LASTEXITCODE -ne 0){throw "Tests failed: $suite"}
     }
   }finally{Pop-Location}
 }
 $program=[IO.File]::ReadAllBytes((Join-Path $bin 'Volmica.exe'))
 if((Get-Item -LiteralPath (Join-Path $bin 'Volmica.exe')).VersionInfo.ProductVersion -ne $version){throw 'Unexpected product version'}
 if([Text.Encoding]::UTF8.GetString($program).Contains('Volmica.pdb')){throw 'Release contains a debug path'}
 $files=Get-ReleaseFiles
 $notices=Get-NoticeFiles
 foreach($folder in @($payload,$stage)){
   foreach($name in $files){Copy-Item -LiteralPath (Join-Path $bin $name) -Destination $folder -Force}
   Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.html') -Destination $folder -Force
   Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE.txt') -Destination $folder -Force
   $third=Join-Path $folder 'ThirdParty'
   if(-not(Test-Path -LiteralPath $third)){New-Item -ItemType Directory -Path $third|Out-Null}
   foreach($n in $notices){Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('ThirdParty\'+$n)) -Destination $third -Force}
   if(@(Get-ChildItem -LiteralPath $third -File -Force).Count -ne $notices.Count){throw 'Unexpected notice files'}
   $unknown=@(Get-ChildItem -LiteralPath $folder -Force | Where-Object {$_.Name -notin $files -and $_.Name -notin @('ThirdParty','使用说明.html','LICENSE.txt','portable.mode')})
   if($unknown.Count -gt 0){throw 'Unexpected output files. Build into clean dist, never into a personal data folder.'}
 }
 Set-Content -LiteralPath (Join-Path $stage 'portable.mode') -Encoding ASCII -Value "Volmica Portable $version"
 $archive=Join-Path $out "Volmica-$version-$platform-portable.zip"
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 Assert-FileList $payload (Get-CommonFiles)
 Assert-FileList $stage (@(Get-CommonFiles)+@('portable.mode'))
 [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$archive,[System.IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
 if(-not $PortableOnly){
    & "$PSScriptRoot\Deployment\Compile.ps1" -DotNet $DotNet -Payload $payload -Version $version -Out $out
    & $MakeNSIS "/DENGINE=$relative\engine\Volmica.Setup.exe" '/INPUTCHARSET' 'UTF8' '/OUTPUTCHARSET' 'UTF8' '/V3' "/DVERSION=$version" "/DPAYLOAD=$relative\volmica-payload" "/DOUTPUT_EXE=$relative\Volmica-$version-$platform-setup.exe" 'Installer.nsi'
    if($LASTEXITCODE -ne 0){throw 'NSIS failed'}
 }
 Get-ChildItem -LiteralPath $out -File | Select-Object Name,Length
}finally{Pop-Location}
