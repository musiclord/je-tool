namespace JET.Domain;

/// <summary>
/// 科目配對匯出列，用於匯出底稿的「自動化工具-科目配對資訊」工作表。
/// GL_NUMBER 對應 AccountNumber，GL_NAME 對應 <see cref="GlName"/>，STANDARDIZED_ACCOUNT_NAME 對應 Category。
/// <see cref="AccountName"/> 是已儲存的科目配對的名稱，沒有名稱時是 null。
/// <see cref="NotInTb"/> 為 true 表示這個科目在 GL 有、TB 沒有，也就是完整性測試的 not-in-tb 集合。GL_NAME 寫什麼與這個旗標無關。
/// </summary>
public sealed record AccountMappingExportRow(
    string AccountNumber,
    string? AccountName,
    string Category,
    bool NotInTb)
{
    /// <summary>沒有 TB 名稱可寫的科目在 GL_NAME 寫的字。匯入科目配對時遇到它當成沒有科目名稱。</summary>
    public const string NotInTbName = "Not in TB";

    /// <summary>
    /// GL_NAME 欄實際寫的字。已儲存的科目配對有名稱時寫這個名稱，科目只在 GL 出現也一樣。
    /// 沒有名稱時，也就是沒有值、空字串或只有空白字元，寫「Not in TB」，這一欄不會留白。
    /// 科目配對範本在 TB 沒有名稱的科目寫「Not in TB」，匯入時當成沒有名稱，在畫面上分類時也同樣只存 TB 的名稱。
    /// 所以這裡寫回的字和使用者上傳的範本一致，使用者自己在範本填的名稱也照樣寫出。
    /// </summary>
    public string GlName => string.IsNullOrWhiteSpace(AccountName) ? NotInTbName : AccountName;
}

/// <summary>
/// 科目配對範本列，供使用者填分類。範本列出 GL 與 TB 聯集裡可配對的科目，空白科目編號不列入。
/// A 欄是 <see cref="AccountNumber"/>，取自聯集的 account_number，B 欄是 <see cref="TemplateName"/>。
/// <see cref="AccountName"/> 是 TB 的科目名稱。TB 沒有名稱或科目只在 GL 出現時是 null，範本不帶 GL 的名稱。
/// B 欄在 TB 有名稱時寫名稱，其餘照舊版寫固定文字「Not in TB」。舊版範本只看 TB 的名稱有沒有內容，名稱是空的就寫這幾個字。
/// <see cref="NotInTb"/> 為 true 表示科目在 GL 有、TB 沒有，也就是完整性的 not_in_tb 集合，和匯出底稿的科目配對工作表用同一個旗標。
/// 匯回範本時「Not in TB」當成沒有科目名稱。
/// C 欄是分類，由 writer 留空並加上下拉選單。範本產出前還沒有配對，所以這個 model 不含 C 欄。
/// </summary>
public sealed record AccountMappingTemplateRow(
    string AccountNumber,
    string? AccountName,
    bool NotInTb = false)
{
    /// <summary>範本 B 欄實際寫的字。科目只在 GL 出現，或 TB 沒有科目名稱（沒有值、空字串、只有空白字元）時是「Not in TB」。</summary>
    public string TemplateName =>
        NotInTb || string.IsNullOrWhiteSpace(AccountName) ? AccountMappingExportRow.NotInTbName : AccountName;
}

/// <summary>
/// 科目配對的唯讀全列匯出查詢，供匯出底稿的「自動化工具-科目配對資訊」工作表使用。回傳 <c>account_mapping</c> 的每一列，並附上 not-in-tb 旗標。
/// 旗標取自 <c>JET.AuditCore.ValidationProcedures.CompletenessDiffCte</c> 的 not_in_tb，GL 有、TB 沒有時是 1。
/// 科目數量有限，一般是數百個，所以一次回傳完整清單，不分頁，做法和 <see cref="IPreparerSummaryExportRepository"/> 相同。
///
/// <see cref="IAccountMappingStore"/> 只做整份取代的匯入，匯出則透過 WorkingPaperWriter 注入的唯讀 repository 讀取，所以另外用這個介面。
/// </summary>
public interface IAccountMappingExportRepository
{
    /// <summary>
    /// not-in-tb 旗標只看納入測試的 GL 分錄，範圍和完整性差異查詢相同。
    /// 依據是整理分錄時存好的 <c>is_excluded</c>，所以 SQL 不用 periodStart 與 periodEnd 重新判斷期間。
    /// </summary>
    Task<IReadOnlyList<AccountMappingExportRow>> FetchAllAsync(
        string projectId,
        string periodStart,
        string periodEnd,
        CancellationToken cancellationToken);

    /// <summary>
    /// 讀取產生空白科目配對範本所需的科目。回傳可配對的科目，也就是完整性差異裡 GL 與 TB 科目的聯集，去掉空白科目編號，
    /// 依 account_number 升冪排列。查詢定義在 <c>JET.Infrastructure.AccountMappingPopulationQuery</c>，和「配對檔未列的科目」用同一份科目範圍。
    /// 科目編輯清單另外還包含配對檔多出來的科目。
    /// <see cref="FetchAllAsync"/> 讀的是已配對的 account_mapping，供匯出底稿的科目配對工作表使用。
    /// 這個方法讀的則是所有可配對的科目，不論目前有沒有配對，用來產生範本讓使用者填 C 欄。
    /// GL 那一側只看納入測試的分錄，依據是整理分錄時存好的 <c>is_excluded</c>，所以 SQL 不用 periodStart 與 periodEnd 重新判斷期間。
    /// </summary>
    Task<IReadOnlyList<AccountMappingTemplateRow>> FetchTemplateRowsAsync(
        string projectId,
        string periodStart,
        string periodEnd,
        CancellationToken cancellationToken);
}

/// <summary>
/// 行事曆匯出用的唯讀查詢，涵蓋假日與補班日，每一天回傳一筆 <see cref="CalendarDayEntry"/>，內容是 yyyy-MM-dd 格式的日期與名稱。
/// 用在匯出底稿「自動化工具-假期假日資訊」工作表的假日表與補班段。日數有限，一年大約一百列上下，
/// 所以不分頁，一次回傳完整清單。day_type 由 <see cref="CalendarDayType"/> 指定，結果依日期升冪排列。
///
/// <see cref="ICalendarStore"/> 只做整份取代的匯入與計數，沒有逐日讀回的功能。匯出要逐日列出，所以透過 WorkingPaperWriter 注入這個唯讀 repository。
/// </summary>
public interface ICalendarExportRepository
{
    Task<IReadOnlyList<CalendarDayEntry>> FetchDaysAsync(
        string projectId,
        CalendarDayType type,
        CancellationToken cancellationToken);
}
