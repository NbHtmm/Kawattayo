using System;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace TrafficLab;

// Names used by people and generators. They do not replace the protocol key.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProtocolNames(string Japanese, string English, string Code, string Description)
{
    internal static ProtocolNames Create(string ja, string en, string code, string description)
    {
        static string Optional(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var names = new ProtocolNames(Optional(ja), Optional(en), Optional(code), Optional(description));
        return names == new ProtocolNames(null, null, null, null) ? null : names;
    }

    internal static bool IsIdentifier(string value) =>
        value is { Length: >= 1 and <= 80 } && char.IsAsciiLetter(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    internal static void Validate(ProtocolNames names, string path)
    {
        if (names == null) return;
        if (!ValidText(names.Japanese, 120) || !ValidText(names.English, 120) || !ValidText(names.Description, 500, multiline: true))
            throw new InvalidDataException($"「{path}」の和名・英名は各120文字、説明は500文字までです。");
        if (names.Code != null && !IsIdentifier(names.Code))
            throw new InvalidDataException($"「{path}」のコード名は半角英字で始まる半角英数字・_（80文字まで）にしてください。");
    }

    private static bool ValidText(string value, int limit, bool multiline = false) =>
        value == null || (value.Length <= limit && value.All(c => !char.IsControl(c) || (multiline && c is '\r' or '\n' or '\t')));
}
