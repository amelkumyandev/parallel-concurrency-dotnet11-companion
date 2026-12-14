# Reproducible release probes

These are functional assertions for release research. The fixture runs locally without network services, third-party packages, or timing measurements. It has a 20-second watchdog. The async and worker fixtures use task completion and an application lifecycle signal to control ordering.

## Environment

| Configuration | SDK and C# compiler | Shared frameworks actually run |
| --- | --- | --- |
| .NET 10 default | SDK 10.0.401, C# 14.0, Roslyn 5.9.0-1.26423.113 (`e34a38d2ae1fc26406a317517196e55c68ff83ab`) | Microsoft.NETCore.App 10.0.12 and Microsoft.AspNetCore.App 10.0.12 |
| .NET 11 default and opt-in | SDK 11.0.101, C# 15.0, Roslyn 5.12.0-1.26569.104 (`d203efbcc95e6e682202de9bfe890a1bfd20a3f9`) | Microsoft.NETCore.App 11.0.1 and Microsoft.AspNetCore.App 11.0.1 |

The initial probes ran on 11 December 2026. The expanded probes ran on 12 December 2026 on the same Windows x64 host. Release builds used framework-dependent execution and the default runtime tuning, apart from the flagged Runtime Async configuration. The .NET 11 SDK was extracted from Microsoft’s Windows x64 zip after verifying SHA-512 against its release metadata. [.NET 11.0.101 download](https://dotnet.microsoft.com/en-us/download/dotnet/11.0) · [Release metadata](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/11.0/releases.json)

## Observations

All three final builds finished with zero errors and warnings. Each completed five successful runs with identical assertion output for that configuration.

| Assertion | .NET 10 default | .NET 11 default | .NET 11 Runtime Async opt-in |
| --- | --- | --- | --- |
| Zero-capacity wait-mode write remains pending until the reader arrives, then reader receives the item and completion succeeds | Passed | Passed | Passed |
| Directional barrier APIs present and callable | Passed | Passed | Passed |
| Array binds to the span extension member | Passed | Passed | Passed |
| `AsyncLocal` value survives a forced suspension under `ConfigureAwait(false)` | Passed | Passed | Passed |
| `AsyncStateMachineAttribute` on the sampled application method | Present | Present | Absent |
| Exhaustive C# 15 union match and collection constructor arguments | Inapplicable | Passed | Passed |
| `RunAsync` surfaced the worker failure under default `StopHost` | No | Yes | Yes |
| .NET 10 startup finished while the worker’s synchronous prologue was held | Passed | Passed | Passed |
| .NET 10 rendezvous skipped a cancelled writer and delivered the next value | Passed | Passed | Passed |
| .NET 10 `WhenAll` captured a deferred sequence before returning and waited for both children | Passed | Passed | Passed |
| In-box async LINQ pulled one item before the gated selector resumed | Passed | Passed | Passed on final runs |
| Strict `PipeReader` JSON decoded a split document and rejected duplicate identity | Passed | Passed | Passed |
| C# 14 property validation, conditional assignment, instance compound assignment, partial members and modified lambda parameter | Passed | Passed | Passed |
| Async method returned 42 for a completed operand and propagated distinct gated fault and cancellation outcomes | Passed | Passed | Passed |
| One rate-limiter lease held, one queued, third refused and queued lease later acquired | Passed | Passed | Passed |
| C# 15 extension indexer, labeled disposal paths and closed hierarchy switch | Inapplicable | Passed | Passed |
| .NET 11 zero-copy stream alias, union and closed hierarchy JSON, and exact JSON Lines framing | Inapplicable | Passed | Passed |
| .NET 11 SIMD Zip/Unzip, BitArray span constructor and HTTP/2 option configuration | Inapplicable | Passed | Passed |
| .NET 11 child process capture verified separate stdout, stderr and nonzero code 7 | Inapplicable | Passed | Passed |

One initial development run of the extended Runtime Async suite failed the async-LINQ result assertion before the assertion logged the returned values. After adding logging to the assertion message, 20 sequential and 40 concurrent-repeat executions passed. The five final preview runs passed after adding the deferred-join and language checks. This record cannot attribute the first failure to Runtime Async, async LINQ, or the fixture. The application preview remains separate from the stable manuscript examples.

The [C# 15 orchestrator](../../src/projects/snapshots-and-orchestration/Program.cs) also passed after replacing string-valued internal results with a three-case union. An isolated compile with its `ChildFailed` switch arm removed produced `CS8509`. These observations cover function and configuration on the tested host. Hardware throughput, HTTP/2 peer negotiation, Linux and Arm64 behavior, hosted rate-limiting integration and alternate publishing modes require separate tests.

## Reproduce

Run from the extracted companion root in PowerShell. Select both SDK executables by full path. The reference versions are 10.0.401 and 11.0.101. The builds use distinct temporary output directories. On this review host the default executable selected SDK 10 and the .NET 11 lab failed with `NETSDK1045`. Selecting the isolated SDK 11 executable resolved it.

```powershell
$dotnet10 = '<path to the .NET 10.0.401 dotnet.exe>'
$dotnet11 = '<path to the .NET 11.0.101 dotnet.exe>'
& $dotnet10 --version
& $dotnet11 --version
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$project = '.\evidence\release-probes\ReleaseProbes.csproj'
$cases = @(
    @{ Host = $dotnet10; Tfm = 'net10.0'; Preview = 'false' }
    @{ Host = $dotnet11; Tfm = 'net11.0'; Preview = 'false' }
    @{ Host = $dotnet11; Tfm = 'net11.0'; Preview = 'true' }
)

foreach ($case in $cases) {
    $hostExe = $case.Host
    $tfm = $case.Tfm
    $preview = $case.Preview
    $output = Join-Path ([IO.Path]::GetTempPath()) "book-release-probes-$tfm-$preview"
    & $hostExe build $project -c Release "-p:BookProbeFramework=$tfm" `
        "-p:BookProbeRuntimeAsync=$preview" --artifacts-path $output --nologo
    if ($LASTEXITCODE) { throw "Build failed for $tfm/$preview" }
    & $hostExe (Join-Path $output 'bin\ReleaseProbes\release\ReleaseProbes.dll')
    if ($LASTEXITCODE) { throw "Probe failed for $tfm/$preview" }
}
```

## Compiler checks

Run the separately opted-in [memory-safety project](../memory-safety-probe/MemorySafetyProbe.csproj) with the .NET 11.0.101 SDK. Both successful builds return 42. The first reports `MemorySafetyRulesAttribute=True` and the second reports `False`. Then build the intentionally unguarded variants. Under updated rules the compiler produces `CS9362`. With preview pointer syntax alone it produces `CS9363` for the pointer-signature call.

~~~powershell
dotnet run --project evidence/memory-safety-probe -c Release
dotnet run --project evidence/memory-safety-probe -c Release -p:BookUpdatedRules=false
dotnet build evidence/memory-safety-probe -c Release -p:BookUnguardedCall=true
dotnet build evidence/memory-safety-probe -c Release -p:BookUnguardedCall=true -p:BookUpdatedRules=false
~~~

An isolated .NET 11 project with `EnableNETAnalyzers` enabled and `dotnet_diagnostic.CA2027.severity = warning` in `.editorconfig` emitted `CA2027` for the following compile-only control. Keep a running operation's stop policy separate when replacing the pattern with `WaitAsync`.

~~~csharp
static async Task Wait(Task operation)
{
    if (await Task.WhenAny(operation, Task.Delay(TimeSpan.FromSeconds(30))) != operation)
        throw new TimeoutException();
    await operation;
}
~~~

See the [entry point](Program.cs), [common checks](ReleaseChecks.cs), [.NET 11 checks](Net11Checks.cs), and [release analysis](../../research/release-analysis.md).
