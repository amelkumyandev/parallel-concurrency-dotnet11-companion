using System.Diagnostics;

internal static class Program
{
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Observation = TimeSpan.FromMilliseconds(300);
    private const int ChunkSize = 8192;
    private const int ChunksPerStream = 128;
    private const int StreamLength = ChunkSize * ChunksPerStream;
    private const string LiteralArgument = "two words & a+b";
    private static int s_localValue = 7;

    private static async Task<int> Main(string[] args)
    {
        switch (args)
        {
            case ["--child", var childMode, ..]:
                return RunChild(childMode, args[2..]);
            case ["identity"]:
                await CheckIdentityAsync();
                break;
            case ["pipes"]:
                await CheckPipesAsync();
                break;
            case ["observe", var releaseFile]:
                string release = Path.GetFullPath(releaseFile);
                if (File.Exists(release))
                    throw new ArgumentException("Choose a release file that does not exist yet.");
                await CheckPipesAsync(release);
                break;
            case ["lifetime"]:
                await CheckLifetimeAsync();
                break;
            case ["capture"]:
                await CheckCaptureAsync();
                break;
            case [] or ["all"]:
                await CheckIdentityAsync();
                await CheckPipesAsync();
                await CheckLifetimeAsync();
                await CheckCaptureAsync();
                break;
            default:
                Console.Error.WriteLine("Choose identity, pipes, observe <release-file>, lifetime, capture, or all.");
                return 2;
        }

        return 0;
    }

