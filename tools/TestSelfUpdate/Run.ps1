#requires -Version 7
# Uses two offline WPF stubs. The user installation and GitHub are not involved.
param([switch]$SelfContained)
$ErrorActionPreference='Stop'
$bin=Join-Path $PSScriptRoot $(if($SelfContained){'bin/standalone'}else{'bin/isolated'})
$flags=@()
if($SelfContained){
    $flags=@('-p:SelfContained=true','-p:EnableCompressionInSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true')
}
foreach($version in '0.2.0','0.2.1') {
    dotnet publish "$PSScriptRoot/TestSelfUpdate.csproj" -c Release "-p:Version=$version" @flags -o "$bin/$version" -v:q
    if($LASTEXITCODE){throw "Failed to publish test version $version"}
}
& "$bin/0.2.0/MMU.exe" verify "$bin/0.2.1/MMU.exe"
if($LASTEXITCODE){throw "Test failed"}
