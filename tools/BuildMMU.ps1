#requires -Version 7
<#
.SYNOPSIS
Build MMU's bridge and plugins from source, then create a fresh API 1 catalog.
.DESCRIPTION
InputRoot contains the official x64 v<version>/MAA.dll and externals/ for each host.
ExternalDir can point to a shared set of MAA dependencies. CoreRoot, if provided,
contains <version>/MaaCore.dll built by DeepNative.py for each host.

OnlineLayout writes the online catalog and archives to Output, without an installer.
Otherwise Output/local-plugins is an offline store for the local preview of MMU.
Use a new output directory for each build. PackOnly reuses the compiled Stage.
.EXAMPLE
./tools/BuildMMU.ps1 -InputRoot D:/maa -Output D:/stage/catalog -OnlineLayout
#>
[CmdletBinding()]
param(
    [string]$InputRoot="$PSScriptRoot/../official",
    [string]$ExternalDir,
    [string]$CoreRoot,
    [string]$RankArchives,
    [string]$CecilPath='C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\Microsoft\AppCAT\Mono.Cecil.dll',
    [string]$Stage="$PSScriptRoot/local/mmu/bin",
    [string]$Output="$PSScriptRoot/local/mmu/preview",
    [string[]]$Versions,
    [switch]$BuildModulesOnly,
    [switch]$PackOnly,
    [switch]$CatalogOnly,
    [switch]$OnlineLayout
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$Stage=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Stage)
$Output=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$manifest=Get-Content -LiteralPath "$root/manifest.json" -Raw | ConvertFrom-Json
$hosts=$manifest.Hosts
$training=Get-Content -LiteralPath "$root/tools/training.json" -Raw | ConvertFrom-Json
if (!$Versions) { $Versions=$hosts.Version }
if ($PackOnly -and $BuildModulesOnly) { throw 'Cannot combine PackOnly and BuildModulesOnly' }
if (!$PackOnly) {
    $CecilPath=(Resolve-Path -LiteralPath $CecilPath).Path
    foreach ($version in $Versions) {
        $spec=$hosts | Where-Object Version -eq $version
        if (!$spec) { throw "Unsupported host $version" }
        $official=(Resolve-Path -LiteralPath "$InputRoot/v$version").Path
        $src="$official/MAA.dll"
        if ((Get-FileHash -LiteralPath $src).Hash -ne $spec.StockGui) { throw "Expected official v$version MAA.dll" }
        $deps=if ($ExternalDir) { $ExternalDir } else { "$official/externals" }
        $deps=(Resolve-Path -LiteralPath $deps).Path
        $dir=New-Item -ItemType Directory -Path "$Stage/$version" -Force
        foreach ($project in 'SharedGui','Stronghold','TrainingPlanner','DeepRecognition','ProtocolRank') {
            $moduleVersion=switch ($project) {
                'Stronghold' { $manifest.Version }
                'TrainingPlanner' { $training.Version }
                'ProtocolRank' { (Get-Content -LiteralPath "$PSScriptRoot/protocolrank.json" -Raw -Encoding utf8 | ConvertFrom-Json).Version }
                default { '1.0.0' }
            }
            dotnet build "$root/$project/$project.csproj" -c Release --artifacts-path "$dir/build" -o "$dir/$project" `
                "-p:MaaPath=$src" "-p:ExternalDir=$deps" "-p:Version=$moduleVersion" `
                -p:IncludeSourceRevisionInInformationalVersion=false --no-incremental -v:q
            if ($LASTEXITCODE) { throw "$project build failed for $version" }
        }
        & "$root/SharedGui/Patch.ps1" -Source $src -Bridge "$dir/SharedGui/Maybe.Bridge.dll" -Output "$dir/MAA.dll" -CecilPath $CecilPath
        if (!$BuildModulesOnly) {
            $core=if ($CoreRoot) { "$CoreRoot/$version/MaaCore.dll" } else {
                $suffix=if ($version.StartsWith('6.23.')) { $version.Split('.')[-1] } else { $version.Replace('.','') }
                "$PSScriptRoot/local/deep/src$suffix/build/bin/Release/MaaCore.dll"
            }
            if (!(Test-Path -LiteralPath $core -PathType Leaf)) { throw "Run DeepNative.py for v$version or specify CoreRoot. Missing $core" }
            Copy-Item -LiteralPath $core -Destination "$dir/MaaCore.dll"
        }
    }
}
if ($BuildModulesOnly) { return }
foreach ($version in $Versions) {
    if ($version -notin $hosts.Version) { throw "Unsupported host $version" }
    $gui=[Reflection.AssemblyName]::GetAssemblyName("$Stage/$version/MAA.dll")
    if ($gui.Name -cne 'MAA' -or $gui.Version.ToString(3) -ne $version) { throw "GUI mismatch for $version" }
}
$catalogArgs=if ($OnlineLayout) { $Output,$Stage,'--online-layout' } else { "$Output/local-plugins",$Stage }
if ($RankArchives) { $catalogArgs+=@('--rank-archives',$RankArchives) }
python -B -X utf8 "$PSScriptRoot/MMUCatalog.py" bootstrap @catalogArgs --versions @Versions
if ($LASTEXITCODE) { throw 'Catalog packaging failed' }
if ($OnlineLayout -or $CatalogOnly) { return }
dotnet publish "$root/MaybeInstaller/maamaybeuseless.csproj" -c Release -p:LocalPreview=true -o $Output -v:q
if ($LASTEXITCODE) { throw 'Preview publish failed' }
Copy-Item -LiteralPath "$root/LICENSE" -Destination "$Output/LICENSE"
Copy-Item -LiteralPath "$root/MaybeInstaller/本地预览说明.txt" -Destination "$Output/使用说明.txt"
Copy-Item -LiteralPath "$root/ProtocolRank/README.md" -Destination "$Output/卫戍协议规程等级.md"
