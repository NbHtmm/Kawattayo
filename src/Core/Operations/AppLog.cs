using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace ShareFileWatch;

/// @brief 全画面・CLI共通の診断ログ。イベント名に業務データを渡さない。
internal static class AppLog
{
    private static AppLogWriter? _writer;
    internal static string? DirectoryPath { get; } = ResolveDirectory();

    private static string? ResolveDirectory()
    {
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "Kawattayo", "logs");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    internal static IDisposable? Initialize()
    {
        try
        {
            if (DirectoryPath is not { } directory)
            {
                return null;
            }
            var writer = new AppLogWriter(Path.Combine(directory, "app.log"));
            if (Interlocked.CompareExchange(ref _writer, writer, null) is not null)
            {
                writer.Dispose();
                return null;
            }
            return new Scope(writer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or
            ArgumentException or WaitHandleCannotBeOpenedException)
        {
            // 診断ログなしでも本来の処理を続ける。
            return null;
        }
    }

    internal static void Info(string eventId) => Volatile.Read(ref _writer)?.Write("INFO", eventId);
    internal static void Warning(string eventId, Exception? error = null) => Volatile.Read(ref _writer)?.Write("WARN", eventId, error);
    internal static void Error(string eventId, Exception? error = null) => Volatile.Read(ref _writer)?.Write("ERROR", eventId, error);

    private sealed class Scope(AppLogWriter writer) : IDisposable
    {
        public void Dispose()
        {
            if (Interlocked.CompareExchange(ref _writer, null, writer) == writer)
            {
                writer.Dispose();
            }
        }
    }
}

/// @brief 呼び出し側は有限キューへ投入するだけ。単一ワーカーとプロセス間排他で追記を整列する。
internal sealed class AppLogWriter : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly string _file;
    private readonly long _maxBytes;
    private readonly Channel<string> _queue;
    private readonly Task _worker;
    private readonly Mutex _fileMutex;
    private long _omitted;
    private long _lossCount;
    private int _disposed;

    internal AppLogWriter(string file, int capacity = 2048, long maxBytes = 4 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 256);
        _file = Path.GetFullPath(file);
        _maxBytes = maxBytes;
        _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        var id = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(_file.ToUpperInvariant())));
        _fileMutex = new Mutex(false, (OperatingSystem.IsWindows() ? @"Global\": "") + "Kawattayo.Log." + id);
        _worker = Task.Run(Consume);
    }

    internal long LossCount => Interlocked.Read(ref _lossCount);
    internal Task Completion => _worker;

    internal void Write(string level, string eventId, Exception? error = null)
    {
        string kind = level is "INFO" or "WARN" or "ERROR" ? level : "ERROR";
        // 制御文字、パス、例外文を外へ出さない。エラー型とOSコードだけで分類できるようにする。
        string safeId = eventId.Length is > 0 and <= 100 && eventId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            ? eventId : "logging.invalid_event";
        string details = error is null ? "" : $" error={error.GetType().Name} hresult=0x{error.HResult:X8}";
        if (!_queue.Writer.TryWrite(Line(kind, safeId, details)))
        {
            Lose();
        }
    }

    private static string Line(string level, string id, string suffix = "") =>
        $"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)} {level} pid={Environment.ProcessId} {id}{suffix}\n";

    private void Lose()
    {
        Interlocked.Increment(ref _lossCount);
        Interlocked.Increment(ref _omitted);
    }

    private async Task Consume()
    {
        try
        {
            await foreach (string line in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                long omitted = Interlocked.Exchange(ref _omitted, 0);
                if (omitted != 0 && !TryAppend(Line("WARN", "logging.omitted", $" count={omitted}")))
                {
                    Interlocked.Add(ref _omitted, omitted);
                }
                if (!TryAppend(line))
                {
                    Lose();
                }
            }
            long pending = Interlocked.Exchange(ref _omitted, 0);
            if (pending != 0)
            {
                TryAppend(Line("WARN", "logging.omitted", $" count={pending}"));
            }
        }
        finally { _fileMutex.Dispose(); }
    }

    private bool TryAppend(string line)
    {
        bool owns = false;
        try
        {
            try { owns = _fileMutex.WaitOne(TimeSpan.FromMilliseconds(100)); }
            catch (AbandonedMutexException) { owns = true; }
            if (!owns)
            {
                return false;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            byte[] bytes = Utf8.GetBytes(line);
            var active = new FileInfo(_file);
            if (active.Exists && active.Length + bytes.Length > _maxBytes)
            {
                File.Move(_file, _file + ".1", overwrite: true);
            }
            using var stream = new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
            stream.Write(bytes);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            // ログ保存失敗が画面や処理を止めない。次回の書き出しで再度開く。
            return false;
        }
        finally
        {
            if (owns)
            {
                _fileMutex.ReleaseMutex();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        _queue.Writer.TryComplete();
        // 終了時に小さく待つが、アクセス不能なディスクに終了を依存させない。
        try { _worker.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* ログワーカーの障害を終了コードに反映しない。 */ }
    }
}