    private static ProcessStartInfo CreateStartInfo(string mode, params string[] arguments)
    {
        // This project runs through the dotnet host and publishes no apphost executable.
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing host path.");
        var info = new ProcessStartInfo(host) { UseShellExecute = false };
        info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--child");
        info.ArgumentList.Add(mode);
        foreach (string argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }

    private static int RunChild(string mode, string[] arguments)
    {
        switch (mode)
        {
            case "identity":
                Require(arguments is [_], "Expected one argv element.");
                string label = Environment.GetEnvironmentVariable("BOOK_PROCESS_LABEL") ?? "missing";
                Console.WriteLine($"identity pid={Environment.ProcessId} static={s_localValue} env={label}");
                Console.WriteLine(arguments[0]);
                return 23;
            case "flood":
                WriteReady();
                string error = new('E', ChunkSize);
                string output = new('O', ChunkSize);
                for (int i = 0; i < ChunksPerStream; i++)
                {
                    Console.Error.Write(error);
                    Console.Out.Write(output);
                }
                return 0;
            case "hold":
                WriteReady();
                return Console.ReadLine() == "stop" ? 0 : 3;
            case "emit":
                Console.Out.WriteLine("result:42");
                Console.Error.WriteLine("log:done");
                return 7;
            default:
                return 2;
        }
    }

    private static async Task CheckIdentityAsync()
    {
        s_localValue = 99;
        ProcessStartInfo info = CreateStartInfo("identity", LiteralArgument);
        info.Environment["BOOK_PROCESS_LABEL"] = "worker-A";
        await WithChildAsync(info, async child =>
        {
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            Task<string> stderr = child.StandardError.ReadToEndAsync();
            await FinishAsync(child, stdout, stderr);
            string[] lines = stdout.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int childId = child.Id;
            Require(childId != Environment.ProcessId && lines.Length == 2, "Expected a separate child and two lines.");
            Require(lines[0] == $"identity pid={childId} static=7 env=worker-A", "Wrong PID, static field, or environment.");
            Require(lines[1] == LiteralArgument && s_localValue == 99, "Argument or parent static changed.");
            Require(child.ExitCode == 23 && stderr.Result.Length == 0, "Unexpected child exit or stderr.");
            Console.WriteLine($"identity parent-static=99 child-static=7 separate-pids=true exit={child.ExitCode}");
            Console.WriteLine($"identity argument='{lines[1]}' environment=worker-A");
        });
    }

    private static async Task CheckPipesAsync(string? releaseFile = null)
    {
        await WithChildAsync(CreateStartInfo("flood"), async child =>
        {
            await ReadReadyAsync(child);
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            try
            {
                await stdout.WaitAsync(Observation);
                throw new InvalidOperationException("stdout reached EOF while stderr was undrained.");
            }
            catch (TimeoutException)
            {
                Require(!stdout.IsCompleted && !child.HasExited, "The damaged ordering must leave both waits pending.");
                Console.WriteLine("pipes stdout-first=stalled child-exited=false");
            }

            if (releaseFile is not null)
                await ObserveStallAsync(child, releaseFile);

            Task<string> stderr = child.StandardError.ReadToEndAsync();
            await FinishAsync(child, stdout, stderr);
            CheckStreams(child, stdout.Result, stderr.Result);
            Console.WriteLine("pipes recovery=started-stderr-drain");
        });

        await WithChildAsync(CreateStartInfo("flood"), async child =>
        {
            await ReadReadyAsync(child);
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            Task<string> stderr = child.StandardError.ReadToEndAsync();
            await FinishAsync(child, stdout, stderr);
            CheckStreams(child, stdout.Result, stderr.Result);
            Console.WriteLine($"pipes concurrent-drains stdout={stdout.Result.Length} stderr={stderr.Result.Length} exit={child.ExitCode}");
        });
    }

    private static async Task ObserveStallAsync(Process child, string releaseFile)
    {
        Console.WriteLine($"READY parent={Environment.ProcessId} child={child.Id}");
        var elapsed = Stopwatch.StartNew();
        while (!File.Exists(releaseFile) && elapsed.Elapsed < TimeSpan.FromMinutes(2))
            await Task.Delay(100);

        if (!File.Exists(releaseFile))
            throw new TimeoutException("The release file did not appear within two minutes.");
    }

    private static async Task CheckLifetimeAsync()
    {
        await WithChildAsync(CreateStartInfo("hold"), async child =>
        {
            await ReadReadyAsync(child);
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            Task<string> stderr = child.StandardError.ReadToEndAsync();
            using var canceledWait = new CancellationTokenSource(Observation);
            try
            {
                await child.WaitForExitAsync(canceledWait.Token);
                throw new InvalidOperationException("The child exited before receiving a stop request.");
            }
            catch (OperationCanceledException) when (canceledWait.IsCancellationRequested)
            {
                Require(!child.HasExited, "Canceling the wait must leave the child running.");
                Console.WriteLine("lifetime wait=canceled child-exited=false");
            }

            await child.StandardInput.WriteLineAsync("stop").WaitAsync(Watchdog);
            await child.StandardInput.FlushAsync().WaitAsync(Watchdog);
            await FinishAsync(child, stdout, stderr);
            ProcessExitStatus status = child.WaitForExitStatus();
            Require(status.ExitCode == 0 && status.Signal is null, "Expected cooperative termination.");
            Console.WriteLine($"lifetime cooperative exit={status.ExitCode} signal=none");
        });

        await WithChildAsync(CreateStartInfo("hold"), async child =>
        {
            await ReadReadyAsync(child);
            Task<string> stdout = child.StandardOutput.ReadToEndAsync();
            Task<string> stderr = child.StandardError.ReadToEndAsync();
            await StopOwnedChildAsync(child);
            await FinishAsync(child, stdout, stderr);
            ProcessExitStatus status = child.WaitForExitStatus();
            Require(child.HasExited && status.ExitCode != 0, "Expected observed forced termination.");
            Console.WriteLine($"lifetime forced exit={status.ExitCode} signal={status.Signal?.ToString() ?? "none"}");
        });
    }

    private static async Task CheckCaptureAsync()
    {
        ProcessStartInfo info = CreateStartInfo("emit");
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var deadline = new CancellationTokenSource(Watchdog);
        ProcessTextOutput result = await Process.RunAndCaptureTextAsync(info, deadline.Token);
        Require(result.ExitStatus.ExitCode == 7, "Expected the nonzero child exit code.");
        Require(result.StandardOutput.TrimEnd() == "result:42", "Incorrect captured stdout.");
        Require(result.StandardError.TrimEnd() == "log:done", "Incorrect captured stderr.");
        Console.WriteLine("capture stdout='result:42' stderr='log:done' exit=7");
    }

    private static async Task WithChildAsync(ProcessStartInfo info, Func<Process, Task> run)
    {
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using Process child = Process.Start(info) ?? throw new InvalidOperationException("No child was launched.");
        try
        {
            await run(child);
        }
        finally
        {
            await StopOwnedChildAsync(child);
        }
    }

    private static async Task StopOwnedChildAsync(Process child)
    {
        if (!child.HasExited)
        {
            try
            {
                child.Kill();
            }
            catch (InvalidOperationException) when (child.HasExited)
            {
                // Exit may win the race with a termination request.
            }
        }
        await child.WaitForExitAsync().WaitAsync(Watchdog);
    }

    private static Task FinishAsync(Process child, Task<string> stdout, Task<string> stderr) =>
        Task.WhenAll(child.WaitForExitAsync(), stdout, stderr).WaitAsync(Watchdog);

    private static void CheckStreams(Process child, string stdout, string stderr)
    {
        Require(stdout.Length == StreamLength && stdout.All(c => c == 'O'), "stdout lost or changed data.");
        Require(stderr.Length == StreamLength && stderr.All(c => c == 'E'), "stderr lost or changed data.");
        Require(child.ExitCode == 0, "The flood child failed.");
    }

    private static async Task ReadReadyAsync(Process child) =>
        Require(await child.StandardOutput.ReadLineAsync().WaitAsync(Watchdog) == "READY", "Missing child readiness marker.");

    private static void WriteReady()
    {
        Console.Out.WriteLine("READY");
        Console.Out.Flush();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
