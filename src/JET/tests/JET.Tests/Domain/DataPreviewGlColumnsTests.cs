using JET.Domain;
using Xunit;

namespace JET.Tests.Domain;

/// <summary>
/// 資料預覽 GL 兩頁的欄位計畫涵蓋欄位目錄的每個 GL 欄位（預覽要看得到
/// 已配對的欄位）。目錄以後多了欄位，這裡會失敗，提醒決定它在預覽列在哪裡，不會默默漏掉。
/// </summary>
public sealed class DataPreviewGlColumnsTests
{
    [Fact]
    public void EveryCatalogField_IsListedExactlyOnceWhenAllAreMapped()
    {
        var mapping = JetFieldCatalog.GlMappingSlots
            .Where(slot => !slot.IsLiteral)
            .ToDictionary(slot => slot.Key, slot => "來源-" + slot.Key, StringComparer.Ordinal);

        var columns = DataPreviewGlColumns.For(DataPreviewDataset.GlExcluded, mapping, GlMappingOptions.NormalizeLegacy(mapping));

        var entryStorage = columns
            .Where(column => column.Source != DataPreviewGlValueSource.Rde)
            .Select(column => column.Storage)
            .ToArray();
        Assert.Equal(entryStorage.Length, entryStorage.Distinct(StringComparer.Ordinal).Count());
        Assert.All(JetFieldCatalog.GlFields, field => Assert.Contains(field.SemanticSqlTarget, entryStorage));
        // 目錄之外只多兩欄：由金額配對方式決定的借貸別，以及 GL(未納入測試) 的未納入原因。
        Assert.Equal(
            ["dr_cr", "exclusion_reason"],
            entryStorage.Except(JetFieldCatalog.GlFields.Select(field => field.SemanticSqlTarget), StringComparer.Ordinal));
    }

    // 預覽的欄名和資料驗證報告「自動化工具-檔案欄位資訊」的配對後欄位名稱相同。
    // 攸關資料元素撞名時，照報告的做法補上來源欄名：兩個都叫「部門」，或「過帳碼」加 _JE 剛好是過帳狀態的輸出名稱。
    [Fact]
    public void ColumnNames_AreTheReportNames_IncludingRdeNamesThatClash()
    {
        var mapping = JetFieldCatalog.GlMappingSlots
            .Where(slot => !slot.IsLiteral)
            .ToDictionary(slot => slot.Key, slot => "來源-" + slot.Key, StringComparer.Ordinal);
        var options = GlMappingOptions.NormalizeLegacy(mapping) with
        {
            RdeFields =
            [
                new GlRdeFieldMetadata("rde-1", "合成部門甲", "部門", RdeFieldValueTypeNames.Text),
                new GlRdeFieldMetadata("rde-2", "合成部門乙", "部門", RdeFieldValueTypeNames.Text),
                new GlRdeFieldMetadata("rde-3", "合成過帳欄", "過帳碼", RdeFieldValueTypeNames.Text),
                new GlRdeFieldMetadata("rde-4", "合成到期日", "到期日", RdeFieldValueTypeNames.Date)
            ]
        };

        var columns = DataPreviewGlColumns.For(DataPreviewDataset.GlExcluded, mapping, options);

        Assert.Equal(
            [
                ("voucherNumber", "傳票號碼_JE"),
                ("lineItem", "傳票文件項次_JE_S"),
                ("glDate", "總帳日期_JE"),
                ("accountNumber", "會計科目編號_JE"),
                ("accountName", "會計科目名稱_JE"),
                ("description", "傳票摘要_JE"),
                ("amount", "傳票金額_JE"),
                ("drCr", "借貸別"),
                ("approvalDate", "傳票核准日_JE"),
                ("sourceModule", "分錄來源模組_JE"),
                ("createdBy", "傳票建立人員_JE"),
                ("approvedBy", "傳票核准人員_JE"),
                ("manualAuto", "人工傳票否_JE_S"),
                ("postingStatus", "過帳碼_JE"),
                ("rde-1", "部門（合成部門甲）_JE"),
                ("rde-2", "部門（合成部門乙）_JE"),
                ("rde-3", "過帳碼（合成過帳欄）_JE"),
                ("rde-4", "到期日_JE"),
                ("exclusionReason", "未納入原因")
            ],
            columns.Select(column => (column.Key, column.Label)).ToArray());
    }
}
