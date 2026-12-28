param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$SevenZip,
    [Parameter(Mandatory)][string]$MakeNSIS,
    [Parameter(Mandatory)][string]$Artifacts,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [Parameter(Mandatory)][string]$OfflineSource,
    [string]$Architecture='win-x64',
    [string]$OutFolder
)
# PowerShell 7。在新目录从白名单源码离线重建，不启动产品或安装器。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$src=Split-Path -Parent $PSScriptRoot
. "$src\Deployment\Artifacts.ps1"
$c=Resolve-Candidate $Artifacts $ExpectedVersion $Architecture
Assert-Portable $c
$stage=if($OutFolder){[IO.Path]::GetFullPath($OutFolder)}else{Join-Path $src ('dist\rebuild-'+[Guid]::NewGuid().ToString('N'))}
if(Test-Path -LiteralPath $stage){throw '重建需要全新目录'}
New-Item -ItemType Directory -Path $stage|Out-Null
Assert-OrdinaryPath $stage
$installer=Expand-CheckedInstaller $c $SevenZip (Join-Path $stage 'setup')
$archive=Join-Path $stage "Volmica-$ExpectedVersion-源码.zip"
& "$src\PackageSource.ps1" -Destination $archive
$clean=Join-Path $stage 'from-source'
[IO.Compression.ZipFile]::ExtractToDirectory($archive,$clean,[Text.Encoding]::UTF8)
$opts=@{}
if($ExpectedVersion.Contains('-ui.preview.')){$opts.PreviewVersion=$ExpectedVersion}
& "$clean\Build.ps1" -DotNet $DotNet -MakeNSIS $MakeNSIS -OfflineSource $OfflineSource -Architecture $Architecture -SkipTests @opts 2>&1 |
    Tee-Object -FilePath (Join-Path $stage 'clean-build.log') | Where-Object {$_ -match '警告|错误|Warning|Error'}
if($LASTEXITCODE){throw '归档重建失败'}
$rebuilt=Resolve-Candidate "$clean\dist\$ExpectedVersion" $ExpectedVersion $Architecture
Assert-Portable $rebuilt
$reinstaller=Expand-CheckedInstaller $rebuilt $SevenZip (Join-Path $stage 'rebuilt-setup')
$checks=foreach($name in Get-CommonFiles){
    $sha=(Get-FileHash -LiteralPath (Join-Path $c.Payload $name)).Hash
    foreach($folder in @($installer,$rebuilt.Payload,$reinstaller)){
        if((Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash -ne $sha){throw "重建不符 $name"}
    }
    "$sha  $($name.Replace('\','/'))"
}
$engine='engine\Volmica.Setup.exe'
if((Get-FileHash -LiteralPath (Join-Path $c.Root $engine)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $rebuilt.Root $engine)).Hash){throw '重建的安装辅助程序不符'}
foreach($name in @('LICENSE.txt','使用说明.html')+@(Get-NoticeFiles | ForEach-Object {"ThirdParty\$_"})){
    if((Get-FileHash -LiteralPath (Join-Path $src $name)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $c.Payload $name)).Hash){throw "源码随附文本不符 $name"}
}
$checks|Set-Content -LiteralPath (Join-Path $stage '程序文件SHA256.txt') -Encoding utf8
"版本 $ExpectedVersion $Architecture，两次构建、两份 ZIP 与两份 NSIS 共用文件逐项一致，共 $($checks.Count) 项。辅助程序一致。"
foreach($file in @($archive,$c.Setup,$c.Archive,(Join-Path $c.Payload Volmica.exe),(Join-Path $c.Root $engine))){
    (Get-FileHash -LiteralPath $file).Hash+'  '+(Split-Path $file -Leaf)
}
