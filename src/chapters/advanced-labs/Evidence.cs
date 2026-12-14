using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

internal static partial class Labs
{
    private static Task Explore(CancellationToken _)
    {
        var bad = new List<string>();
        int explored = 0;
        void Visit(int left, int right, int value, int a, int b, string trace)
        {
            if (left == 2 && right == 2)
            {
                explored++;
                if (value != 2) bad.Add(trace.Trim());
                return;
            }
            if (left == 0) Visit(1, right, value, value, b, trace + " AR");
            else if (left == 1) Visit(2, right, a + 1, a, b, trace + " AW");
            if (right == 0) Visit(left, 1, value, a, value, trace + " BR");
            else if (right == 1) Visit(left, 2, b + 1, a, b, trace + " BW");
        }
        Visit(0, 0, 0, 0, 0, "");
        Check(explored == 6 && bad.Count == 4, "Schedule coverage mismatch.");
        Console.WriteLine($"  explored {explored} schedules, {bad.Count} lost an update; witness {bad[0]}");
        return Task.CompletedTask;
    }

    private static Task Model(CancellationToken _)
    {
        // Trace a finite prefix: an enqueue invocation can take effect before its response.
        static bool CanExplain(int pending, int returned, bool overlaps)
        {
            // Place the unfinished enqueue before the dequeue, or omit its effect.
            foreach (bool include in new[] { false, true })
            {
                if (include && !overlaps) continue;
                var fifo = new Queue<int>();
                if (include) fifo.Enqueue(pending);
                if (fifo.TryDequeue(out int item) && item == returned) return true;
            }
            return false;
        }
        Check(CanExplain(7, 7, true) && !CanExplain(7, 8, true) && !CanExplain(7, 7, false),
              "Pending invocation or real-time order violated.");
        foreach (bool broken in new[] { true, false })
        {
            bool approved = true; // Read while Open.
            bool stopped = true; // Close and stop before outstanding caller commits.
            bool accepted = approved && (broken || !stopped);
            Check(accepted == broken, "Commit-time check did not block stale admission.");
            Console.WriteLine($"  delayed commit: broken={broken}, accepted after stop={accepted}");
        }
        Console.WriteLine("  a pending enqueue of 7 can explain dequeue(7); it cannot explain dequeue(8)");
        return Task.CompletedTask;
    }

    private static async Task Measure(CancellationToken stop)
    {
        var random = new Random(929);
        double[] differences = new double[12];
        Console.WriteLine("  block,first,scalar_ms,vector_ms");
        for (int i = 0; i < differences.Length; i++)
        {
            stop.ThrowIfCancellationRequested();
            bool scalarFirst = random.Next(2) == 0;
            string order = scalarFirst ? "scalar" : "vector";
            var (status, timings) = await ReadChildAsync(Child(true, "--measurement", order), stop);
            string[] fields = timings.Trim().Split(',');
            Check(status == 0 && fields.Length == 2, "Measurement child failed.");
            double scalar = double.Parse(fields[0], CultureInfo.InvariantCulture);
            double vector = double.Parse(fields[1], CultureInfo.InvariantCulture);
            differences[i] = scalar - vector;
            Console.WriteLine($"  {i + 1},{order},{scalar:F4},{vector:F4}");
        }
        double[] bootstrap = new double[2000];
        for (int i = 0; i < bootstrap.Length; i++)
        {
            double total = 0;
            foreach (double value in differences) total += differences[random.Next(differences.Length)];
            bootstrap[i] = total / differences.Length;
        }
        Array.Sort(bootstrap);
        Console.WriteLine($"  exploratory paired-block bootstrap interval [{bootstrap[49]:F4}, {bootstrap[1949]:F4}] ms for scalar minus vector");
    }

    private static void MeasurementChild(bool scalarFirst)
    {
        int[] values = Enumerable.Range(0, 1_048_579).Select(i => i & 3).ToArray();
        int oracle = ScalarSum(values);
        Check(SimdSum(values) == oracle, "Benchmark variants differ.");
        for (int i = 0; i < 4; i++) { Check(ScalarSum(values) == oracle && SimdSum(values) == oracle, "Warmup result changed."); }
        double first = Time(scalarFirst);
        double second = Time(!scalarFirst);
        Console.WriteLine($"{(scalarFirst ? first : second):F6},{(scalarFirst ? second : first):F6}");
        double Time(bool scalar)
        {
            long begin = Stopwatch.GetTimestamp();
            long result = 0;
            for (int n = 0; n < 8; n++) result += scalar ? ScalarSum(values) : SimdSum(values);
            double elapsed = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            Check(result == (long)oracle * 8, "Timed result differs.");
            return elapsed / 8;
        }
    }

