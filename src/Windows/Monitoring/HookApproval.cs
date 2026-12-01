using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShareFileWatch;

/// @brief コピーした設定のフックを暗黙に起動しない。承認は現在のユーザーと保存先に結び付ける。
internal static unsafe partial class HookApproval
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public byte* Data; }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial int CryptProtectData(Blob* input, nint description, nint entropy,
        nint reserved, nint prompt, uint flags, Blob* output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    private static partial int CryptUnprotectData(Blob* input, nint description, nint entropy,
        nint reserved, nint prompt, uint flags, Blob* output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint handle);

    internal static byte[] Create(string file, Guid id, HookRule rule) =>
        Transform(Digest(file, id, rule), protect: true) ??
        throw new IOException("Windowsでフックの実行を承認できませんでした。");

    internal static bool Matches(string file, Guid id, HookRule rule, byte[] token)
    {
        var authenticated = Transform(token, protect: false);
        return authenticated is not null && CryptographicOperations.FixedTimeEquals(authenticated, Digest(file, id, rule));
    }

    private static byte[] Digest(string file, Guid id, HookRule rule) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToUpperInvariant() + "\n" + id.ToString("N") +
            "\n" + JsonSerializer.Serialize(rule, HookJsonContext.Default.HookRule)));

    private static byte[]? Transform(byte[] bytes, bool protect)
    {
        const uint UiForbidden = 1;
        fixed (byte* data = bytes)
        {
            var input = new Blob { Data = data, Size = bytes.Length };
            Blob output = default;
            try
            {
                int result = protect ? CryptProtectData(&input, 0, 0, 0, 0, UiForbidden, &output)
                    : CryptUnprotectData(&input, 0, 0, 0, 0, UiForbidden, &output);
                return result != 0 ? new ReadOnlySpan<byte>(output.Data, output.Size).ToArray() : null;
            }
            finally
            {
                if (output.Data != null) LocalFree((nint)output.Data);
            }
        }
    }
}
