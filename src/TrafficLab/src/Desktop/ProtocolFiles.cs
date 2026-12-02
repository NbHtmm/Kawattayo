using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;

namespace TrafficLab;

internal static class ProtocolFiles
{
    private const string DefinitionFilter = "通信ラボ定義 (*.tlproto.json)|*.tlproto.json|JSON (*.json)|*.json";

    internal static string ChooseDefinition(IWin32Window owner)
    {
        using var dialog = new OpenFileDialog {
            Title = "通信ラボの定義JSONを開く", Filter = DefinitionFilter, CheckFileExists = true
        };
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
    }

    internal static void SaveDefinitions(IWin32Window owner, FormatDesigner designer) =>
        Run(owner, "定義JSONを保存", () => {
            string json = ProtocolDocument.Write(designer.Snapshot());
            using var dialog = new SaveFileDialog {
                Title = "通信ラボの定義JSONを保存", Filter = DefinitionFilter,
                DefaultExt = "json", AddExtension = true, FileName = "protocol.tlproto.json"
            };
            if (dialog.ShowDialog(owner) == DialogResult.OK)
                WriteAtomic(dialog.FileName, Format.Utf8.GetBytes(json));
        });

    internal static void LoadDefinitions(IWin32Window owner, FormatDesigner designer) =>
        Run(owner, "定義JSONを開く", () => {
            string path = ChooseDefinition(owner);
            if (path == null) return;
            var definitions = ProtocolDocument.Load(path);
            if (MessageBox.Show(owner,
                "編集中のメッセージ形式を読み込んだ定義に置き換えます。\n応答シーケンスは残ります。形式名を変更した場合は、読み込み後に「入力を確認」で参照先を確認してください。",
                "定義JSONを開く", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                designer.LoadFormats(definitions);
        });

    internal static void Run(IWin32Window owner, string title, Action action)
    {
        try { action(); }
        catch (Exception e) when (IsInputError(e))
        {
            MessageBox.Show(owner, e.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static bool IsInputError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or JsonException;

    internal static byte[] Generate(IReadOnlyList<MessageFormat> definitions, bool portable) =>
        portable ? PortableCodecGenerator.Generate(definitions)
            : Format.Utf8.GetBytes(CodecSourceGenerator.Generate(definitions));

    internal static int GenerateFromCommandLine(string[] args)
    {
        if (args.Length != 3) return 2;
        string input = args[1], output = args[2];
        try
        {
            bool portable = Path.GetExtension(output).Equals(".zip", StringComparison.OrdinalIgnoreCase);
            if (!portable && !Path.GetExtension(output).Equals(".cs", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("出力ファイルは .zip または .cs を指定してください。");
            if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("入力とは別の出力ファイル名を指定してください。");
            WriteAtomic(output, Generate(ProtocolDocument.Load(input), portable));
            return 0;
        }
        catch (Exception e) when (IsInputError(e))
        {
            string diagnostic = output + ".error.txt";
            try
            {
                if (!string.Equals(Path.GetFullPath(input), Path.GetFullPath(diagnostic), StringComparison.OrdinalIgnoreCase))
                    WriteAtomic(diagnostic, Format.Utf8.GetBytes(e.Message + Environment.NewLine));
            }
            catch (Exception writeError) when (IsInputError(writeError)) { /* Exit status still reports failure. */ }
            return 1;
        }
    }

    internal static void WriteAtomic(string path, byte[] bytes)
    {
        string final = Path.GetFullPath(path);
        string temp = final + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
            }
            File.Move(temp, final, overwrite: true);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
