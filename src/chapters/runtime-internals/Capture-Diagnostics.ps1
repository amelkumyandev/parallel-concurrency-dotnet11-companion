[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [string] $DotnetHost = 'dotnet',
    [string] $ToolDirectory,
    [switch] $TraceAndDump,
    [ValidateSet('pool-blocking', 'pool-await', 'scheduler-blocking', 'scheduler-await', 'async-cycle', 'async-one-way', 'collection-blocking', 'collection-reordered')]
    [string[]] $Mode = @('pool-blocking', 'pool-await', 'scheduler-blocking', 'scheduler-await', 'async-cycle', 'async-one-way', 'collection-blocking', 'collection-reordered')
)

$ErrorActionPreference = 'Stop'
$dotnet = (Get-Command $DotnetHost -CommandType Application).Source
function Resolve-DiagnosticTool([string] $Name) {
    $command = if ($ToolDirectory) { Join-Path $ToolDirectory "$Name.exe" } else { $Name }
    (Get-Command $command -CommandType Application).Source
}
$lab = Join-Path $PSScriptRoot 'bin/Release/net11.0/RuntimeInternals.dll'
if (!(Test-Path -LiteralPath $lab)) { throw 'Build RuntimeInternals.csproj in Release first.' }

if ($TraceAndDump) {
    $trace = Resolve-DiagnosticTool 'dotnet-trace'
    $dump = Resolve-DiagnosticTool 'dotnet-dump'
    $reader = Join-Path $PSScriptRoot '../runtime-trace-reader/bin/Release/net11.0/RuntimeTraceReader.dll'
    if (!(Test-Path -LiteralPath $reader)) { throw 'Build RuntimeTraceReader.csproj in Release first.' }
} else {
    $counters = Resolve-DiagnosticTool 'dotnet-counters'
    $stack = Resolve-DiagnosticTool 'dotnet-stack'
}

function Wait-LabMarker($Target, [string] $Output, [string] $Scenario, [string] $Marker) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $line = Select-String -LiteralPath $Output -Pattern "^$Marker pid=$($Target.Id) mode=$scenario(?: |$)" -ErrorAction SilentlyContinue
        if ($line) { return $line.Line }
        if ($Target.HasExited -or [DateTime]::UtcNow -ge $deadline) {
            throw "Lab $Scenario did not emit $Marker. Inspect $Output."
        }
        Start-Sleep -Milliseconds 100
    } while ($true)
}

$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
$metrics = 'System.Runtime[dotnet.thread_pool.queue.length,dotnet.thread_pool.thread.count,dotnet.thread_pool.work_item.count]'
$providers = 'Microsoft-Windows-DotNETRuntime:0x40000004000:5,Book-Runtime-Internals:0xFFFFFFFFFFFFFFFF:4'

foreach ($scenario in $Mode) {
    $capture = Join-Path $outputRoot $scenario
    New-Item -ItemType Directory -Path $capture | Out-Null
    $release = Join-Path $capture 'release.signal'
    $stdout = Join-Path $capture 'lab.txt'
    $stderr = Join-Path $capture 'lab.stderr.txt'
    $arguments = @(('"{0}"' -f $lab), $scenario, '--observe', ('"{0}"' -f $release))
    if ($TraceAndDump) { $arguments += '--trace-start' }
    $target = Start-Process -FilePath $dotnet -ArgumentList $arguments `
        -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru -WindowStyle Hidden
    $collector = $null
    try {
        if ($TraceAndDump) {
            Wait-LabMarker $target $stdout $scenario 'ATTACH'
            $nettrace = Join-Path $capture 'waits.nettrace'
            $dumpPath = Join-Path $capture 'ready.dmp'
            $traceArguments = @('collect', '--process-id', $target.Id, '--providers', $providers,
                '--buffersize', '32', '--duration', '00:01:00', '--output', ('"{0}"' -f $nettrace))
            $collector = Start-Process -FilePath $trace -ArgumentList $traceArguments `
                -RedirectStandardOutput (Join-Path $capture 'trace-collect.txt') `
                -RedirectStandardError (Join-Path $capture 'trace.stderr.txt') -PassThru -WindowStyle Hidden
            Wait-LabMarker $target $stdout $scenario 'READY'
            & $dump collect --process-id $target.Id --type Heap --output $dumpPath > (Join-Path $capture 'dump-collect.txt')
            if ($LASTEXITCODE) { throw "dotnet-dump collect failed for $scenario." }
        } else {
            Wait-LabMarker $target $stdout $scenario 'READY'
            & $counters collect --process-id $target.Id --refresh-interval 1 --duration 00:00:06 `
                --counters $metrics --format csv --output (Join-Path $capture 'counters.csv')
            if ($LASTEXITCODE) { throw "dotnet-counters failed for $scenario." }
            & $stack report --process-id $target.Id > (Join-Path $capture 'stack.txt')
            if ($LASTEXITCODE) { throw "dotnet-stack failed for $scenario." }

            $counts = Import-Csv -LiteralPath (Join-Path $capture 'counters.csv')
            if (@($counts).Count -lt 6) { throw "Too few counters samples for $scenario." }
            if (!(Select-String -LiteralPath (Join-Path $capture 'stack.txt') -Pattern '^Thread ' -Quiet)) {
                throw "The stack report for $scenario contained no managed thread headers."
            }
        }
    }
    finally {
        if (!$target.HasExited) { New-Item -ItemType File -Path $release | Out-Null }
        if (!$target.WaitForExit(15000)) { throw "The lab $scenario did not exit after release." }
    }
    if ($target.ExitCode) { throw "Lab $scenario failed with exit code $($target.ExitCode). Inspect $stderr." }
    if ($TraceAndDump) {
        if (!$collector.WaitForExit(15000) -or $collector.ExitCode) { throw "dotnet-trace failed for $scenario." }
        $traceReport = Join-Path $capture 'wait-events.txt'
        & $dotnet $reader $nettrace > $traceReport
        if ($LASTEXITCODE) { throw "The trace reader failed for $scenario." }
        foreach ($phase in 'scenario.begin', 'observer.release', 'scenario.checked') {
            if (!(Select-String -LiteralPath $traceReport -SimpleMatch $phase -Quiet)) {
                throw "The trace for $scenario missed $phase."
            }
        }

        $dumpReport = Join-Path $capture 'dump-analysis.txt'
        & $dump analyze $dumpPath -c 'clrthreads' -c 'syncblk' -c 'clrstack -all' `
            -c 'dumpasync --type FinishAfterAsync --fields' -c 'exit' > $dumpReport
        if ($LASTEXITCODE -or !(Select-String -LiteralPath $dumpReport -Pattern 'ManagedThreadId|DBG.*ID|MonitorHeld' -Quiet)) {
            throw "dotnet-dump analyze did not produce a managed report for $scenario."
        }
    }
    Get-Content -LiteralPath $stdout | Where-Object { $_ -notmatch '^(?:ATTACH|READY) pid=' }
}
