using System.Globalization;
using Microsoft.Diagnostics.Tracing;

if (args is not [var tracePath])
{
    Console.Error.WriteLine("Supply the path to a lab .nettrace file.");
    return 2;
}

const string LabProvider = "Book-Runtime-Internals";
using var events = new EventPipeEventSource(tracePath);
events.Clr.All += data =>
{
    if ((int)data.ID is 81 or 91 or 301 or 302)
        PrintEvent(data);
};
events.Dynamic.All += data =>
{
    if (data.ProviderName == LabProvider)
        PrintEvent(data);
};
events.Process();
return 0;

static void PrintEvent(TraceEvent data)
{
    string timestamp = data.TimeStampRelativeMSec.ToString("F3", CultureInfo.InvariantCulture);
    string[] fields = data.PayloadNames.Select((name, index) => FormatField(name, data.PayloadValue(index))).ToArray();
    string payload = fields.Length == 0 ? "" : " " + string.Join(" ", fields);
    Console.WriteLine($"{timestamp,9} ms  0x{data.ThreadID:X4}  {data.EventName}{payload}");
}

static string FormatField(string name, object? value)
{
    if (name is "AssociatedObjectID" or "LockID" or "LockOwnerThreadID" && value is ulong address)
        return $"{name}=0x{address:X}";
    if (value is string text)
        return $"{name}=\"{text}\"";
    return $"{name}={Convert.ToString(value, CultureInfo.InvariantCulture)}";
}
