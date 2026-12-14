#:property PublishAot=false
#:package Microsoft.Windows.EventTracing.Processing.All@1.12.10

using System.Globalization;
using Microsoft.Windows.EventTracing;

if (args is not [string path])
{
    Console.Error.WriteLine("Supply the public Visual Studio sample ETL path.");
    return 2;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var trace = TraceProcessor.Create(path);
var pending = trace.UseCpuSchedulingData();
trace.Process();
var row = pending.Result.ThreadActivity.Single(activity =>
    activity.Thread?.Id == 10364 &&
    activity.StartTime.TotalSeconds is > 11.8576m and < 11.8577m);

Console.WriteLine($"Process={row.Process.ImageName} PID={row.Process.Id} TID={row.Thread.Id}");
Console.WriteLine($"Previous switch-out={row.PreviousActivity?.StopTime.TotalSeconds:F9} s");
Console.WriteLine($"Ready={row.ReadyThreadEvent?.Timestamp.TotalSeconds:F9} s");
Console.WriteLine($"Switch-in={row.StartTime.TotalSeconds:F9} s CPU={row.Processor}");
Console.WriteLine($"Wait={row.WaitingDuration?.TotalSeconds:F9} s");
Console.WriteLine($"Ready delay={row.ReadyDuration?.TotalMicroseconds:F3} us");
Console.WriteLine($"Readying thread={row.ReadyingThread?.Id} ({row.ReadyingProcess?.ImageName})");
Console.WriteLine($"Ready in DPC={row.ReadyThreadEvent?.IsExecutingDeferredProcedureCall}");
return 0;
