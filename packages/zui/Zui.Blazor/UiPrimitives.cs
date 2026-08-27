using System.Security.Cryptography;
using System.Text;

namespace Zui.Blazor;

public readonly record struct UiKey(object Value)
{
    public override string ToString() => Value?.ToString() ?? "null";
}

public readonly record struct UiCallsite(string File, int Line, string Member)
{
    public int Sequence => Line > 0 ? Line : 0;

    public string StableId
    {
        get
        {
            string document = Path.GetFileName(File);
            byte[] digest = SHA256.HashData(
                Encoding.UTF8.GetBytes($"{document}|{Line}|{Member}"));
            return Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant();
        }
    }
}

internal static class UiIdentity
{
    public static string Node(string parent, UiCallsite callsite, string tag, UiKey? key)
    {
        string keyText = key is null ? string.Empty : key.Value.ToString();
        byte[] digest = SHA256.HashData(
            Encoding.UTF8.GetBytes($"{parent}|{callsite.StableId}|{tag}|{keyText}"));
        return Convert.ToHexString(digest.AsSpan(0, 10)).ToLowerInvariant();
    }
}
