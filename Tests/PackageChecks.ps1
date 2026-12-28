param(
    [Parameter(Mandatory)][string]$SevenZip,
    [Parameter(Mandatory)][string]$Artifacts,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [string]$Architecture='win-x64',
    [string]$InstallerBaselines
)
# 不调用安装器、产品、注册表或真实快捷方式。只把实际解包文件送给模拟适配器。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$src=Split-Path -Parent $PSScriptRoot
. "$src\Deployment\Artifacts.ps1"
$c=Resolve-Candidate $Artifacts $ExpectedVersion $Architecture
Assert-Portable $c
$bin=Join-Path $PSScriptRoot 'bin\x64\Release\net48'
if((Get-RuntimeDigest $bin Volmica.exe) -ne (Get-RuntimeDigest $c.Payload Volmica.exe)){throw '本次构建与候选不符'}
$work=Join-Path $src ('dist\package-check-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
Assert-OrdinaryPath $work
$content=Expand-CheckedInstaller $c $SevenZip (Join-Path $work 'static')
$legacy=if($InstallerBaselines){(Resolve-Path -LiteralPath $InstallerBaselines).Path}else{'-'}
Push-Location -LiteralPath $work
try{
    & "$bin\SpaceManager.Tests.exe" deployment-only $content $ExpectedVersion $legacy "$src\Deployment\LegacyPayloads.txt"
    if($LASTEXITCODE){throw '部署模拟失败'}
}finally{Pop-Location}
