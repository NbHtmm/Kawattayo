using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ShareFileWatch;

/// @brief 試験時間内のローカルWindowsイベントログを読み取り専用で取得する。
internal static class TrialEventLog
{
    internal const int Limit = 200;
    private const int MessageLimit = 2048;
    private static readonly XNamespace EventSchema = "http://schemas.microsoft.com/win/2004/08/events/event";

    internal sealed record Entry(DateTimeOffset At, string Provider, string EventId, string Level, string Message)
    {
        public override string ToString() => $"{At.ToLocalTime():MM/dd HH:mm:ss}  {Level}  {Provider}  #{EventId}";
    }

    internal static string Query(DateTimeOffset start, DateTimeOffset end)
    {
        if (start > end)
        {
            throw new ArgumentException("試験の開始日時が終了日時より後になっています。");
        }
        var from = start.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        var to = end.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
        return $"*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime>='{from}' and @SystemTime<='{to}']]]";
    }

    internal static async Task<Entry[]> Read(string channel, DateTimeOffset start, DateTimeOffset end, CancellationToken stop)
    {
        if (channel is not ("Application" or "System"))
        {
            throw new ArgumentException("ApplicationまたはSystemログを選んでください。");
        }
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.Unicode, StandardErrorEncoding = Encoding.Unicode
        };
        foreach (var arg in new[] { "qe", channel, "/q:" + Query(start, end), "/c:" + Limit, "/rd:true", "/f:RenderedXml", "/e:Events", "/uni:true" })
        {
            info.ArgumentList.Add(arg);
        }
        using var process = Process.Start(info) ?? throw new IOException("Windowsイベントログを読み込めません。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
            {
                var detail = (await error).Trim();
                throw new IOException(detail.Length == 0 ? $"イベントログを取得できません（コード {process.ExitCode}）。" : detail);
            }
            return Parse(await output);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
            stop.ThrowIfCancellationRequested();
            throw new IOException("イベントログの読み込みがタイムアウトしました。");
        }
    }

    internal static Entry[] Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml.TrimStart('\uFEFF')))
        {
            return [];
        }
        using var input = new StringReader(xml.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 32 * 1024 * 1024 });
        var document = XDocument.Load(reader);
        var events = new List<Entry>();
        foreach (var element in document.Descendants(EventSchema + "Event").Take(Limit))
        {
            var system = element.Element(EventSchema + "System");
            var time = (string?)system?.Element(EventSchema + "TimeCreated")?.Attribute("SystemTime");
            if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                continue;
            }
            var label = (string?)system?.Element(EventSchema + "Level") switch
            {
                "1" => "重大", "2" => "エラー", "3" => "警告", _ => "その他"
            };
            var message = (string?)element.Element(EventSchema + "RenderingInfo")?.Element(EventSchema + "Message");
            if (string.IsNullOrWhiteSpace(message))
            {
                // メッセージのリソースがない場合も、イベントのデータとIDは確認できるようにする。
                message = string.Join("\n", element.Element(EventSchema + "EventData")?.Elements(EventSchema + "Data").Select(x => x.Value) ?? []);
            }
            if (message.Length > MessageLimit)
            {
                message = message[..MessageLimit] + "…（省略）";
            }
            events.Add(new(at, (string?)system?.Element(EventSchema + "Provider")?.Attribute("Name") ?? "不明",
                (string?)system?.Element(EventSchema + "EventID") ?? "?", label, message));
        }
        return events.ToArray();
    }
}
