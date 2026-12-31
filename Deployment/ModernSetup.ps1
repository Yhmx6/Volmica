# PowerShell 7 · 从同一次自包含发布生成安装器。只包含列明的文件。
param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$MakeNSIS,
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(?:-rc\.[1-9]\d*)?$')][string]$Version,
    [Parameter(Mandatory)][string[]]$Files,
    [string]$FrameworkReferences,
    [string]$VerifiedLocalPredecessor
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
. (Join-Path $PSScriptRoot 'Artifacts.ps1')
$root=Split-Path -Parent $PSScriptRoot
$setup=Join-Path $Out "Volmica-$Version-win-x64-setup.exe"
$include=Join-Path $Out 'files.nsh'
$engine=Join-Path $Out 'engine\Volmica.Setup.exe'
foreach($path in @($Out,$Payload,$MakeNSIS)){
    Assert-OrdinaryPath $path
    if(![IO.Path]::IsPathFullyQualified($path) -or $path.IndexOfAny([char[]]'$"!') -ge 0){throw '请使用无脚本元字符的绝对构建路径。'}
}
if((Test-Path -LiteralPath $setup) -or (Test-Path -LiteralPath $include)){throw '安装包输出目录已用过。'}
$unique=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach($name in $Files){
    if($name -cnotmatch '^(?:[\w.\-]+\\){0,3}[\w.\-]+$' -or $name.Contains('..') -or $name.Length -gt 120 -or
        $name -in @('portable.mode','SpaceManager.install.ini','卸载Volmica.exe') -or !$unique.Add($name)){
        throw "安装清单含异常项 $name"
    }
}
if($Files.Count -gt 1024){throw '安装文件数量超出限制。'}
$compile=@{DotNet=$DotNet;Payload=$Payload;Version=$Version;Out=$Out;ModernFiles=$Files;
    FrameworkReferences=$FrameworkReferences;VerifiedLocalPredecessor=$VerifiedLocalPredecessor}
& (Join-Path $PSScriptRoot 'Compile.ps1') @compile
Assert-OrdinaryPath $engine
$commands=[Collections.Generic.List[string]]::new()
$current=$null
foreach($name in ($Files | Sort-Object @{Expression={[IO.Path]::GetDirectoryName($_)}},@{Expression={$_}})){
    $dir=[IO.Path]::GetDirectoryName($name)
    if($null -eq $current -or $current -cne $dir){
        $target=if($dir){"\$dir"}else{''}
        $commands.Add('SetOutPath "$PLUGINSDIR\content'+$target+'"')
        $commands.Add('IfErrors unpackFailed')
        $current=$dir
    }
    $commands.Add('File "'+(Join-Path $Payload $name)+'"')
    $commands.Add('IfErrors unpackFailed')
}
[IO.File]::WriteAllLines($include,$commands,[Text.UTF8Encoding]::new($false))
Push-Location -LiteralPath $root
try{
    & $MakeNSIS '/INPUTCHARSET' 'UTF8' '/OUTPUTCHARSET' 'UTF8' '/V3' "/DENGINE=$engine" "/DVERSION=$Version" "/DMODERN_FILES=$include" "/DOUTPUT_EXE=$setup" 'Installer.nsi'
    if($LASTEXITCODE){throw 'NSIS 安装器编译失败。'}
}finally{Pop-Location}
Assert-Image $setup $Version 'Volmica' 'nsis-x86'
Get-FileHash -LiteralPath $setup
