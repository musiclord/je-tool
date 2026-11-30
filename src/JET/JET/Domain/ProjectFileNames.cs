namespace JET.Domain;

/// <summary>
/// 案件資料夾裡由 JET 命名的檔案。檔名前綴取自 projectId，檔名不允許的字元換成底線，最長 48 字。
/// 報告與工作檔共用同一個前綴，使用者在資料夾裡一眼就能看出檔案屬於哪個案件。
/// </summary>
public static class ProjectFileNames
{
    public const string AccountMappingTemplateSuffix = "AccountMapping";

    public static string SafePrefix(string projectId)
    {
        ArgumentNullException.ThrowIfNull(projectId);
        var safeProjectId = string.Concat(projectId.Select(character =>
            char.IsControl(character) || character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                ? '_'
                : character));
        safeProjectId = safeProjectId.Trim(' ', '.');
        if (safeProjectId.Length == 0)
        {
            safeProjectId = "JET";
        }

        return safeProjectId.Length <= 48 ? safeProjectId : safeProjectId[..48];
    }

    /// <summary>給使用者填寫分類後再匯回的科目配對範本。檔名固定，每次產生都會覆蓋舊檔。</summary>
    public static string AccountMappingTemplate(string projectId)
        => $"{SafePrefix(projectId)}_{AccountMappingTemplateSuffix}.xlsx";
}
