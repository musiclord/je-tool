using Xunit;

namespace JET.Tests.Architecture;

/// <summary>
/// 工作流程控制項的可用性檢查：每個輸入都有可讀名稱、群組選項用 fieldset 與 legend、
/// 區塊在窄視窗可收縮或自行捲動。這些都讀前端的程式與樣式檔核對，不實際縮放視窗。
/// 停用的控制項要說明原因，由前端測試在畫面上核對。
/// </summary>
public sealed class WorkflowControlsAccessibilityFrontendTests
{
    [Fact]
    public void EveryNewInputHasAProgrammaticName()
    {
        var mapping = ReadFrontend("js", "steps", "mapping-step.js");
        var validate = ReadFrontend("js", "steps", "validate-step.js");
        var css = ReadFrontend("css", "app.css");

        // 只以視覺鄰近表達的欄位一律補 visually-hidden label（下拉、單行輸入、清單項目）。
        Assert.Contains("class=\"visually-hidden\" for=\"rde-label-", mapping, StringComparison.Ordinal);
        Assert.Contains("class=\"visually-hidden\" for=\"rde-type-", mapping, StringComparison.Ordinal);
        Assert.Contains("class=\"visually-hidden\" for=\"manual-code-add\"", mapping, StringComparison.Ordinal);
        Assert.Contains("class=\"visually-hidden\" for=\"automatic-code-add\"", mapping, StringComparison.Ordinal);
        // 分類標籤直接可見，for 對應控制項的 id。
        Assert.Contains("<label for=\"category-label-", validate, StringComparison.Ordinal);
        Assert.Contains("<label for=\"category-role-", validate, StringComparison.Ordinal);
        Assert.Contains("id=\"category-label-", validate, StringComparison.Ordinal);
        Assert.Contains("id=\"category-role-", validate, StringComparison.Ordinal);

        // 移除鈕是純符號按鈕，必須帶可讀名稱。
        Assert.Contains("aria-label=\"移除 ", mapping, StringComparison.Ordinal);

        Assert.Contains(".visually-hidden {", css, StringComparison.Ordinal);
        Assert.Contains("clip: rect(0 0 0 0)", css, StringComparison.Ordinal);
    }

    [Fact]
    public void VisuallyHiddenLabels_StayOutOfLayoutAndHitTesting()
    {
        var css = ReadFrontend("css", "app.css");
        var index = css.IndexOf(".visually-hidden {", StringComparison.Ordinal);
        Assert.True(index >= 0, "app.css 找不到 .visually-hidden。");
        var block = css[index..(css.IndexOf('}', index) + 1)];

        // 兩個座標都必須明示：省略時元素落在靜態位置，而它的 containing block 是
        // .app-shell（中間的 overflow:hidden 不會裁切 absolutely positioned 後代），
        // 因此可能落到視窗外並撐大文件捲動範圍，把標題列捲出視窗。
        Assert.Contains("position: absolute", block, StringComparison.Ordinal);
        Assert.Contains("left: 0", block, StringComparison.Ordinal);
        Assert.Contains("top: 0", block, StringComparison.Ordinal);

        // clip 只影響繪製，clip-path 與 pointer-events 才真正讓它不參與點擊命中。
        Assert.Contains("clip-path: inset(50%)", block, StringComparison.Ordinal);
        Assert.Contains("pointer-events: none", block, StringComparison.Ordinal);
    }

