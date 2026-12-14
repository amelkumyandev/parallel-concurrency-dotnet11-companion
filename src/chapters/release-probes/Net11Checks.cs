#if NET11_0_OR_GREATER
using System.Buffers;
using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

internal static partial class ReleaseChecks
{
    internal static async Task VerifyNet11ChangesAsync(CancellationToken stop)
    {
        VerifyCSharp15();
        await VerifyStreamsAndJsonAsync(stop);
        VerifyLanesAndOptions();
        await VerifyProcessCaptureAsync(stop);
    }

    private static void VerifyCSharp15()
    {
        var rows = new BatchRows([[-1], [7, 42], [99]]);
        int found = 0, releases = 0;
        batch: for (int row = 0; row < rows.Values.Length; row++)
        {
            using var lease = new Scope(() => releases++);
            foreach (int value in rows[row])
            {
                if (value < 0)
                    continue batch;
                if (value == 42)
                {
                    found = value;
                    break batch;
                }
            }
        }
        GateState state = new GateOpen(2);
        string stateText = state switch
        {
            GateOpen(var permits) => $"open:{permits}",
            GateClosing => "closing",
        };
        List<int> admitted = [with(capacity: 1), 1, 2];
        Check(found == 42 && releases == 2 && stateText == "open:2" && admitted.Count == 2,
            "Labeled cleanup, extension indexer, closed state, or capacity hint failed.");
        Console.WriteLine("C# 15: extension indexer, labeled cleanup, closed hierarchy, and capacity hint.");
    }

    private static async Task VerifyStreamsAndJsonAsync(CancellationToken stop)
    {
        byte[] array = [7, 8];
        using var view = new ReadOnlySequenceStream(new ReadOnlySequence<byte>(array));
        array[0] = 42;
        Check(view.ReadByte() == 42 && view.ReadByte() == 8 && !view.CanWrite,
            "Read-only sequence adapter must see the original storage.");

        TelemetryValue result = 42;
        string encoded = JsonSerializer.Serialize(result);
        TelemetryValue parsed = JsonSerializer.Deserialize<TelemetryValue>(encoded);
        TelemetryValue absent = JsonSerializer.Deserialize<TelemetryValue>("null");
        Check(encoded == "42" && parsed.Value is 42 && absent.Value is null, "Union JSON and default behavior changed.");
        GateState gate = new GateClosing();
        var roundTrip = JsonSerializer.Deserialize<GateState>(JsonSerializer.Serialize(gate));
        Check(roundTrip is GateClosing, "Closed hierarchy polymorphism failed.");

        using var log = new MemoryStream();
        await JsonSerializer.SerializeAsyncEnumerable(log, Results(), topLevelValues: true, cancellationToken: stop);
        string contents = Encoding.UTF8.GetString(log.ToArray());
        Check(contents == "42\n\"stalled\"\n", "JSON Lines framing lost a result.");
        Console.WriteLine(".NET 11: zero-copy stream alias, union wire value, closed-state round-trip, and JSON Lines.");

        static async IAsyncEnumerable<TelemetryValue> Results()
        {
            yield return 42;
            await Task.Yield();
            yield return "stalled";
        }
    }

    private static void VerifyLanesAndOptions()
    {
        Vector128<int> left = Vector128.Create(10, 20, 30, 40);
        Vector128<int> right = Vector128.Create(1, 2, 3, 4);
        var (low, high) = Vector128.Zip(left, right);
        var (a, b) = Vector128.Unzip(low, high);
        Check(low.GetElement(0) == 10 && low.GetElement(1) == 1 &&
            high.GetElement(0) == 30 && high.GetElement(3) == 4 && a == left && b == right,
            "Cross-lane transforms changed ordering.");
        ReadOnlySpan<byte> words = [0b0000_0011, 0b1000_0000];
        var activeSlots = new BitArray(words);
        using var handler = new SocketsHttpHandler { InitialHttp2MaxConcurrentStreams = 8 };
        Check(activeSlots.PopCount() == 3 && handler.InitialHttp2MaxConcurrentStreams == 8,
            "Slot telemetry or HTTP/2 configuration changed.");
        Console.WriteLine(".NET 11: vector lane round-trip, BitArray span constructor, and HTTP/2 option.");
    }

    private static async Task VerifyProcessCaptureAsync(CancellationToken stop)
    {
        string host = Environment.ProcessPath ?? throw new InvalidOperationException("The process host path is unavailable.");
        string[] childArgs = Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? [Assembly.GetExecutingAssembly().Location, "--capture-child"]
            : ["--capture-child"];
        ProcessTextOutput result = await Process.RunAndCaptureTextAsync(host, childArgs, cancellationToken: stop);
        Check(result.ExitStatus.ExitCode == 7 && result.StandardOutput.Trim() == "result=42" &&
            result.StandardError.Trim() == "diagnostic=fixture", "Independent output and exit status must all survive.");
        Console.WriteLine(".NET 11 process capture: stdout, stderr, and exit code 7 all retained.");
    }

    private sealed class Scope(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}

internal sealed record BatchRows(int[][] Values);

internal static class BatchExtensions
{
    extension(BatchRows rows)
    {
        internal ReadOnlySpan<int> this[int index] => rows.Values[index];
    }
}

[JsonPolymorphic(InferClosedTypePolymorphism = true)]
internal closed record class GateState;
internal sealed record GateOpen(int Permits) : GateState;
internal sealed record GateClosing : GateState;
internal union TelemetryValue(int, string);
#endif
