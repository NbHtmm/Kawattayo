using TrafficLab;

namespace ShareFileWatch;

internal sealed partial class MessageDefinitionView
{
    private IReadOnlyList<DiagramVariableExtent?> DiagramVariableExtents(IReadOnlyDictionary<string, MessageFormat> definitions)
    {
        var cache = new Dictionary<string, DiagramVariableExtent?>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        long limit = Math.Clamp(_current!.MaxWireBytes ?? Format.MaxMessageBytes, 1, Format.MaxConfiguredMessageBytes) * 8;

        DiagramVariableExtent? Width(IReadOnlyList<MessageField> fields, int index, int depth)
        {
            var field = fields[index];
            if (MessageDiagramLayout.FixedBits(field, definitions) is { } fixedBits)
                return new(fixedBits, fixedBits);
            if (field.Kind == "Padding" && field.AlignmentBytes is int alignment && alignment is > 0 and <= Format.MaxMessageBytes)
                return new(0, Math.Min((long)alignment * 8 - 1, limit));
            if (field.Kind is "Hex" or "Text")
            {
                int terminatorBits = 0;
                long? max = field.MaxBytes;
                if (field.TerminatorHex is { Length: > 0 } terminator)
                {
                    // 終端そのものは必ず付くため、最小と最大の両方に足す。
                    if ((terminator.Length & 1) != 0 || !terminator.All(Uri.IsHexDigit)) return null;
                    terminatorBits = terminator.Length * 4;
                }
                else if (field.LengthFrom is { Length: > 0 } length)
                {
                    var counter = fields.Take(index).LastOrDefault(other => other.Name == length && other.Kind == "UInt");
                    if (counter is null) return null;
                    try
                    {
                        max = FormatSchema.VariableMaxBytes(field, counter, field.Name);
                        if (MessageCodec.HasNumericRange(counter))
                        {
                            long minimum = (long)MessageCodec.NumericBounds(counter).Min;
                            return new(Math.Min(minimum * 8, limit), Math.Min(max.Value * 8, limit));
                        }
                    }
                    catch (System.IO.InvalidDataException) { return null; }
                }
                long min = field.MinBytes ?? 0;
                if (max is not (>= 0 and <= Format.MaxConfiguredMessageBytes) || min < 0 || min > max.Value) return null;
                long upper = Math.Min(max.Value * 8 + terminatorBits, limit);
                return new(Math.Min(min * 8 + terminatorBits, upper), upper);
            }
            if (field.Kind == "Struct") return Structure(field.Structure, depth + 1);
            if (field.Kind != "Repeat") return null;

            bool variable = !string.IsNullOrEmpty(field.CountFrom);
            int count = variable ? field.MaxCount : field.Count;
            int maximum = variable ? FormatSchema.MaxRepeat : FormatSchema.MaxFixedRepeat;
            if (count < 1 || count > maximum) return null;
            if (variable)
            {
                var counter = fields.Take(index).LastOrDefault(other => other.Name == field.CountFrom && other.Kind == "UInt");
                if (counter is null || counter.Bits < 1) return null;
                if (counter.Bits < 31) count = Math.Min(count, (1 << counter.Bits) - 1);
            }
            var element = !string.IsNullOrEmpty(field.Structure) ? Structure(field.Structure, depth + 1) :
                field.Bits is >= 1 and <= MessageCodec.MaxIntegerBits ? new DiagramVariableExtent(field.Bits, field.Bits) : null;
            if (element is null) return null;
            long maxBits = Math.Min(limit, element.MaxBits * count);
            long minBits = variable ? 0 : Math.Min(maxBits, element.MinBits * count);
            return new(minBits, maxBits, element.Estimated);
        }

        DiagramVariableExtent? Structure(string? name, int depth)
        {
            if (name is null || depth > FormatSchema.MaxDepth || !definitions.TryGetValue(name, out var definition) ||
                !definition.IsStructure || !active.Add(name)) return null;
            try
            {
                if (cache.TryGetValue(name, out var known)) return known;
                long min = 0, max = 0;
                bool estimated = false;
                for (int i = 0; i < definition.Fields.Count; i++)
                {
                    var item = definition.Fields[i];
                    if (Width(definition.Fields, i, depth) is not { } width) return null;
                    // 条件付きの項目は最小に足さない。最大は全候補の保守的な上限として表示する。
                    bool conditional = !string.IsNullOrEmpty(item.WhenField);
                    if (!conditional) min += width.MinBits;
                    max += width.MaxBits;
                    estimated |= width.Estimated || conditional;
                }
                return cache[name] = new(Math.Min(min, limit), Math.Min(max, limit), estimated);
            }
            finally { active.Remove(name); }
        }

        return _current.Fields.Select((field, index) =>
            MessageDiagramLayout.FixedBits(field, definitions) is null ? Width(_current.Fields, index, 0) : null).ToArray();
    }
}
