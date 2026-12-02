using System.Diagnostics;
using System.Net;
using ShareFileWatch;

const int count = 100_000;
var input = Path.Combine(AppContext.BaseDirectory, "fixture.pcap");
if (!File.Exists(input))
{
    using var output = new BinaryWriter(File.Create(input));
    output.Write(Convert.FromHexString("D4C3B2A1020004000000000000000000FFFF000001000000"));
    var frame = Convert.FromHexString("00000000000000000000000008004500001D0000000040110000C0000201C000020204D2162E0009000041");
    for (int i = 0; i < count; i++)
    {
        output.Write((uint)(1_785_000_000 + i / 1000)); output.Write((uint)((i % 1000) * 1000));
        output.Write((uint)frame.Length); output.Write((uint)frame.Length);
        frame[37] = (byte)(i % 36 + 10);
        output.Write(frame);
    }
}
var recording = MapReplaySession.Load([input], CancellationToken.None);
double[] loadMs = new double[5], loadAlloc = new double[5], seekMs = new double[5], seekAlloc = new double[5];
var warm = new MapReplayTopology(recording.Rows);
_ = warm.ObserveThrough(99999);
for (int run = 0; run < 5; run++)
{
    long a = GC.GetAllocatedBytesForCurrentThread();
    long start = Stopwatch.GetTimestamp();
    var value = MapReplaySession.Load([input], CancellationToken.None);
    if (value.Rows.Length != count) throw new Exception("Wrong number of packets");
    loadMs[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    loadAlloc[run] = GC.GetAllocatedBytesForCurrentThread() - a;
    a = GC.GetAllocatedBytesForCurrentThread(); start = Stopwatch.GetTimestamp();
    var topology = new MapReplayTopology(value.Rows);
    int total = 0;
    for (int i = 0; i < 2000; i++) total += topology.ObserveThrough((i * 7919) % count).Edges.Length;
    if (total == 0) throw new Exception("No edges");
    seekMs[run] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    seekAlloc[run] = GC.GetAllocatedBytesForCurrentThread() - a;
}
Console.WriteLine($"load median: {loadMs.Order().ElementAt(2):F1} ms, {loadAlloc.Order().ElementAt(2)/1048576:F1} MiB allocations");
Console.WriteLine($"index and 2000 seeks median: {seekMs.Order().ElementAt(2):F1} ms, {seekAlloc.Order().ElementAt(2)/1048576:F1} MiB allocations");