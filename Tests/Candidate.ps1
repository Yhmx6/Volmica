#requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$MakeNSIS,
    [Parameter(Mandatory)][string]$SevenZip,
    [Parameter(Mandatory)][string]$OfflineSource,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [string]$Architecture='win-x64',
    [string]$Python,
    [string]$Baselines,
    [string]$InstallerBaselines,
    [ValidateSet('Headless','IsolatedUI','Packages','Migration','Local')][string]$Layer='Headless',
    [switch]$UseBuiltArtifacts,
    [switch]$InjectFailure
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$src=Split-Path -Parent $PSScriptRoot
. "$src\Deployment\Artifacts.ps1"
$release=([xml](Get-Content -LiteralPath "$src\Directory.Build.props" -Raw)).Project.PropertyGroup.Version
if($ExpectedVersion -cne $release -or $Architecture -cne 'win-x64'){throw '候选版本或架构与源码不符'}
foreach($tool in @($DotNet,$MakeNSIS,$SevenZip,$OfflineSource)){
    if(!(Test-Path -LiteralPath $tool)){throw '请指定本机工具和离线包源'}
}
if($Layer -in 'IsolatedUI','Local' -and (!$Python -or !(Test-Path -LiteralPath $Python))){throw '隔离窗口站需要本机 Python 3'}
if($Layer -in 'Local','Migration' -and (!$Baselines -or !$InstallerBaselines)){throw '完整本机核对需要旧版程序与静态安装包副本'}
if(!$UseBuiltArtifacts){
    & "$src\Build.ps1" -DotNet $DotNet -MakeNSIS $MakeNSIS -OfflineSource $OfflineSource -SkipTests
}
$dir=Join-Path $src "dist\$ExpectedVersion"
$bin=Join-Path $PSScriptRoot 'bin\x64\Release\net48'
$work=Join-Path $src ('dist\review-'+[Guid]::NewGuid().ToString('N').Substring(0,10))
New-Item -ItemType Directory -Path $work | Out-Null
Assert-OrdinaryPath $work
"Evidence $work"
$summary=[ordered]@{version=$ExpectedVersion;architecture=$Architecture;layer=$Layer;result='blocked';tests=[ordered]@{};
    realInstallation='not-tested';interactiveWindows10='not-tested';windows11='deferred'
    timedTargets='separate-review';extendedRun='separate-review';published=$false}
