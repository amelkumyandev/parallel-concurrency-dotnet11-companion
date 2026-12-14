using System.Threading.Channels;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Csv;
using BenchmarkDotNet.Running;

if (args is ["--verify"])
{
    new HandoffBenchmark().Setup();
    Console.WriteLine("Both handoffs accepted 64 values, declined a full write, and drained in FIFO order.");
    return;
}

var config = ManualConfig.Create(DefaultConfig.Instance).AddExporter(CsvMeasurementsExporter.Default);
BenchmarkSwitcher.FromAssembly(typeof(HandoffBenchmark).Assembly).Run(args, config);

[MemoryDiagnoser]
public class HandoffBenchmark
{
    private const int Capacity = 64;
    private const int Value = 42;
    private Channel<int> channel = null!;
    private SpscRing ring = null!;

    [GlobalSetup]
    public void Setup()
    {
        channel = Channel.CreateBounded<int>(new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        ring = new SpscRing(Capacity, initialPosition: 0);

        for (int value = 0; value < Capacity; value++)
            if (!channel.Writer.TryWrite(value) || !ring.TryWrite(value))
                throw new InvalidOperationException("Both handoffs must admit the same initial values.");

        if (channel.Writer.TryWrite(Value) || ring.TryWrite(Value))
            throw new InvalidOperationException("Both handoffs must decline at capacity.");

        for (int expected = 0; expected < Capacity; expected++)
            if (!channel.Reader.TryRead(out int fromChannel) || !ring.TryRead(out int fromRing) ||
                fromChannel != expected || fromRing != expected)
                throw new InvalidOperationException("Both handoffs must preserve FIFO order.");

        if (channel.Reader.TryRead(out _) || ring.TryRead(out _))
            throw new InvalidOperationException("Both handoffs must be empty after the drain.");
    }

    [Benchmark(Baseline = true)]
    public int ChannelRoundTrip()
    {
        if (!channel.Writer.TryWrite(Value) || !channel.Reader.TryRead(out int item))
            throw new InvalidOperationException("Channel round trip failed.");
        return item;
    }

    [Benchmark]
    public int RingRoundTrip()
    {
        if (!ring.TryWrite(Value) || !ring.TryRead(out int item))
            throw new InvalidOperationException("Ring round trip failed.");
        return item;
    }
}
