using System.Globalization;

namespace JET.Domain;

public sealed record TbProjectedRow(
    int SourceRowNumber,
    string? AccountNumber,
    string? AccountName,
    long ChangeAmountScaled);

public static class TbRowProjector
{
    public static bool TryProject(
        StagingRow row,
        TbMappingSpec spec,
        int moneyScale,
        out TbProjectedRow? projected,
        out RowProjectionError? error)
    {
        projected = null;
        error = null;

        decimal change;

        switch (spec.ChangeMode)
        {
            case TbChangeMode.DirectChange:
            {
                if (!TryParseAmountCell(row, spec, TbMappingKeys.ChangeAmount, out change, out error))
                {
                    return false;
                }

                break;
            }

            case TbChangeMode.DebitCredit:
            {
                if (!TryParseAmountCell(row, spec, TbMappingKeys.DebitAmount, out var debit, out error)
                    || !TryParseAmountCell(row, spec, TbMappingKeys.CreditAmount, out var credit, out error))
                {
                    return false;
                }

                change = debit - credit;
                break;
            }

            case TbChangeMode.OpenClose:
            {
                // 照舊版：本期變動 = 期末 − 期初。
                if (!TryParseAmountCell(row, spec, TbMappingKeys.OpeningBalance, out var opening, out error)
                    || !TryParseAmountCell(row, spec, TbMappingKeys.ClosingBalance, out var closing, out error))
                {
                    return false;
                }

                change = closing - opening;
                break;
            }

            case TbChangeMode.OpenCloseBySide:
            {
                // 照舊版：本期變動 = (期末借 − 期末貸) − (期初借 − 期初貸)。
                if (!TryParseAmountCell(row, spec, TbMappingKeys.OpeningDebitBalance, out var openingDr, out error)
                    || !TryParseAmountCell(row, spec, TbMappingKeys.OpeningCreditBalance, out var openingCr, out error)
                    || !TryParseAmountCell(row, spec, TbMappingKeys.ClosingDebitBalance, out var closingDr, out error)
                    || !TryParseAmountCell(row, spec, TbMappingKeys.ClosingCreditBalance, out var closingCr, out error))
                {
                    return false;
                }

                change = (closingDr - closingCr) - (openingDr - openingCr);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(spec), spec.ChangeMode, null);
        }

        if (!MoneyScaling.TryToScaled(change, moneyScale, out var changeScaled))
        {
            error = new RowProjectionError(
                row.SourceRowNumber,
                MappedColumnOrKey(spec, TbMappingKeys.ChangeAmount),
                change.ToString(CultureInfo.InvariantCulture),
                ProjectionErrorReasons.AmountOutOfRange);
            return false;
        }

        var accountNumber = GetMappedValue(row, spec, TbMappingKeys.AccountNumber);
        var accountName = GetMappedValue(row, spec, TbMappingKeys.AccountName);
        // 科目編號與科目名稱超過共用的長度上限（TextStorageLimits）時，這一列回報錯誤，文字不會被截斷後存入。
        if (TextTooLong(row, spec, TbMappingKeys.AccountNumber, accountNumber, TextStorageLimits.KeyUtf16CodeUnits, out error)
            || TextTooLong(row, spec, TbMappingKeys.AccountName, accountName, TextStorageLimits.TextUtf16CodeUnits, out error))
        {
            return false;
        }

        projected = new TbProjectedRow(
            row.SourceRowNumber,
            accountNumber,
            accountName,
            changeScaled);

        return true;
    }

    private static bool TextTooLong(
        StagingRow row,
        TbMappingSpec spec,
        string key,
        string? value,
        int limit,
        out RowProjectionError? error)
    {
        error = value is not null && value.Length > limit
            ? new RowProjectionError(
                row.SourceRowNumber,
                MappedColumnOrKey(spec, key),
                value,
                ProjectionErrorReasons.TextTooLong(limit))
            : null;
        return error is not null;
    }

    private static bool TryParseAmountCell(
        StagingRow row,
        TbMappingSpec spec,
        string key,
        out decimal value,
        out RowProjectionError? error) =>
        MappedAmountCell.TryParse(row, spec.Mapping, key, out value, out error);

    private static string? GetMappedValue(StagingRow row, TbMappingSpec spec, string key)
    {
        if (!spec.Mapping.TryGetValue(key, out var column) || string.IsNullOrWhiteSpace(column))
        {
            return null;
        }

        return row.Values.TryGetValue(column, out var value) ? value : null;
    }

    private static string MappedColumnOrKey(TbMappingSpec spec, string key)
    {
        return spec.Mapping.TryGetValue(key, out var column) && !string.IsNullOrWhiteSpace(column)
            ? column
            : key;
    }
}
