namespace JET.Domain;

/// <summary>示範資料的一筆 GL 分錄。金額欄是絕對值，借貸方向另外用借方旗標表示，對應 GL 金額方式的 flag。</summary>
public sealed record DemoGlRow(
    DateOnly GlDate,
    string VoucherNumber,
    int LineNumber,
    string AccountNumber,
    string AccountName,
    string Description,
    decimal Amount,
    bool IsDebit,
    string CreatedBy,
    DateOnly ApprovalDate,
    bool IsManual);

/// <summary>單筆示範 TB 科目餘額（期末 = 期初 + 借方 − 貸方）。</summary>
public sealed record DemoTbRow(
    string AccountNumber,
    string AccountName,
    decimal OpeningBalance,
    decimal DebitTotal,
    decimal CreditTotal,
    decimal ClosingBalance);

/// <summary>單筆示範科目配對（包含科目代號、科目名稱與標準化分類三欄）。</summary>
public sealed record DemoAccountMappingRow(
    string AccountNumber,
    string AccountName,
    string Category);

public sealed record DemoProjectData(
    string ProjectCode,
    string ProjectName,
    string ClientName,
    string OperatorId,
    string PeriodStart,
    string PeriodEnd,
    string PrepStartDate,
    string GlFileName,
    IReadOnlyList<string> GlColumns,
    IReadOnlyList<DemoGlRow> GlRows,
    IReadOnlyDictionary<string, string> GlMapping,
    string GlAmountMode,
    string TbFileName,
    IReadOnlyList<string> TbColumns,
    IReadOnlyList<DemoTbRow> TbRows,
    IReadOnlyDictionary<string, string> TbMapping,
    string TbChangeMode,
    string AccountMappingFileName,
    IReadOnlyList<string> AccountMappingColumns,
    IReadOnlyList<DemoAccountMappingRow> AccountMappingRows,
    string AuthorizedPreparerFileName,
    IReadOnlyList<string> AuthorizedPreparerColumns,
    IReadOnlyList<string> AuthorizedPreparers,
    IReadOnlyList<string> Holidays,
    IReadOnlyList<string> MakeupDays);
