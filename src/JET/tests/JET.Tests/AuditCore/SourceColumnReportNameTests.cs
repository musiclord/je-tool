using JET.AuditCore;
using JET.Domain;
using Xunit;

namespace JET.Tests.AuditCore;

/// <summary>
/// 條件篩選報告明細的表頭照確認配對時存下的配對後欄位定義取名，和檔案欄位資訊同一份：
/// 在原位置改名的來源欄寫配對後的名稱，數字型的科目編號寫轉成文字的那一欄的名稱，
/// 金額、借貸旗標、過帳狀態與攸關資料元素的來源欄照舊寫來源檔的欄名。
/// 明細的值照原始資料列寫，所以值和 JET 整理後不同的欄也照舊寫來源檔的欄名。照舊寫的欄名撞到配對後的名稱時加「（來源）」。
/// </summary>
public sealed class SourceColumnReportNameTests
{
    private static readonly string[] SourceColumns =
    [
        "傳票號碼", "傳票日期", "核准日期", "科目代號", "科目名稱", "摘要", "金額",
        "借方旗標", "建立人員", "過帳碼", "部門", "備註", "傳票摘要_JE"
    ];

    [Fact]
    public void MappedSourceColumns_UseTheNamesOfTheFieldInfoSheet_OtherColumnsKeepTheSourceName()
    {
        var targetDefinitions = ProjectTargetDefinitions();

        var actual = JetAuditProgram.ReportNamesForSourceColumns(SourceColumns, targetDefinitions, []);

        Assert.Equal(
            new[]
            {
                "傳票號碼_JE", "總帳日期_JE", "傳票核准日_JE", "會計科目編號_JE", "會計科目名稱_JE", "傳票摘要_JE", "金額",
                "借方旗標", "傳票建立人員_JE", "過帳碼", "部門", "備註", "傳票摘要_JE（來源）"
            },
            actual);
        // 沒有配對後欄位定義的批次，表頭整份照來源檔的欄名。
        Assert.Equal(SourceColumns, JetAuditProgram.ReportNamesForSourceColumns(SourceColumns, [], []));
    }

