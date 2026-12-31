param([string]$Destination='')
# 源码归档白名单。禁止用户数据、编译输出、测试运行目录和链接。
$ErrorActionPreference='Stop'
Set-StrictMode -Version 3
$root=(Resolve-Path -LiteralPath $PSScriptRoot).Path
. (Join-Path $root 'Deployment\Artifacts.ps1')
$version=([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Encoding utf8 -Raw)).Project.PropertyGroup.Version
if (!$Destination) {$Destination=Join-Path $root ("dist\Volmica-"+$version+"-源码.zip")}
if(Test-Path -LiteralPath $Destination){throw "目标已存在，请换一个新路径。"}
$folder=Split-Path -Parent ([IO.Path]::GetFullPath($Destination))
if(!(Test-Path -LiteralPath $folder)){New-Item -ItemType Directory -Path $folder|Out-Null}
$files=[Collections.Generic.List[object]]::new()
function Add-ProjectInput {
    param([string]$Directory,[bool]$Top=$false)
    foreach($child in Get-ChildItem -LiteralPath $Directory -Force){
        # 独立工作树的 .git 是指向管理目录的文件。离线说明由构建脚本重新生成。
        if($Top -and ($child.Name -in '.git','使用说明.html' -or $child.Extension -eq '.log')){continue}
        if($child.PSIsContainer -and $Directory -eq (Join-Path $root 'Native') -and $child.Name -eq 'target'){continue}
        if ($child.PSIsContainer){
            if($child.Name -in 'dist','bin','obj','.git','.vs','.idea'){continue}
            if($Top -and $child.Name -notin 'Docs','Tests','Evaluation','ThirdParty','SpaceManager','Deployment','Native'){throw "未知顶层目录 $($child.Name)"}
            if($child.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "不跟随链接 $($child.Name)"}
            Add-ProjectInput $child.FullName
        }else{
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "未知链接 $($child.Name)"}
            $rel=[IO.Path]::GetRelativePath($root,$child.FullName).Replace('\','/')
            if($rel -ceq 'global.json' -or $rel -cin 'Native/Cargo.toml','Native/Cargo.lock' -or $rel -cmatch '^Native/src/[a-z_]+\.rs$'){
                $files.Add($child)
                continue
            }
            if($child.Name -notin '.gitignore','.gitattributes','.editorconfig','packages.lock.json','NuGet.Config','Guide.template.html','index.html','browser-lab.mjs','station.py','run.py' -and
                $child.Extension -notin '.cs','.csproj','.xaml','.md','.props','.ps1','.manifest','.nsi','.ico','.png','.webp','.svg','.txt','.config'){
                throw "非法源文件类型 $($child.Name)"
            }
            if($child.Extension -eq '.txt'){
                $textFile=[IO.Path]::GetRelativePath($root,$child.FullName).Replace('\','/')
                if($textFile -notin @('LICENSE.txt','Deployment/Baselines.txt','Deployment/LegacyPayloads.txt',
                    'Tests/PairedProbe.txt','Tests/UpgradeProbe.txt','ThirdParty/Apache-2.0.txt','ThirdParty/MIT-dotnet.txt',
                    'ThirdParty/NSIS.txt','ThirdParty/SQLite.txt','ThirdParty/VirtualizingWrapPanel-MIT.txt','ThirdParty/关于第三方组件.txt')){
                    throw '发现未列入清单的文本文件，请将日志等私人文件放在源码目录之外。'
                }
            }
            if($child.Extension -eq '.py' -and $child.DirectoryName -ne (Join-Path $root 'Tests\Isolated')){throw '只允许隔离测试脚本'}
            if($child.Extension -eq '.webp' -and $child.DirectoryName -ne (Join-Path $root 'Docs\images')){throw '预览图只限 Docs/images'}
            if($child.Extension -eq '.svg'  -and $child.Name -notin 'pnpm.svg','huggingface.svg','puppeteer.svg'){throw '未列入清单的标志'}
            if($child.Extension -in '.png','.ico','.svg' -and $child.Directory.Name -ne 'Assets'){throw '图片只限程序 Assets'}
            $files.Add($child)
        }
    }
}
Add-ProjectInput $root $true
$paths=@($files | ForEach-Object {[IO.Path]::GetRelativePath($root,$_.FullName)})
New-VolmicaArchive $root $paths $Destination
$zip=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($Destination))
try{
    if($files.Count -ne $zip.Entries.Count){throw '文件数不一致'}
    foreach($entry in $zip.Entries){
        $st=$entry.Open()
        try{$sha=(Get-FileHash -InputStream $st -Algorithm SHA256).Hash}finally{$st.Dispose()}
        if($sha -ne (Get-FileHash -LiteralPath (Join-Path $root $entry.FullName)).Hash){throw "文件不符 $($entry.FullName)"}
    }
}finally{$zip.Dispose()}
"源码 $version 共 $($files.Count) 个文件，压缩归档与工作树逐项相符。"
(Get-FileHash -LiteralPath $Destination -Algorithm SHA256).Hash
