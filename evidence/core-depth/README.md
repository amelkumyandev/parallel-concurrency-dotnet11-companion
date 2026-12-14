# TaskFactory, async state machine, and cancellation fixtures

These fixtures accompany Labs 13.2A, 14.1A, and 15.2A. Extract the companion ZIP and open a terminal in its root. Use a .NET 11 SDK and the Release build. The recorded results use SDK 11.0.101 and runtime 11.0.1 on Windows x64. The generated field names are specific to that compiler build.

~~~powershell
dotnet run --project src/chapters/core-depth -c Release -- factory
dotnet run --project src/chapters/core-depth -c Release -- state-machine
dotnet run --project src/chapters/core-depth -c Release -- cancellation
~~~

- [Factory output](factory.txt) compares manual Start, a configured exclusive scheduler, and Task.Run. Follow the outer Task separately from the inner Task and its unwrapped handle.
- [State machine output](state-machine.txt) prints the generated type and fields. The closed gate forces suspension. The fixture also observes a fault and a cancellation on the returned task.
- [Cancellation output](cancellation.txt) distinguishes linked signals, callback invocation and disposal, and a canceled observer wait. The second CancelAsync result is a check of the tagged implementation. The callback is held behind a bounded gate solely for observation.

The fixture asserts scheduler identity, task states, and results. Platform-specific task IDs or elapsed times are unnecessary for these checks. The lab uses the default Roslyn async lowering. Chapter 14's separate Runtime Async example covers the opt-in comparison.

[Tagged TaskFactory](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/TaskFactory.cs). [Tagged async builder](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Runtime/CompilerServices/AsyncTaskMethodBuilderT.cs). [Tagged cancellation source](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/CancellationTokenSource.cs).

## IL, delegate entry, and CLR thread lifetimes

Use the same SDK and Release configuration. The listing was decoded from the actual companion assembly using reflection and metadata resolution. Branch offsets and generated member names apply to that build. In the CLR trace, managed thread and task IDs can vary.

~~~powershell
dotnet run --project src/chapters/core-depth -c Release -- async-il
dotnet run --project src/chapters/core-depth -c Release -- factory-cancel
dotnet run --project src/chapters/core-depth -c Release -- clr-threads
~~~

- [Full IL listing](async-il.txt) includes TransformAsync, the generated MoveNext, and the catch range. Follow Lab 14.1B for the selected offsets.
- [TaskFactory cancellation trace](factory-cancel.txt) holds dispatch, signals cancellation before and during execution, then compares a matching checkpoint with a normal return. The constructor control supports dequeue on the same manual scheduler. See Lab 13.2B.
- [CLR task and thread trace](clr-threads.txt) shows a dedicated publisher, a concurrent pool delegate and the method that resumes after publication. See Lab 13.1A.

The outputs were recorded with SDK 11.0.101 and .NET 11.0.1 on Windows x64. The manual scheduler and held gates make the relevant order independent of arbitrary delays.
