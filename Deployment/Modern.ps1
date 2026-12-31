# PowerShell 7 · 默认便携。显式传入 NSIS 时，安装清单从同一组已核对的文件生成。
param(
    [string]$DotNet='dotnet',
    [ValidateSet('win-x64')][string]$Architecture='win-x64',
    [string]$PreviewVersion,
    [string]$OfflineSource,
    [string]$MakeNSIS,
    [string]$FrameworkReferences,
    [string]$VerifiedLocalPredecessor,
    [string]$VolmicaKernel,
    [string]$RustNotices,
    [switch]$ReadyToRun,
    [switch]$SkipTests,
    [switch]$NoRestore
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
. (Join-Path $PSScriptRoot 'Artifacts.ps1')
$root=Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $settings=([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup
    $tfm=$settings.TargetFramework
    $version=$settings.Version
    if($tfm -ne 'net10.0-windows10.0.19041.0'){throw '预期 .NET 10 Windows 项目。'}
    if($PreviewVersion){
        if($PreviewVersion -notmatch ('^'+[regex]::Escape($version)+'-ui\.preview\.[1-9][0-9]*$')){throw '预览版本不匹配'}
        $version=$PreviewVersion
    }
    $sdk=(Get-Command -CommandType Application $DotNet).Source
    $env:DOTNET_ROOT_X64=Split-Path -Parent $sdk
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_NOLOGO='1'
    $platform=$Architecture.ToLowerInvariant()
    $dist=Join-Path $root 'dist'
    if(Test-Path -LiteralPath $dist){Assert-OrdinaryPath $dist}
    $out=Join-Path $dist "$version-net10"
    if($ReadyToRun){$out+='-r2r'}
    if($VolmicaKernel){
        $out+='-hybrid'
        $VolmicaKernel=(Resolve-Path -LiteralPath $VolmicaKernel).Path
        Assert-OrdinaryPath $VolmicaKernel
        if(!$RustNotices){throw '混合包需要同一 Rust 工具链的 share/doc/rust 许可目录。'}
        $RustNotices=(Resolve-Path -LiteralPath $RustNotices).Path
        Assert-OrdinaryPath $RustNotices
        $nativeHash=(Get-FileHash -LiteralPath $VolmicaKernel).Hash
    }
    if($MakeNSIS){
        if($PreviewVersion){throw '界面预览仅提供便携包。'}
        $MakeNSIS=(Get-Command -CommandType Application $MakeNSIS).Source
        if($VerifiedLocalPredecessor){$out+='-local'}
    }
    $publishMode="-p:PublishReadyToRun=$($ReadyToRun.IsPresent)"
    if(Test-Path -LiteralPath $out){throw '构建目录已存在，请保留原件并选用新目录。'}
    & (Join-Path $root 'Docs\MakeGuide.ps1')
    if(!$NoRestore){
        $options=if($OfflineSource){@('--source',(Resolve-Path -LiteralPath $OfflineSource).Path,'-p:NuGetAudit=false')}else{@('--configfile','NuGet.Config')}
        & $sdk restore Tests/Tests.csproj --locked-mode @options
        if($LASTEXITCODE){throw '依赖或锁文件验证失败'}
        if($ReadyToRun){
            # Crossgen2 只用于产品，不能给测试项目隐式添加 RID 或改变测试锁文件。
            & $sdk restore SpaceManager/SpaceManager.csproj --locked-mode @options $publishMode
            if($LASTEXITCODE){throw 'ReadyToRun 工具或产品锁文件验证失败'}
        }
    }
    $flags=@('--no-restore','--configuration','Release','--nologo',"-p:Version=$version",'-p:UseSharedCompilation=false')
    if($VolmicaKernel){$flags+="-p:VolmicaKernel=$VolmicaKernel"}
    & $sdk build Tests/Tests.csproj @flags --no-incremental
    if($LASTEXITCODE){throw '编译失败'}
    New-Item -ItemType Directory -Path $out | Out-Null
    Assert-OrdinaryPath $out
    if(!$SkipTests){
        $runner=Join-Path $root "Tests\bin\x64\Release\$tfm\SpaceManager.Tests.exe"
        Push-Location -LiteralPath $out
        try {
            foreach($suite in @('map-data-only','reliability-only','compatibility-only','performance-only','recovery-only','index','index-speed')){
                & $runner $suite
                if($LASTEXITCODE){throw "检查失败 $suite"}
            }
        } finally { Pop-Location }
    }
    $stage=Join-Path $out 'volmica-portable'
    $manifest=Join-Path $out 'resolved.txt'
    & $sdk publish SpaceManager/SpaceManager.csproj @flags $publishMode --runtime $platform --self-contained true --output $stage "-p:VolmicaManifest=$manifest"
    if($LASTEXITCODE){throw '自包含发布失败'}
    $names=@(Get-Content -LiteralPath $manifest -Encoding UTF8 | ForEach-Object { $_.Replace('/','\') })
    foreach($name in $names){
        if($name -notmatch '^(?:[a-zA-Z0-9._-]+\.dll|[a-zA-Z-]+\\[a-zA-Z0-9._-]+\.resources\.dll|Volmica\.(exe|deps\.json|runtimeconfig\.json)|createdump\.exe|使用说明\.html)$'){throw "意外的发布文件 $name"}
    }
    foreach($item in @('Volmica.exe','Volmica.dll','Volmica.deps.json','Volmica.runtimeconfig.json','使用说明.html','coreclr.dll','hostfxr.dll','PresentationFramework.dll','Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll','Microsoft.Data.Sqlite.dll','e_sqlite3.dll','VirtualizingWrapPanel.dll')){
        if($item -cnotin $names){throw "缺少运行组件 $item"}
    }
    Assert-FileList $stage $names
    if($VolmicaKernel){
        if((Get-FileHash -LiteralPath (Join-Path $stage 'volmica_kernel.dll')).Hash -cne $nativeHash){throw '原生组件被替换。'}
    }elseif('volmica_kernel.dll' -in $names){throw '纯托管包混入可选组件。'}
    Assert-Image (Join-Path $stage 'Volmica.exe') $version 'Volmica' $platform
    $runtime=(Get-Content (Join-Path $stage 'Volmica.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions
    if($runtime.tfm -ne 'net10.0' -or $runtime.includedFrameworks.name -notcontains 'Microsoft.WindowsDesktop.App'){throw '缺少自包含 Windows 桌面运行时'}
    Copy-Item -LiteralPath 'LICENSE.txt' -Destination $stage
    $third=New-Item -ItemType Directory -Path (Join-Path $stage 'ThirdParty')
    if($VolmicaKernel){
        $rust=Join-Path $stage 'ThirdParty\Rust'
        New-Item -ItemType Directory -Path (Join-Path $rust 'licenses')|Out-Null
        $licences=@('Apache-2.0','BSD-2-Clause','CC-BY-SA-4.0','GCC-exception-3.1','GPL-2.0-only','GPL-3.0-or-later','ISC','LLVM-exception','MIT','NCSA','OFL-1.1','Unicode-3.0')
        $docs=@('COPYRIGHT-library.html')+@($licences|ForEach-Object {"licenses\$_.txt"})
        foreach($notice in $docs){
            $from=Join-Path $RustNotices $notice
            Assert-OrdinaryPath $from
            Copy-Item -LiteralPath $from -Destination (Join-Path $rust $notice)
            $names+="ThirdParty\Rust\$notice"
        }
    }
    foreach($name in Get-NoticeFiles){
        Copy-Item -LiteralPath (Join-Path $root "ThirdParty\$name") -Destination $third.FullName
        $names+="ThirdParty\$name"
    }
    $cache=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $HOME '.nuget\packages'}
    foreach($fx in $runtime.includedFrameworks){
        $pack=$fx.name.ToLowerInvariant()+'.runtime.'+$platform
        $notices=if($fx.name -eq 'Microsoft.WindowsDesktop.App'){@('LICENSE')}else{@('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')}
        foreach($notice in $notices){
            $file=Join-Path $cache "$pack\$($fx.version)\$notice"
            $dest="ThirdParty\$pack-$notice"
            Copy-Item -LiteralPath $file -Destination (Join-Path $stage $dest)
            $names+=$dest
        }
    }
    Set-Content -LiteralPath (Join-Path $stage 'portable.mode') -Encoding ascii -Value "Volmica Portable $version"
    $names+=@('LICENSE.txt','portable.mode')
    Assert-FileList $stage $names
    $sums=foreach($file in ($names | Sort-Object)){(Get-FileHash -LiteralPath (Join-Path $stage $file)).Hash+'  '+$file}
    $sums | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding utf8
    $archive=Join-Path $out "Volmica-$version-$platform-net10-portable.zip"
    New-VolmicaArchive $stage $names $archive
    Get-FileHash -LiteralPath $archive
    if($MakeNSIS){
        $setupArgs=@{DotNet=$sdk;MakeNSIS=$MakeNSIS;Payload=$stage;Out=$out;Version=$version;
            Files=@($names|Where-Object {$_ -cne 'portable.mode'});FrameworkReferences=$FrameworkReferences;
            VerifiedLocalPredecessor=$VerifiedLocalPredecessor}
        & (Join-Path $PSScriptRoot 'ModernSetup.ps1') @setupArgs
    }
} finally { Pop-Location }
