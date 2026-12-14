param(
    [Parameter(Mandatory)][string] $Sdk10,
    [Parameter(Mandatory)][string] $Sdk11,
    [string] $Artifacts = (Join-Path ([IO.Path]::GetTempPath()) ("book-upgrade-" + [Guid]::NewGuid()))
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'UpgradeMatrix.csproj'
$Sdk10 = (Get-Command $Sdk10).Source
$Sdk11 = (Get-Command $Sdk11).Source

function Build-Probe($hostPath, $target, $language, $label) {
    $out = Join-Path $Artifacts $label
    & $hostPath build $project -c Release --nologo -v quiet --artifacts-path $out "-p:MatrixTarget=$target" "-p:LangVersion=$language" | Out-Host
    if ($LASTEXITCODE) { throw "Build failed for $label." }
    Join-Path $out 'bin/UpgradeMatrix/release/UpgradeMatrix.dll'
}

function Run-Probe($label, $hostPath, $assembly) {
    $value = & $hostPath $assembly
    if ($LASTEXITCODE) { throw "Probe failed for $label." }
    "$label | $value"
}

$before = Build-Probe $Sdk10 'net10.0' '14.0' 'sdk10-net10'
$newCompiler = Build-Probe $Sdk11 'net10.0' '14.0' 'sdk11-net10'
$after = Build-Probe $Sdk11 'net11.0' '15.0' 'sdk11-net11'
$savedRoll = [Environment]::GetEnvironmentVariable('DOTNET_ROLL_FORWARD', 'Process')
try {
    [Environment]::SetEnvironmentVariable('DOTNET_ROLL_FORWARD', $null, 'Process')
    Run-Probe 'SDK10 net10 on .NET 10' $Sdk10 $before
    Run-Probe 'SDK11 net10 on .NET 10' $Sdk10 $newCompiler
    [Environment]::SetEnvironmentVariable('DOTNET_ROLL_FORWARD', 'Major', 'Process')
    Run-Probe 'same SDK10 binary on .NET 11' $Sdk11 $before
    [Environment]::SetEnvironmentVariable('DOTNET_ROLL_FORWARD', $null, 'Process')
    Run-Probe 'SDK11 net11 on .NET 11' $Sdk11 $after
}
finally {
    [Environment]::SetEnvironmentVariable('DOTNET_ROLL_FORWARD', $savedRoll, 'Process')
}
