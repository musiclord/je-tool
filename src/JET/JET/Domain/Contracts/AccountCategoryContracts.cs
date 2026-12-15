namespace JET.Domain;

/// <summary>
/// 內建科目分類的不可變身分與 legacy label 對照。
/// 顯示順序刻意沿用 <see cref="AccountMappingCategories.All"/>。
/// </summary>
public static class AccountCategoryBuiltIns
{
    public const string RevenueId = "builtin.revenue";
    public const string ReceivablesId = "builtin.receivables";
    public const string CashId = "builtin.cash";
    public const string ReceiptInAdvanceId = "builtin.receipt_in_advance";
    public const string OthersId = "builtin.others";

    public const string RevenueRole = "revenue";
    public const string ReceivablesRole = "receivables";
    public const string CashRole = "cash";
    public const string ReceiptInAdvanceRole = "receipt_in_advance";
    public const string OthersRole = "others";

    public static readonly IReadOnlyList<AccountCategory> All =
    [
        new(RevenueId, AccountMappingCategories.Revenue, 0, RevenueRole, true),
        new(ReceivablesId, AccountMappingCategories.Receivables, 1, ReceivablesRole, true),
        new(CashId, AccountMappingCategories.Cash, 2, CashRole, true),
        new(ReceiptInAdvanceId, AccountMappingCategories.ReceiptInAdvance, 3, ReceiptInAdvanceRole, true),
        new(OthersId, AccountMappingCategories.Others, 4, OthersRole, true)
    ];

    public static bool TryResolveLegacyLabel(string? label, out AccountCategory category)
    {
        if (AccountMappingCategories.TryNormalize(label, out var canonical))
        {
            category = All.Single(item => string.Equals(item.Label, canonical, StringComparison.Ordinal));
            return true;
        }

        category = null!;
        return false;
    }
}

public sealed record AccountCategory(
    string CategoryId,
    string Label,
    int Ordinal,
    string SemanticRole,
    bool IsBuiltIn,
    string? ParentCategoryId = null);

public sealed record AccountCategorySnapshot(
    int Revision,
    IReadOnlyList<AccountCategory> Categories);

/// <summary>
/// 整份取代科目分類時必須成立的 Domain invariant。內建 ID 與 semantic role 不能改變，
/// custom ID 一律是後端產生的 custom.&lt;32hex&gt;。使用者儲存設定時，由 <see cref="ValidateForSave"/> 一併檢查內建分類名稱。
/// </summary>
public static class AccountCategoryInvariant
{
    public const int MaxLabelLength = TextStorageLimits.TextUtf16CodeUnits;
    public const int MaxSemanticRoleLength = 64;

    /// <summary>分類指定的上層分類已經不在清單裡時，儲存要回給使用者的訊息。草稿與整份取代兩處檢查共用這一句。</summary>
    public static string MissingParentMessage(string label) => $"科目分類「{label}」的上層分類不存在，請重新選擇。";

