param(
  [string]$DotNet="dotnet",
  [string]$MakeNSIS="makensis.exe",
  [ValidatePattern('^1\.2\.0-ui\.preview\.[1-9][0-9]*$')][string]$PreviewVersion,
  [switch]$SkipTests,
  [switch]$PortableOnly,
  [switch]$NoRestore
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false)
Push-Location -LiteralPath $PSScriptRoot
try {
 $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
 $env:DOTNET_NOLOGO='1'
 & (Join-Path $PSScriptRoot 'Docs\MakeGuide.ps1')
 if(-not $NoRestore){
   & $DotNet restore 'Tests\Tests.csproj' --configfile 'NuGet.Config' --locked-mode
   if($LASTEXITCODE -ne 0){throw 'NuGet restore failed'}
 }
 # WPF 增量构建可能沿用上一轮的 GeneratedInternalTypeHelper，发布时强制两遍标记编译。
 $version='1.2.0'
 $platform='win10-x64'
 $relative='dist'
 if($PreviewVersion){
   $version=$PreviewVersion
   $platform='win-x64'
   $relative=Join-Path 'dist' $version
 }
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
     if($PreviewVersion){
       & $tests map-data-only
     }else{
       & $tests base catalog usage recorder tree index refresh ownership ai-mock deepseek products libraries capacity verified-data cleanup-safety system-history
     }
     if($LASTEXITCODE -ne 0){throw 'Tests failed'}
   }finally{Pop-Location}
 }
 $program=[IO.File]::ReadAllBytes((Join-Path $bin 'Volmica.exe'))
 if((Get-Item -LiteralPath (Join-Path $bin 'Volmica.exe')).VersionInfo.ProductVersion -ne $version){throw 'Unexpected product version'}
 if([Text.Encoding]::UTF8.GetString($program).Contains('Volmica.pdb')){throw 'Release contains a debug path'}
 $files=@('Volmica.exe','Volmica.exe.config','Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll','e_sqlite3.dll','System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll','System.Runtime.CompilerServices.Unsafe.dll','VirtualizingWrapPanel.dll')
 $notices=@('关于第三方组件.txt','Apache-2.0.txt','MIT-dotnet.txt','NSIS.txt','SQLite.txt','VirtualizingWrapPanel-MIT.txt')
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
 if(Test-Path -LiteralPath $archive){Remove-Item -LiteralPath $archive -Force}
 [System.IO.Compression.ZipFile]::CreateFromDirectory($stage,$archive,[System.IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
 if(-not $PortableOnly){
    & $MakeNSIS '/INPUTCHARSET' 'UTF8' '/OUTPUTCHARSET' 'UTF8' '/V3' "/DVERSION=$version" "/DPAYLOAD=$relative\volmica-payload" "/DOUTPUT_EXE=$relative\Volmica-$version-$platform-setup.exe" 'Installer.nsi'
    if($LASTEXITCODE -ne 0){throw 'NSIS failed'}
 }
 Get-ChildItem -LiteralPath $out -File | Select-Object Name,Length
}finally{Pop-Location}