    private static async Task DiagnoseAsync(CancellationToken stop)
    {
        foreach (bool blocks in new[] { true, false })
        {
            using var lane = new BlockingCollection<Action>();
            var result = Gate();
            var handlerWaiting = Gate();
            var childRan = Gate();
            var finishHandler = Gate();
            Task? pendingHandler = null;
            var handlerDone = Gate();
            using var escape = new CancellationTokenSource();
            var stamps = new ConcurrentQueue<string>();
            long start = Stopwatch.GetTimestamp();
            void Mark(string action) => stamps.Enqueue($"{action}@{Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2}");
            async Task AwaitResultAsync()
            {
                handlerWaiting.SetResult();
                await result.Task.WaitAsync(stop);
                await finishHandler.Task.WaitAsync(stop);
                Mark("handler-done");
                handlerDone.SetResult();
            }
            var worker = new Thread(() =>
            {
                foreach (Action work in lane.GetConsumingEnumerable()) work();
            }) { IsBackground = true };
            lane.Add(() =>
            {
                Mark("handler-start");
                lane.Add(() => { Mark("completion-dispatched"); result.SetResult(); childRan.SetResult(); });
                if (blocks)
                {
                    handlerWaiting.SetResult();
                    try { result.Task.Wait(escape.Token); }
                    catch (OperationCanceledException) when (escape.IsCancellationRequested) { }
                }
                else pendingHandler = AwaitResultAsync();
            }, stop);
            worker.Start();
            try
            {
                await handlerWaiting.Task.WaitAsync(stop);
                if (!blocks) await childRan.Task.WaitAsync(stop);
                Check(!handlerDone.Task.IsCompleted && childRan.Task.IsCompleted == !blocks, "Invalid active checkpoint.");
                Mark($"active(q={lane.Count},done=0)");
                Console.WriteLine($"  blocking={blocks}: {string.Join(" ", stamps)}");
            }
            finally
            {
                lane.CompleteAdding();
                escape.Cancel();
                finishHandler.TrySetResult();
                Check(worker.Join(TimeSpan.FromSeconds(4)), "Teaching lane failed to stop.");
                if (pendingHandler is not null)
                    await pendingHandler.WaitAsync(TimeSpan.FromSeconds(4));
            }
            if (!blocks) await handlerDone.Task.WaitAsync(stop);
        }
    }

    private static async Task IncidentAsync(CancellationToken stop)
    {
        using var connections = new SemaphoreSlim(2, 2);
        var pinned = Gate();
        var both = Gate();
        int active = 0;
        async Task RequestAsync()
        {
            await connections.WaitAsync(stop);
            try
            {
                if (Interlocked.Increment(ref active) == 2) both.TrySetResult();
                await pinned.Task.WaitAsync(stop);
            }
            finally { Interlocked.Decrement(ref active); connections.Release(); }
        }
        Task[] originals = [RequestAsync(), RequestAsync()];
        await both.Task.WaitAsync(stop);
        Task entrant = RequestAsync();
        int ran = await Task.Run(() => 42, stop);
        bool retryReceivedPermit = connections.Wait(0);
        if (retryReceivedPermit) connections.Release();
        Check(ran == 42 && !entrant.IsCompleted && !retryReceivedPermit, "The competing hypotheses were not distinguishable.");
        pinned.SetResult();
        await Task.WhenAll([.. originals, entrant]);
        Check(active == 0 && connections.CurrentCount == 2, "Connection leak after the incident.");
        Console.WriteLine("  CPU marker ran, retry found no permit, releasing downstream restored both permits");
    }

    private static Task Feedback(CancellationToken _)
    {
        foreach (int period in new[] { 1, 5 })
        {
            int limit = 6, last = 6, moves = 0, maximumQueue = 0, coldMiss = 0, sharedMiss = 0;
            int waiting = 0, useful = 0;
            for (int tick = 0; tick < 60; tick++)
            {
                int downstream = tick < 20 || tick >= 40 ? 8 : 3;
                const int hot = 10;
                int cold = tick % 3 == 0 ? 1 : 0;
                int capacity = Math.Min(limit, 24 - waiting);
                int acceptedCold = Math.Min(cold, capacity);
                int acceptedHot = Math.Min(hot, capacity - acceptedCold);
                coldMiss += cold - acceptedCold;
                sharedMiss += cold - Math.Min(cold, Math.Max(0, capacity - hot));
                waiting += acceptedCold + acceptedHot;
                int served = Math.Min(waiting, downstream);
                useful += served;
                waiting -= served;
                maximumQueue = Math.Max(maximumQueue, waiting);
                if (tick % period == period - 1)
                {
                    limit = waiting > 0 ? Math.Max(1, limit / 2) : Math.Min(12, limit + 1);
                    if (last != limit) moves++;
                    last = limit;
                }
            }
            Check(coldMiss < sharedMiss && maximumQueue is > 0 and <= 24, "Expected preferential admission and bounded pressure.");
            Console.WriteLine($"  update period={period}, target moves={moves}, max waiting={maximumQueue}, useful={useful}, cold rejected reserved/shared={coldMiss}/{sharedMiss}");
        }
        return Task.CompletedTask;
    }

