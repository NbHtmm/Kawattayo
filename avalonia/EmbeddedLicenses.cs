namespace ShareFileWatch;

// 配布EXEだけを持っている利用者も、実際に同梱した通知をネットなしで読める。
internal static class EmbeddedLicenses
{
    private const string Prefix = "Kawattayo.Licenses.";

    internal static Document[] List() => typeof(EmbeddedLicenses).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .Select(name => new Document(name[Prefix.Length..][3..], name))
        .ToArray();

    internal sealed record Document(string Title, string Resource)
    {
        public override string ToString() => Title;

        internal string Read()
        {
            using var stream = typeof(EmbeddedLicenses).Assembly.GetManifestResourceStream(Resource)
                ?? throw new InvalidOperationException($"ライセンスリソースが見つかりません：{Resource}");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}
