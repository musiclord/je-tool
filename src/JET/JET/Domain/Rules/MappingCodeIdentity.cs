using System.Text;

namespace JET.Domain;

/// <summary>配對代碼在不同請求之間的識別鍵。先 Trim 再換成大寫，大小寫的對應以目前 .NET 的 OrdinalIgnoreCase 為準。這裡不用雜湊，因為雜湊值可能碰撞。</summary>
internal static class MappingCodeIdentity
{
    internal static string? Key(string? raw)
    {
        var value = raw?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        var upper = value.ToUpperInvariant();
        if (StringComparer.OrdinalIgnoreCase.Equals(value, upper)) return upper;

        // 轉成大寫的字元不一定和原字元 OrdinalIgnoreCase 相等，所以逐字比對：相等才換成大寫，不相等就保留原字元。
        // BMP 以外的字元以完整的 Rune 處理。
        var builder = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length;)
        {
            if (!Rune.TryGetRuneAt(value, index, out var rune))
            {
                builder.Append(value[index++]);
                continue;
            }
            var original = rune.ToString();
            var candidate = Rune.ToUpperInvariant(rune).ToString();
            builder.Append(StringComparer.OrdinalIgnoreCase.Equals(original, candidate) ? candidate : original);
            index += rune.Utf16SequenceLength;
        }
        return builder.ToString();
    }
}
