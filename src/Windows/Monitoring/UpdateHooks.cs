using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace ShareFileWatch;

internal sealed record HookRule(string Target, string Executable, string[] Arguments, int WaitSeconds);

internal sealed record HookSettings(Dictionary<Guid, HookRule> Rules, Dictionary<Guid, byte[]> Approvals);

[JsonSerializable(typeof(Dictionary<Guid, HookRule>))]
[JsonSerializable(typeof(HookRule))]
[JsonSerializable(typeof(HookSettings))]
internal sealed partial class HookJsonContext : JsonSerializerContext;

internal interface IUpdateHooks : IDisposable
{
    HookRule? Get(Guid id, string target);
    HookRule? Draft(Guid id, string target) => Get(id, target);
    string Status(Guid id);
    void Set(Guid id, HookRule? rule);
    void Disable(Guid id);
    void Enqueue(Guid id, HookRule rule, string path, Fingerprint expected);
}

internal sealed class UpdateHooks : IUpdateHooks
{
    internal const string FileName = "hooks.json";
    private readonly string file;
    private readonly Dictionary<Guid, HookRule> drafts = [];
    private readonly Dictionary<Guid, byte[]> approvals = [];
    private readonly ConcurrentDictionary<Guid, HookRule> rules;
    private readonly ConcurrentDictionary<Guid, string> results = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<Job> queue = Channel.CreateBounded<Job>(new BoundedChannelOptions(4096) { SingleReader = true });
    private readonly Task runner;
    private readonly string? loadError;
    private sealed record Job(Guid Id, HookRule Rule, string Path, Fingerprint Expected, long Due);

