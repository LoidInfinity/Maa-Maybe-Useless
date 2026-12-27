#requires -Version 7
param([string]$LocalStore="$PSScriptRoot/local/mmu/preview/local-plugins",
      [string]$ExternalDir="$PSScriptRoot/../../externals",
      [string[]]$Versions=@('6.23.5','6.23.4','6.23.3'),
      [string[]]$Scenarios=@('both','stronghold','training','protocolrank','deeprecognition','all','damaged','unsupported','broken-runtime'))
$ErrorActionPreference='Stop'
$test="$PSScriptRoot/../SharedGui/Tests"
dotnet build "$test/Runtime.csproj" -c Release -v:q
if ($LASTEXITCODE){throw 'Build failed'}
foreach($v in $Versions) {
    foreach($scenario in $Scenarios) {
        $id=[guid]::NewGuid().ToString()
        $root=[IO.Path]::GetFullPath("$PSScriptRoot/local/tests")
        $work=New-Item -Path (Join-Path $root $id) -ItemType Directory
        Copy-Item "$test/bin/Release/net10.0-windows/Runtime.*" $work
        dotnet "$work/Runtime.dll" $LocalStore $ExternalDir $v $scenario
        if($LASTEXITCODE){throw "Runtime failure: $v $scenario"}
        # Keep failed cases for inspection. Successful cases include a full
        # copy of the local inference runtime and can be discarded.
        $resolved=(Resolve-Path -LiteralPath $work.FullName).ProviderPath
        if($resolved -ne (Join-Path $root $id)){throw "Unexpected test directory"}
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
