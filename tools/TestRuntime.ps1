#requires -Version 7
param([string]$LocalStore="$PSScriptRoot/local/mmu/preview/local-plugins",
      [string]$ExternalDir="$PSScriptRoot/../../externals",
      [string[]]$Versions=@('6.23.5','6.23.4','6.23.3'),
      [string[]]$Scenarios=@('both','stronghold','training','deeprecognition','all','damaged','unsupported','broken-runtime'))
$ErrorActionPreference='Stop'
$test="$PSScriptRoot/../SharedGui/Tests"
dotnet build "$test/Runtime.csproj" -c Release -v:q
if ($LASTEXITCODE){throw 'Build failed'}
foreach($v in $Versions) {
    foreach($scenario in $Scenarios) {
        $work=New-Item -Path "$PSScriptRoot/local/tests/$([guid]::NewGuid())" -ItemType Directory -Force
        Copy-Item "$test/bin/Release/net10.0-windows/Runtime.*" $work
        dotnet "$work/Runtime.dll" $LocalStore $ExternalDir $v $scenario
        if($LASTEXITCODE){throw "Runtime failure: $v $scenario"}
    }
}
