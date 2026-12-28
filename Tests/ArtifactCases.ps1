param(
    [Parameter(Mandatory)][string]$Artifacts,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [Parameter(Mandatory)][string]$Baselines,
    [string]$Architecture='win-x64'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
. "$PSScriptRoot\..\Deployment\Artifacts.ps1"
function Assert-Rejected([string]$Name,[scriptblock]$Case,[string]$Reason){
    try{& $Case | Out-Null}
    catch{
        if($_.Exception.Message -notlike "*$Reason*"){throw}
        "PASS D01 拒绝 $Name"
        return
    }
    throw "未阻止 $Name"
}
$actual=Resolve-Candidate $Artifacts $ExpectedVersion $Architecture
Assert-Portable $actual
$root=Join-Path (Split-Path $actual.Root -Parent) ('negative-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$old=Join-Path $Baselines '1.2.0-ui.preview.23'
$null=Resolve-Baseline $old '1.2.0-ui.preview.23' $Architecture
Copy-Item -LiteralPath $old -Destination "$root\volmica-payload" -Recurse
$target=Join-Path $root $ExpectedVersion
New-Item -ItemType Directory -Path $target | Out-Null
Copy-Item -LiteralPath $actual.Payload -Destination "$target\volmica-payload" -Recurse
Copy-Item -LiteralPath $actual.Archive,$actual.Setup -Destination $target
$selected=Resolve-Candidate $target $ExpectedVersion $Architecture
Assert-Portable $selected
if($selected.Payload -cne "$target\volmica-payload"){throw '新旧目录选错'}
'PASS D01 两版共存'
Assert-Rejected '从父目录回退' {Resolve-Candidate $root $ExpectedVersion $Architecture} '目标产品或版本不符'
Assert-Rejected '旧程序冒充目标' {Resolve-Candidate $old $ExpectedVersion $Architecture -PayloadOnly} '目标产品或版本不符'
Assert-Rejected '错误架构' {Resolve-Candidate $target $ExpectedVersion win-arm64} '不支持'
Assert-Rejected '旧版基线标错' {Resolve-Baseline "$Baselines\1.2.0" '1.1.0' $Architecture} '目标产品或版本不符'
Assert-Rejected '旧名称与新程序混用' {Resolve-Baseline $old '1.2.0' $Architecture} '分发清单不匹配'
$copy="$root\volmica-payload"
[IO.File]::AppendAllText("$copy\System.Memory.dll",'stale')
Assert-Rejected '基线依赖被替换' {Resolve-Baseline $copy '1.2.0-ui.preview.23' $Architecture} '指纹'
[IO.File]::AppendAllText("$target\volmica-payload\System.Memory.dll",'mismatch')
Assert-Rejected '同版错包' {Assert-Portable $selected} '便携包不符'
Copy-Item -LiteralPath "$old\Volmica.exe" -Destination $selected.Setup -Force
Assert-Rejected '错版文件冒充安装包' {Resolve-Candidate $target $ExpectedVersion $Architecture} '目标产品或版本不符'
Copy-Item -LiteralPath "$target\volmica-payload\Volmica.exe" -Destination $selected.Setup -Force
Assert-Rejected '同版程序冒充安装器' {Resolve-Candidate $target $ExpectedVersion $Architecture} '架构不符'
[IO.File]::WriteAllText("$target\volmica-payload\portable.mode",'marker')
Assert-Rejected '安装目录混入便携标记' {Resolve-Candidate $target $ExpectedVersion $Architecture} '分发清单不匹配'
