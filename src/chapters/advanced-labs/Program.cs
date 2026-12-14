using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

internal static partial class Labs
{
    private static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["--pool", var profile]) { PoolChild(profile); return 0; }
        if (args is ["--measurement", var order]) { MeasurementChild(order == "scalar"); return 0; }
        if (args is ["--transaction", var db, var phase]) { DeliveryChild(db, phase); return 0; }
        if (args is ["--pipe-child", var role, var release]) { PipeChild(role, release); return 0; }

        Func<CancellationToken, Task>[] labs =
        [
            AdmissionAsync, Greedy, Queueing, WakeAsync, CacheLines, PublicationAsync, ContextAsync, PoolAsync, SocketAsync,
            LocksAsync, SignalsAsync, WaitGraph, SchedulerAsync, PooledAwaitable, CancellationAsync, Partitioning, Scan, Eviction,
            TableGenerationAsync, CasHistory, StackAndSnapshot, Reclamation, ChannelModesAsync, PipelineAsync, Retention, VectorKernel,
            Explore, Model, Measure, DiagnoseAsync, IncidentAsync, Feedback, DeliveryAsync,
            TelemetryAsync, SupervisorsAsync, InferenceAsync, Decision, UpgradeAsync, DescendantAsync
        ];

        int first, last;
        if (args is ["all"]) (first, last) = (1, labs.Length);
        else if (args is [var number] && int.TryParse(number, out first) && first >= 1 && first <= labs.Length) last = first;
        else { Console.Error.WriteLine("Use all or a chapter number from 1 to 39."); return 2; }

        Console.WriteLine($"{RuntimeInformation.OSDescription} | {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}");
        for (int n = first; n <= last; n++)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await labs[n - 1](timeout.Token).WaitAsync(timeout.Token);
            Console.WriteLine($"Chapter {n:00} passed");
        }
        return 0;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static ProcessStartInfo Child(bool redirect, params string[] args)
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing process path.");
        var start = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardOutput = redirect, RedirectStandardError = redirect };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Labs).Assembly.Location);
        foreach (string arg in args) start.ArgumentList.Add(arg);
        return start;
    }

    private static async Task<(int Status, string Output)> ReadChildAsync(ProcessStartInfo start, CancellationToken stop)
    {
        using Process child = Process.Start(start) ?? throw new InvalidOperationException("Could not start child.");
        try
        {
            Task<string> output = child.StandardOutput.ReadToEndAsync(stop);
            Task<string> error = child.StandardError.ReadToEndAsync(stop);
            await child.WaitForExitAsync(stop);
            string stderr = await error;
            Check(stderr.Length == 0, stderr);
            return (child.ExitCode, await output);
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                await child.WaitForExitAsync();
            }
        }
    }
}
