using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using TrafficLab;

namespace ShareFileWatch;

/// @brief お試し入力。項目ごとに値を入れると、その値で組み立てたバイト列を色分けして表示する。
/// 回数や分岐の値を変えると、送る項目に合わせて入力欄が増減する。入力した値は保存しない。
internal sealed partial class MessageDefinitionView
{
    private const int PreviewBytes = 512, TrialPageSize = 96;
    private int _trialPage;
    private readonly TextBlock _trialPageLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _trialPaging = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private Button? _trialPrevious, _trialNext;
    private readonly StackPanel _trialRows = new() { Spacing = 3 };
    private readonly TextBlock _trialProblem = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
    private readonly SelectableTextBlock _hex = new() { FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
    private readonly StackPanel _legend = new() { Spacing = 2 };
    private readonly Dictionary<string, string> _trialValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBox> _trialBoxes = new(StringComparer.Ordinal);
    private string _trialLayout = "";
    private MessageFormat? _trialFor;
    private bool _trialBinding;

    private Control BuildTrial()
    {
        AutomationProperties.SetAutomationId(_trialRows, "MessageDefinitionTrial");
        var reset = Command("お試しの値を初期値に戻す", "MessageDefinitionTrialReset", () =>
        {
            _trialValues.Clear();
            _trialLayout = "";
            ShowPreview();
        }, "入力したお試しの値を消し、初期値で組み立て直します。");
        _trialPrevious = Command("前の項目", "MessageDefinitionTrialPrevious", () => ChangeTrialPage(-1), "前の 96 項目を表示します。");
        _trialNext = Command("次の項目", "MessageDefinitionTrialNext", () => ChangeTrialPage(1), "次の 96 項目を表示します。");
        _trialPaging.Children.Add(_trialPrevious);
        _trialPaging.Children.Add(_trialPageLabel);
        _trialPaging.Children.Add(_trialNext);
        return new StackPanel
        {
            Margin = new Thickness(4, 8, 8, 12),
            Spacing = 8,
            Children =
            {
                Hint("値を入れると、下のバイト列に反映します（保存はしません）。空欄の項目は初期値を使います。繰り返しの回数や分岐の値を変えると、入力欄が増減します。"),
                _trialPaging, _trialRows, reset, _trialProblem,
                _hex, _legend
            }
        };
    }

    private void ChangeTrialPage(int direction)
    {
        _trialPage += direction;
        ShowPreview();
    }

    /// @brief 固定長の文字列・バイト列は、お試しでは短い値を埋めて試せるようにする。
    private static string? TrialInput(MessageField field, string? raw)
    {
        // 入力がない項目は、組み立て側で初期値を使う。
        if (raw is null)
        {
            return null;
        }
        bool fixedSize = !HasVariableBytes(field);
        // 数値と可変長は、入力をそのまま使う。
        if (field.Kind is "UInt" or "Padding" || !fixedSize)
        {
            return field.Kind == "Hex" ? string.Concat(raw.Where(c => !char.IsWhiteSpace(c))) : raw;
        }
        // 固定長に足りない分は、文字列なら空白、バイト列なら 00 で埋める（長すぎる値はそのまま渡して誤りを知らせる）。
        if (field.Kind == "Hex")
        {
            string hex = string.Concat(raw.Where(c => !char.IsWhiteSpace(c)));
            return hex.Length < field.Bytes * 2 ? hex.PadRight(field.Bytes * 2, '0') : hex;
        }
        int missing = field.Bytes - Format.Utf8.GetByteCount(raw);
        return missing > 0 ? raw + new string(' ', missing) : raw;
    }

    /// @brief お試しの値で組み立て直し、送る項目が変わったときだけ入力欄を作り直す。
    private void ShowPreview()
    {
        _hex.Inlines?.Clear();
        _legend.Children.Clear();
        _trialProblem.IsVisible = false;
        _trialPaging.IsVisible = false;
        // 別の定義に切り替えたら、前の定義のお試しの値は使わない。
        if (!ReferenceEquals(_trialFor, _current))
        {
            _trialFor = _current;
            _trialPage = 0;
            _trialValues.Clear();
            _trialLayout = "";
        }
        // 選択がないときは表示するものがない。
        if (_current is null || _current.IsEnum)
        {
            _trialRows.Children.Clear();
            _trialBoxes.Clear();
            _trialLayout = "";
            return;
        }
        _hex.Inlines ??= new InlineCollection();
        MessageFormat expanded;
        MessageField[] active;
        MessageCodec codec;
        try
        {
            expanded = new FormatSchema(_definitions).Expand(_current).Format;
            codec = new MessageCodec(expanded, allowPartialByteForPreview: _current.IsStructure);
            var selectorValues = expanded.Fields.Where(field => field.Kind == "UInt").ToDictionary(field => field.Name,
                field => TrialInput(field, _trialValues.GetValueOrDefault(field.Name)) ?? FormatSample.InitialValue(field), StringComparer.Ordinal);
            active = codec.ActiveFields(selectorValues, tolerant: true);
            codec.CheckPreviewSize(active);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException or IOException)
        {
            _trialRows.Children.Clear();
            _trialBoxes.Clear();
            _trialLayout = "";
            _hex.Inlines.Add(new Run("プレビューを表示できません：" + e.Message));
            return;
        }
        var activeNames = active.Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        // 長さを表す数値と、メッセージサイズは、組み立てた結果から自動で入る。
        var automatic = expanded.Fields.Where(field => codec.IsAutomatic(field.Name))
            .Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        int lastPage = Math.Max(0, (active.Length - 1) / TrialPageSize);
        _trialPage = Math.Clamp(_trialPage, 0, lastPage);
        int first = _trialPage * TrialPageSize;
        var page = active.Skip(first).Take(TrialPageSize).ToArray();
        _trialPaging.IsVisible = lastPage > 0;
        _trialPrevious!.IsEnabled = _trialPage > 0;
        _trialNext!.IsEnabled = _trialPage < lastPage;
        _trialPageLabel.Text = $"{first + 1}～{first + page.Length} / {active.Length} 項目";
        string layout = string.Join("\n", page.Select(field => field.Name));
        // 送る項目の並びが変わったときだけ入力欄を作り直し、入力中の欄のフォーカスを保つ。
        if (layout != _trialLayout)
        {
            RebuildTrialRows(page, automatic);
            _trialLayout = layout;
        }
        FormatSample sample;
        try
        {
            var inputs = expanded.Fields.Select(field => activeNames.Contains(field.Name)
                ? TrialInput(field, _trialValues.GetValueOrDefault(field.Name)) : null).ToArray();
            sample = FormatSample.Build(expanded, inputs, sharedPreview: _current.IsStructure);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or FormatException or OverflowException or IOException)
        {
            _trialProblem.Text = "この値では組み立てられません：" + e.Message;
            _trialProblem.IsVisible = true;
            return;
        }
        // 自動で決まる長さの欄には、組み立てた結果の値を出す。
        foreach (var range in sample.Fields.Where(range => range.Automatic))
        {
            // 入力欄が見つかったときだけ書き換える。
            if (_trialBoxes.TryGetValue(range.Name, out var box))
            {
                _trialBinding = true;
                box.Text = range.Value;
                _trialBinding = false;
            }
        }
        RenderHex(sample, expanded);
    }

    private static string TrialFieldNote(MessageField field, bool automatic)
    {
        // 自動項目は、何を数えて入れるかを区別して表示する。
        if (automatic)
        {
            return field.Kind == "Padding" ? $"自動（{field.AlignmentBytes} バイト境界まで0）"
                : field.Role == "Size" ? $"自動（メッセージの大きさ。{MessageDiagramLayout.SizeRule(field)}）"
                : "自動（後ろの項目のバイト数）";
        }

        // 数値の回数や終端は、利用者が直接入力する値ではない設定を添える。
        if (field.RepeatLimit > 0)
        {
            return $"繰り返しの回数（0～{field.RepeatLimit}）";
        }
        if (field.Kind == "UInt")
        {
            return RangeText(field).Replace("ビット", $"{field.Bits} ビット", StringComparison.Ordinal);
        }
        if (field.TerminatorHex is { } terminator)
        {
            return $"終端 {terminator}（自動付加）";
        }
        return HasVariableBytes(field) ? "可変長"
            : field.Kind == "Hex" ? $"16進 {field.Bytes * 2} 桁" : $"文字列 {field.Bytes} バイトまで";
    }

    private void RebuildTrialRows(MessageField[] active, HashSet<string> automatic)
    {
        string? focused = _trialBoxes.FirstOrDefault(pair => pair.Value.IsFocused).Key;
        _trialRows.Children.Clear();
        _trialBoxes.Clear();
        foreach (var field in active)
        {
            bool isAutomatic = automatic.Contains(field.Name);
            int depth = field.Name.Count(c => c is '.' or '[');
            string label = string.IsNullOrWhiteSpace(field.Names?.Japanese) ? field.Name : $"{field.Name}（{field.Names.Japanese}）";
            var box = new TextBox
            {
                Text = isAutomatic ? "" : _trialValues.GetValueOrDefault(field.Name) ?? FormatSample.InitialValue(field).TrimEnd(),
                IsReadOnly = isAutomatic, MaxLength = Format.MaxMessageBytes * 2, Width = 260, HorizontalAlignment = HorizontalAlignment.Left
            };
            AutomationProperties.SetName(box, "お試し " + field.Name);
            // お試しの値は定義に含めないため、欄の中の取り消しに任せる。
            box.Classes.Add(LocalUndoClass);
            string name = field.Name;
            box.TextChanged += (_, _) =>
            {
                // 画面側で書き込んだ値（自動の長さ・作り直し）は、利用者の入力として扱わない。
                if (_trialBinding || isAutomatic)
                {
                    return;
                }
                string text = box.Text ?? "";
                // 値が変わったときだけ組み立て直す（作り直し直後の遅れた通知を無視する）。
                if (_trialValues.TryGetValue(name, out var before) ? before == text : text == FormatSample.InitialValue(field).TrimEnd())
                {
                    return;
                }
                _trialValues[name] = text;
                ShowPreview();
            };
            string note = TrialFieldNote(field, isAutomatic);
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(depth * 14, 0, 0, 0),
                Children =
                {
                    new TextBlock { Text = label, Width = Math.Max(120, 240 - depth * 14), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                    box,
                    new TextBlock { Text = note, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center }
                }
            };
            if (!isAutomatic && NewEnumValuePicker(field.EnumType, box) is { } enumPicker)
            {
                line.Children.Insert(2, enumPicker);
            }
            ToolTip.SetTip(line.Children[0], label);
            _trialRows.Children.Add(line);
            _trialBoxes[field.Name] = box;
        }
        // 入力中だった欄が残っていれば、フォーカスを戻して入力を続けられるようにする。
        if (focused is not null && _trialBoxes.TryGetValue(focused, out var again))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                again.Focus();
                again.CaretIndex = again.Text?.Length ?? 0;
            });
        }
    }

    /// @brief 組み立てたバイト列を、項目ごとに色分けして表示する。
    private void RenderHex(FormatSample sample, MessageFormat expanded)
    {
        int shown = Math.Min(sample.Bytes.Length, PreviewBytes);
        var text = new StringBuilder();
        int lastColor = -2;
        void Flush()
        {
            // まとめた文字がないときは区切りを作らない。
            if (text.Length == 0)
            {
                return;
            }
            _hex.Inlines!.Add(new Run(text.ToString()) { Background = lastColor >= 0 ? FieldColors[lastColor % FieldColors.Length] : null });
            text.Clear();
        }
        for (int i = 0; i < shown; i++)
        {
            // 16 バイトごとに改行し、先頭に位置を付ける。
            if (i % 16 == 0)
            {
                Flush();
                lastColor = -1;
                text.Append(i == 0 ? "" : "\n").Append(i.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
            }
            int color = Array.FindIndex(sample.Fields, field => field.ContainsBit(i * 8));
            // 色が変わる位置で区切り、同じ項目のバイトはまとめて塗る。
            if (color != lastColor)
            {
                Flush();
                lastColor = color;
            }
            text.Append(sample.Bytes[i].ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
        }
        Flush();
        // 長いメッセージは先頭だけを表示し、省略したことを示す。
        if (sample.Bytes.Length > shown)
        {
            _hex.Inlines!.Add(new Run($"\n… 以降 {sample.Bytes.Length - shown} バイトは省略"));
        }
        // 項目がすべて可変長で空のときも、空であることを示す。
        if (sample.Bytes.Length == 0)
        {
            _hex.Inlines!.Add(new Run("（0 バイト）"));
        }
        var fieldsByName = expanded.Fields.ToDictionary(field => field.Name, StringComparer.Ordinal);
        for (int i = _trialPage * TrialPageSize; i < Math.Min(sample.Fields.Length, (_trialPage + 1) * TrialPageSize); i++)
        {
            _legend.Children.Add(LegendRow(sample.Fields[i], fieldsByName.GetValueOrDefault(sample.Fields[i].Name), i));
        }
        _legend.Children.Add(Hint($"合計 {sample.Bytes.Length} バイト"));
    }

    private static Control LegendRow(SampleField sample, MessageField? field, int index)
    {
        string position = sample.Start % 8 == 0
            ? $"{sample.Start / 8} バイト目から"
            : $"{sample.Start / 8} バイト目の {sample.Start % 8} ビット目から";
        string width = field?.Kind == "UInt" ? $"{sample.Width} ビット" : $"{sample.Width / 8} バイト";
        string name = string.IsNullOrWhiteSpace(field?.Names?.Japanese) ? sample.Name : $"{sample.Name}（{field.Names.Japanese}）";
        string flags = (field?.IsHeader == true ? "　ヘッダ" : "") + (sample.Automatic ? (field?.Role == "Size" ? "　メッセージサイズを自動で設定" : "　長さを自動で設定") : "")
            + (field?.Conditions is { Length: > 0 } || field?.Repeats is { Length: > 0 } ? "　条件付き" : "");
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children =
            {
                new Border { Width = 14, Height = 14, Background = FieldColors[index % FieldColors.Length], VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = $"{name}　{position} {width}{flags}" }
            }
        };
    }
}
