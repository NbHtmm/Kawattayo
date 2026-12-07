using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace ShareFileWatch;

/// @brief 全画面・CLI共通の診断ログ。イベント名に業務データを渡さない。
internal static class AppLog
{
    private static AppLogWriter? _writer;
    internal const string DirectoryName = "logs";

    internal static IDisposable? Initialize()
    {
        try
        {
            string directory = Path.Combine(AppContext.BaseDirectory, DirectoryName);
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

    /// @brief 画面に出した失敗の文言もログへ残す。後から原因を特定できない採取・再生の失敗に限って使う。
    internal static void Failure(string eventId, Exception error) =>
        Volatile.Read(ref _writer)?.Write("ERROR", eventId, error, includeMessage: true);

    /// @brief 原因調査用に件数・時間・状態名だけを残す。アドレス・ポート・プロセス名・パスは渡さない。
    internal static void Debug(string eventId, string fields) =>
        Volatile.Read(ref _writer)?.Write("DEBUG", eventId, fields: fields);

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
    private const int MaxFailureText = 2000;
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

    internal void Write(string level, string eventId, Exception? error = null, bool includeMessage = false, string? fields = null)
    {
        string kind = level is "DEBUG" or "INFO" or "WARN" or "ERROR" ? level : "ERROR";
        // 既定では制御文字、パス、例外文を外へ出さない。エラー型とOSコードだけで分類できるようにする。
        string safeId = eventId.Length is > 0 and <= 100 && eventId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            ? eventId : "logging.invalid_event";
        string details = error is null ? "" : $" error={error.GetType().Name} hresult=0x{error.HResult:X8}";
        // 呼び出し側が明示した失敗だけ、利用者が画面で見た文言を1行に整えて残す。
        if (error is not null && includeMessage)
        {
            details += $" message=\"{FailureText(error)}\"";
        }
        // 調査用の値は、行や項目を偽装できない文字だけにして残す。
        if (!string.IsNullOrWhiteSpace(fields))
        {
            details += " " + DebugFields(fields);
        }
        if (!_queue.Writer.TryWrite(Line(kind, safeId, details)))
        {
            Lose();
        }
    }

    /// @brief 例外の文言を1行にまとめる。改行と引用符でログの行や項目を偽装させず、利用者フォルダーの名前は残さない。
    internal static string FailureText(Exception error)
    {
        string message = error.Message;
        // 包み直した例外は内側の文言を含むことが多い。含まれていない原因だけを後ろに足す。
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (!message.Contains(inner.Message, StringComparison.Ordinal))
            {
                message += " <- " + inner.Message;
            }
        }
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3)
        {
            message = message.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        var text = new StringBuilder(Math.Min(message.Length, MaxFailureText));
        bool space = false;
        foreach (char c in message)
        {
            if (text.Length == MaxFailureText)
            {
                text.Append('…');
                break;
            }
            bool blank = char.IsControl(c) || char.IsWhiteSpace(c);
            // 連続する空白と改行は1つの空白にまとめる。
            if (blank && space)
            {
                continue;
            }
            text.Append(blank ? ' ' : c == '"' ? '\'' : c);
            space = blank;
        }
        return text.ToString().Trim();
    }

    /// @brief 調査用の key=value を1行・300文字までにし、英数字と区切り記号以外は '_' に置き換える。
    internal static string DebugFields(string fields)
    {
        const int MaxDebugText = 300;
        var text = new StringBuilder(Math.Min(fields.Trim().Length, MaxDebugText));
        foreach (char c in fields.Trim())
        {
            if (text.Length == MaxDebugText)
            {
                break;
            }
            text.Append(char.IsAsciiLetterOrDigit(c) || c is '=' or '.' or '_' or '-' or ':' or ',' or '/' or ' ' ? c : '_');
        }
        return text.ToString();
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