    internal UpdateHooks(string profile, string? storage = null)
    {
        file = Path.GetFullPath(storage ?? Path.Combine(profile, FileName));
        rules = new();
        try
        {
            var settings = Load(file, storage is null ? LegacyPath(profile) : null);
            foreach (var entry in settings.Rules)
            {
                if (entry.Value is not { Arguments: not null, Executable: not null, Target: not null, WaitSeconds: >= 0 and <= 300 })
                    continue;
                drafts[entry.Key] = entry.Value;
                if (settings.Approvals.TryGetValue(entry.Key, out var token) && token is { Length: > 0 and <= 4096 } &&
                    HookApproval.Matches(file, entry.Key, entry.Value, token))
                {
                    rules[entry.Key] = entry.Value;
                    approvals[entry.Key] = token;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { loadError = "フック設定を読めません：" + error.Message; }
        runner = Task.Run(() => Run(stop.Token));
    }

    private static string? LegacyPath(string profile)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(profile).ToUpperInvariant())));
        return Path.Combine(local, "Kawattayo", "Hooks", key + ".json");
    }

    private static HookSettings Load(string file, string? legacy)
    {
        try
        {
            using var input = File.OpenRead(file);
            if (input.Length > 4 * 1024 * 1024) throw new IOException("フック設定が大きすぎます。");
            var settings = JsonSerializer.Deserialize(input, HookJsonContext.Default.HookSettings);
            return settings is { Rules: not null, Approvals: not null } ? settings :
                throw new IOException("フック設定の形式が不正です。");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (legacy is null) return new([], []);
            try
            {
                using var input = File.OpenRead(legacy);
                if (input.Length > 4 * 1024 * 1024) throw new IOException("旧フック設定が大きすぎます。");
                return new(JsonSerializer.Deserialize(input, HookJsonContext.Default.DictionaryGuidHookRule) ?? [], []);
            }
            catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException) { return new([], []); }
        }
    }

    public HookRule? Draft(Guid id, string target) =>
        drafts.TryGetValue(id, out var rule) && string.Equals(rule.Target, target, StringComparison.OrdinalIgnoreCase) ? rule : null;

    public HookRule? Get(Guid id, string target) =>
        rules.TryGetValue(id, out var rule) && string.Equals(rule.Target, target, StringComparison.OrdinalIgnoreCase) ? rule : null;
    public string Status(Guid id) => results.GetValueOrDefault(id) ?? loadError ??
        (drafts.ContainsKey(id) && !rules.ContainsKey(id) ? "未承認です。設定を確認し、有効にして保存してください。" : "実行履歴はありません。");

    public void Set(Guid id, HookRule? rule)
    {
        if (loadError is not null) throw new IOException(loadError);
        if (rule is not null) ValidateExecutable(rule.Executable);
        var next = new Dictionary<Guid, HookRule>(drafts);
        var nextApprovals = new Dictionary<Guid, byte[]>(approvals);
        if (rule is null)
        {
            next.Remove(id);
            nextApprovals.Remove(id);
        }
        else
        {
            next[id] = rule;
            nextApprovals[id] = HookApproval.Create(file, id, rule);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        DurableFile.Publish(file, DurableFile.WriteMode.Overwrite, output =>
            JsonSerializer.Serialize(output, new HookSettings(next, nextApprovals), HookJsonContext.Default.HookSettings));

        if (rule is null)
        {
            drafts.Remove(id);
            approvals.Remove(id);
            rules.TryRemove(id, out _);
        }
        else
        {
            drafts[id] = rule;
            approvals[id] = nextApprovals[id];
            rules[id] = rule;
        }
        results.TryRemove(id, out _);
    }

    // 登録解除後には待機中の実行も取り消す。GUID は新規登録と共有しない。
    public void Disable(Guid id)
    {
        rules.TryRemove(id, out _);
        results.TryRemove(id, out _);
    }

    public void Enqueue(Guid id, HookRule rule, string path, Fingerprint expected)
    {
        var job = new Job(id, rule, path, expected, Environment.TickCount64 + rule.WaitSeconds * 1000L);
        if (!queue.Writer.TryWrite(job)) results[id] = "フックの待ち行列が満杯のため、一部実行を見送りました。";
    }

    private async Task Run(CancellationToken token)
    {
        try
        {
            await foreach (var job in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (Get(job.Id, job.Rule.Target) != job.Rule) continue;
                long delay = job.Due - Environment.TickCount64;
                if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), token).ConfigureAwait(false);
                await Execute(job, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task Execute(Job job, CancellationToken token)
    {
        if (Get(job.Id, job.Rule.Target) != job.Rule) return;
        try
        {
            token.ThrowIfCancellationRequested();
            // 安定待ちの間に変わった版は走らせない。新しい版を検知すれば別途キューに入る。
            if (FileProbe.Read(job.Path).Fingerprint != job.Expected)
            {
                results[job.Id] = "再更新されたか読み取れないため実行しませんでした：" + job.Path;
                return;
            }
            ValidateExecutable(job.Rule.Executable);
            if (Get(job.Id, job.Rule.Target) != job.Rule || token.IsCancellationRequested) return;
            try
            {
                var result = await WindowsCommandRunner.Shared.RunAsync(Command(job.Rule, job.Path),
                    TimeSpan.FromMinutes(2), token, captureOutput: false, stopProcessOnCancellation: false).ConfigureAwait(false);
                results[job.Id] = $"終了コード {result.ExitCode}：{job.Path}";
            }
            catch (TimeoutException) { results[job.Id] = "実行がタイムアウトしました：" + job.Path; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception)
        {
            AppLog.Warning("monitor.hook.failed", error);
            results[job.Id] = "フック実行失敗：" + error.Message;
        }
    }

    internal static ProcessStartInfo StartInfo(HookRule rule, string path) =>
        WindowsCommandRunner.StartInfo(Command(rule, path), capture: false, hideWindow: true);

    // 外部ユーザーが命名したパスも、一つのリテラル引数として渡す。
    private static ProcessCommand Command(HookRule rule, string path) =>
        new(rule.Executable, [..rule.Arguments, path], Path.GetDirectoryName(rule.Executable));

    private static void ValidateExecutable(string path) =>
        ValidateExecutable(path, static drive => new DriveInfo(drive).DriveType, File.Exists, File.GetAttributes);

    // Keep path decisions testable without probing a real drive or launching the configured command.
    internal static void ValidateExecutable(string path, Func<string, DriveType> driveType,
        Func<string, bool> fileExists, Func<string, FileAttributes> attributes)
    {
        if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
            Path.GetPathRoot(path) is not { Length: 3 } drive || driveType(drive) != DriveType.Fixed || !fileExists(path))
            throw new IOException("ローカル固定ドライブ上の存在する .exe を選んでください。");
        if (Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is
            "cmd" or "powershell" or "pwsh" or "wscript" or "cscript" or "mshta" or "bash" or "sh" or "wsl")
            throw new IOException("シェルやスクリプトホストは直接指定せず、ファイルを引数に取る実行ファイルを指定してください。");
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            if ((attributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("リンクやジャンクション経由の実行ファイルは登録できません。");
    }

    public void Dispose()
    {
        queue.Writer.TryComplete();
        stop.Cancel();
        _ = runner.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
