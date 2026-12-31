# PowerShell 7. 一次只解析一个明确版本的目录，不扫描或回退到其他 dist。
function Get-ReleaseFiles([string]$Exe='Volmica.exe') {
    @($Exe,"$Exe.config",'Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.e_sqlite3.dll',
      'e_sqlite3.dll','System.Buffers.dll','System.Memory.dll','System.Numerics.Vectors.dll',
      'System.Runtime.CompilerServices.Unsafe.dll','VirtualizingWrapPanel.dll')
}
function Get-NoticeFiles {
    @('关于第三方组件.txt','Apache-2.0.txt','MIT-dotnet.txt','NSIS.txt','SQLite.txt','VirtualizingWrapPanel-MIT.txt')
}
function Get-CommonFiles([string]$Exe='Volmica.exe') {
    Get-ReleaseFiles $Exe
    '使用说明.html'
    if($Exe -eq 'Volmica.exe'){'LICENSE.txt'}
    foreach($n in Get-NoticeFiles){"ThirdParty\$n"}
}
function Assert-OrdinaryPath([string]$Path) {
    $f=Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    while($null -ne $f){
        if($f.Attributes -band [IO.FileAttributes]::ReparsePoint){throw '拒绝链接或重定向的分发路径'}
        if($f -is [IO.DirectoryInfo]){$f=$f.Parent}else{$f=$f.Directory}
    }
}
function Assert-FileList([string]$Root,[string[]]$Names) {
    Assert-OrdinaryPath $Root
    $actual=@(Get-ChildItem -LiteralPath $Root -Recurse -File -Force | ForEach-Object {
        Assert-OrdinaryPath $_.FullName
        [IO.Path]::GetRelativePath($Root,$_.FullName)
    })
    if($actual.Count -ne $Names.Count -or @($actual | Where-Object {$_ -cnotin $Names}).Count){throw '分发清单不匹配'}
    foreach($dir in Get-ChildItem -LiteralPath $Root -Recurse -Directory -Force){
        Assert-OrdinaryPath $dir.FullName
        $name=[IO.Path]::GetRelativePath($Root,$dir.FullName)+'\'
        if(!($Names | Where-Object {$_.StartsWith($name,[StringComparison]::Ordinal)})){throw '非分发子目录'}
    }
}
# 归档仅使用调用方已核对的清单。固定路径顺序和 ZIP 元数据，不改动源文件日期。
function New-VolmicaArchive([string]$Root,[string[]]$Names,[string]$Destination) {
    Assert-OrdinaryPath $Root
    $output=[IO.Path]::GetFullPath($Destination)
    Assert-OrdinaryPath ([IO.Path]::GetDirectoryName($output))
    $fixed=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [string[]]$order=foreach($item in $Names){
        $path=$item.Replace('\','/')
        if(!$path -or $path -match '(^|/)\.{0,2}(/|$)|:' -or !$seen.Add($path)){
            throw '归档清单包含重复或非法路径。'
        }
        $path
    }
    [Array]::Sort($order,[StringComparer]::Ordinal)
    $zip=[IO.Compression.ZipFile]::Open($output,[IO.Compression.ZipArchiveMode]::Create,[Text.Encoding]::UTF8)
    try{
        foreach($name in $order){
            $source=Join-Path $Root $name
            Assert-OrdinaryPath $source
            $entry=$zip.CreateEntry($name,[IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime=$fixed
            $entry.ExternalAttributes=32
            $inputFile=[IO.File]::OpenRead($source)
            try {
                $stream=$entry.Open()
                try{$inputFile.CopyTo($stream)}finally{$stream.Dispose()}
            }finally{$inputFile.Dispose()}
        }
    }finally{$zip.Dispose()}
}
function Assert-Image([string]$File,[string]$Version,[string]$Product,[string]$Architecture) {
    Assert-OrdinaryPath $File
    $info=[Diagnostics.FileVersionInfo]::GetVersionInfo($File)
    if($info.ProductVersion -cne $Version -or $info.ProductName -cne $Product){throw "目标产品或版本不符，应为 $Product $Version"}
    $s=[IO.BinaryReader]::new([IO.File]::OpenRead($File))
    try{
        if($s.ReadUInt16() -ne 0x5a4d){throw '缺少 PE 头'}
        $s.BaseStream.Position=60
        $s.BaseStream.Position=$s.ReadUInt32()
        if($s.ReadUInt32() -ne 0x4550 -or $s.ReadUInt16() -ne $(if($Architecture -ceq 'win-x64'){0x8664}elseif($Architecture -ceq 'nsis-x86'){0x14c}else{throw '架构不支持'})){
            throw 'PE 架构不符'
        }
    }finally{$s.Dispose()}
}
function Get-RuntimeDigest([string]$Root,[string]$Exe) {
    [string[]]$files=Get-ReleaseFiles $Exe
    [Array]::Sort($files,[StringComparer]::OrdinalIgnoreCase)
    $digests=foreach($name in $files){(Get-FileHash -LiteralPath (Join-Path $Root $name) -Algorithm SHA256).Hash}
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes(($digests -join ''))))
}
function Resolve-Baseline([string]$Root,[string]$Expected,[string]$Architecture){
    $rows=@(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Baselines.txt') | Where-Object {($_ -split ' ')[0] -ceq $Expected})
    if($rows.Count -ne 1){throw '没有已核验的升级基线'}
    $exe=if($Expected.Contains('-ui.preview.')){'Volmica.exe'}else{'SpaceManager.exe'}
    $product=if($exe -eq 'Volmica.exe'){'Volmica'}else{'Windows 空间管理器'}
    $folder=(Resolve-Path -LiteralPath $Root).Path
    Assert-FileList $folder (Get-CommonFiles $exe)
    Assert-Image (Join-Path $folder $exe) $Expected $product $Architecture
    if((Get-RuntimeDigest $folder $exe) -cne ($rows[0] -split ' ')[1]){throw '基线程序或依赖指纹不匹配'}
    [pscustomobject]@{Root=$folder;Exe=$exe;Version=$Expected}
}
function Resolve-Candidate([string]$Artifacts,[string]$Expected,[string]$Architecture,[switch]$PayloadOnly) {
    if($Expected -cnotmatch '^\d+\.\d+\.\d+(?:-(?:ui\.preview|rc)\.[1-9]\d*)?$' -or $Architecture -cne 'win-x64'){throw '不支持的版本或架构'}
    $dir=(Resolve-Path -LiteralPath $Artifacts).Path
    $payload=if($PayloadOnly){$dir}else{Join-Path $dir 'volmica-payload'}
    Assert-FileList $payload (Get-CommonFiles)
    Assert-Image (Join-Path $payload 'Volmica.exe') $Expected 'Volmica' $Architecture
    $prefix=Join-Path $dir "Volmica-$Expected-$Architecture-"
    if(!$PayloadOnly){
        Assert-OrdinaryPath ($prefix+'portable.zip')
        Assert-Image ($prefix+'setup.exe') $Expected 'Volmica' 'nsis-x86'
    }
    [pscustomobject]@{Root=$dir;Payload=$payload;Version=$Expected;Archive=$prefix+'portable.zip';Setup=$prefix+'setup.exe'}
}
function Assert-Portable($Candidate){
    $z=[IO.Compression.ZipFile]::OpenRead($Candidate.Archive)
    try{
        $names=@(Get-CommonFiles)+@('portable.mode')
        $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($e in $z.Entries){
            $n=$e.FullName.Replace('/','\')
            if($n -cnotin $names -or !$seen.Add($n)){throw '便携包存在额外或重复条目'}
            if($n -eq 'portable.mode'){
                if($e.Length -gt 128){throw '便携标记异常'}
                $reader=[IO.StreamReader]::new($e.Open())
                try{if($reader.ReadToEnd().TrimEnd() -cne "Volmica Portable $($Candidate.Version)"){throw '便携标记版本不符'}}finally{$reader.Dispose()}
            }else{
                $file=Join-Path $Candidate.Payload $n
                $s=$e.Open()
                try{
                    if($e.Length -ne (Get-Item -LiteralPath $file).Length -or (Get-FileHash -InputStream $s).Hash -ne (Get-FileHash -LiteralPath $file).Hash){throw "便携包不符 $n"}
                }finally{$s.Dispose()}
            }
        }
        if($seen.Count -ne $names.Count){throw '便携包不完整'}
    }finally{$z.Dispose()}
}

function Expand-CheckedInstaller($Candidate,[string]$SevenZip,[string]$Fresh) {
    if(Test-Path -LiteralPath $Fresh){throw '静态解包目录已存在'}
    $engine=Join-Path $Candidate.Root 'engine\Volmica.Setup.exe'
    Assert-OrdinaryPath $engine
    $folder='$PLUGINSDIR\content'
    $expected=@('$PLUGINSDIR\modern-wizard.bmp','$PLUGINSDIR\nsDialogs.dll','$PLUGINSDIR\System.dll','$PLUGINSDIR\Volmica.Setup.exe',"$folder\卸载Volmica.exe")
    foreach($name in Get-CommonFiles){$expected+="$folder\$name"}
    $listing=& $SevenZip l -slt -sccUTF-8 $Candidate.Setup
    if($LASTEXITCODE -or 'Type = Nsis' -cnotin $listing){throw '不是可识别的 NSIS 安装包'}
    $paths=@($listing | Where-Object {$_.StartsWith('Path = ')} | Select-Object -Skip 1 | ForEach-Object {$_.Substring(7)})
    if($paths.Count -ne $expected.Count -or @($paths|Sort-Object -Unique).Count -ne $paths.Count -or
        @($paths|Where-Object {$_ -cnotin $expected}).Count){throw '安装包清单不匹配'}
    & $SevenZip x -y -bd -sccUTF-8 ('-o'+$Fresh) $Candidate.Setup | Out-Null
    if($LASTEXITCODE){throw '静态解包失败'}
    Assert-FileList $Fresh $expected
    if((Get-FileHash -LiteralPath $engine).Hash -ne (Get-FileHash -LiteralPath (Join-Path $Fresh '$PLUGINSDIR\Volmica.Setup.exe')).Hash){throw '安装辅助程序不符'}
    $content=Join-Path $Fresh $folder
    Assert-Image (Join-Path $content '卸载Volmica.exe') $Candidate.Version 'Volmica' 'nsis-x86'
    $un=Join-Path $content '卸载Volmica.exe'
    $unzip=$Fresh+'-uninstaller'
    if(Test-Path -LiteralPath $unzip){throw '静态卸载目录已存在'}
    $unlist=& $SevenZip l -slt -sccUTF-8 $un
    $unnames=@($unlist|Where-Object {$_.StartsWith('Path = ')}|Select-Object -Skip 1)
    if($LASTEXITCODE -or $unnames.Count -ne 1 -or $unnames[0] -cne 'Path = $PLUGINSDIR\Volmica.Setup.exe'){throw '卸载器内容异常'}
    & $SevenZip x -y -bd -sccUTF-8 ('-o'+$unzip) $un | Out-Null
    if($LASTEXITCODE -or (Get-FileHash -LiteralPath $engine).Hash -ne (Get-FileHash -LiteralPath (Join-Path $unzip '$PLUGINSDIR\Volmica.Setup.exe')).Hash){throw '卸载辅助程序不符'}
    foreach($n in Get-CommonFiles){
        if((Get-FileHash -LiteralPath (Join-Path $Candidate.Payload $n)).Hash -ne
           (Get-FileHash -LiteralPath (Join-Path $content $n)).Hash){throw "安装程序文件不符 $n"}
    }
    return $content
}
