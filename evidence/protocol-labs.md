# Protocol demonstrations

The [protocol examples project](../src/chapters/protocol-labs/ProtocolLabs.csproj) checks the worked examples for work and span, channel outcomes, streaming frame parsing, admission shutdown, and destination fencing.

Run from the repository root using a .NET 11 SDK.

```powershell
dotnet run --project src/chapters/protocol-labs/ProtocolLabs.csproj -c Release
```

The Release build used SDK 11.0.101, runtime 11.0.1, and C# 15 on Windows x64. It completed with zero warnings and zero errors when warnings were treated as errors. Five repeat executions produced identical passing results.

| Chapter | Verified fixture result |
| --- | --- |
| 2 | Three topologically ordered vertices produced work 6, span 4, and a two-processor lower bound of 4 |
| 23 | A full channel declined the immediate attempt in wait mode. In drop-write mode, TryWrite returned true and the drop callback identified the new item |
| 24 | The reader retained a split header and payload until both were available. One final read delivered the completed frame and a second coalesced frame with the expected bytes |
| 27 and 28 | A gated stale admission entered the deliberately broken stopped model. Validating the state at commit prevented the same transition |
| 33 | The in-memory destination applied two unique effects, declined redelivery of the first request, and rejected a stale fencing value |

The destination example models serialized state transitions in memory. A deployed version requires a durable transaction and a destination that verifies the fencing token. The pipe and channel fixtures check specific inputs and dispositions. Benchmark, failure-injection, and compatibility scopes beyond those cases are described in the corresponding chapters.
