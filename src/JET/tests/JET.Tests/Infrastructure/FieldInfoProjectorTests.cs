using JET.AuditCore;
using JET.Domain;
using JET.Infrastructure;
using Xunit;

namespace JET.Tests.Infrastructure;

/// <summary>
/// 核對 mapping 這一側產生的欄位定義和舊版相同。
/// 來源欄位維持匯入時第一次出現的順序。舊版會改名的欄位在原位置改名，並把原本的來源欄名留作 description。
/// 數字型的識別欄在原位置保留為 _Temp 欄，並在尾端另外追加文字型態的 _JE 欄位。
/// 不是直接金額的模式會保留來源金額欄，並把統一的金額欄追加在尾端。
/// </summary>
public sealed class FieldInfoProjectorTests
{
    [Fact]
    public void GlNumericIdentifierProjection_PreservesTempShadowsAndAppendsCanonicalTextRows()
    {
        var source = new[]
        {
            new FieldInfoState(1, "doc-source", null, LegacyFieldKind.Number, 0, 0, 8, true),
            new FieldInfoState(2, "line-source", null, LegacyFieldKind.Number, 0, 0, 2, true),
            new FieldInfoState(3, "account-source", null, LegacyFieldKind.Number, 0, 0, 6, true),
            new FieldInfoState(4, "amount-source", null, LegacyFieldKind.Number, 0, 2, 7, true)
        };
        var spec = new GlMappingSpec(
            new Dictionary<string, string>
            {
                [GlMappingKeys.VoucherNumber] = "doc-source",
                [GlMappingKeys.LineItem] = "line-source",
                [GlMappingKeys.AccountNumber] = "account-source",
                [GlMappingKeys.Amount] = "amount-source"
            },
            GlAmountMode.SignedAmount);

        var definitions = FieldInfoProjector.ProjectGl(source, spec, moneyScale: 100);

        Assert.Equal(
            [
                "傳票號碼_JE_Temp",
                "傳票文件項次_JE_S",
                "會計科目編號_JE_Temp",
                "amount-source",
                "傳票號碼_JE",
                "會計科目編號_JE",
                "傳票金額_JE"
            ],
            definitions.Select(static definition => definition.FieldName));
        Assert.Equal(Enumerable.Range(1, definitions.Count), definitions.Select(static definition => definition.Ordinal));

        AssertTextProjection(definitions[0], "doc-source", textLength: 8);
        AssertTextProjection(definitions[4], "doc-source", textLength: 8);
        AssertTextProjection(definitions[2], "account-source", textLength: 6);
        AssertTextProjection(definitions[5], "account-source", textLength: 6);
    }

    // 同一個來源欄配給多個欄位時，依欄位目錄的順序，第一個欄位在原位置改名，之後的欄位照來源欄原本的定義追加。
    // 數字來源已經被改名時不留 _Temp。正式流程的測試在 MappingSharedSourceColumnTests。
    [Fact]
    public void GlSharedSourceColumns_FirstFieldRenamesInPlaceAndLaterFieldsAppendFromTheSourceDefinition()
    {
        var source = new[]
        {
            new FieldInfoState(1, "num", null, LegacyFieldKind.Number, 0, 0, 6, true),
            new FieldInfoState(2, "flag", null, LegacyFieldKind.Text, 1, null, 1, true),
            new FieldInfoState(3, "amount-source", null, LegacyFieldKind.Number, 0, 2, 7, true)
        };
        var spec = new GlMappingSpec(
            new Dictionary<string, string>
            {
                [GlMappingKeys.VoucherNumber] = "num",
                [GlMappingKeys.LineItem] = "num",
                [GlMappingKeys.AccountNumber] = "num",
                [GlMappingKeys.SourceModule] = "flag",
                [GlMappingKeys.IsManual] = "flag",
                [GlMappingKeys.Amount] = "amount-source"
            },
            GlAmountMode.SignedAmount);

        var definitions = FieldInfoProjector.ProjectGl(source, spec, moneyScale: 100);

        Assert.Equal(
            [
                "傳票號碼_JE_Temp",
                "分錄來源模組_JE",
                "amount-source",
                "傳票號碼_JE",
                "傳票文件項次_JE_S",
                "會計科目編號_JE",
                "人工傳票否_JE_S",
                "傳票金額_JE"
            ],
            definitions.Select(static definition => definition.FieldName));
        Assert.Equal(Enumerable.Range(1, definitions.Count), definitions.Select(static definition => definition.Ordinal));
        AssertTextProjection(definitions[0], "num", textLength: 6);
        AssertTextProjection(definitions[3], "num", textLength: 6);
        Assert.Equal("num", definitions[4].Description);
        Assert.Equal(LegacyFieldKind.Number, definitions[4].Kind);
        Assert.Equal(0, definitions[4].DecimalPlaces);
        AssertTextProjection(definitions[5], "num", textLength: 6);
        Assert.Equal("flag", definitions[1].Description);
        Assert.Equal(LegacyFieldKind.Text, definitions[1].Kind);
        Assert.Equal("flag", definitions[6].Description);
        Assert.Equal(LegacyFieldKind.Number, definitions[6].Kind);
        Assert.Equal(0, definitions[6].DecimalPlaces);
    }

