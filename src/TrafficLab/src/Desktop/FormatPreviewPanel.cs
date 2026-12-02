using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace TrafficLab;

internal sealed record SampleField(string Name, int Start, int Width, string Value, bool Automatic)
{
    public bool ContainsBit(int bit) => Start <= bit && bit - Start < Width;
}

internal sealed record FormatSample(byte[] Bytes, SampleField[] Fields)
{
    public static FormatSample Build(MessageFormat format, IReadOnlyList<string> inputs, bool sharedPreview = false)
    {
        // Use the same encoder and decoder as the worker; the UI never has its own wire rules.
        var codec = new MessageCodec(format, allowPartialByteForPreview: sharedPreview);
        var lengths = format.Fields.Where(f => !string.IsNullOrEmpty(f.LengthFrom))
            .Select(f => f.LengthFrom).ToHashSet(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < format.Fields.Count; i++)
        {
            var f = format.Fields[i];
            if (lengths.Contains(f.Name)) continue;
            string input = inputs[i] ?? (f.Kind switch {
                "UInt" => "0", "Hex" => new string('0', f.Bytes * 2), _ => new string(' ', f.Bytes)
            });
            values.Add(f.Name, f.Kind == "Hex" ? string.Concat(input.Where(c => !char.IsWhiteSpace(c))) : input);
        }
        var data = codec.Encode(values);
        using var stream = new MemoryStream(data, writable: false);
        var actual = codec.Read(stream, datagram: true).Values;
        var ranges = new List<SampleField>();
        int bit = 0;
        foreach (var f in format.Fields)
        {
            if (!actual.TryGetValue(f.Name, out string value)) continue;
            int size = f.Kind == "UInt" ? f.Bits :
                (f.Kind == "Hex" ? value.Length / 2 : Format.Utf8.GetByteCount(value)) * 8;
            ranges.Add(new(f.Name, bit, size, value, lengths.Contains(f.Name)));
            bit += size;
        }
        return new(data, ranges.ToArray());
    }
}