function Get-Inputs {
    $names=@("Volmica-$ExpectedVersion-$Architecture-portable.zip","Volmica-$ExpectedVersion-$Architecture-setup.exe",'engine\Volmica.Setup.exe')
    foreach($n in $names){(Get-FileHash -LiteralPath (Join-Path $dir $n)).Hash}
    foreach($n in Get-CommonFiles){(Get-FileHash -LiteralPath (Join-Path "$dir\volmica-payload" $n)).Hash}
}
function Assert-Unsigned([string]$File){
    $inputFile=[IO.File]::OpenRead($File)
    try{
        $reader=[Reflection.PortableExecutable.PEReader]::new($inputFile)
        try{
            $data=$reader.PEHeaders.PEHeader.CertificateTableDirectory
            if($data.Size -ne 0 -or $data.RelativeVirtualAddress -ne 0){throw '签名状态变化，须重新核对说明和候选包'}
        }finally{$reader.Dispose()}
    }finally{$inputFile.Dispose()}
}
function Invoke-Layer([string]$Name,[scriptblock]$Step){
    "BEGIN $Name"
    $summary.tests[$Name]='blocked'
    & $Step 2>&1 | Tee-Object -FilePath "$work\$Name.log"
    $summary.tests[$Name]='passed'
    "PASS $Name"
}
Push-Location -LiteralPath $work
try{
    $candidate=Resolve-Candidate $dir $ExpectedVersion $Architecture
    Assert-Portable $candidate
    $inputSet=@(Get-Inputs)
    $main=Join-Path $candidate.Payload 'Volmica.exe'
    $summary.program=(Get-FileHash -LiteralPath $main).Hash
    $summary.portable=$inputSet[0]
    $summary.setup=$inputSet[1]
    $summary.engine=$inputSet[2]
    $runtime=Get-RuntimeDigest $bin Volmica.exe
    if((Get-RuntimeDigest $candidate.Payload Volmica.exe) -cne $runtime){throw '测试与候选程序不一致'}
    if($InjectFailure){Invoke-Layer 'injected' {throw '注入的验收失败，不得继续'}}
    Invoke-Layer 'identity' {
        foreach($file in @($main,$candidate.Setup,"$dir\engine\Volmica.Setup.exe")){
            Assert-Unsigned $file
            "Unsigned PE "+(Split-Path $file -Leaf)
        }
        foreach($file in @('README.md','Docs\index.html','Docs\Guide.template.html','SpaceManager\UI\SettingsView.cs')){
            if(!(Select-String -LiteralPath (Join-Path $src $file) -Pattern '未签名|未进行数字签名' -Quiet)){throw '缺少未签名提示'}
        }
        if(!(Select-String -LiteralPath "$dir\volmica-payload\使用说明.html" -SimpleMatch '未签名' -Quiet)){throw '离线说明缺少签名提示'}
        if(!(Select-String -LiteralPath "$dir\volmica-payload\LICENSE.txt" -SimpleMatch 'PolyForm Noncommercial' -Quiet)){throw '缺少项目许可'}
    }
    if($Layer -in 'Headless','Local'){
        foreach($suite in 'map-data-only','reliability-only','compatibility-only','performance-only','recovery-only','index','index-speed'){
            Invoke-Layer $suite {
                & "$bin\SpaceManager.Tests.exe" $suite
                if($LASTEXITCODE){throw "无窗口回归失败 $suite"}
            }
            if(!(Select-String -LiteralPath "$work\$suite.log" -Pattern '^PASS=[1-9][0-9]*\s+FAIL=0$' -Quiet)){throw '缺失通过记录'}
        }
    }
    if($Layer -in 'Local','Packages'){
        Invoke-Layer 'distribution' {
            & "$PSScriptRoot\Distribution.ps1" -Artifacts $dir -ExpectedVersion $ExpectedVersion -DotNet $DotNet -SevenZip $SevenZip -MakeNSIS $MakeNSIS -OfflineSource $OfflineSource -OutFolder "$work\rebuild"
        }
        Invoke-Layer 'deployment' {
            & "$PSScriptRoot\PackageChecks.ps1" -SevenZip $SevenZip -Artifacts $dir -ExpectedVersion $ExpectedVersion -InstallerBaselines $InstallerBaselines
        }
    }
    if($Layer -in 'Migration','Local'){
        Invoke-Layer 'wrong-package' {
            & "$PSScriptRoot\ArtifactCases.ps1" -Artifacts $dir -ExpectedVersion $ExpectedVersion -Baselines $Baselines
        }
        Invoke-Layer 'upgrade' {
            foreach($row in Get-Content -LiteralPath "$src\Deployment\Baselines.txt"){
                $v=($row -split ' ')[0]
                & "$PSScriptRoot\Upgrade.ps1" -DotNet $DotNet -Older (Join-Path $Baselines $v) -BaselineVersion $v -Current $candidate.Payload -ExpectedVersion $ExpectedVersion -ExpectedRuntime $runtime
            }
        }
    }
    if($Layer -in 'IsolatedUI','Local'){
        Invoke-Layer 'isolated' {
            & $Python -I -B -X utf8 "$PSScriptRoot\Isolated\run.py" $DotNet $candidate.Payload $ExpectedVersion startup nav empty rapid diagnostics refresh cancel search backup exit accelerate cache stress direct extra paper busyexit busycancel applist burst preference prefowner
            if($LASTEXITCODE){throw '隔离窗口站验证失败，禁止转至交互桌面'}
        }
    }
    if((Get-Inputs) -join ',' -cne ($inputSet -join ',')){throw '验收期间产物有变动，请保留现场后重建'}
    $summary.result='passed-local-scope-only'
}finally{
    Pop-Location
    $summary|ConvertTo-Json -Depth 5|Set-Content -LiteralPath "$work\result.json" -Encoding utf8
}
'本层通过。未执行真实安装、实机桌面验证、签名或发布。'
