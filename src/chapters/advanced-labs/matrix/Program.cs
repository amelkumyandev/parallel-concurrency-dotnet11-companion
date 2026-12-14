using System.Reflection;
using System.Security.Cryptography;

var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
Task<int> suspended = FinishAsync(source.Task);
if (suspended.IsCompleted) throw new InvalidOperationException("The incomplete await was skipped.");
source.SetResult(21);
int value = await suspended;
if (value != 42 || await FinishAsync(Task.FromResult(4)) != 8)
    throw new InvalidOperationException("Async outcome changed.");
MethodInfo stateMachine = typeof(Program).GetNestedTypes(BindingFlags.NonPublic)
    .Where(t => t.Name.Contains("FinishAsync", StringComparison.Ordinal))
    .Single().GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance)!;
byte[] il = stateMachine.GetMethodBody()!.GetILAsByteArray()!;
Console.WriteLine($"{AppContext.TargetFrameworkName} | runtime {Environment.Version} | MoveNext SHA256 {Convert.ToHexString(SHA256.HashData(il))} | pending=42 inline=8");

static async Task<int> FinishAsync(Task<int> input) => (await input.ConfigureAwait(false)) * 2;
