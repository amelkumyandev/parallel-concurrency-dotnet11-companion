using System.Runtime.InteropServices;

if (args is ["lock"])
{
    LockLowering.Run();
    return 0;
}
int iterations = 100_000;
if (args is ["memory"] ||
    (args is ["memory", string value] && int.TryParse(value, out iterations) && iterations is >= 1 and <= 1_000_000))
{
    Console.WriteLine($"{RuntimeInformation.OSDescription.Trim()} | {RuntimeInformation.ProcessArchitecture} | .NET {Environment.Version}");
    Console.WriteLine($"iterations per mode: {iterations}");
    foreach (StoreBuffering.Mode mode in Enum.GetValues<StoreBuffering.Mode>())
        StoreBuffering.Run(mode, iterations);
    return 0;
}

Console.Error.WriteLine("Specify lock or memory [iterations from 1 to 1000000].");
return 2;