    [Fact]
    public void FilledDownAndManualFlagColumns_KeepTheSourceName_BecauseTheDetailWritesTheirRawValues()
    {
        // 往下填補空白的欄，原始列在同一張傳票第二列以後是空白。人工或自動分錄欄的原始值是來源的代碼，不是整理後的值。
        // 這兩種欄的表頭寫配對後的名稱，會和底稿與資料預覽同名欄的內容對不上。
        string[] columns = ["傳票號碼", "傳票日期", "科目代號", "科目名稱", "摘要", "金額", "人工"];
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票號碼",
            [GlMappingKeys.GlDate] = "傳票日期",
            [GlMappingKeys.AccountNumber] = "科目代號",
            [GlMappingKeys.AccountName] = "科目名稱",
            [GlMappingKeys.Description] = "摘要",
            [GlMappingKeys.Amount] = "金額",
            [GlMappingKeys.IsManual] = "人工"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.SignedAmount)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with
            {
                FillDownFields = [GlMappingKeys.VoucherNumber, GlMappingKeys.GlDate]
            }
        };

        var actual = JetAuditProgram.ReportNamesForSourceColumns(
            columns,
            Project(columns, spec),
            GlStagingFillDown.SourceColumns(spec));

        Assert.Equal(
            new[] { "傳票號碼", "傳票日期", "會計科目編號_JE", "會計科目名稱_JE", "傳票摘要_JE", "金額", "人工" },
            actual);
    }

    [Fact]
    public void RdeSourceColumnNamedLikeAReportName_YieldsTheNameLikeTheFieldInfoSheet()
    {
        // 攸關資料元素的來源欄剛好叫「傳票摘要_JE」，傳票摘要又配到另一欄時，兩欄不能同名。
        string[] columns = ["傳票號碼", "摘要", "金額", "傳票摘要_JE"];
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票號碼",
            [GlMappingKeys.Description] = "摘要",
            [GlMappingKeys.Amount] = "金額"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.SignedAmount)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with
            {
                RdeFields = [new GlRdeFieldMetadata("rde-copy", "傳票摘要_JE", "傳票摘要_JE", RdeFieldValueTypeNames.Text)]
            }
        };

        var actual = JetAuditProgram.ReportNamesForSourceColumns(columns, Project(columns, spec), []);

        Assert.Equal(new[] { "傳票號碼_JE", "傳票摘要_JE", "金額", "傳票摘要_JE（來源）" }, actual);
    }

    [Fact]
    public void ReportNamesForSourceColumns_YieldedNameIsAlsoASourceColumn_AddsTheSuffixAgain()
    {
        // 攸關資料元素的來源欄叫「傳票摘要_JE」，要讓出原名。另一欄剛好叫「傳票摘要_JE（來源）」，所以讓名時要再加一次「（來源）」。
        string[] columns = ["傳票號碼", "摘要", "金額", "傳票摘要_JE", "傳票摘要_JE（來源）"];
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票號碼",
            [GlMappingKeys.Description] = "摘要",
            [GlMappingKeys.Amount] = "金額"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.SignedAmount)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with
            {
                RdeFields = [new GlRdeFieldMetadata("rde-copy", "傳票摘要_JE", "傳票摘要_JE", RdeFieldValueTypeNames.Text)]
            }
        };

        var actual = JetAuditProgram.ReportNamesForSourceColumns(columns, Project(columns, spec), []);

        Assert.Equal(new[] { "傳票號碼_JE", "傳票摘要_JE", "金額", "傳票摘要_JE（來源）（來源）", "傳票摘要_JE（來源）" }, actual);
    }

    private static IReadOnlyList<FieldInfo> ProjectTargetDefinitions()
    {
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票號碼",
            [GlMappingKeys.GlDate] = "傳票日期",
            [GlMappingKeys.ApprovalDate] = "核准日期",
            [GlMappingKeys.AccountNumber] = "科目代號",
            [GlMappingKeys.AccountName] = "科目名稱",
            [GlMappingKeys.Description] = "摘要",
            [GlMappingKeys.Amount] = "金額",
            [GlMappingKeys.DrCr] = "借方旗標",
            [GlMappingKeys.DrCrDebitCode] = "1",
            [GlMappingKeys.DrCrCreditCode] = "0",
            [GlMappingKeys.CreatedBy] = "建立人員",
            [GlMappingKeys.ApprovedBy] = "建立人員",
            [GlMappingKeys.PostingStatus] = "過帳碼"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.AmountWithFlag)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with
            {
                PostingStatusPolicy = new GlPostingStatusPolicy(["Y"], false),
                RdeFields = [new GlRdeFieldMetadata("rde-dept", "部門", "部門", RdeFieldValueTypeNames.Text)]
            }
        };

        return Project(SourceColumns, spec);
    }

    private static IReadOnlyList<FieldInfo> Project(IReadOnlyList<string> columns, GlMappingSpec spec)
    {
        var source = columns
            .Select(static (name, index) => new FieldInfoState(
                index + 1,
                name,
                null,
                name is "科目代號" or "金額" ? LegacyFieldKind.Number : name is "傳票日期" or "核准日期" ? LegacyFieldKind.Date : LegacyFieldKind.Text,
                0,
                name is "科目代號" or "金額" ? 0 : null,
                8,
                true))
            .ToArray();
        return FieldInfoProjector.ProjectGl(source, spec, moneyScale: 100)
            .Select(static state => new FieldInfo(
                state.Ordinal,
                state.FieldName,
                state.Description,
                state.Kind,
                state.Kind == LegacyFieldKind.Text ? state.TextLength : null,
                state.DecimalPlaces,
                state.Origin,
                state.JetField))
            .ToArray();
    }
}
