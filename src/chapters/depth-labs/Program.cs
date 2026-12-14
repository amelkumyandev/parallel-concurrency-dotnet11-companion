using System.Reflection;

internal static partial class Labs
{
    private static readonly IReadOnlyDictionary<int, Func<CancellationToken, Task>> Scenarios =
        new Dictionary<int, Func<CancellationToken, Task>>
        {
            [1] = ExecutionAsync, [2] = Run(WorkSpan), [3] = Run(QueueArea),
            [4] = ThreadStatesAsync, [5] = Run(CacheGeometry), [6] = PublicationAsync,
            [7] = AmbientAsync, [9] = SocketAsync, [10] = Run(LockTransfer),
            [11] = SemaphoreAsync, [12] = Run(WaitGraph), [14] = LoweringAsync,
            [15] = StreamLifetimeAsync, [16] = Run(Partitions), [17] = Run(Scan),
            [18] = SingleFlightAsync, [20] = Run(CasBudget), [21] = HelpingAsync,
            [22] = Run(Reclamation), [23] = ChannelAsync, [25] = BufferLeaseAsync,
            [26] = Run(VectorSum), [27] = LostUpdateAsync, [28] = Run(HistoryCheck),
            [29] = Run(LatencyAccounting), [30] = ObserveWaitsAsync, [31] = InvestigateAsync,
            [32] = AdmissionAsync, [33] = ReplayAsync, [37] = Run(ComparePolicies),
            [38] = Run(UpgradeOracle),
        };

    private static async Task<int> Main(string[] args)
    {
        if (args is ["--journal-child", string path, string reply])
        {
            HandleJournalDelivery(path, reply == "reply");
            return 0;
        }

        if (args is ["all"])
        {
            foreach (var scenario in Scenarios)
                await ExecuteAsync(scenario.Key, scenario.Value);
            return 0;
        }

        if (args is [string chapter] && int.TryParse(chapter, out int number) &&
            Scenarios.TryGetValue(number, out var run))
        {
            await ExecuteAsync(number, run);
            return 0;
        }

        Console.Error.WriteLine("Specify all or one of: " + string.Join(", ", Scenarios.Keys));
        return 2;
    }

    private static async Task ExecuteAsync(int chapter, Func<CancellationToken, Task> scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await scenario(timeout.Token).WaitAsync(timeout.Token);
        Console.WriteLine($"Chapter {chapter:00}: passed");
    }

    private static Func<CancellationToken, Task> Run(Action action) => _ =>
    {
        action();
        return Task.CompletedTask;
    };

    private static void Check(bool condition, string detail)
    {
        if (!condition)
            throw new InvalidOperationException(detail);
    }

    private static TaskCompletionSource Gate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task MustCancelAsync(Task task, CancellationToken observed)
    {
        try
        {
            await task;
            throw new InvalidOperationException("Expected cancellation.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == observed)
        {
        }
    }

    private static string AssemblyPath => Assembly.GetExecutingAssembly().Location;
}