    [Fact]
    public void GroupedChoicesUseFieldsetAndLegendInsteadOfBareDivs()
    {
        var mapping = ReadFrontend("js", "steps", "mapping-step.js");
        var filter = ProductSources.FilterStepFrontend();
        var core = ReadFrontend("js", "ui-core.js");

        Assert.Contains("<fieldset class=\"map-options__group\">", mapping, StringComparison.Ordinal);
        Assert.Contains("<legend class=\"map-options__legend\">", mapping, StringComparison.Ordinal);
        Assert.Contains("aria-describedby=\"gl-approval-help\"", mapping, StringComparison.Ordinal);

        // 群組由共同分類樹輸出，這裡要求實際輸出 fieldset、legend 及有名稱的控制項。
        Assert.Contains("Ui.categoryPickerHtml(state, selected, idsKey, legend, view)", filter, StringComparison.Ordinal);
        var pickerStart = core.IndexOf("function categoryPickerHtml(", StringComparison.Ordinal);
        var pickerEnd = core.IndexOf("function bindCategoryPicker(", StringComparison.Ordinal);
        Assert.True(pickerStart >= 0 && pickerEnd > pickerStart, "找不到共同分類樹的呈現函式。");
        var picker = core[pickerStart..pickerEnd];
        Assert.Contains("<fieldset class=\"category-select\" data-category-picker=", picker, StringComparison.Ordinal);
        Assert.Contains("<legend class=\"category-select__legend\">' + esc(legend) + '</legend>", picker, StringComparison.Ordinal);
        // 分類選取器沒有搜尋，但有名稱的分類勾選與展開控制都要在。
        Assert.DoesNotContain("data-category-search", picker, StringComparison.Ordinal);
        Assert.Contains("<label class=\"category-option\"><input type=\"checkbox\"", picker, StringComparison.Ordinal);
        Assert.Contains("<span>' + esc(category.label) + '</span></label>", picker, StringComparison.Ordinal);
        // 展開按鈕在三處共用的樹函式，fieldset 與勾選語意留在選取器。
        // 這裡檢查名稱及展開狀態。
        Assert.Contains("categoryTreeHtml(state, view, function (category)", picker, StringComparison.Ordinal);
        var treeStart = core.IndexOf("function categoryTreeHtml(", StringComparison.Ordinal);
        Assert.True(treeStart >= 0 && treeStart < pickerStart);
        var tree = core[treeStart..pickerStart];
        // 同功能的元件只有一套：展開按鈕用共用的 disclosureAttributes，名稱寫出是哪一類的下層分類。
        // 這裡檢查名稱與展開狀態。
        Assert.Contains("aria-label=\"' + esc(category.label) + '的下層分類\"' +", tree, StringComparison.Ordinal);
        Assert.Contains("disclosureAttributes(open) + '></button>'", tree, StringComparison.Ordinal);
        Assert.Contains("return ' aria-expanded=\"' + (open ? 'true' : 'false') + '\"'", core, StringComparison.Ordinal);
    }

    [Fact]
    public void NewBlocksShrinkOrScrollInsteadOfWideningTheDocumentFlow()
    {
        var css = ReadFrontend("css", "app.css");

        foreach (var selector in new[]
        {
            ".map-options {",
            ".map-options__group {",
            ".value-option {",
            ".rde-field {",
            ".category-row {",
            ".category-select {"
        })
        {
            var index = css.IndexOf(selector, StringComparison.Ordinal);
            Assert.True(index >= 0, $"app.css 找不到 {selector}");
            var block = css[index..(css.IndexOf('}', index) + 1)];
            Assert.Contains("min-width: 0", block, StringComparison.Ordinal);
        }

        // 畫面不顯示分錄摘要的區塊。長清單自行捲動，不會把整頁撐長。
        var lists = css[css.IndexOf(".value-option-list,", StringComparison.Ordinal)..];
        Assert.Contains("overflow-y: auto", lists, StringComparison.Ordinal);
        Assert.DoesNotContain(".population-summary {", css, StringComparison.Ordinal);
        Assert.Contains(".stats-bar--validation { grid-template-columns: repeat(3, minmax(0, 1fr)); }", css, StringComparison.Ordinal);

        // 來源欄名與分類名稱可能很長：允許在任意位置換行，不撐破容器。
        Assert.Contains("overflow-wrap: anywhere", css, StringComparison.Ordinal);
    }

    private static string ReadFrontend(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { SolutionRoot(), "JET", "wwwroot" }.Concat(segments).ToArray()));

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "JET.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("向上尋不到 JET.slnx。");
    }
}