internal sealed class FormatPreviewPanel : UserControl
{
    private static readonly Color Surface = Color.FromArgb(13, 19, 32), Highlight = Color.FromArgb(43, 80, 115);
    private readonly RichTextBox hex = new() { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false,
        DetectUrls = false, AccessibleName = "サンプルの16進データ", Font = new Font("Consolas", 11),
        BackColor = Surface, ForeColor = Graph.Ink, ScrollBars = RichTextBoxScrollBars.Both };
    private readonly Label heading = new() { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label bitTitle = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label[] bits = new Label[8];
    private readonly SplitContainer split = new() { Dock = DockStyle.Fill, Panel2Collapsed = true, SplitterWidth = 8 };
    private readonly TreeView tree = new() { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Graph.Ink,
        AccessibleName = "構造体の展開", HideSelection = false, ShowNodeToolTips = true };
    private string[] treePaths = [];
    internal string GetFieldName(int index) => sample?.Fields[index].Name;
    private readonly ToolTip hints = new();
    private int[] owners = [];
    private FormatSample sample;
    private int currentField = -1;
    private int focusedByte = -1;
    internal int SelectedByte => focusedByte;
    internal event Action<int> FieldSelected;

    public FormatPreviewPanel()
    {
        Dock = DockStyle.Fill;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        Controls.Add(root);
        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(split, 0, 1);
        split.Panel1.Controls.Add(hex);
        split.Panel2.Controls.Add(tree);
        tree.AfterSelect += (_, e) => {
            if (e.Action != TreeViewAction.Unknown && e.Node.Tag is int index) FieldSelected?.Invoke(index);
        };
        var bitBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 9, RowCount = 1 };
        bitBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115));
        bitBar.Controls.Add(bitTitle, 0, 0);
        for (int i = 0; i < 8; i++)
        {
            bitBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 12.5F));
            var cell = bits[i] = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
                BackColor = Surface, ForeColor = Graph.Ink, TextAlign = ContentAlignment.MiddleCenter };
            int index = i;
            cell.Click += (_, _) => ChooseBit(index);
            bitBar.Controls.Add(cell, i + 1, 0);
        }
        root.Controls.Add(bitBar, 0, 2);
        hex.MouseClick += (_, e) => ChooseByte(hex.GetCharIndexFromPosition(e.Location));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hints.Dispose();
        base.Dispose(disposing);
    }

    internal void ShowTree(string[] paths)
    {
        if (treePaths.SequenceEqual(paths)) return;
        if (split.Panel2Collapsed)
        {
            split.Panel2Collapsed = false;
            split.SplitterDistance = Math.Max(25, split.Width * 2 / 3);
        }
        treePaths = paths;
        tree.BeginUpdate();
        try
        {
            tree.Nodes.Clear();
            for (int i = 0; i < paths.Length; i++)
            {
                TreeNodeCollection parent = tree.Nodes;
                var parts = paths[i].Split('.');
                for (int j = 0; j < parts.Length; j++)
                {
                    var node = parent[parts[j]] ?? parent.Add(parts[j], parts[j]);
                    if (j == parts.Length - 1)
                    {
                        node.Tag = i;
                        node.ToolTipText = paths[i];
                    }
                    parent = node.Nodes;
                }
            }
            foreach (TreeNode root in tree.Nodes) if (root.Nodes.Count > 0) root.Expand();
        }
        finally { tree.EndUpdate(); }
    }

    internal void HideTree()
    {
        if (split.Panel2Collapsed) return;
        split.Panel2Collapsed = true;
        treePaths = [];
        tree.Nodes.Clear();
    }

    internal void ShowEmpty(string status, bool error = false)
    {
        sample = null;
        focusedByte = -1;
        currentField = -1;
        owners = [];
        heading.Text = status;
        heading.ForeColor = error ? Color.LightSalmon : Graph.Ink;
        hex.Clear();
        ShowBits();
    }

    internal void ShowSample(string name, FormatSample layout, int fieldIndex, int fieldCount = 1)
    {
        bool keepByte = currentField == fieldIndex && focusedByte >= 0 && focusedByte < layout.Bytes.Length &&
            sample != null && sample.Bytes.AsSpan().SequenceEqual(layout.Bytes);
        sample = layout;
        currentField = fieldIndex;
        heading.ForeColor = Graph.Ink;
        var range = fieldIndex >= 0 ? layout.Fields[fieldIndex] : null;
        var last = range == null ? null : layout.Fields[Math.Min(layout.Fields.Length - 1,
            fieldIndex + Math.Max(1, fieldCount) - 1)];
        int lastBit = last == null ? 0 : last.Start + last.Width;
        string details = range is null ? "" : fieldCount > 1 ? $"  /  展開後 {fieldCount} 項目" : range.Automatic ? $"  /  {range.Name}: 自動計算 = {range.Value}" :
            $"  /  {range.Name}: {range.Width} bit";
        int logicalWidth = layout.Fields.Sum(f => f.Width);
        string size = logicalWidth % 8 == 0 ? $"{layout.Bytes.Length} B" : $"{logicalWidth} bit（末尾の空きは表示用）";
        heading.Text = $"16進プレビュー  /  {name}  /  {size}{details}";
        string display = string.Join("\n", layout.Bytes.Chunk(16).Select(
            (line, i) => $"{i * 16:X4}  {BitConverter.ToString(line).Replace('-', ' ')}"));
        if (display != hex.Text) hex.Text = display;
        // Index the actual RichTextBox text so line-break normalization is harmless.
        owners = Enumerable.Repeat(-1, hex.TextLength).ToArray();
        for (int i = 0; i < layout.Bytes.Length; i++)
        {
            int index = CharIndex(i);
            if (index < 0 || index + 1 >= owners.Length) break;
            owners[index] = owners[index + 1] = i;
        }
        hex.SelectAll();
        hex.SelectionBackColor = Surface;
        if (range != null && lastBit > range.Start)
            for (int b = range.Start / 8; b <= (lastBit - 1) / 8; b++)
            {
                hex.Select(CharIndex(b), 2);
                hex.SelectionBackColor = Highlight;
            }
        if (!keepByte) focusedByte = range?.Start / 8 ?? 0;
        if (focusedByte >= layout.Bytes.Length) focusedByte = -1;
        hex.Select(focusedByte >= 0 ? CharIndex(focusedByte) : 0, 0);
        hex.ScrollToCaret();
        ShowBits();
    }

    private int CharIndex(int byteIndex) => hex.GetFirstCharIndexFromLine(byteIndex / 16) + 6 + (byteIndex % 16) * 3;

    internal void ChooseByte(int character)
    {
        if (sample == null || character < 0 || character >= owners.Length || owners[character] < 0) return;
        int b = owners[character];
        // A byte can belong to several bit fields. Keep the current field if it touches it;
        // the individual bit cells below let the operator choose any other field in that byte.
        int index = Array.FindIndex(sample.Fields, r => r.Width > 0 && r.Start / 8 <= b &&
            (r.Start + r.Width - 1) / 8 >= b);
        if (currentField >= 0 && sample.Fields[currentField] is { Width: > 0 } r &&
            r.Start / 8 <= b && (r.Start + r.Width - 1) / 8 >= b) index = currentField;
        if (index >= 0 && index != currentField) FieldSelected?.Invoke(index);
        focusedByte = b;
        ShowBits();
    }

    internal void ChooseBit(int index)
    {
        if (sample == null || focusedByte < 0 || index < 0 || index > 7) return;
        int b = focusedByte;
        int field = Array.FindIndex(sample.Fields, r => r.ContainsBit(b * 8 + index));
        if (field >= 0 && field != currentField) FieldSelected?.Invoke(field);
        focusedByte = b;
        ShowBits();
    }

    private void ShowBits()
    {
        bitTitle.Text = focusedByte < 0 ? "ビット配置" : $"{focusedByte:X4} / ビット";
        for (int i = 0; i < bits.Length; i++)
        {
            var owner = focusedByte < 0 ? null : sample?.Fields.FirstOrDefault(r => r.ContainsBit(focusedByte * 8 + i));
            bool one = focusedByte >= 0 && (sample.Bytes[focusedByte] & (0x80 >> i)) != 0;
            bits[i].Text = owner == null ? $"bit {i} / —" : $"{i}: {(one ? 1 : 0)}\n{owner.Name[(owner.Name.LastIndexOf('.') + 1)..]}";
            bits[i].BackColor = currentField >= 0 && ReferenceEquals(owner, sample?.Fields[currentField]) ? Highlight : Surface;
            bits[i].Cursor = owner == null ? Cursors.Default : Cursors.Hand;
            hints.SetToolTip(bits[i], owner?.Name ?? "");
        }
    }
}