    private static async Task DeliveryAsync(CancellationToken stop)
    {
        string directory = Path.Combine(Path.GetTempPath(), "book-delivery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string db = Path.Combine(directory, "ledger.db");
        try
        {
            using (SqliteConnection connection = OpenLedger(db))
                Execute(connection, null, """
                    CREATE TABLE effect(id TEXT PRIMARY KEY);
                    CREATE TABLE outbox(id TEXT PRIMARY KEY, published INTEGER NOT NULL DEFAULT 0);
                    CREATE TABLE inbox(id TEXT PRIMARY KEY);
                    CREATE TABLE transport(id TEXT NOT NULL);
                    CREATE TABLE fence(resource TEXT PRIMARY KEY, token INTEGER NOT NULL, value INTEGER NOT NULL);
                    INSERT INTO fence VALUES('worker', 4, 0);
                    """);
            async Task<int> Run(string mode) => (await ReadChildAsync(Child(true, "--transaction", db, mode), stop)).Status;
            Check(await Run("before") == 73, "Before-commit control did not stop.");
            using (SqliteConnection connection = OpenLedger(db))
                Check(Scalar(connection, "SELECT COUNT(*) FROM effect") == 0, "Uncommitted effect survived.");
            Check(await Run("after") == 74, "Lost acknowledgment control did not stop.");
            int[] statuses = await Task.WhenAll(Run("retry"), Run("retry"));
            Check(statuses.All(s => s == 0) && await Run("relay-break") == 75 && await Run("relay") == 0, "Retry or relay control failed.");
            using (SqliteConnection connection = OpenLedger(db))
            {
                Check(Scalar(connection, "SELECT COUNT(*) FROM effect") == 1 &&
                      Scalar(connection, "SELECT COUNT(*) FROM outbox WHERE published=1") == 1 &&
                      Scalar(connection, "SELECT COUNT(*) FROM inbox") == 1 &&
                      Scalar(connection, "SELECT COUNT(*) FROM transport") == 2, "Restart ledger did not balance.");
                Check(Execute(connection, null, "UPDATE fence SET token=5, value=7 WHERE resource='worker' AND token<5") == 1 &&
                      Execute(connection, null, "UPDATE fence SET value=99 WHERE resource='worker' AND token=4") == 0 &&
                      Scalar(connection, "SELECT value FROM fence") == 7, "Stale authority changed durable state.");
            }
            Console.WriteLine("  abrupt pre-commit stop: 0 effects; lost ACK + two retry processes: 1 effect; relay sent twice, inbox applied once; token 4 rejected");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private static void DeliveryChild(string db, string mode)
    {
        using SqliteConnection connection = OpenLedger(db);
        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        const string id = "telemetry-17"; // Fixed identity for the fixture.
        if (mode is "relay-break" or "relay")
        {
            Execute(connection, tx, $"INSERT INTO transport VALUES('{id}')");
            Execute(connection, tx, $"INSERT OR IGNORE INTO inbox VALUES('{id}')");
            tx.Commit();
            if (mode == "relay-break") Environment.Exit(75);
            Execute(connection, null, $"UPDATE outbox SET published=1 WHERE id='{id}'");
            return;
        }
        Execute(connection, tx, $"INSERT OR IGNORE INTO effect VALUES('{id}')");
        Execute(connection, tx, $"INSERT OR IGNORE INTO outbox(id) VALUES('{id}')");
        if (mode == "before") Environment.Exit(73);
        tx.Commit();
        if (mode == "after") Environment.Exit(74);
    }

    private static SqliteConnection OpenLedger(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString());
        connection.Open();
        return connection;
    }

    private static int Execute(SqliteConnection db, SqliteTransaction? tx, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection db, string sql)
    {
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
}
