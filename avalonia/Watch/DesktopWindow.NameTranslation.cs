using System.Net.Http;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace ShareFileWatch;

internal sealed partial class DesktopWindow
{
    /// @brief 保存済みのAPIキーの代わりにキー欄へ入れる値。画面には ● で表示し、本物のキーは戻さない。
    private const string SavedKeyMask = "************";

    /// @brief 翻訳AIの設定欄。保存・一覧取得・接続確認で共有する。
    private sealed record NameTranslationInputs(TextBox Url, ComboBox Model, TextBox Key, TextBlock KeyState, TextBlock Status);

    /// @brief メッセージ定義の和名・英名を補う翻訳AIの接続先を設定する。APIキーは暗号化して保存し、画面には戻さない。
    private Control BuildNameTranslationOptions()
    {
        var current = __state.NameTranslation;
        var url = new TextBox { Text = current?.BaseUrl ?? "", PlaceholderText = "例: https://api.openai.com/v1", MaxLength = 300 };
        var model = new ComboBox
        {
            IsEditable = true, Text = current?.Model ?? "", PlaceholderText = "「一覧を取得」で選ぶか、機種名を入力",
            HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 320
        };
        var key = new TextBox { PasswordChar = '●', MaxLength = 400, PlaceholderText = "キー不要の接続先では空欄" };
        var keyState = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Opacity = 0.8 };
        var inputs = new NameTranslationInputs(url, model, key, keyState, IntegrationText(""));
        ShowSavedKey(inputs, current?.ProtectedKey ?? "");
        // 保存済みの印（●）は、入力を始めたら丸ごと置き換える。
        key.GotFocus += (_, _) =>
        {
            // 印のままのときだけ全選択し、入力途中のキーは選択し直さない。
            if (key.Text == SavedKeyMask)
            {
                key.SelectAll();
            }
        };
        key.TextChanged += (_, _) => UpdateKeyState(inputs);
        AutomationProperties.SetName(url, "翻訳AIの接続先");
        AutomationProperties.SetName(model, "翻訳AIの機種");
        AutomationProperties.SetName(key, "翻訳AIのAPIキー");
        AutomationProperties.SetAutomationId(keyState, "NameTranslationKeyState");