    public static void ValidateReplacement(IReadOnlyList<AccountCategory> categories)
    {
        ArgumentNullException.ThrowIfNull(categories);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordinals = new HashSet<int>();

        foreach (var category in categories)
        {
            if (!ids.Add(category.CategoryId))
            {
                Reject("category_id_duplicate");
            }
            if (string.IsNullOrWhiteSpace(category.Label)
                || category.Label.Length > MaxLabelLength)
            {
                Invalid($"科目分類名稱不可空白，也不可超過 {MaxLabelLength} 字。");
            }
            if (!labels.Add(category.Label))
            {
                Invalid($"科目分類名稱「{category.Label}」重複，請改用其他名稱。");
            }
            if (category.Ordinal < 0 || !ordinals.Add(category.Ordinal))
            {
                Invalid($"科目分類的排序有重複或無效的值：{category.Ordinal}，請重新開啟分類設定再儲存。");
            }
            if (string.IsNullOrWhiteSpace(category.SemanticRole)
                || category.SemanticRole.Length > MaxSemanticRoleLength)
            {
                Invalid($"科目分類「{category.Label}」的分類用途不可空白，也不可超過 {MaxSemanticRoleLength} 字，請重新選擇。");
            }

            var builtIn = AccountCategoryBuiltIns.All.SingleOrDefault(
                item => string.Equals(item.CategoryId, category.CategoryId, StringComparison.Ordinal));
            if (builtIn is not null)
            {
                if (!category.IsBuiltIn
                    || !string.Equals(category.SemanticRole, builtIn.SemanticRole, StringComparison.Ordinal))
                {
                    Invalid($"內建科目分類「{category.Label}」的分類用途不可變更。");
                }
            }
            else if (category.IsBuiltIn || !IsCustomId(category.CategoryId))
            {
                Reject("category_custom_category_id_invalid");
            }
        }

        foreach (var builtIn in AccountCategoryBuiltIns.All)
        {
            if (!ids.Contains(builtIn.CategoryId))
            {
                Reject("category_built_in_removed");
            }
        }

        var byId = categories.ToDictionary(item => item.CategoryId, StringComparer.Ordinal);
        foreach (var category in categories)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { category.CategoryId };
            var parent = category.ParentCategoryId;
            while (parent is not null)
            {
                if (!byId.TryGetValue(parent, out var ancestor))
                    Invalid(MissingParentMessage(category.Label));
                if (!visited.Add(parent)) Invalid($"科目分類「{category.Label}」不能以自己或自己的下層作為上層，請重新選擇。");
                parent = ancestor!.ParentCategoryId;
            }
        }
    }

    /// <summary>使用者儲存分類設定時，先確認清單完整，再比對內建分類的新舊名稱。</summary>
    public static void ValidateForSave(
        IReadOnlyList<AccountCategory> current,
        IReadOnlyList<AccountCategory> replacement)
    {
        ValidateReplacement(replacement);
        ValidateBuiltInLabels(current, replacement);
    }

    /// <summary>
    /// 使用者儲存分類設定時，內建分類的名稱不能換成新的名稱。後端的規則只認分類的身分，
    /// 名稱一換，畫面上就看不出這個分類原本是哪一個。案件裡已經存著別的名稱時，可以維持那個名稱，也可以改回原本的名稱。
    /// </summary>
    public static void ValidateBuiltInLabels(
        IReadOnlyList<AccountCategory> current,
        IReadOnlyList<AccountCategory> replacement)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(replacement);
        foreach (var builtIn in AccountCategoryBuiltIns.All)
        {
            var requested = replacement.SingleOrDefault(
                item => string.Equals(item.CategoryId, builtIn.CategoryId, StringComparison.Ordinal));
            if (requested is null
                || string.Equals(requested.Label, builtIn.Label, StringComparison.Ordinal))
            {
                continue;
            }

            var storedLabel = current.SingleOrDefault(
                item => string.Equals(item.CategoryId, builtIn.CategoryId, StringComparison.Ordinal))?.Label
                ?? builtIn.Label;
            if (string.Equals(requested.Label, storedLabel, StringComparison.Ordinal))
            {
                continue;
            }

            Invalid(string.Equals(storedLabel, builtIn.Label, StringComparison.Ordinal)
                ? $"內建科目分類「{builtIn.Label}」的名稱不能修改，需要其他名稱請新增分類。"
                : $"內建科目分類「{storedLabel}」只能維持現在的名稱，或改回「{builtIn.Label}」，需要其他名稱請新增分類。");
        }
    }

    public static bool IsCustomId(string? categoryId)
    {
        const string prefix = "custom.";
        if (categoryId is null
            || categoryId.Length != prefix.Length + 32
            || !categoryId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        return categoryId.AsSpan(prefix.Length).IndexOfAnyExcept(
            "0123456789abcdef".AsSpan()) < 0;
    }

    /// <summary>替新的自訂分類產生身分。分類設定與科目配對匯入都由後端產生這個值，不採用畫面或檔案帶來的值。</summary>
    public static string NewCustomId() => $"custom.{Guid.NewGuid():N}";

    private static void Invalid(string message) =>
        throw new JetActionException(JetErrorCodes.InvalidPayload, message);

    // 只有程式送錯資料時才會走到這裡。畫面顯示非預期錯誤的那一句，檢查代號則記進支援日誌。
    private static void Reject(string check) =>
        throw JetPayloadRejection.Create(JetErrorCodes.InvalidPayload, check);
}

public static class AccountCategoryCatalog
{
    public static AccountCategorySnapshot BuiltInSnapshot { get; } =
        new(1, AccountCategoryBuiltIns.All);

    /// <summary>
    /// 把匯入檔分類欄的一格對到案件的分類。空白算 Others，有內容時先比對分類身分與目前的分類名稱，名稱不分大小寫。
    /// 都對不到時，內建分類原本的英文名稱仍然指向那個內建分類。因為案件裡的內建分類可能存著改過的名稱，
    /// 而舊版的範本與沒有改過名的案件寫的是原本的名稱，照樣要歸到同一個內建分類。
    /// 另一個案件改成的名稱這裡認不得，呼叫端會把它當成新的分類名稱。
    /// </summary>
    public static bool TryResolveImportCategory(
        AccountCategorySnapshot categorySnapshot,
        string? raw,
        out AccountCategory category)
    {
        ArgumentNullException.ThrowIfNull(categorySnapshot);
        var value = raw?.Trim();
        var resolved = string.IsNullOrEmpty(value)
            ? ById(AccountCategoryBuiltIns.OthersId)
            : categorySnapshot.Categories.SingleOrDefault(item =>
                string.Equals(item.CategoryId, value, StringComparison.Ordinal)
                || string.Equals(item.Label, value, StringComparison.OrdinalIgnoreCase));
        if (resolved is null && AccountCategoryBuiltIns.TryResolveLegacyLabel(value, out var builtIn))
        {
            resolved = ById(builtIn.CategoryId);
        }

        category = resolved!;
        return resolved is not null;

        AccountCategory? ById(string categoryId) => categorySnapshot.Categories.SingleOrDefault(item =>
            string.Equals(item.CategoryId, categoryId, StringComparison.Ordinal));
    }

    public static string LegacyLabelForSemanticRole(string semanticRole)
    {
        var builtIn = AccountCategoryBuiltIns.All.SingleOrDefault(item =>
            string.Equals(item.SemanticRole, semanticRole, StringComparison.Ordinal));
        return builtIn?.Label ?? AccountMappingCategories.Others;
    }
}

/// <summary>project.load 與 accountCategory.save 共用的科目分類 store，每個案件各自一份。</summary>
public interface IAccountCategoryStore
{
    Task<AccountCategorySnapshot> ReadAsync(string projectId, CancellationToken cancellationToken);

    Task<AccountCategorySnapshot> SaveAsync(
        string projectId,
        int expectedRevision,
        IReadOnlyList<AccountCategory> categories,
        CancellationToken cancellationToken);
}
