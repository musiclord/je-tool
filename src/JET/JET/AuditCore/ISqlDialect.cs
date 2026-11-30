namespace JET.AuditCore;

/// <summary>
/// 由資料庫引擎決定寫法的 SQL 片段：週末判定、不分大小寫包含、轉大寫、主單位整數商、參數命名等。
/// 實作只有 SQLite 一種。
/// </summary>
public interface ISqlDialect
{
    /// <summary>第 index 個 SQL 參數的名稱，例如 @p0。</summary>
    string ParameterName(int index);

    /// <summary>判斷 dateExpr 是不是落在案件設定的非工作日。nonWorkingDays 是星期幾的集合，編碼同 .NET 的 DayOfWeek：
    /// 週日是 0，週六是 6。集合是空的時候回傳永遠不成立的 "0 = 1"。</summary>
    string WeekendPredicate(string dateExpr, IReadOnlyCollection<int> nonWorkingDays);

    /// <summary>判斷 columnExpr 是否不分大小寫地包含 parameterName 的參數值，NULL 當成空字串比對。</summary>
    string ContainsIgnoreCase(string columnExpr, string parameterName);

    /// <summary>
    /// 把 expr 轉成大寫，作為不分大小寫比較與分組的鍵；條件值在 .NET 端用 <c>ToUpperInvariant()</c> 轉換。
    /// SQLite 的連線把 <c>upper</c> 換成同一個 .NET 轉換。
    /// </summary>
    string Upper(string expr);

    /// <summary>
    /// 去掉 expr 頭尾的空白字元，字元集合是 .NET <c>string.Trim()</c> 的集合（<see cref="JET.Domain.TextWhitespace"/>）：
    /// 半形空白、Tab、換行、全形空白、不換行空格等。SQLite 原生 TRIM 只去半形空白，
    /// 所以判斷空白、比較文字與分組都必須經過這裡。
    /// </summary>
    string Trim(string expr);

    /// <summary>
    /// 非負整數 dividend 除以正整數 divisor 的向零整數商。
    /// </summary>
    string IntegerQuotient(string dividendExpression, string divisorExpression);

    /// <summary>
    /// 取出 ISO 日期字串的「幾日」，結果是 1 到 31 的整數。日期欄都存成 yyyy-MM-dd 字串，
    /// 所以取第 9 到 10 字元轉成整數。空值由呼叫端另外判斷。
    /// </summary>
    string DayOfMonth(string dateExpr);

    /// <summary>ISO 日期所在月份的天數，已考慮閏年，結果和案件期末日無關。</summary>
    string DaysInMonth(string dateExpr);

    /// <summary>
    /// INF 抽樣（演算法第 2 版）的排序鍵。實作必須照 AuditCore 定的整數算式產生 SQL，
    /// 所有中間值都要在有號 BIGINT 的範圍內，也不能改用資料庫內建的雜湊函式或浮點函式。
    /// </summary>
    string InfSampleOrderingKey(string sourceRowNumberExpression, string seedExpression);

    /// <summary>取前 N 列的子句（查詢本身須已有 ORDER BY）。</summary>
    string LimitClause(string parameterName);

    /// <summary>
    /// 開發用唯讀檢視裡列出使用者資料表的查詢。第一欄是資料表名稱，結果裡沒有引擎內部的資料表。
    /// </summary>
    string ListTablesSql { get; }

    /// <summary>開發用唯讀檢視裡查詢資料庫引擎版本字串的 SQL，回傳單一個值。</summary>
    string EngineVersionSql { get; }
}
