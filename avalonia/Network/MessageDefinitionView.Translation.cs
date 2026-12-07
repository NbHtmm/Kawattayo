using System.Net.Http;
using TrafficLab;

namespace ShareFileWatch;

/// @brief 和名・英名の片方だけが入力された名前を、共通設定の翻訳AIでもう片方に補う。
internal sealed partial class MessageDefinitionView
{
    /// @brief 翻訳を依頼する1件。Source を訳して、まだ空の側へ Apply で書き込む。
    private sealed record NameSlot(string Source, bool ToEnglish, Func<bool> StillEmpty, Action<string> Apply);

    /// @brief 共通設定の翻訳AI。設定がなければ null を返す。
    internal Func<NameTranslationOptions?> TranslationOptions { get; init; } = () => null;

    /// @brief 翻訳の通信を差し替える（試験用）。既定は共有の HTTP クライアントで翻訳AIを呼ぶ。
    internal Func<NameTranslationOptions, IReadOnlyList<string>, bool, CancellationToken, Task<string[]>> Translate { get; init; } =
        (options, names, toEnglish, token) => NameTranslator.TranslateAsync(NameTranslator.Shared, options, names, toEnglish, token);

    // 自動の翻訳は、同じ名前を何度も送らないよう1度だけ試す（失敗した名前もボタンで再度試せる）。
    private readonly HashSet<string> _autoTried = new(StringComparer.Ordinal);
    private bool _translating;

    /// @brief 入力欄からフォーカスが外れたときの自動補完。翻訳AIが未設定なら何もしない。
    private Task AutoTranslate() => AutoTranslateEnabled ? TranslateMissing(explicitRequest: false) : Task.CompletedTask;

    /// @brief 選択中の定義で、和名・英名の片方だけが入力された名前を集める。
    private List<NameSlot> MissingNames()
    {
        var slots = new List<NameSlot>();
        // 選択がないときは集める名前がない。
        if (_current is null)
        {
            return slots;
        }
        var format = _current;
        void Collect(Func<ProtocolNames?> read, Action<ProtocolNames> write, Action<string, bool> show)
        {
            var names = read();
            string japanese = names?.Japanese ?? "", english = names?.English ?? "";
            // 両方そろっている・両方空の名前は訳さない。
            if ((japanese.Length == 0) == (english.Length == 0))
            {
                return;
            }
            bool toEnglish = english.Length == 0;
            slots.Add(new NameSlot(toEnglish ? japanese : english, toEnglish,
                () => toEnglish ? string.IsNullOrEmpty(read()?.English) : string.IsNullOrEmpty(read()?.Japanese),
                text =>
                {
                    var now = read();
                    write(ProtocolNames.Create(toEnglish ? now?.Japanese : text, toEnglish ? text : now?.English, now?.Code, now?.Description));
                    show(text, toEnglish);
                }));
        }
        Collect(() => format.Names, names => format.Names = names, (text, toEnglish) =>
        {
            // 表示中の定義なら、入力欄にも反映する。
            if (ReferenceEquals(_current, format))
            {
                _binding = true;
                (toEnglish ? _english : _japanese).Text = text;
                _binding = false;
                RefreshListLabels();
            }
        });
        foreach (var field in format.Fields)
        {
            var target = field;
            Collect(() => target.Names, names => target.Names = names, (text, toEnglish) =>
            {
                var row = _rows.FirstOrDefault(item => ReferenceEquals(item.Field, target));
                // 表示中の行があれば、入力欄にも反映する。
                if (row is not null)
                {
                    _binding = true;
                    (toEnglish ? row.English : row.Japanese).Text = text;
                    _binding = false;
                }
            });
        }
        return slots;
    }

    /// @brief 片方だけの名前を翻訳で補う。explicitRequest はボタンから呼ばれたことを表し、結果や理由を必ず知らせる。
    internal async Task TranslateMissing(bool explicitRequest)
    {
        var options = TranslationOptions();
        // 翻訳AIが未設定なら、ボタンのときだけ設定場所を案内する。
        if (!NameTranslator.IsConfigured(options))
        {
            if (explicitRequest)
            {
                SetStatus("翻訳AIが未設定です。共通設定の「外部プログラム連携」→「名前の自動翻訳 · AI」で接続先と機種を設定してください。");
            }
            return;
        }
        // 前の翻訳が終わるまで、重ねて送らない。
        if (_translating)
        {
            return;
        }
        var slots = MissingNames().Where(slot => explicitRequest || _autoTried.Add((slot.ToEnglish ? "en:" : "ja:") + slot.Source)).ToList();
        // 補う名前がなければ通信しない。
        if (slots.Count == 0)
        {
            if (explicitRequest)
            {
                SetStatus("和名・英名の片方だけが入力された名前はありません。");
            }
            return;
        }
        _translating = true;
        SetStatus($"{slots.Count} 件の名前を翻訳しています…");
        int applied = 0;
        try
        {
            foreach (var group in slots.GroupBy(slot => slot.ToEnglish))
            {
                var batch = group.Take(NameTranslator.MaxNames).ToArray();
                string[] result = await Translate(options!, batch.Select(slot => slot.Source).ToArray(), group.Key, CancellationToken.None);
                for (int i = 0; i < batch.Length; i++)
                {
                    // 待っている間に利用者が入力した名前は上書きしない。
                    if (!batch[i].StillEmpty())
                    {
                        continue;
                    }
                    batch[i].Apply(result[i]);
                    applied++;
                }
            }
            // 書き込んだ名前があれば未保存にして、検証と一覧の表示を更新する。
            if (applied > 0)
            {
                MarkChanged();
            }
            SetStatus($"翻訳AIで {applied} 件の名前を補いました。内容を確認してください。");
            AppLog.Debug("message_definitions.translated", $"requested={slots.Count} applied={applied}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or ArgumentException or IOException)
        {
            AppLog.Warning("message_definitions.translate_failed", e);
            SetStatus("名前を翻訳できませんでした：" + e.Message);
        }
        finally
        {
            _translating = false;
        }
    }
}
