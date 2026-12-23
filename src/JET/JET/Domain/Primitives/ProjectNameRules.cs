using System.Text.RegularExpressions;

namespace JET.Domain;

/// <summary>
/// 案件名稱（projectId）的字元規則。projectId 就是案件名稱，也是資料夾名稱（見 JetProjectFolder），
/// 所以這組規則同時負責防止路徑穿越：只允許白名單裡的字元，其餘一律拒絕，. / \ : * ? " &lt; &gt; | 等字元都會被擋下。
/// </summary>
public static partial class ProjectNameRules
{
    public const int MaxLength = 100;

    /// <summary>案件名稱空白時的訊息。建立案件的畫面送出前的檢查照抄這一句。</summary>
    public const string BlankNameMessage = "案件名稱不可為空白。";

    // 只允許 Unicode 文字、數字、空白、底線、連字號以及半形與全形括號，其餘字元（含 . / \ : * ? " < > |）一律拒絕。
    [GeneratedRegex(@"^[\p{L}\p{N} _\-()（）]+$")]
    private static partial Regex AllowedPattern();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static bool IsValid(string? name) => Validate(name) is null;

    /// <summary>名稱合法時回傳 null，不合法時回傳中文錯誤說明，供 project.create 提示使用者。</summary>
    public static string? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return BlankNameMessage;
        }

        if (name.Length != name.Trim().Length)
        {
            return "案件名稱前後不可有空白。";
        }

        if (name.Length > MaxLength)
        {
            return $"案件名稱長度不可超過 {MaxLength} 字。";
        }

        if (!AllowedPattern().IsMatch(name))
        {
            var invalid = name.Where(c => !(char.IsLetter(c) || char.IsNumber(c)) && " _-()（）".IndexOf(c) < 0)
                .Distinct().Select(c => char.IsWhiteSpace(c) ? $"空白字元 U+{(int)c:X4}" : c.ToString());
            return "案件名稱含不允許的字元：" + string.Join("、", invalid.Select(c => "「" + c + "」"))
                + "。";
        }

        if (ReservedNames.Contains(name))
        {
            return $"「{name}」是系統保留名稱，請改用其他案件名稱。";
        }

        return null;
    }
}
