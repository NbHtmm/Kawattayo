using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TrafficLab;

// One review session per format designer. Candidates are drafts and never serialized.
internal sealed class TranslationReview : IDisposable
{
    internal sealed record Input(string Key, string Japanese, string English, string[] Terms);
    private sealed record Candidate(Input Input, string English);
    internal sealed record Failure(Input Input, string Reason, string Reply)
    {
        internal string Tooltip => $"AI生成に失敗: {Reason}\n\nAIの返答:\n{Reply ?? "（なし）"}";
    }

    private readonly Dictionary<string, Failure> failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Candidate> candidates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Input> queued = new(StringComparer.Ordinal);
    private CancellationTokenSource operation;
    internal event Action Changed;
    internal bool Running => operation != null;
    internal string Status { get; private set; } = "";

    internal string Find(string key, string japanese, string english) =>
        candidates.TryGetValue(key, out var candidate) && Matches(candidate.Input, key, japanese, english) ? candidate.English : null;

    internal Failure FindFailure(string key, string japanese, string english) =>
        failures.TryGetValue(key, out var failure) && Matches(failure.Input, key, japanese, english) ? failure : null;

    internal bool IsQueued(string key, string japanese, string english) =>
        queued.TryGetValue(key, out var input) && Matches(input, key, japanese, english);

    private static bool Matches(Input input, string key, string japanese, string english) =>
        input.Key == key && input.Japanese == japanese && input.English == english;

    internal void Discard(string key)
    {
        if (candidates.Remove(key)) Changed?.Invoke();
    }

    internal async Task Start(Input[] inputs, Func<CancellationToken, Task> verify,
        Func<(string Japanese, string[] RequiredEnglish)[], CancellationToken, Task<string[]>> translate)
    {
        if (Running || inputs.Length == 0) return;
        using var job = new CancellationTokenSource();
        operation = job;
        var groups = inputs.GroupBy(x => x.Japanese, StringComparer.Ordinal).ToArray();
        foreach (var input in inputs)
        {
            queued[input.Key] = input;
            failures.Remove(input.Key);
        }
        int completed = 0, proposed = 0, failed = 0;
        void Fail(Input row, string reason, string reply)
        {
            if (!queued.Remove(row.Key)) return;
            failures[row.Key] = new(row, reason, reply);
            failed++;
        }
        try
        {
            Update($"AI翻訳中: 0 / {groups.Length} 件");
            await verify(job.Token);
            foreach (var batch in groups.Chunk(12))
            {
                var args = batch.Select(group => (group.Key, group.First().Terms)).ToArray();
                string[] translated;
                try
                {
                    translated = await translate(args, job.Token);
                }
                catch (Exception ex) when (!job.IsCancellationRequested &&
                    ex is TranslationResponseException or HttpRequestException or OperationCanceledException)
                {
                    var response = ex as TranslationResponseException;
                    string reason = response?.Message ?? (ex is OperationCanceledException
                        ? "AI APIの応答がタイムアウトしました。" : "AI APIとの通信に失敗しました。");
                    foreach (var row in batch.SelectMany(group => group)) Fail(row, reason, response?.Reply);
                    completed += batch.Length;
                    Update($"AI翻訳中: {completed} / {groups.Length} 件（失敗 {failed} 件）");
                    continue;
                }
                job.Token.ThrowIfCancellationRequested();
                for (int i = 0; i < batch.Length; i++)
                {
                    string en = NameDictionary.VerifyTerms(translated[i], args[i].Terms);
                    foreach (var row in batch[i])
                    {
                        if (en == null)
                        {
                            Fail(row, "英名に使えない形式、または指定した専門用語が含まれていません。",
                                TranslationResponseException.Preview(translated[i]));
                            continue;
                        }
                        if (!queued.Remove(row.Key) || en == row.English) continue;
                        candidates[row.Key] = new(row, en);
                        proposed++;
                    }
                }
                completed += batch.Length;
                Update($"AI翻訳中: {completed} / {groups.Length} 件");
            }
            Update($"AI翻訳完了: 候補 {proposed} 件、失敗 {failed} 件。");
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or JsonException or
            KeyNotFoundException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
        {
            if (!job.IsCancellationRequested)
                Update(ex is InvalidDataException ? ex.Message : "AI翻訳が途中で止まりました。接続設定を確認してください。");
        }
        finally
        {
            if (operation == job)
            {
                operation = null;
                queued.Clear();
                Changed?.Invoke();
            }
        }
    }

    internal void Invalidate(string key)
    {
        bool changed = candidates.Remove(key) | failures.Remove(key);
        if (queued.Remove(key) || changed) Changed?.Invoke();
    }

    internal void Reset()
    {
        operation?.Cancel();
        operation = null;
        queued.Clear();
        candidates.Clear();
        failures.Clear();
        Update("");
    }

    private void Update(string status)
    {
        Status = status;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Changed = null;
        Reset();
    }
}
