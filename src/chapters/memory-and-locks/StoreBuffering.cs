using System.Runtime.CompilerServices;

internal static class StoreBuffering
{
    internal enum Mode { Ordinary, AcquireRelease, FullFence }

    internal static void Run(Mode mode, int iterations)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        CancellationToken stop = timeout.Token;
        using var phase = new Barrier(3);
        var state = new State();

        void Work(bool left)
        {
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                phase.SignalAndWait(stop);
                if (left)
                    state.LeftResult = StoreThenLoad(ref state.X, ref state.Y, mode);
                else
                    state.RightResult = StoreThenLoad(ref state.Y, ref state.X, mode);
                phase.SignalAndWait(stop);
            }
        }

        const TaskCreationOptions worker = TaskCreationOptions.LongRunning;
        Task left = Task.Factory.StartNew(() => Work(true), default, worker, TaskScheduler.Default);
        Task right = Task.Factory.StartNew(() => Work(false), default, worker, TaskScheduler.Default);
        Task workers = Task.WhenAll(left, right);
        var counts = new int[4];
        try
        {
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                state.X = state.Y = 0;
                phase.SignalAndWait(stop);
                phase.SignalAndWait(stop);
                counts[(state.LeftResult << 1) | state.RightResult]++;
            }
        }
        catch
        {
            timeout.Cancel();
            try { workers.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            throw;
        }
        workers.GetAwaiter().GetResult();

        if (counts.Sum() != iterations)
            throw new InvalidOperationException("The result counts did not cover every trial.");
        Console.WriteLine($"{mode,-14} 00={counts[0]} 01={counts[1]} 10={counts[2]} 11={counts[3]}");
        if (mode == Mode.FullFence && counts[0] != 0)
            throw new InvalidOperationException("Both reads returned zero across full fences.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int StoreThenLoad(ref int own, ref int peer, Mode mode)
    {
        switch (mode)
        {
            case Mode.Ordinary:
                own = 1;
                return peer;
            case Mode.AcquireRelease:
                Volatile.Write(ref own, 1);
                return Volatile.Read(ref peer);
            case Mode.FullFence:
                own = 1;
                Interlocked.MemoryBarrier();
                return peer;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private sealed class State
    {
        public int X, Y;
        public int LeftResult, RightResult;
    }
}