    [Fact]
    public void TbSharedSourceColumn_AccountNumberAndNameBothCarryTheSourceDefinition()
    {
        var source = new[]
        {
            new FieldInfoState(1, "科目", null, LegacyFieldKind.Text, 8, null, 8, true),
            new FieldInfoState(2, "變動", null, LegacyFieldKind.Number, 0, 2, 9, true)
        };
        var spec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "科目",
                [TbMappingKeys.AccountName] = "科目",
                [TbMappingKeys.ChangeAmount] = "變動"
            },
            TbChangeMode.DirectChange);

        var definitions = FieldInfoProjector.ProjectTb(source, spec, moneyScale: 100);

        Assert.Equal(
            ["會計科目編號_TB", "試算表變動金額_TB", "會計科目名稱_TB"],
            definitions.Select(static definition => definition.FieldName));
        Assert.Equal(Enumerable.Range(1, definitions.Count), definitions.Select(static definition => definition.Ordinal));
        AssertTextProjection(definitions[0], "科目", textLength: 8);
        AssertTextProjection(definitions[2], "科目", textLength: 8);
        Assert.Equal("變動", definitions[1].Description);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task GlDualProjection_PreservesCompleteSourceScopeAndAppliesActualLegacyNames(string provider)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var batch = await fixture.ImportGlAsync();

        var result = await new LocalGlRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            GlDualSpec(),
            moneyScale: 10_000,
            DateParseOptions.Default,
            periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        var definitions = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Gl,
            FieldInfoScope.Target,
            CancellationToken.None);

        Assert.Equal(
            [
                "傳票號碼_JE",
                "傳票文件項次_JE_S",
                "總帳日期_JE",
                "傳票核准日_JE",
                "傳票日期",
                "會計科目編號_JE_Temp",
                "會計科目名稱_JE",
                "傳票摘要_JE",
                "分錄來源模組_JE",
                "傳票建立人員_JE",
                "傳票核准人員_JE",
                "人工傳票否_JE_S",
                "借方",
                "貸方",
                "未對應欄",
                "錯誤金額",
                "金額",
                "借貸別",
                "會計科目編號_JE",
                "傳票金額_JE"
            ],
            definitions.Select(static definition => definition.FieldName));
        Assert.Equal(Enumerable.Range(1, definitions.Count), definitions.Select(static definition => definition.Ordinal));

        AssertRenamed(definitions[0], "文件號碼", LegacyFieldKind.Text);
        Assert.Equal(2, definitions[0].TextLength);
        Assert.Null(definitions[0].DecimalPlaces);
        AssertRenamed(definitions[1], "項次", LegacyFieldKind.Number);
        Assert.Equal(0, definitions[1].DecimalPlaces);
        AssertRenamed(definitions[2], "過帳日", LegacyFieldKind.Date);
        Assert.Null(definitions[2].TextLength);
        Assert.Null(definitions[2].DecimalPlaces);
        AssertRenamed(definitions[3], "核准日", LegacyFieldKind.Date);
        AssertRenamed(definitions[5], "科目代碼", LegacyFieldKind.Text);
        Assert.Equal(4, definitions[5].TextLength);
        Assert.Null(definitions[5].DecimalPlaces);
        AssertRenamed(definitions[6], "科目名稱", LegacyFieldKind.Text);
        // 改名只改欄名，來源的欄位定義照樣保留，mix 欄的型態不能被 catalog 的型態蓋掉。
        AssertRenamed(definitions[7], "摘要", LegacyFieldKind.Number);
        Assert.Equal(0, definitions[7].DecimalPlaces);
        AssertRenamed(definitions[8], "來源模組", LegacyFieldKind.Text);
        AssertRenamed(definitions[9], "建立人", LegacyFieldKind.Text);
        AssertRenamed(definitions[10], "核准人", LegacyFieldKind.Text);

        // 未配對的「傳票日期」來源欄維持原名，不加 _JE，也不憑空產生 description。
        Assert.Equal("傳票日期", definitions[4].FieldName);
        Assert.True(string.IsNullOrEmpty(definitions[4].Description));
        Assert.Equal(LegacyFieldKind.Date, definitions[4].Kind);

        // manual 欄位的定義描述的是整理後實際寫入的旗標，型態不從來源的文字推測。舊版用小數 0 位的 number 表示。
        AssertRenamed(definitions[11], "人工", LegacyFieldKind.Number);
        Assert.Null(definitions[11].TextLength);
        Assert.Equal(0, definitions[11].DecimalPlaces);

        // dual 模式的兩個來源金額欄與未對應欄都完整保留，統一的 signed amount 另外依目標 schema 追加。
        AssertUnchanged(definitions[12], "借方", LegacyFieldKind.Number);
        Assert.Null(definitions[12].TextLength);
        Assert.Equal(2, definitions[12].DecimalPlaces);
        AssertUnchanged(definitions[13], "貸方", LegacyFieldKind.Number);
        Assert.Null(definitions[13].TextLength);
        Assert.Equal(0, definitions[13].DecimalPlaces);
        AssertUnchanged(definitions[14], "未對應欄", LegacyFieldKind.Text);
        Assert.Equal(4, definitions[14].TextLength);
        Assert.Null(definitions[14].DecimalPlaces);
        AssertUnchanged(definitions[15], "錯誤金額", LegacyFieldKind.Text);
        AssertUnchanged(definitions[16], "金額", LegacyFieldKind.Number);
        AssertUnchanged(definitions[17], "借貸別", LegacyFieldKind.Text);
        AssertRenamed(definitions[18], "科目代碼", LegacyFieldKind.Text);
        Assert.Equal(4, definitions[18].TextLength);
        Assert.Null(definitions[18].DecimalPlaces);
        var amount = definitions[19];
        Assert.Equal("傳票金額_JE", amount.FieldName);
        // 說明句裡的欄位名稱照原樣寫，前後不加任何符號。借貸兩欄相減照舊版寫成「借方-貸方」，減號前後不空格。
        Assert.Equal("傳票金額_JE 由系統產生 : 借方-貸方", amount.Description);
        Assert.Equal(LegacyFieldKind.Number, amount.Kind);
        Assert.Null(amount.TextLength);
        Assert.Equal(4, amount.DecimalPlaces);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, TbChangeMode.DebitCredit)]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, TbChangeMode.OpenClose)]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, TbChangeMode.OpenCloseBySide)]
    public async Task TbNonDirectProjection_AppendsNormalizedChangeAmountAfterAllSourceFields(
        string provider,
        TbChangeMode changeMode)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var batch = await fixture.ImportTbAsync();

        var result = await new LocalTbRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            TbNonDirectSpec(changeMode),
            moneyScale: 10_000,
            committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(result.Errors);
        var definitions = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Tb,
            FieldInfoScope.Target,
            CancellationToken.None);

        Assert.Equal(
            [
                "會計科目編號_TB",
                "會計科目名稱_TB",
                "借方",
                "貸方",
                "期初",
                "期末",
                "期初借",
                "期初貸",
                "期末借",
                "期末貸",
                "未對應欄",
                "直接變動",
                "試算表變動金額_TB"
            ],
            definitions.Select(static definition => definition.FieldName));
        Assert.Equal(Enumerable.Range(1, definitions.Count), definitions.Select(static definition => definition.Ordinal));
        AssertRenamed(definitions[0], "科目代碼", LegacyFieldKind.Text);
        AssertRenamed(definitions[1], "科目名稱", LegacyFieldKind.Text);
        AssertUnchanged(definitions[2], "借方", LegacyFieldKind.Number);
        AssertUnchanged(definitions[3], "貸方", LegacyFieldKind.Number);
        AssertUnchanged(definitions[4], "期初", LegacyFieldKind.Number);
        AssertUnchanged(definitions[5], "期末", LegacyFieldKind.Number);
        AssertUnchanged(definitions[6], "期初借", LegacyFieldKind.Number);
        AssertUnchanged(definitions[7], "期初貸", LegacyFieldKind.Number);
        AssertUnchanged(definitions[8], "期末借", LegacyFieldKind.Number);
        AssertUnchanged(definitions[9], "期末貸", LegacyFieldKind.Number);
        AssertUnchanged(definitions[10], "未對應欄", LegacyFieldKind.Text);
        AssertUnchanged(definitions[11], "直接變動", LegacyFieldKind.Number);

        var amount = definitions[12];
        Assert.Equal("試算表變動金額_TB", amount.FieldName);
        Assert.Equal(TbDerivedDescription(changeMode), amount.Description);
        Assert.Equal(LegacyFieldKind.Number, amount.Kind);
        Assert.Null(amount.TextLength);
        Assert.Equal(4, amount.DecimalPlaces);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task FailedGlProjection_PreservesPreviouslyCommittedTargetDefinitions(string provider)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var batch = await fixture.ImportGlAsync();
        var repository = new LocalGlRepository(fixture.Database);

        var first = await repository.ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            GlDualSpec(),
            moneyScale: 10_000,
            DateParseOptions.Default,
            periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        Assert.Empty(first.Errors);
        var before = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Gl,
            FieldInfoScope.Target,
            CancellationToken.None);

        var invalidSignedSpec = new GlMappingSpec(
            new Dictionary<string, string>
            {
                [GlMappingKeys.VoucherNumber] = "文件號碼",
                [GlMappingKeys.GlDate] = "過帳日",
                [GlMappingKeys.AccountNumber] = "科目代碼",
                [GlMappingKeys.AccountName] = "科目名稱",
                [GlMappingKeys.Description] = "摘要",
                [GlMappingKeys.Amount] = "錯誤金額"
            },
            GlAmountMode.SignedAmount);

        var failed = await repository.ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            invalidSignedSpec,
            moneyScale: 10_000,
            DateParseOptions.Default,
            periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.NotEmpty(failed.Errors);
        var after = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Gl,
            FieldInfoScope.Target,
            CancellationToken.None);
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, GlAmountMode.SignedAmount)]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, GlAmountMode.AmountWithSide)]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, GlAmountMode.AmountWithFlag)]
    [InlineData(ProjectDocument.DefaultDatabaseProvider, GlAmountMode.DualAmount)]
    public async Task GlAllAmountModes_PreserveOperandsAndAppendCanonicalAmount(
        string provider,
        GlAmountMode amountMode)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var batch = await fixture.ImportGlAsync();
        var spec = GlSpec(amountMode);

        var result = await new LocalGlRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            spec,
            moneyScale: 10_000,
            DateParseOptions.Default,
            periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: false, postingStatusPolicy: null, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);

        Assert.Empty(result.Errors);
        var definitions = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Gl,
            FieldInfoScope.Target,
            CancellationToken.None);

        var amount = Assert.Single(definitions, definition => definition.FieldName == "傳票金額_JE");
        Assert.Equal(definitions.Count, amount.Ordinal);
        Assert.Equal(GlDerivedDescription(spec), amount.Description);
        Assert.Equal(LegacyFieldKind.Number, amount.Kind);
        Assert.Equal(4, amount.DecimalPlaces);
        Assert.Contains(definitions, definition => definition.FieldName == "金額");
        if (amountMode == GlAmountMode.DualAmount)
        {
            Assert.Contains(definitions, definition => definition.FieldName == "借方");
            Assert.Contains(definitions, definition => definition.FieldName == "貸方");
        }
        else if (amountMode is GlAmountMode.AmountWithSide or GlAmountMode.AmountWithFlag)
        {
            Assert.Contains(definitions, definition => definition.FieldName == "借貸別");
        }
    }

    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task TbDirectProjection_RenamesSourceAndPreservesNativeMetadata(string provider)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var batch = await fixture.ImportTbAsync();
        var spec = new TbMappingSpec(
            new Dictionary<string, string>
            {
                [TbMappingKeys.AccountNumber] = "科目代碼",
                [TbMappingKeys.AccountName] = "科目名稱",
                [TbMappingKeys.ChangeAmount] = "直接變動"
            },
            TbChangeMode.DirectChange);

        var result = await new LocalTbRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            batch.BatchId,
            spec,
            moneyScale: 10_000,
            committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Empty(result.Errors);
        var definitions = await fixture.Facts.ReadAsync(
            fixture.ProjectId,
            DatasetKind.Tb,
            FieldInfoScope.Target,
            CancellationToken.None);
        var amount = Assert.Single(definitions, definition => definition.FieldName == "試算表變動金額_TB");
        Assert.Equal("直接變動", amount.Description);
        Assert.Equal(LegacyFieldKind.Number, amount.Kind);
        Assert.Equal(2, amount.DecimalPlaces);
        Assert.DoesNotContain(definitions, definition => definition.FieldName == "直接變動");
    }

    private static GlMappingSpec GlDualSpec() => new(
        new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "文件號碼",
            [GlMappingKeys.LineItem] = "項次",
            [GlMappingKeys.GlDate] = "過帳日",
            [GlMappingKeys.ApprovalDate] = "核准日",
            // 來源的「傳票日期」欄不配對，留作未配對來源欄。
            [GlMappingKeys.AccountNumber] = "科目代碼",
            [GlMappingKeys.AccountName] = "科目名稱",
            [GlMappingKeys.Description] = "摘要",
            [GlMappingKeys.SourceModule] = "來源模組",
            [GlMappingKeys.CreatedBy] = "建立人",
            [GlMappingKeys.ApprovedBy] = "核准人",
            [GlMappingKeys.IsManual] = "人工",
            [GlMappingKeys.DebitAmount] = "借方",
            [GlMappingKeys.CreditAmount] = "貸方"
        },
        GlAmountMode.DualAmount);

    private static GlMappingSpec GlSpec(GlAmountMode mode)
    {
        var mapping = GlDualSpec().Mapping
            .Where(pair => pair.Key is not GlMappingKeys.DebitAmount and not GlMappingKeys.CreditAmount)
            .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);

        switch (mode)
        {
            case GlAmountMode.SignedAmount:
                mapping[GlMappingKeys.Amount] = "金額";
                break;
            case GlAmountMode.AmountWithSide:
            case GlAmountMode.AmountWithFlag:
                mapping[GlMappingKeys.Amount] = "金額";
                mapping[GlMappingKeys.DrCr] = "借貸別";
                mapping[GlMappingKeys.DrCrDebitCode] = mode == GlAmountMode.AmountWithFlag ? "1" : "D";
                // 來源資料只有 D，flag 模式刻意設成借方 1、貸方 D。
                // 這個案例只核對 metadata。
                mapping[GlMappingKeys.DrCrCreditCode] = mode == GlAmountMode.AmountWithFlag ? "D" : "C";
                break;
            case GlAmountMode.DualAmount:
                mapping[GlMappingKeys.DebitAmount] = "借方";
                mapping[GlMappingKeys.CreditAmount] = "貸方";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        return new GlMappingSpec(mapping, mode);
    }

    // 說明句裡的欄位名稱照來源欄名原樣寫，前後不加符號，和前後文字之間用半形空白分開。借方代碼這類值不是欄位，所以用「」括起來。
    // 兩欄相減時減號前後要不要空格照舊版，借貸兩欄寫成「借方-貸方」。
    private static string GlDerivedDescription(GlMappingSpec spec) => spec.AmountMode switch
    {
        GlAmountMode.SignedAmount => "傳票金額_JE 由系統產生 : 金額",
        GlAmountMode.DualAmount => "傳票金額_JE 由系統產生 : 借方-貸方",
        // 完整寫出兩側代碼。
        GlAmountMode.AmountWithSide => "傳票金額_JE 由系統產生 : 金額欄位 金額、借貸方判斷欄位 借貸別，借方為「D」，貸方為「C」",
        GlAmountMode.AmountWithFlag => "傳票金額_JE 由系統產生 : 金額欄位 金額、借貸方判斷欄位 借貸別，借方為「1」，貸方為「D」",
        _ => throw new ArgumentOutOfRangeException(nameof(spec), spec.AmountMode, null)
    };

    // 減號前後的空白照舊版。借減貸與期末減期初，減號兩邊各空一格。期末與期初各分借貸時，期初那一組括號裡不空格。
    private static string TbDerivedDescription(TbChangeMode mode) => mode switch
    {
        TbChangeMode.DebitCredit => "試算表變動金額_TB 由系統產生 : 借方 - 貸方",
        TbChangeMode.OpenClose => "試算表變動金額_TB 由系統產生 : 期末 - 期初",
        TbChangeMode.OpenCloseBySide => "試算表變動金額_TB 由系統產生 : (期末借 - 期末貸) - (期初借-期初貸)",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
    };

    /// <summary>
    /// 金額加借貸別只填貸方代碼時，說明句只寫貸方代碼，配對鍵的名稱不會寫進底稿。
    /// 只填借方代碼時同樣只寫借方代碼，兩側都填時兩側都寫。
    /// </summary>
    [Theory]
    [InlineData(null, "C", "，貸方為「C」")]
    [InlineData("D", null, "，借方為「D」")]
    [InlineData("D", "C", "，借方為「D」，貸方為「C」")]
    public void SidedAmountDescription_WritesTheCodeThatWasFilled(string? debitCode, string? creditCode, string expectedEnding)
    {
        var source = new[]
        {
            new FieldInfoState(1, "傳票編號", null, LegacyFieldKind.Text, 8, null, 8, true),
            new FieldInfoState(2, "金額", null, LegacyFieldKind.Number, 0, 2, 7, true),
            new FieldInfoState(3, "借貸別", null, LegacyFieldKind.Text, 1, null, 1, true)
        };
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票編號",
            [GlMappingKeys.Amount] = "金額",
            [GlMappingKeys.DrCr] = "借貸別"
        };
        if (debitCode is not null)
        {
            mapping[GlMappingKeys.DrCrDebitCode] = debitCode;
        }

        if (creditCode is not null)
        {
            mapping[GlMappingKeys.DrCrCreditCode] = creditCode;
        }

        var definitions = FieldInfoProjector.ProjectGl(source, new GlMappingSpec(mapping, GlAmountMode.AmountWithSide), moneyScale: 100);

        var amount = definitions.Single(static definition => definition.FieldName == "傳票金額_JE");
        Assert.Equal("傳票金額_JE 由系統產生 : 金額欄位 金額、借貸方判斷欄位 借貸別" + expectedEnding, amount.Description);
    }

    /// <summary>
    /// 來源欄剛好叫 JET 的輸出欄名「傳票金額_JE」時要讓出原名。另一欄剛好叫「傳票金額_JE（來源）」時，讓名要再加一次「（來源）」，
    /// 兩欄才不會同名。讓名的那一欄說明寫原名，另一欄照原名留著。
    /// </summary>
    [Fact]
    public void ProjectGl_YieldedNameIsAlsoASourceColumn_AddsTheSuffixAgain()
    {
        var source = new[]
        {
            new FieldInfoState(1, "傳票編號", null, LegacyFieldKind.Text, 8, null, 8, true),
            new FieldInfoState(2, "金額", null, LegacyFieldKind.Number, 0, 2, 7, true),
            new FieldInfoState(3, "傳票金額_JE", null, LegacyFieldKind.Number, 0, 2, 7, true),
            new FieldInfoState(4, "傳票金額_JE（來源）", null, LegacyFieldKind.Text, 8, null, 8, true)
        };
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票編號",
            [GlMappingKeys.Amount] = "金額"
        };

        var definitions = FieldInfoProjector.ProjectGl(source, new GlMappingSpec(mapping, GlAmountMode.SignedAmount), moneyScale: 100);

        Assert.Equal("傳票金額_JE（來源）（來源）", definitions[2].FieldName);
        Assert.Equal("傳票金額_JE", definitions[2].Description);
        Assert.Equal(FieldInfoOrigin.Source, definitions[2].Origin);
        Assert.Equal("傳票金額_JE（來源）", definitions[3].FieldName);
        Assert.Null(definitions[3].Description);
        Assert.Single(definitions, static definition => definition.FieldName == "傳票金額_JE");
    }

    /// <summary>
    /// 傳票核准日選「與總帳日期相同」時會追加欄位，它的說明句裡兩個欄位名稱都照原樣寫，前後不加任何符號。
    /// 「同」與「來源」照舊版和總帳日期_JE 連著寫，中間不空格。
    /// </summary>
    [Fact]
    public void ApprovalDateSameAsGlDate_DescriptionNamesBothFieldsWithoutBrackets()
    {
        var source = new[]
        {
            new FieldInfoState(1, "傳票編號", null, LegacyFieldKind.Text, 8, null, 8, true),
            new FieldInfoState(2, "入帳日", null, LegacyFieldKind.Date, 0, null, 10, true),
            new FieldInfoState(3, "金額", null, LegacyFieldKind.Number, 0, 2, 7, true)
        };
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票編號",
            [GlMappingKeys.GlDate] = "入帳日",
            [GlMappingKeys.Amount] = "金額"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.SignedAmount)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with { ApprovalDateMode = ApprovalDateModeNames.SameAsGlDate }
        };

        var definitions = FieldInfoProjector.ProjectGl(source, spec, moneyScale: 100);

        var approval = definitions.Single(static definition => definition.FieldName == "傳票核准日_JE");
        Assert.Equal("傳票核准日_JE 由系統產生 : 同總帳日期_JE來源", approval.Description);
    }

    /// <summary>
    /// 說明句裡的來源欄名要和來源檔的欄名一字不差。欄名有空白、連字號、頓號、逗號或全形括號時，照原樣寫進句子，
    /// 前後不加任何符號。過帳判斷值與借方代碼這類值則用「」括起來。
    /// </summary>
    [Fact]
    public void GeneratedDescriptions_WriteSourceColumnNamesExactlyAsInTheSourceFile()
    {
        var source = new[]
        {
            new FieldInfoState(1, "傳票 編號", null, LegacyFieldKind.Text, 8, null, 8, true),
            new FieldInfoState(2, "借方-金額（元）", null, LegacyFieldKind.Number, 0, 2, 7, true),
            new FieldInfoState(3, "貸方-金額（元）", null, LegacyFieldKind.Number, 0, 2, 7, true),
            new FieldInfoState(4, "過帳、狀態,碼", null, LegacyFieldKind.Text, 1, null, 1, true)
        };
        var mapping = new Dictionary<string, string>
        {
            [GlMappingKeys.VoucherNumber] = "傳票 編號",
            [GlMappingKeys.DebitAmount] = "借方-金額（元）",
            [GlMappingKeys.CreditAmount] = "貸方-金額（元）",
            [GlMappingKeys.PostingStatus] = "過帳、狀態,碼"
        };
        var spec = new GlMappingSpec(mapping, GlAmountMode.DualAmount)
        {
            Options = GlMappingOptions.NormalizeLegacy(mapping) with
            {
                PostingStatusPolicy = new GlPostingStatusPolicy(["Y", "P"], true)
            }
        };

        var definitions = FieldInfoProjector.ProjectGl(source, spec, moneyScale: 100);

        Assert.Equal(
            "傳票金額_JE 由系統產生 : 借方-金額（元）-貸方-金額（元）",
            definitions.Single(static definition => definition.FieldName == "傳票金額_JE").Description);
        Assert.Equal(
            "過帳、狀態,碼 過帳判斷值「Y」「P」，空白也算已過帳",
            definitions.Single(static definition => definition.FieldName == "過帳碼_JE").Description);
        Assert.Equal(
            "傳票 編號",
            definitions.Single(static definition => definition.FieldName == "傳票號碼_JE").Description);
        Assert.DoesNotContain(definitions, static definition => definition.Description?.Contains('【') == true);
    }

    /// <summary>
    /// 已經建立的案件在確認配對時，存進案件資料庫的說明句是較早的寫法，欄位名稱外面加了【】。
    /// 匯出時讀取欄位定義，系統產生欄位的說明句會依案件已確認的配對重新產生，使用者不必重新確認配對或重建案件。
    /// </summary>
    [Theory]
    [InlineData(ProjectDocument.DefaultDatabaseProvider)]
    public async Task StoredDescriptionsFromAnEarlierVersion_AreRewrittenFromTheCommittedMappingWhenRead(string provider)
    {
        await using var fixture = await ProjectionFixture.CreateAsync(provider);
        var glBatch = await fixture.ImportGlAsync();
        var tbBatch = await fixture.ImportTbAsync();
        var glMapping = GlSpec(GlAmountMode.AmountWithSide).Mapping
            .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal);
        glMapping.Remove(GlMappingKeys.ApprovalDate);
        glMapping[GlMappingKeys.PostingStatus] = "未對應欄";
        var postingPolicy = new GlPostingStatusPolicy(["keep"], false);
        var glSpec = new GlMappingSpec(glMapping, GlAmountMode.AmountWithSide)
        {
            Options = GlMappingOptions.NormalizeLegacy(glMapping) with
            {
                ApprovalDateMode = ApprovalDateModeNames.SameAsGlDate,
                PostingStatusPolicy = postingPolicy
            }
        };
        var gl = await new LocalGlRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            glBatch.BatchId,
            glSpec,
            moneyScale: 10_000,
            DateParseOptions.Default,
            periodStart: DateOnly.MinValue, periodEnd: DateOnly.MaxValue,
            postingStatusMapped: true, postingStatusPolicy: postingPolicy, committedUtc: DateTimeOffset.UnixEpoch,
            CancellationToken.None);
        var tb = await new LocalTbRepository(fixture.Database).ProjectStagingToTargetAsync(
            fixture.ProjectId,
            tbBatch.BatchId,
            TbNonDirectSpec(TbChangeMode.OpenCloseBySide),
            moneyScale: 10_000,
            committedUtc: DateTimeOffset.UnixEpoch, CancellationToken.None);
        Assert.Empty(gl.Errors);
        Assert.Empty(tb.Errors);
        await fixture.OverwriteStoredDescriptionAsync(
            "傳票金額_JE",
            "【傳票金額_JE】由系統產生 : 金額欄位【金額】、借貸方判斷欄位【借貸別】，借方為「D」，貸方為「C」");
        await fixture.OverwriteStoredDescriptionAsync("傳票核准日_JE", "【傳票核准日_JE】由系統產生 : 同【總帳日期_JE】來源");
        await fixture.OverwriteStoredDescriptionAsync("過帳碼_JE", "【未對應欄】過帳判斷值「keep」");
        await fixture.OverwriteStoredDescriptionAsync(
            "試算表變動金額_TB",
            "【試算表變動金額_TB】由系統產生 : (【期末借】 - 【期末貸】) - (【期初借】-【期初貸】)");

        var glDefinitions = await fixture.Facts.ReadAsync(fixture.ProjectId, DatasetKind.Gl, FieldInfoScope.Target, CancellationToken.None);
        var tbDefinitions = await fixture.Facts.ReadAsync(fixture.ProjectId, DatasetKind.Tb, FieldInfoScope.Target, CancellationToken.None);

        Assert.Equal(
            "傳票金額_JE 由系統產生 : 金額欄位 金額、借貸方判斷欄位 借貸別，借方為「D」，貸方為「C」",
            glDefinitions.Single(static definition => definition.FieldName == "傳票金額_JE").Description);
        Assert.Equal(
            "傳票核准日_JE 由系統產生 : 同總帳日期_JE來源",
            glDefinitions.Single(static definition => definition.FieldName == "傳票核准日_JE").Description);
        Assert.Equal(
            "未對應欄 過帳判斷值「keep」",
            glDefinitions.Single(static definition => definition.FieldName == "過帳碼_JE").Description);
        Assert.Equal(
            TbDerivedDescription(TbChangeMode.OpenCloseBySide),
            tbDefinitions.Single(static definition => definition.FieldName == "試算表變動金額_TB").Description);
        Assert.DoesNotContain(glDefinitions.Concat(tbDefinitions), static definition => definition.Description?.Contains('【') == true);
        // 改名欄位的說明就是來源欄名本身，讀原始資料時會用到，所以照存下來的值。
        Assert.Equal("文件號碼", glDefinitions.Single(static definition => definition.FieldName == "傳票號碼_JE").Description);
    }

    private static TbMappingSpec TbNonDirectSpec(TbChangeMode changeMode)
    {
        var mapping = new Dictionary<string, string>
        {
            [TbMappingKeys.AccountNumber] = "科目代碼",
            [TbMappingKeys.AccountName] = "科目名稱"
        };

        switch (changeMode)
        {
            case TbChangeMode.DebitCredit:
                mapping[TbMappingKeys.DebitAmount] = "借方";
                mapping[TbMappingKeys.CreditAmount] = "貸方";
                break;
            case TbChangeMode.OpenClose:
                mapping[TbMappingKeys.OpeningBalance] = "期初";
                mapping[TbMappingKeys.ClosingBalance] = "期末";
                break;
            case TbChangeMode.OpenCloseBySide:
                mapping[TbMappingKeys.OpeningDebitBalance] = "期初借";
                mapping[TbMappingKeys.OpeningCreditBalance] = "期初貸";
                mapping[TbMappingKeys.ClosingDebitBalance] = "期末借";
                mapping[TbMappingKeys.ClosingCreditBalance] = "期末貸";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(changeMode), changeMode, null);
        }

        return new TbMappingSpec(mapping, changeMode);
    }

    private static void AssertRenamed(
        FieldInfo definition,
        string sourceName,
        LegacyFieldKind expectedKind)
    {
        Assert.Equal(sourceName, definition.Description);
        Assert.Equal(expectedKind, definition.Kind);
    }

    private static void AssertUnchanged(
        FieldInfo definition,
        string sourceName,
        LegacyFieldKind expectedKind)
    {
        Assert.Equal(sourceName, definition.FieldName);
        Assert.True(string.IsNullOrEmpty(definition.Description));
        Assert.Equal(expectedKind, definition.Kind);
    }

    private static void AssertTextProjection(
        FieldInfoState definition,
        string sourceName,
        int textLength)
    {
        Assert.Equal(sourceName, definition.Description);
        Assert.Equal(LegacyFieldKind.Text, definition.Kind);
        Assert.Equal(textLength, definition.TextLength);
        Assert.Null(definition.DecimalPlaces);
        Assert.Equal(textLength, definition.MaxRenderedLength);
        Assert.True(definition.HasObservation);
    }

    private sealed class ProjectionFixture : IAsyncDisposable
    {
        private readonly TempProjectRoot _root;

        private ProjectionFixture(
            TempProjectRoot root,
            ILocalProjectDatabase database,
            string projectId)
        {
            _root = root;
            Database = database;
            ProjectId = projectId;
            Facts = new LocalFieldInfoFactsPort(database);
        }

        internal ILocalProjectDatabase Database { get; }

        internal string ProjectId { get; }

        internal LocalFieldInfoFactsPort Facts { get; }

        internal static async Task<ProjectionFixture> CreateAsync(string provider)
        {
            var root = new TempProjectRoot();
            var folder = new JetProjectFolder(root.Path);
            ILocalProjectDatabase database = new SqliteProjectDatabase(folder);
            var projectId = Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(folder.GetProjectDirectory(projectId));
            await database.EnsureCreatedAsync(projectId, CancellationToken.None);
            return new ProjectionFixture(root, database, projectId);
        }

        internal async Task<ImportBatchInfo> ImportGlAsync()
        {
            var cells = new[]
            {
                Cell("文件號碼", "J1", LegacyFieldKind.Text),
                Cell("項次", "10", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("過帳日", "2024-01-02", LegacyFieldKind.Date),
                Cell("核准日", "2024-01-03", LegacyFieldKind.Date),
                Cell("傳票日期", "2024-01-01", LegacyFieldKind.Date),
                Cell("科目代碼", "1101", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("科目名稱", "現金", LegacyFieldKind.Text),
                Cell("摘要", "42", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("來源模組", "ERP", LegacyFieldKind.Text),
                Cell("建立人", "maker", LegacyFieldKind.Text),
                Cell("核准人", "checker", LegacyFieldKind.Text),
                Cell("人工", "1", LegacyFieldKind.Text),
                Cell("借方", "123.45", LegacyFieldKind.Number, decimalPlaces: 2),
                Cell("貸方", "0", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("未對應欄", "keep", LegacyFieldKind.Text),
                Cell("錯誤金額", "not-a-number", LegacyFieldKind.Text),
                Cell("金額", "123.45", LegacyFieldKind.Number, decimalPlaces: 2),
                Cell("借貸別", "D", LegacyFieldKind.Text)
            };

            return (await new LocalImportRepository(Database).ReplaceBatchAsync(
                ProjectId,
                DatasetKind.Gl,
                [new ImportSourceInput(Source("gl.xlsx"),
                cells.Select(static cell => cell.FieldName).ToArray(),
                ToAsync([ObservedRow(2, cells)]))],
                CancellationToken.None)).Batch;
        }

        internal async Task<ImportBatchInfo> ImportTbAsync()
        {
            var cells = new[]
            {
                Cell("科目代碼", "1101", LegacyFieldKind.Text),
                Cell("科目名稱", "現金", LegacyFieldKind.Text),
                Cell("借方", "150.25", LegacyFieldKind.Number, decimalPlaces: 2),
                Cell("貸方", "50", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("期初", "50", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("期末", "150.25", LegacyFieldKind.Number, decimalPlaces: 2),
                Cell("期初借", "10", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("期初貸", "0", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("期末借", "110.25", LegacyFieldKind.Number, decimalPlaces: 2),
                Cell("期末貸", "0", LegacyFieldKind.Number, decimalPlaces: 0),
                Cell("未對應欄", "keep", LegacyFieldKind.Text),
                Cell("直接變動", "100.25", LegacyFieldKind.Number, decimalPlaces: 2)
            };

            return (await new LocalImportRepository(Database).ReplaceBatchAsync(
                ProjectId,
                DatasetKind.Tb,
                [new ImportSourceInput(Source("tb.xlsx"),
                cells.Select(static cell => cell.FieldName).ToArray(),
                ToAsync([ObservedRow(2, cells)]))],
                CancellationToken.None)).Batch;
        }

        public ValueTask DisposeAsync()
        {
            _root.Dispose();
            return ValueTask.CompletedTask;
        }

        /// <summary>把配對後欄位定義裡某一欄存的說明句改成指定的文字，模擬較早版本確認配對時存下的寫法。</summary>
        internal async Task OverwriteStoredDescriptionAsync(string fieldName, string description)
        {
            await using var connection = Database.CreateConnection(ProjectId);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE field_info SET description = @description WHERE definition_scope = 'target' AND field_name = @fieldName;";
            command.AddWithValue("@description", description);
            command.AddWithValue("@fieldName", fieldName);
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }

        private static ImportSourceDescriptor Source(string fileName) =>
            new($@"C:\{fileName}", fileName, null, null, null);

        private static CellEvidence Cell(
            string fieldName,
            string value,
            LegacyFieldKind kind,
            int? decimalPlaces = null) =>
            new(fieldName, value, kind, decimalPlaces);

        private static StagingRow ObservedRow(int sourceRowNumber, IReadOnlyList<CellEvidence> cells) =>
            new(
                sourceRowNumber,
                cells.ToDictionary(static cell => cell.FieldName, static cell => cell.Value, StringComparer.Ordinal))
            {
                FieldObservations = cells
                    .Select(static cell => new TabularCellObservation(
                        cell.FieldName,
                        cell.Kind,
                        cell.Value.Length,
                        cell.DecimalPlaces))
                    .ToArray()
            };

        private static async IAsyncEnumerable<StagingRow> ToAsync(IEnumerable<StagingRow> rows)
        {
            foreach (var row in rows)
            {
                yield return row;
            }

            await Task.CompletedTask;
        }

        private sealed record CellEvidence(
            string FieldName,
            string Value,
            LegacyFieldKind Kind,
            int? DecimalPlaces);
    }
}
