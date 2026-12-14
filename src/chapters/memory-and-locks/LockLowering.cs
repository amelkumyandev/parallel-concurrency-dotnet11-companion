internal static class LockLowering
{
    internal static void Run()
    {
        var gate = new Lock();
        var observation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task contender;
        bool typedEntryDenied;
        lock (gate)
        {
            contender = Task.Factory.StartNew(() =>
            {
                bool entered = gate.TryEnter(0);
                if (entered)
                    gate.Exit();
#pragma warning disable CS9216 // The lab deliberately enters the wrong gate.
                EnterViaObject(gate, () => observation.SetResult(!entered));
#pragma warning restore CS9216
            }, default, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            typedEntryDenied = observation.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        contender.GetAwaiter().GetResult();

        if (!typedEntryDenied)
            throw new InvalidOperationException("The second thread entered the typed gate while it was held.");
        Console.WriteLine("typed gate held: second thread denied by typed Lock and admitted by object Monitor");
        lock (gate)
            Console.WriteLine("typed gate acquired again after release");
    }

    private static void EnterViaObject(object gate, Action entered)
    {
        lock (gate)
            entered();
    }

#if BOOK_ERASED_LOCK_DIAGNOSTIC
    private static void CompileErasedLock(Lock gate)
    {
        lock ((object)gate) { }
    }
#endif
}
