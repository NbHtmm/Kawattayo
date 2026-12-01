using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace ShareFileWatch;

public sealed class TrialProcessDiagnosticsTests
{
    [Fact]
    public void CheckTargets_KeepsIdenticalNamesInDifferentDirectoriesAndMergesRepeatedPaths()
    {
        string[] selected = TrialProcessDiagnostics.CheckTargets(
            [@"C:\build a\test.exe", @"c:\Build A\TEST.EXE", @"C:\build b\test.exe"]);
        Assert.Equal(new[] { @"C:\build a\test.exe", @"C:\build b\test.exe" }, selected);
    }

    [Fact]
    public void CheckTargets_RejectsMoreThanTheMaximumUniqueTargets()
    {
        var paths = Enumerable.Range(0, TrialProcessDiagnostics.TargetLimit + 1)
            .Select(index => $@"C:\test\exe{index}.exe");
        Assert.Throws<ArgumentException>(() => TrialProcessDiagnostics.CheckTargets(paths));
    }

    [Fact]
    public void ReadRows_OnlyExportsOwnedIpv4EndpointsAndReadsNetworkOrder()
    {
        var table = new byte[4 + 2 * 24];
        BinaryPrimitives.WriteInt32LittleEndian(table, 2);
        WriteIpv4Row(table.AsSpan(4), 888, 80);
        WriteIpv4Row(table.AsSpan(28), 123, 443);

        List<string[]> rows = [];
        TrialProcessDiagnostics.ReadRows(rows, table, [123], false, new Dictionary<int, string> { [123] = @"C:\trial\observed.exe" });

        var row = Assert.Single(rows);
        Assert.Equal("123", row[1]);
        Assert.Equal("tcp4", row[4]);
        Assert.Equal("127.0.0.1:443", row[5]);
        Assert.Equal("127.0.0.2:8080", row[6]);
        Assert.Equal("5", row[7]);
        Assert.Equal(@"C:\trial\observed.exe", row[8]);
    }

    [Fact]
    public void ReadRows_ProducesAnIpv6ListenerWithoutARemoteAddress()
    {
        var table = new byte[4 + 56];
        BinaryPrimitives.WriteInt32LittleEndian(table, 1);
        var entry = table.AsSpan(4);
        entry[15] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(entry[20..], 50000);
        BinaryPrimitives.WriteInt32LittleEndian(entry[48..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(entry[52..], 123);
        List<string[]> rows = [];

        TrialProcessDiagnostics.ReadRows(rows, table, [123], true);

        var row = Assert.Single(rows);
        Assert.Equal("tcp6", row[4]);
        Assert.Equal("[::1]:50000", row[5]);
        Assert.Empty(row[6]);
    }

    [Fact]
    public void ReadRows_ReportsAnInconsistentLengthWithoutReadingBeyondTheBuffer()
    {
        byte[] table = [1, 0, 0, 0, 0, 0, 0, 0];
        List<string[]> rows = [];
        TrialProcessDiagnostics.ReadRows(rows, table, [123], true);
        Assert.Equal("invalid_tcp_table", Assert.Single(rows)[4]);
    }

    [Fact]
    public void CheckTarget_RejectsPathsThatCannotIdentifyAnExecutable()
    {
        Assert.Throws<ArgumentException>(() => TrialProcessDiagnostics.CheckTarget("fixture.exe"));
        Assert.Throws<ArgumentException>(() => TrialProcessDiagnostics.CheckTarget(@"C:\test\fixture.txt"));
        Assert.Equal(@"C:\test\fixture.EXE", TrialProcessDiagnostics.CheckTarget(@"C:\test\folder\..\fixture.EXE"));
    }

    [Fact]
    public void RecordTcp_WindowsReportsTheCurrentProcessLoopbackListener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        List<string[]> rows = [];

        TrialProcessDiagnostics.RecordTcp(rows, [Environment.ProcessId], 2);

        var expected = listener.LocalEndpoint.ToString();
        Assert.Contains(rows, row => row[4] == "tcp4" && row[5] == expected && row[7] == "2");
    }

    private static void WriteIpv4Row(Span<byte> row, int pid, ushort localPort)
    {
        BinaryPrimitives.WriteInt32LittleEndian(row, 5);
        row[4] = 127; row[7] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(row[8..], localPort);
        row[12] = 127; row[15] = 2;
        BinaryPrimitives.WriteUInt16BigEndian(row[16..], 8080);
        BinaryPrimitives.WriteInt32LittleEndian(row[20..], pid);
    }
}