        var fetch = new Button { Content = "一覧を取得" };
        ToolTip.SetTip(fetch, "入力中の接続先とAPIキーで、使える機種の一覧を取得します（OpenAI 互換の models）。");
        fetch.Click += async (_, _) =>
        {
            fetch.IsEnabled = false;
            try
            {
                await LoadTranslationModels(inputs);
            }
            finally
            {
                fetch.IsEnabled = true;
            }
        };
        var save = Button("翻訳AIの設定を保存", () => SaveNameTranslation(inputs));
        var clear = Button("設定を削除", () =>
        {
            __state.NameTranslation = null;
            __monitor.UpdateSettings();
            url.Text = model.Text = "";
            model.ItemsSource = null;
            ShowSavedKey(inputs, "");
            inputs.Status.Text = "翻訳AIの設定を削除しました。";
        });
        var test = new Button { Content = "接続を試す" };
        ToolTip.SetTip(test, "入力中の接続先・機種・APIキーで「状態要求」を英訳して確かめます。保存はしません。");
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            try
            {
                await TestNameTranslation(inputs);
            }
            finally
            {
                test.IsEnabled = true;
            }
        };

        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto"), RowSpacing = 6 };
        PlaceOption(form, new TextBlock { Text = "接続先", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 0, 0);
        PlaceOption(form, url, 0, 1, span: 2);
        PlaceOption(form, new TextBlock { Text = "機種", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 1, 0);
        PlaceOption(form, model, 1, 1);
        fetch.Margin = new Thickness(6, 0, 0, 0);
        PlaceOption(form, fetch, 1, 2);
        PlaceOption(form, new TextBlock { Text = "APIキー", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 2, 0);
        PlaceOption(form, key, 2, 1);
        PlaceOption(form, keyState, 2, 2);
        return OptionGroup("名前の自動翻訳 · AI",
            IntegrationText("メッセージ定義の画面で、和名・英名の片方だけを入力したときに、もう片方を AI の翻訳で補います。"
                + "OpenAI 互換（chat/completions）の接続先を指定してください。"),
            IntegrationText("送信するのは、翻訳する名前（和名・英名）だけです。通信データや定義の他の内容は送りません。"
                + "APIキーは Windows のユーザー単位で暗号化して settings.json に保存し、他の PC・ユーザーでは読めません。"),
            form, Bar(save, test, clear), inputs.Status);
    }

    private static void PlaceOption(Grid grid, Control control, int row, int column, int span = 1)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, span);
        grid.Children.Add(control);
    }

    /// @brief 保存済みのキーがあれば ● で示し、なければ空欄にする。
    private void ShowSavedKey(NameTranslationInputs inputs, string protectedKey)
    {
        inputs.Key.Text = protectedKey.Length > 0 ? SavedKeyMask : "";
        UpdateKeyState(inputs);
    }

    /// @brief キー欄の横に、保存済み・入力中・削除予定・なしのどれかを示す。
    private void UpdateKeyState(NameTranslationInputs inputs)
    {
        string typed = inputs.Key.Text ?? "";
        bool saved = !string.IsNullOrEmpty(__state.NameTranslation?.ProtectedKey);
        inputs.KeyState.Text = typed == SavedKeyMask ? "● 保存済み"
            : typed.Length > 0 ? "未保存（保存で置き換え）"
            : saved ? "空欄で保存するとキーを削除" : "キーなし";
    }

    /// @brief キー欄の値から、送信に使う平文のキーを求める。● のままなら保存済みのキーを使う。
    private string? PlainKey(NameTranslationInputs inputs)
    {
        string typed = inputs.Key.Text ?? "";
        // 保存済みの印のままなら、保存してあるキーを復号して使う。
        if (typed == SavedKeyMask)
        {
            return NameTranslator.UnprotectKey(__state.NameTranslation?.ProtectedKey);
        }
        return typed.Trim();
    }

    /// @brief 入力中の接続先とキーで機種の一覧を取得し、機種欄の候補にする。入力済みの機種名は残す。
    private async Task LoadTranslationModels(NameTranslationInputs inputs)
    {
        string baseUrl = inputs.Url.Text?.Trim() ?? "";
        // 接続先がないと一覧の場所が決まらない。
        if (baseUrl.Length == 0)
        {
            inputs.Status.Text = "先に接続先を入力してください。";
            return;
        }
        string? key = PlainKey(inputs);
        // 保存したキーを読めないときは、入力し直してもらう。
        if (key is null)
        {
            inputs.Status.Text = "保存したAPIキーを読めません。APIキーを入力し直してください。";
            return;
        }
        inputs.Status.Text = "機種の一覧を取得しています…";
        try
        {
            string[] models = await NameTranslator.ListModelsAsync(NameTranslator.Shared, baseUrl, key, CancellationToken.None);
            string typed = inputs.Model.Text ?? "";
            inputs.Model.ItemsSource = models;
            inputs.Model.Text = typed;
            inputs.Status.Text = models.Length == 0
                ? "接続先は機種を返しませんでした。機種名を直接入力してください。"
                : $"{models.Length} 件の機種を取得しました。機種欄の ▼ から選んで保存してください。";
            // 未入力なら一覧を開いて、選ぶ操作へつなげる。
            if (models.Length > 0 && typed.Length == 0)
            {
                inputs.Model.IsDropDownOpen = true;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidDataException or ArgumentException or IOException)
        {
            inputs.Status.Text = error.Message;
        }
    }

    /// @brief 入力中の接続先・機種・APIキーで「状態要求」を英訳して、接続を確かめる。保存はしない。
    private async Task TestNameTranslation(NameTranslationInputs inputs)
    {
        string baseUrl = inputs.Url.Text?.Trim() ?? "";
        string model = inputs.Model.Text?.Trim() ?? "";
        // 接続先と機種がそろわないと試せない。
        if (baseUrl.Length == 0 || model.Length == 0)
        {
            inputs.Status.Text = "接続先と機種を入力してください。";
            return;
        }
        string? key = PlainKey(inputs);
        // 保存したキーを読めないときは、入力し直してもらう。
        if (key is null)
        {
            inputs.Status.Text = "保存したAPIキーを読めません。APIキーを入力し直してください。";
            return;
        }
        var options = new NameTranslationOptions { BaseUrl = baseUrl, Model = model, ProtectedKey = NameTranslator.ProtectKey(key) };
        inputs.Status.Text = "「状態要求」を英訳しています…";
        try
        {
            string[] result = await NameTranslator.TranslateAsync(NameTranslator.Shared, options, ["状態要求"], true, CancellationToken.None);
            bool unsaved = !SameAsSaved(options, inputs);
            inputs.Status.Text = $"接続できました：状態要求 → {result[0]}" + (unsaved ? "　（入力中の値で確認しました。使うには保存してください）" : "");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidDataException or ArgumentException or IOException)
        {
            inputs.Status.Text = "接続できませんでした：" + error.Message;
        }
    }

    /// @brief 入力中の値が保存済みの設定と同じか（キーは ● のままなら同じとみなす）。
    private bool SameAsSaved(NameTranslationOptions options, NameTranslationInputs inputs) =>
        __state.NameTranslation is { } saved && saved.BaseUrl == options.BaseUrl && saved.Model == options.Model &&
        (inputs.Key.Text == SavedKeyMask || (inputs.Key.Text ?? "").Trim().Length == 0 && saved.ProtectedKey.Length == 0);

    private void SaveNameTranslation(NameTranslationInputs inputs)
    {
        string baseUrl = inputs.Url.Text?.Trim() ?? "";
        string name = inputs.Model.Text?.Trim() ?? "";
        try
        {
            // 接続先と機種はそろって必要。URL の誤りは保存前に知らせる。
            if (baseUrl.Length == 0 || name.Length == 0)
            {
                throw new ArgumentException("接続先と機種の両方を入力してください。");
            }
            // 機種名は設定に保存できる長さに限る。
            if (name.Length > NameTranslator.MaxModelLength)
            {
                throw new ArgumentException($"機種名は {NameTranslator.MaxModelLength} 文字までです。");
            }
            _ = NameTranslator.Endpoint(baseUrl);
            string typed = inputs.Key.Text ?? "";
            // ● のままなら保存済みのキーを引き継ぎ、空欄ならキーなし、それ以外は新しいキーとして暗号化する。
            string protectedKey = typed == SavedKeyMask ? __state.NameTranslation?.ProtectedKey ?? ""
                : typed.Trim().Length == 0 ? "" : NameTranslator.ProtectKey(typed.Trim());
            __state.NameTranslation = new NameTranslationOptions
            {
                BaseUrl = baseUrl, Model = name, ProtectedKey = protectedKey, AutoTranslate = __state.NameTranslation?.AutoTranslate ?? true
            };
            __monitor.UpdateSettings();
            ShowSavedKey(inputs, protectedKey);
            inputs.Status.Text = "翻訳AIの設定を保存しました。";
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
            inputs.Status.Text = error.Message;
        }
    }
}
