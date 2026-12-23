/*
  第四步：資料驗證與測試，四項資料驗證與預篩選在同一步。
  規則名稱與後端 RuleCatalog 一致，畫面不顯示 V、R 開頭的舊代號。
  標題與說明只負責呈現，規則內容以後端 SQL 為準。
  規則無法執行時只顯示後端寫的那一句原因。這句話已經寫出缺什麼、到哪裡補，所以畫面不另外接補救文字。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;

  function naStatus(rule) {
    return { tone: 'na', text: '無法執行', tip: rule.naReason };
  }

  // 完整性測試會在背後核對存下的分錄筆數與借貸合計，是否和確認配對時算出的一致，畫面只在不一致時提示。
  // 後端沒有 storedTotals，或比對結果是 null 時，都不算不一致。
  function controlTotalsMismatch(validation) {
    var storedTotals = validation.completenessTest.storedTotals;
    return !!storedTotals && (storedTotals.rowCountMatch === false || storedTotals.amountMatch === false);
  }

  // 命中型規則（row-tag）的命中只代表「值得留意」，所以狀態用 hit 色調顯示，和錯誤分開。
  // 預篩選結果一定帶有每條規則的結果。
  function hitCountStatus(rule, tip) {
    if (rule.naReason) { return naStatus(rule); }
    if (rule.count == null) { return null; }
    var n = Number(rule.count);
    return n > 0
      ? { tone: 'hit', text: Ui.countText(n) + ' 筆', tip: tip }
      : { tone: 'ok', text: '未發現', tip: tip };
  }

  // 過帳與核准成對計數（週末與假日規則）。naReason 只在整張卡無法執行時才有。只有核准側沒有檢查時
  // approvalCount 為 null，提示用後端的 approvalNaReason，說明只檢查了總帳日期。
  function pairCountStatus(rule) {
    if (rule.naReason) { return naStatus(rule); }
    if (rule.postingCount == null && rule.approvalCount == null) { return null; }
    // 狀態用欄位名稱稱呼兩側，不用「過帳」「核准」這兩個詞。核准側沒有檢查時只寫「—」。
    var approval = rule.approvalCount == null ? '傳票核准日 —' : '傳票核准日 ' + Ui.countText(rule.approvalCount) + ' 筆';
    var any = Number(rule.postingCount) > 0 || Number(rule.approvalCount) > 0;
    return {
      tone: any ? 'hit' : 'ok',
      text: '總帳日期 ' + Ui.countText(rule.postingCount) + ' 筆，' + approval,
      tip: rule.approvalNaReason || undefined
    };
  }

  // 週末與假日卡的明細用同一個方法：整張卡無法執行時只顯示後端的原因。只有核准側沒有檢查時，
  // 照常列出總帳日期那一側的分錄，前面放後端那句「只檢查了總帳日期」的說明。
  function activityDetail(activity, postingKey, approvalKey) {
    if (activity.naReason) { return { kind: 'reason', text: activity.naReason }; }
    var previews = [];
    if (Number(activity.postingCount) > 0) { previews.push({ label: '依總帳日期', key: postingKey }); }
    if (activity.approvalCount != null && Number(activity.approvalCount) > 0) { previews.push({ label: '依傳票核准日', key: approvalKey }); }
    var sections = [];
    if (activity.approvalNaReason) { sections.push({ kind: 'reason', text: activity.approvalNaReason }); }
    if (previews.length > 0) { sections.push({ kind: 'prescreenPreview', previews: previews }); }
    if (sections.length === 0) { return null; }
    return sections.length === 1 ? sections[0] : { kind: 'sections', sections: sections };
  }

  // 預篩選命中的第一頁快取，以 resultId + '|' + prescreenKey 為鍵。完整明細仍由使用者以 keyset 逐頁載入。
  // 每次新的 run 都有新的 resultId，所以不會用到舊的快取，而是重新抓取。
  var prescreenPreviewCache = {};
  var detailPreviewProject = null;
  var detailPreviewGeneration = null;
  var detailPreviewRuns = {};
  var detailViews = { project: null, generation: null, runs: {} };

  // 只保存目前案件、資料世代與執行結果的畫面狀態。列資料只來自使用者實際載入的分頁，每頁筆數有上限。
  function detailView(runKind) {
    var state = Store.getState();
    if (detailViews.project !== state.project || detailViews.generation !== state.dataGeneration) {
      detailViews = { project: state.project, generation: state.dataGeneration, runs: {} };
    }
    var view = detailViews.runs[runKind];
    if (!view || view.run !== state.results[runKind]) {
      view = { run: state.results[runKind], expanded: {}, pages: {} };
      detailViews.runs[runKind] = view;
    }
    return view;
  }

  // 明細的範圍字串由畫出清單的地方給：'v' 是資料驗證卡片。預篩選卡片有三張清單，'pa' 是兩項彙總，'ps' 是篩選結果，
  // 'pn' 是資料缺漏輔助檢視。資料缺漏輔助檢視雖然畫在預篩選卡片，資料卻來自驗證，預篩選卡片其餘的清單則來自預篩選。
  // 展開狀態跟著資料來源的那一份結果：重跑哪一種，只收起那一種的明細。
  function detailRunKind(scope) { return scope === 'v' || scope === 'pn' ? 'validate' : 'prescreen'; }

  function detailPageState(runKind, key) {
    var view = detailView(runKind);
    if (!view.pages[key]) { view.pages[key] = {}; }
    return view.pages[key];
  }

  function detailPageKey(element, suffix) {
    var panel = element.closest('.rule-detail');
    return (panel ? panel.getAttribute('data-bind') : 'detail') + ':' + suffix;
  }

  // 明細查詢是唯讀的，所以用區塊自己的載入狀態，不占用全畫面的 mutation busy。
  // 重繪後的新區塊可以接回同一個請求。案件、資料或執行結果改變後，晚到的回應就作廢。
  function loadDetailPreview(body, key, runKind, run, fetchPage, display) {
    var state = Store.getState();
    if (detailPreviewProject !== state.project || detailPreviewGeneration !== state.dataGeneration) {
      prescreenPreviewCache = {};
      dynamicPageCache = {};
      detailPreviewProject = state.project;
      detailPreviewGeneration = state.dataGeneration;
      detailPreviewRuns = {};
    }
    if (detailPreviewRuns[runKind] !== run) {
      if (runKind === 'prescreen') { prescreenPreviewCache = {}; }
      else { dynamicPageCache = {}; }
      detailPreviewRuns[runKind] = run;
    }
    var cache = runKind === 'prescreen' ? prescreenPreviewCache : dynamicPageCache;
    var project = state.project;
    var generation = state.dataGeneration;
    function current() {
      var latest = Store.getState();
      return latest.project === project && latest.dataGeneration === generation && latest.results[runKind] === run;
    }
    var entry = cache[key];
    if (!entry) {
      entry = {};
      cache[key] = entry;
      // 先登記再發出，避免連續收合、展開建立重複請求。
      try { entry.promise = Promise.resolve(fetchPage()); }
      catch (error) { entry.promise = Promise.reject(error); }
      entry.promise = entry.promise.then(function (data) {
        if (current()) { entry.data = data; }
        return data;
      }).catch(function (error) {
        if (cache[key] === entry) { delete cache[key]; }
        throw error;
      });
    }
    function show(data) {
      if (body._jetDetailEntry === entry) { return; }
      body.setAttribute('aria-busy', 'false');
      display(data);
      body._jetDetailEntry = entry;
    }
    if (entry.data) { show(entry.data); return; }
    body.setAttribute('aria-busy', 'true');
    body.innerHTML = '<p role="status">正在讀取分錄…</p>';
    entry.promise.then(function (data) {
      if (current() && body.isConnected) { morphDetailBody(body, function () { show(data); }); }
    }).catch(function (error) {
      if (!current() || !body.isConnected) { return; }
      // 預篩選結果已不是目前的結果時，重新載入一樣讀不到，所以只寫後端給的原因與下一步，不放「重新載入」。
      var staleResult = runKind === 'prescreen' && error && error.code === 'stale_result' && Ui.errorText(error, '');
      morphDetailBody(body, function () {
        body.setAttribute('aria-busy', 'false');
        if (staleResult) {
          body.innerHTML = '<p role="status">' + Ui.esc(Ui.errorText(error, '')) + '</p>';
          return;
        }
        // 被取消或被另一項作業擋下時不算失敗，寫出共用的那一句。
        var message = Ui.readInterruptionText(error) ||
          '讀取分錄失敗' + (Ui.errorText(error, '') ? '：' + Ui.errorText(error, '') : '');
        body.innerHTML = '<p role="status">' + Ui.esc(message) + '</p>' +
          '<button type="button" class="btn btn--ghost btn--tiny" data-detail-retry>重新載入</button>';
      });
      var retry = body.querySelector('[data-detail-retry]');
      if (!retry) { return; }
      retry.addEventListener('click', function () {
        if (current() && body.isConnected) {
          morphDetailBody(body, function () { loadDetailPreview(body, key, runKind, run, fetchPage, display); });
        }
      });
    });
  }

  // 明細晚到的內容（讀到的分錄或失敗提示）走 JetMotion，讓明細從「正在讀取分錄…」的高度沿彈簧平順長到表格的高度。
  // body 自己有 data-motion-key（detailBodyKey）。
  // 展開當下同步放進去的內容不走這裡：那時外層的展開區正在由 app.css 長出來，量一次會讓它停在舊的高度。
  function morphDetailBody(body, fill) {
    if (global.JetMotion && typeof global.JetMotion.morph === 'function' && body.hasAttribute &&
        body.hasAttribute('data-motion-key')) {
      global.JetMotion.morph(body, fill);
    } else {
      fill();
    }
  }

  function detailBodyKey(scrollKey, part) {
    return Ui.esc('detail-preview-' + (scrollKey || 'detail') + '-' + part);
  }

  // 科目分類的編輯草稿，只是畫面狀態。值為 null 代表尚未編輯，直接顯示後端 snapshot。
  // 使用者一改動就在本地保留草稿，直到儲存成功、取消，或後端 revision 換版為止。
  // 草稿和已儲存的內容逐項相同時，不算有修改。
  var categoryDraft = null;
  var categoryDraftRevision = null;
  var categoryOpen = false;
  var categoryAdvanced = false;
  var accountExcelOpen = false;
  // 「用 Excel 配對」選了有多個工作表的 Excel 檔時，先在托盤裡選工作表再匯入：
  // { projectId, filePath, fileName, sheets, sheetName }。取消、匯入或換案件後清掉。
  var accountSheetPick = null;
  // 匯入的檔案正被 Excel 等程式開著時，後端另外列出的提醒（openElsewhereWarnings）：{ projectId, batchId, warnings }。
  // 放在托盤的匯入結果上方，使用者不必打開訊息面板就看得到。下一次匯入成功或換案件後換掉。
  // 提醒跟著那一次匯入的批次走：科目配對被上游修改清掉，或換成別批之後就不畫。
  var accountMappingOpenElsewhere = null;
  // 工作底稿的科目配對工作表，和 WorkingPaperSheetCatalog.AccountMapping 同名，檔案裡有它時預先選它。
  var WORKING_PAPER_ACCOUNT_MAPPING_SHEET = '自動化工具-科目配對資訊';
  // JET 科目配對範本的主工作表（AccountMappingTemplateWriter.MappingWorksheetName）與報告共用的隱藏中繼資料工作表（ReportWorkbookMetadataFormat.WorksheetName）。
  var ACCOUNT_MAPPING_TEMPLATE_SHEET = 'AccountMapping';
  var REPORT_METADATA_SHEET = 'JET_Metadata';
  // 新增分類的流水號，用來產生 draft-N 形式的暫時 ID。這個 ID 在取得後端 stable ID 之前用來對應 DOM 元素，
  // 儲存時也讓新分類之間互相參照，後端在同一次儲存中換成正式 ID。
  var categoryDraftSeq = 0;
  var categoryRemoval = null;
  // 從「在 JET 配對」的「新增分類」按鈕進分類設定時記下來：存好後回到科目配對，並把新分類選進「套用分類」。
  var categoryReturnToMapping = false;
  // 記錄預篩選的「篩選結果」是否展開，重繪時照原本的展開狀態畫出來。
  var prescreenSignalsOpen = false;

  Ui.registerWorkflowReset(function () {
    prescreenPreviewCache = {};
    dynamicPageCache = {};
    detailPreviewProject = null;
    detailPreviewGeneration = null;
    detailPreviewRuns = {};
    detailViews = { project: null, generation: null, runs: {} };
    categoryDraft = null;
    categoryDraftRevision = null;
    categoryOpen = false;
    categoryAdvanced = false;
    categoryRemoval = null;
    categoryReturnToMapping = false;
    accountExcelOpen = false;
    accountSheetPick = null;
    accountMappingOpenElsewhere = null;
    prescreenSignalsOpen = false;
  });

  var PRESCREEN_PAGE_COLUMNS = [
    function (row) { return row.voucherNumber || ''; },
    function (row) { return row.lineItem || '—'; },
    function (row) { return row.glDate || ''; },
    function (row) { return (row.accountNumber || '') + ' ' + (row.accountName || ''); },
    function (row) { return row.description || ''; },
    { cell: function (row) { return Ui.money(row.amount); }, className: 'preview-table__amount' },
    function (row) { return row.drCr === 'DEBIT' ? '借' : '貸'; }
  ];

  // 預篩選命中表每頁最多 200 筆，排序與搜尋由後端對完整查詢範圍處理。
  // 第一次點排序或改變排序時，先清掉一開始顯示的資料列，再從資料庫端的第一頁接續。
  function bindPrescreenTable(block, key, data) {
    var tbody = block.querySelector('.preview-table tbody');
    if (!tbody) { return; }
    Ui.bindPagedTable(block, {
      initialPage: data,
      sourceKind: 'prescreen',
      viewState: detailPageState('prescreen', detailPageKey(block, 'prescreen-' + key)),
      fetchPage: function (cursor, sort, search) {
        return global.JetApi.queryPrescreenPage({ ruleKey: key, cursor: cursor, pageSize: 200, sort: sort, search: search || null });
      },
      appendRows: function (rows) { Ui.appendRowsToTbody(tbody, rows, PRESCREEN_PAGE_COLUMNS); },
      clearRows: function () { tbody.innerHTML = ''; },
      table: block.querySelector('.preview-table'),
      search: block.querySelector('[data-page-search]')
    });
  }

  function prescreenPageHtml(data, scrollKey) {
    var rows = (data && data.rows) || [];
    return (
      Ui.pageSearchHtml('依傳票號碼查看') +
      '<div class="preview-table__wrap" data-preserve-scroll="' + Ui.esc(scrollKey || 'prescreen-detail') + '">' + Ui.previewTableHtml(rows) + '</div>'
    );
  }

  // 把 detail 物件轉成 HTML 字串，放進 hidden 的明細容器。
  // prescreenPreview 類型先回傳預留位置的 HTML，展開時才去抓取資料（見 bind()）。
  function detailHtml(detail, scrollKey) {
    if (!detail) { return ''; }
    if (detail.kind === 'sections') { return detail.sections.map(function (section, index) { return detailHtml(section, (scrollKey || 'detail') + '-' + index); }).join(''); }
    if (detail.kind === 'reason') {
      return '<p class="rule-detail__reason">' + Ui.esc(detail.text) + '</p>';
    }
    if (detail.kind === 'table') {
      // detail.pageQuery 是這張表分頁查詢的識別（DETAIL_PAGE_SPECS 的鍵），有分頁查詢的表才提供排序與搜尋。
      var pageQuery = detail.pageQuery || null;
      var sortable = !!detail.sortAction && !!pageQuery;
      // 金額與筆數的資料格靠右，表頭統一靠左。detail.numeric 列出哪些欄是數字。
      var numeric = detail.numeric || [];
      var amountClass = function (index) { return numeric.indexOf(index) >= 0 ? 'preview-table__amount' : ''; };
      var thead = '<tr>' + (sortable
        ? Ui.sortableHeadCellsHtml(detail.sortAction, detail.columns.map(function (c, index) {
            return { label: c, key: (detail.sortKeys || [])[index] || null, className: amountClass(index) };
          }))
        : detail.columns.map(function (c, index) {
            return '<th' + (amountClass(index) ? ' class="' + amountClass(index) + '"' : '') + '>' + Ui.esc(c) + '</th>';
          }).join('')) + '</tr>';
      var searchHtml = sortable && detail.searchLabel ? Ui.pageSearchHtml(detail.searchLabel) : '';
      var tbody = detail.rows.map(function (row) {
        return '<tr>' + row.map(function (cell, index) {
          return '<td' + (amountClass(index) ? ' class="' + amountClass(index) + '"' : '') + '>' +
            Ui.esc(String(cell == null ? '' : cell)) + '</td>';
        }).join('') + '</tr>';
      }).join('');
      var prefix = detail.prefix ? '<p class="rule-detail__prefix">' + Ui.esc(detail.prefix) + '</p>' : '';
      // tbody 以 data-page-query 對應分頁查詢，展開後由共用分頁讀第一頁，取代摘要樣本。
      var targetAttr = pageQuery ? ' data-page-query="' + Ui.esc(pageQuery) + '"' : '';
      return prefix + searchHtml +
        '<div class="preview-table__wrap" data-preserve-scroll="detail-' + Ui.esc(scrollKey || pageQuery || 'table') + '">' +
          '<table class="preview-table"><thead>' + thead + '</thead>' +
          '<tbody' + targetAttr + '>' + tbody + '</tbody></table>' +
        '</div>';
    }
    if (detail.kind === 'dynamicPage') {
      var spec = DYNAMIC_PAGE_SPECS[detail.pageKey];
      return '<div class="rule-detail__preview-block" data-dynamic-page="' + Ui.esc(detail.pageKey) + '">' +
        '<span class="rule-detail__preview-label">' + Ui.esc(spec ? spec.label : '') + '</span>' +
        '<div class="rule-detail__preview-body" data-motion-key="' + detailBodyKey(scrollKey, detail.pageKey) + '">載入中…</div>' +
      '</div>';
    }
    if (detail.kind === 'prescreenPreview') {
      // 每個 preview 項目產生一個帶預留位置的子區塊，並加上 data-prescreen-key 供 bind() 識別。
      return detail.previews.map(function (pv) {
        return '<div class="rule-detail__preview-block" data-prescreen-key="' + Ui.esc(pv.key) + '">' +
          '<span class="rule-detail__preview-label">' + Ui.esc(pv.label) + '</span>' +
          '<div class="rule-detail__preview-body" data-motion-key="' + detailBodyKey(scrollKey, pv.key) + '">載入中…</div>' +
        '</div>';
      }).join('');
    }
    return '';
  }

  // 分頁金額一律走 Ui.money，和摘要樣本保持相同格式。
  // 目前呼叫 num() 的地方都是金額（tbAmount、glAmount、debit、credit）。之後如果要顯示計數，請改用 Ui.countText。
  function num(v) { return Ui.money(v); }

  // 全科目與差異明細共用同一組欄位。搜尋、排序與換頁都沿用展開時的查詢範圍。
  function completenessPageSpec(includeMatched) {
    return {
      fetchPage: function (cursor, sort, search) {
        var request = { cursor: cursor, pageSize: Ui.TABLE_PAGE_SIZE, sort: sort || null, search: search || null };
        if (includeMatched) { request.includeMatched = true; }
        return global.JetApi.queryCompletenessDiffPage(request);
      },
      columns: [
        function (r) { return r.accountNumber || ''; },
        function (r) { return r.accountName || ''; },
        amountColumn(function (r) { return num(r.tbAmount); }),
        amountColumn(function (r) { return num(r.glAmount); }),
        amountColumn(function (r) { return Ui.moneyDifference(r.diff); })
      ]
    };
  }

  // 明細查詢規格：id 對應 fetchPage 與 columns，供共用分頁取得每一頁。
  // fetchPage 只發送對應的 query.*Page action 並回傳 { rows, nextCursor }。columns 是每欄的取值函式，把資料列轉成儲存格內容。
  // 這裡只負責呼叫 action，差異計算、命中判斷與 SQL 都在後端。金額換算與借貸文字由後端的資料列決定，前端只負責格式化。
  var DETAIL_PAGE_SPECS = {
    completeness: completenessPageSpec(false),
    allAccounts: completenessPageSpec(true),
    voucherBalance: {
      fetchPage: function (cursor, sort, search) {
        return global.JetApi.queryVoucherBalancePage({ cursor: cursor, pageSize: 200, sort: sort || null, search: search || null });
      },
      columns: [
        function (r) { return r.voucherNumber || ''; },
        amountColumn(function (r) { return num(r.debit); }),
        amountColumn(function (r) { return num(r.credit); }),
        amountColumn(function (r) { return Ui.moneyDifference(r.diff); })
      ]
    },
  };

  // 分頁數字欄靠右，和 detailHtml 的 numeric 對齊。
  function amountColumn(cell) { return { cell: cell, className: 'preview-table__amount' }; }

  // 「核准日不在期間」的明細多一欄傳票核准日，接在總帳日期後面，使用者才看得出核准日落在哪一天。其他類別不顯示這一欄。
  function showsApprovalDate(category) { return category === 'approvalDateNotInPeriod'; }

  // 讀不成日期的傳票核准日在 GL 裡也是空的，所以後端另外帶來源那一格的原文，這一格寫「無法辨識：」加上原文，和真的空白分開。
  // 分頁表格寫入儲存格前會跳脫文字，原文不會被當成標記。
  function approvalDateCell(r) {
    if (r.approvalDate) { return r.approvalDate; }
    return r.approvalDateRawValue ? '無法辨識：' + r.approvalDateRawValue : '';
  }

  // 每個空值子項對應一個後端 category 與固定的「異常類別」顯示文字。id 寫成 null-<category>，動態註冊進 DETAIL_PAGE_SPECS，
  // columns 的欄序和既有的空值表格一致。空白摘要只在預篩選訊號那一處呈現，這裡不註冊它的明細頁。
  function blankPageSpec(category, categoryLabel) {
    var columns = [
      function (r) { return r.voucherNumber || ''; },
      function (r) { return r.accountNumber || ''; },
      function (r) { return r.glDate || ''; }
    ];
    if (showsApprovalDate(category)) { columns.push(approvalDateCell); }
    columns.push(
      function (r) { return r.description || ''; },
      function () { return categoryLabel; });
    return {
      fetchPage: function (cursor, sort, search) {
        return global.JetApi.queryBlankRecordsPage({ category: category, cursor: cursor, pageSize: 200, sort: sort || null, search: search || null });
      },
      columns: columns
    };
  }

  // 後端 blankRecordsPage 白名單的 category 對應到「異常類別」顯示文字（與 issuesCn 對照表一致）。
  // 空白的總帳日期另外歸在「總帳日期空白」這一項，所以資料缺漏輔助檢視沒有這一類。
  DETAIL_PAGE_SPECS['null-approvalDateNotInPeriod'] = blankPageSpec('approvalDateNotInPeriod', '核准日不在期間');
  DETAIL_PAGE_SPECS['null-blankVoucherNumber'] = blankPageSpec('blankVoucherNumber', '空白傳票號碼');
  DETAIL_PAGE_SPECS['null-blankAccountNumber'] = blankPageSpec('blankAccountNumber', '空白科目編號');

  // 總帳日期空白的完整明細（query.sourceQualityPage）不套用查核期間條件，所以仍看得到
  // 被期間界定排除的空白總帳日期。欄序和下方 detail 的固定欄一致。
  DETAIL_PAGE_SPECS.sourceQuality = {
    fetchPage: function (cursor, sort, search) {
      return global.JetApi.querySourceQualityPage({ cursor: cursor, pageSize: 200, sort: sort || null, search: search || null });
    },
    columns: [
      function (r) { return sourceQualityCategoryLabel(r.category); },
      function (r) { return r.sourceLabel || ''; },
      function (r) { return r.sourceRowNumber == null ? '' : String(r.sourceRowNumber); },
      function (r) { return r.voucherNumber || ''; },
      function (r) { return r.accountNumber || ''; },
      function (r) { return r.description || ''; }
    ]
  };

  // 把總帳日期空白的 finding 類別轉成顯示文字。目前後端只回傳一種類別，其他沒有登錄的值照原樣顯示。
  function sourceQualityCategoryLabel(category) {
    return category === 'blankGlDate' ? '總帳日期空白' : (category || '');
  }

  // INF 抽樣明細的欄位由後端的欄位中繼資料決定，包含固定欄與已提交的攸關資料元素欄位。
  var DYNAMIC_PAGE_SPECS = {
    inf: {
      label: '抽樣樣本明細',
      fetchPage: function (cursor, sort, search) {
        return global.JetApi.queryInfSamplePage({ cursor: cursor, pageSize: 200, sort: sort || null, search: search || null });
      }
    }
  };

  // 動態欄結果表的第一頁快取，以 resultId + pageKey 為鍵，新的 run 不會用到舊的快取。
  var dynamicPageCache = {};

  // 將 issues 陣列的英文鍵轉成中文顯示，並以「、」連接。
  function issuesCn(issues) {
    // 空白的總帳日期歸在「總帳日期空白」這一項，不屬於資料缺漏輔助檢視，所以不在這份固定的類別清單裡。
    var map = {
      accountNumber: '空白科目編號', voucherNumber: '空白傳票號碼', description: '空白摘要',
      approvalDate: '核准日不在期間'
    };
    return (issues || []).map(function (k) { return map[k] || k; }).join('、');
  }

  // 資料缺漏輔助檢視在後端是單一規則（blank_records_test），依異常類別分成四個子計數。
  // 這裡用 blankSubItem 把其中三類畫成子項，空白摘要只在預篩選訊號呈現。
  // 每個子項讀取對應的子計數作為徽章，明細則用 blankRows 的 issues 標籤過濾出該類的列。
  // 摘要樣本只用在尚未展開時的初始結構。展開後直接讀取該類別的第一頁，不用樣本判斷有沒有明細。
  // categories 只放一個 blankRecordsPage 白名單裡的 category 值，對應 DETAIL_PAGE_SPECS 的 null-<category>。
  // naReasonOf：後端判定這一類無法檢查時，回傳後端寫的原因（例如傳票核准日不可用），畫面只顯示這一句，不顯示「通過」。
  function blankSubItem(title, desc, issueKeys, countOf, categories, naReasonOf) {
    function naReason(v) { return naReasonOf ? naReasonOf(v.blankRecordsTest) : null; }
    return {
      title: title,
      desc: desc,
      status: function (v) {
        if (!v) { return null; }
        if (naReason(v)) { return naStatus({ naReason: naReason(v) }); }
        var n = countOf(v.blankRecordsTest);
        return n > 0
          ? { tone: 'alert', text: Ui.countText(n) + ' 筆異常' }
          : { tone: 'ok', text: '通過' };
      },
      detail: function (v) {
        if (v && naReason(v)) { return { kind: 'reason', text: naReason(v) }; }
        if (!v || countOf(v.blankRecordsTest) <= 0) { return null; }
        var withApprovalDate = showsApprovalDate(categories[0]);
        // 欄名與排序鍵各寫一份完整清單，類別不是「核准日不在期間」時，再從兩份清單拿掉第四欄的傳票核准日。排序鍵寫成完整清單，
        // PagedTableFrontendTests 才核對得到每個鍵都在後端的白名單裡。
        var keepApprovalDate = function (item, index) { return withApprovalDate || index !== 3; };
        var rows = (v.blankRecordsTest.blankRows || []).filter(function (r) {
          return (r.issues || []).some(function (k) { return issueKeys.indexOf(k) >= 0; });
        }).map(function (r) {
          var dates = withApprovalDate ? [r.glDate || '', r.approvalDate || ''] : [r.glDate || ''];
          return [r.voucherNumber || '', r.accountNumber || ''].concat(dates, [r.description || '', issuesCn(r.issues)]);
        });
        return {
          kind: 'table',
          columns: [Ui.glFieldReportName('voucherNumber'), Ui.glFieldReportName('accountNumber'), Ui.glFieldReportName('glDate'),
            Ui.glFieldReportName('approvalDate'), Ui.glFieldReportName('description'), '異常類別'].filter(keepApprovalDate),
          sortAction: 'query.blankRecordsPage',
          sortKeys: ['voucherNumber', 'accountNumber', 'glDate', 'approvalDate', 'description', null].filter(keepApprovalDate),
          searchLabel: '依傳票號碼、科目編號或摘要搜尋',
          rows: rows,
          pageQuery: 'null-' + categories[0]
        };
      }
    };
  }

  var VALIDATION_ITEMS = [
    {
      title: '完整性測試',
      // 說明只寫使用者看得到的逐科目比對，JET 在背後做的寫入核對不寫進說明。
      desc: '比對各科目的 GL 本期借貸淨額與 TB 年度變動金額。',
      status: function (v) {
        if (!v) { return null; }
        var eligibility = Ui.completenessEligibility(v);
        var n = Number(v.completenessTest.diffAccountCount);
        if (!eligibility.isEligible || eligibility.warning) {
          if (v.completenessTest.naReason) {
            return { tone: 'na', text: '無法執行', tip: eligibility.reason || eligibility.warning };
          }
          var text = '未通過';
          if (n > 0) { text = Ui.countText(n) + ' 個科目不符'; }
          else if (controlTotalsMismatch(v)) { text = '存入筆數與合計不一致'; }
          return { tone: 'alert', text: text, tip: eligibility.reason || eligibility.warning };
        }
        return { tone: 'ok', text: '通過' };
      },
      detail: function (v) {
        if (!v) { return null; }
        var eligibility = Ui.completenessEligibility(v);
        var diffAccountCount = Number(v.completenessTest.diffAccountCount);
        var notice = eligibility.reason || eligibility.warning;
        if (diffAccountCount === 0 && notice) { return { kind: 'reason', text: notice }; }
        var rows = (v.completenessTest.diffAccounts || []).map(function (d) {
          return [
            d.accountNumber || '',
            d.accountName || '',
            Ui.money(d.tbAmount),
            Ui.money(d.glAmount),
            Ui.moneyDifference(d.diff)
          ];
        });
        return {
          kind: 'table',
          // 科目與 TB 金額寫 TB 配對後的名稱。GL 金額是各科目分錄金額的合計，差額是兩者相減，都沒有配對後的名稱。
          columns: [Ui.tbFieldReportName('accountNumber'), Ui.tbFieldReportName('accountName'), Ui.tbFieldReportName('changeAmount'), 'GL 金額', '差額'],
          numeric: [2, 3, 4],
          sortAction: 'query.completenessDiffPage', sortKeys: ['accountNumber', 'accountName', 'tbAmount', 'glAmount', 'diff'],
          searchLabel: '依科目編號查看',
          rows: rows,
          prefix: notice,
          pageQuery: diffAccountCount > 0 ? 'completeness' : 'allAccounts'
        };
      }
    },
    {
      title: '借貸不平測試',
      desc: '依傳票號碼彙總借方與貸方金額，列出不相等的傳票。',
      status: function (v) {
        if (!v || v.voucherBalanceTest.unbalancedVoucherCount == null) { return null; }
        var n = Number(v.voucherBalanceTest.unbalancedVoucherCount);
        if (n > 0) { return { tone: 'alert', text: Ui.countText(n) + ' 張傳票不平' }; }
        if (v.stats && v.stats.voucherCount === 0) {
          return { tone: 'na', text: v.stats.glRowCount === 0 ? 'GL 分錄數 0 筆' : '無可核對的傳票號碼' };
        }
        return { tone: 'ok', text: '通過' };
      },
      detail: function (v) {
        if (!v) { return null; }
        if (Number(v.voucherBalanceTest.unbalancedVoucherCount) > 0) {
          var rows = (v.voucherBalanceTest.unbalancedVouchers || []).map(function (d) {
            return [
              d.voucherNumber || '',
              Ui.money(d.debit),
              Ui.money(d.credit),
              Ui.moneyDifference(d.diff)
            ];
          });
          return {
            kind: 'table',
            columns: [Ui.glFieldReportName('voucherNumber'), '借方', '貸方', '差額'],
            numeric: [1, 2, 3],
            sortAction: 'query.voucherBalancePage', sortKeys: ['voucherNumber', 'debit', 'credit', 'diff'],
            searchLabel: '依傳票號碼查看',
            rows: rows,
            pageQuery: 'voucherBalance'
          };
        }
        if (v.stats && v.stats.voucherCount > 0 && v.voucherBalanceTest.unbalancedVoucherCount === 0) {
          return { kind: 'reason', text: '已核對 ' + Ui.countText(v.stats.voucherCount) + ' 張傳票，借貸不平 0 張' };
        }
        return null;
      }
    },
    {
      title: '資料可靠性測試',
      status: function (v) {
        if (!v) { return null; }
        if (v.infSamplingTest.naReason) { return naStatus(v.infSamplingTest); }
        return { tone: 'info', text: '已抽出 ' + Ui.countText(v.infSamplingTest.sampleSize) + ' 筆' };
      },
      detail: function (v) {
        // INF 抽樣明細的欄位由系統端決定（包含固定欄與已提交的攸關資料元素欄位），
        // 因此展開時才連同欄位定義一起取回，畫面不預先假設欄序或欄名。
        if (!v || v.infSamplingTest.naReason) { return null; }
        if (Number(v.infSamplingTest.sampleSize) <= 0) { return null; }
        return { kind: 'dynamicPage', pageKey: 'inf' };
      }
    },
    // 傳票核准日不可用時後端不檢查，筆數是 null 並寫原因。
    // 核准日空白的分錄照舊版的做法，也算不在期間。
    blankSubItem('核准日不在期間', '傳票核准日落在查核期間之外或空白的分錄。', ['approvalDate'],
      function (brt) { return Number(brt.approvalDateNotInPeriodCount); }, ['approvalDateNotInPeriod'],
      function (brt) { return brt.approvalDateNotInPeriodNaReason || null; }),
    {
      // 總帳日期空白是 validate.run 裡獨立的一個區塊，並不算第五條資料驗證規則。它看的是 PBC-GL，
      // 不套用查核期間，所以筆數不和資料缺漏輔助檢視的四類相加。
      title: '總帳日期空白',
      desc: '總帳日期空白的分錄，未納入本次測試。',
      status: function (v) {
        if (!v || !v.sourceQuality) { return null; }
        var n = Number(v.sourceQuality.findingCount);
        return n > 0
          ? { tone: 'alert', text: Ui.countText(n) + ' 筆待確認' }
          : { tone: 'ok', text: '未發現' };
      },
      detail: function (v) {
        if (!v || !v.sourceQuality || Number(v.sourceQuality.findingCount) <= 0) { return null; }
        var rows = (v.sourceQuality.sampleRows || []).map(function (r) {
          return [
            sourceQualityCategoryLabel(r.category),
            r.sourceLabel || '',
            r.sourceRowNumber == null ? '' : String(r.sourceRowNumber),
            r.voucherNumber || '',
            r.accountNumber || '',
            r.description || ''
          ];
        });
        return {
          kind: 'table',
          columns: ['類別', '來源檔', '來源列號', Ui.glFieldReportName('voucherNumber'), Ui.glFieldReportName('accountNumber'),
            Ui.glFieldReportName('description')],
          sortAction: 'query.sourceQualityPage', sortKeys: [null, null, 'sourceRowNumber', 'voucherNumber', 'accountNumber', 'description'],
          searchLabel: '依傳票號碼查看',
          rows: rows,
          pageQuery: 'sourceQuality'
        };
      }
    }
  ];

  // 「空白傳票號碼」與「空白科目編號」兩個子項畫在「預篩選」卡的資料缺漏輔助檢視。兩者是後端 blank_records_test 規則的子計數，
  // 由 validate.run 產生，所以它們的 runData 一律讀 state.results.validate，不讀 prescreen。
  // 空白摘要只在預篩選訊號呈現，驗證報告則由後端寫出。
  // 「核准日不在期間」放在資料驗證卡，因為它屬於期間界定的資料品質檢查，不算預篩選的命中。
  var BLANK_PRESCREEN_ITEMS = [
    blankSubItem('空白傳票號碼', '傳票號碼空白的分錄。', ['voucherNumber'],
      function (brt) { return Number(brt.blankVoucherNumberCount); }, ['blankVoucherNumber']),
    blankSubItem('空白科目編號', '科目編號空白的分錄。', ['accountNumber'],
      function (brt) { return Number(brt.blankAccountNumberCount); }, ['blankAccountNumber'])
  ];

  var PRESCREEN_ITEMS = [
    {
      title: '期末財報準備日起核准之分錄',
      desc: Ui.prescreenConditionDescription('prepPeriodApproval'),
      status: function (p) { return p ? hitCountStatus(p.prepPeriodApproval) : null; },
      detail: function (p) {
        if (!p) { return null; }
        if (p.prepPeriodApproval.naReason) { return { kind: 'reason', text: p.prepPeriodApproval.naReason }; }
        if (Number(p.prepPeriodApproval.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'prepPeriodApproval' }] };
        }
        return null;
      }
    },
    {
      title: '分錄摘要出現特定描述',
      // 說明裡的字詞個數照開啟案件時收到的預設清單，每次畫面重繪時再讀。
      get desc() { return Ui.prescreenConditionDescription('suspiciousKeywords'); },
      status: function (p) { return p ? hitCountStatus(p.suspiciousKeywords) : null; },
      detail: function (p) {
        if (!p) { return null; }
        if (Number(p.suspiciousKeywords.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'suspiciousKeywords' }] };
        }
        return null;
      }
    },
    {
      title: '未預期出現之特定借貸組合',
      desc: Ui.prescreenConditionDescription('unexpectedAccountPair'),
      status: function (p) { return p ? hitCountStatus(p.unexpectedAccountPair) : null; },
      detail: function (p) {
        if (!p) { return null; }
        if (p.unexpectedAccountPair.naReason) { return { kind: 'reason', text: p.unexpectedAccountPair.naReason }; }
        if (Number(p.unexpectedAccountPair.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'unexpectedAccountPair' }] };
        }
        return null;
      }
    },
    {
      // 0 的個數跟著已確認的 GL 配對帶回，所以每次畫面讀標題時才組，不在載入時固定下來。
      get title() { return Ui.prescreenConditionLabel('trailingZeros') + ' 的分錄'; },
      desc: Ui.prescreenConditionDescription('trailingZeros'),
      status: function (p) {
        return p ? hitCountStatus(p.trailingZeros,
          '本次門檻：尾數連續 ' + p.trailingZeros.zerosThreshold + ' 個 0') : null;
      },
      detail: function (p) {
        if (!p) { return null; }
        if (Number(p.trailingZeros.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'trailingZeros' }] };
        }
        return null;
      }
    },
    {
      title: '依分錄編製者彙總',
      desc: '依傳票建立人員統計筆數、金額與人工分錄筆數。',
      status: function (p) {
        if (!p) { return null; }
        if (p.preparerSummary.naReason) { return naStatus(p.preparerSummary); }
        // preparers 最多 50 列，人數用後端的完整人數（空白人員算一組，與流程總覽同一個數字）。
        // 預篩選結果一定帶這個數字。
        return { tone: 'info', text: Ui.countText(p.preparerSummary.totalPreparerCount) + ' 位人員' };
      },
      detail: function (p) {
        if (!p) { return null; }
        if (p.preparerSummary.naReason) { return { kind: 'reason', text: p.preparerSummary.naReason }; }
        if (p.preparerSummary.preparers && p.preparerSummary.preparers.length > 0) {
          var rows = p.preparerSummary.preparers.map(function (c) {
            return [
              c.createdBy == null || !String(c.createdBy).trim() ? '（空白）' : c.createdBy,
              Ui.countText(c.entryCount),
              Ui.money(c.debitTotal),
              Ui.money(c.creditTotal),
              Ui.countText(c.manualCount)
            ];
          });
          var total = p.preparerSummary.totalPreparerCount;
          var prefix = total != null && Number(total) > rows.length
            ? '共 ' + Ui.countText(total) + ' 位人員，列出分錄筆數最多的 ' + Ui.countText(rows.length) + ' 位'
            : null;
          return { kind: 'table', prefix: prefix, columns: [Ui.glFieldReportName('createdBy'), '分錄筆數', '借方', '貸方', '人工分錄筆數'], numeric: [1, 2, 3, 4], rows: rows };
        }
        return null;
      }
    },
    {
      title: '較少使用之科目',
      desc: '按科目編號統計分錄筆數並由低到高排列。',
      // 照舊版的做法，只列出依筆數排序的彙總，不另外計算 11 筆以下的科目。狀態寫查核期間的科目數，和「依分錄編製者彙總」寫人數的方式一致。
      status: function (p) {
        if (!p) { return null; }
        return { tone: 'info', text: Ui.countText(p.rareAccounts.distinctAccountCount) + ' 個科目' };
      },
      detail: function (p) {
        if (!p) { return null; }
        if (Number(p.rareAccounts.distinctAccountCount) > 0) {
          var rows = (p.rareAccounts.accounts || []).map(function (a) {
            return [
              a.accountNumber || '',
              a.accountName || '',
              Ui.countText(a.entryCount),
              Ui.money(a.debitTotal),
              Ui.money(a.creditTotal)
            ];
          });
          return { kind: 'table', columns: [Ui.glFieldReportName('accountNumber'), Ui.glFieldReportName('accountName'), '分錄筆數', '借方', '貸方'],
            numeric: [2, 3, 4], rows: rows };
        }
        return null;
      }
    },
    {
      title: '週末過帳／核准之分錄',
      desc: '總帳日期或傳票核准日在每週休息日的分錄，補班日照算',
      status: function (p) { return p ? pairCountStatus(p.weekendActivity) : null; },
      detail: function (p) { return p ? activityDetail(p.weekendActivity, 'weekendPosting', 'weekendApproval') : null; }
    },
    {
      title: '假日過帳／核准之分錄',
      desc: '總帳日期或傳票核准日落在國定假日的分錄',
      status: function (p) { return p ? pairCountStatus(p.holidayActivity) : null; },
      detail: function (p) { return p ? activityDetail(p.holidayActivity, 'holidayPosting', 'holidayApproval') : null; }
    },
    {
      title: '空白摘要',
      desc: Ui.prescreenConditionDescription('blankDescription'),
      status: function (p) { return p ? hitCountStatus(p.blankDescription) : null; },
      detail: function (p) {
        if (!p) { return null; }
        if (Number(p.blankDescription.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'blankDescription' }] };
        }
        return null;
      }
    },
    {
      title: '非授權編製人員之分錄',
      desc: Ui.prescreenConditionDescription('nonAuthorizedPreparer'),
      status: function (p) { return p ? hitCountStatus(p.nonAuthorizedPreparer) : null; },
      detail: function (p) {
        if (!p) { return null; }
        if (p.nonAuthorizedPreparer.naReason) { return { kind: 'reason', text: p.nonAuthorizedPreparer.naReason }; }
        if (Number(p.nonAuthorizedPreparer.count) > 0) {
          return { kind: 'prescreenPreview', previews: [{ label: '符合條件的分錄', key: 'nonAuthorizedPreparer' }] };
        }
        return null;
      }
    }
  ];

  // RuleCatalog 的兩條 Aggregate 規則是第四步主要呈現的內容，其餘逐筆標記分錄的 RowTag 規則放在可展開的「篩選結果」區。
  // 這裡只決定呈現順序，不另外計算，也不改變命中集合。
  var PRESCREEN_AGGREGATE_ITEMS = PRESCREEN_ITEMS.slice(4, 6);
  var PRESCREEN_SIGNAL_ITEMS = PRESCREEN_ITEMS.slice(0, 4).concat(PRESCREEN_ITEMS.slice(6));

  function render(container, state) {
    if (!state.project) {
      container.innerHTML = Ui.noProjectPanel('資料驗證與測試');
      Ui.bindNoProjectPanel(container);
      return;
    }

    var ready = !!state.mapping.gl.committed;
    var v = state.results.validate;
    var p = state.results.prescreen;
    var eligibility = Ui.completenessEligibility(v);

    container.innerHTML =
      '<div class="panel panel--wide" data-motion-key="validate-panel">' +
        '<h2 class="panel__title">資料驗證與測試</h2>' +
        Ui.downstreamResetNoticeHtml(state) +
        (ready ? '' :
          '<p class="panel__warn">GL 尚未確認配對，請先到「欄位配對」按「確認配對」。</p>') +
        statsBarHtml(v) +
        validationCardHtml(v, ready, state, eligibility) +
        '<section class="rule-card account-preparation" aria-labelledby="account-preparation-title">' +
          '<div class="rule-card__head"><h3 class="rule-card__title" id="account-preparation-title">科目配對</h3>' +
            '<button type="button" class="btn btn--ghost" data-action="toggle-category" data-focus-key="account-settings" aria-expanded="' + categoryOpen + '">' +
              (categoryOpen ? '返回科目配對' : '分類設定') + '</button></div>' +
          // 配對方式的頁籤與內容包成一塊：和分類設定互換時整塊原地交叉淡化。換頁籤時只有內容交叉淡化，
          // 高度平順改變，下面的預篩選跟著移動，切換時不閃（app.js 的 JetMotion）。
          (categoryOpen ? categoryCardHtml(state) :
            '<div class="account-methods-block" data-motion-key="account-methods">' +
            '<div class="account-methods" role="tablist" aria-label="科目配對方式">' +
              '<button type="button" data-action="select-account-jet" data-focus-key="account-method-jet"' +
                Ui.tabAttributes(!accountExcelOpen, 'account-method-panel', 'account-method-jet') + '>在 JET 配對</button>' +
              '<button type="button" data-action="toggle-account-excel" data-focus-key="account-method-excel"' +
                Ui.tabAttributes(accountExcelOpen, 'account-method-panel', 'account-method-excel') + '>用 Excel 配對</button>' +
            '</div><div role="tabpanel" id="account-method-panel" data-motion-key="account-method-' + (accountExcelOpen ? 'excel' : 'jet') +
              '" aria-labelledby="account-method-' + (accountExcelOpen ? 'excel' : 'jet') + '">' +
              (accountExcelOpen ? accountMappingCardHtml(state.importState.accountMapping, ready, state.project && state.project.projectId)
                : accountTemplateJetStatusHtml() + Ui.accountMappingEditor.html(state, ready)) + '</div></div>') +
        '</section>' +
        prescreenCardHtml(p, v, ready, state, eligibility) +
        Ui.stepFooterHtml(state) +
      '</div>';

    bind(container, ready);
  }

  function statsBarHtml(v) {
    var stats = v && v.stats ? v.stats : null;
    function card(label, value, modifier) {
      return (
        '<div class="stat-card' + (modifier ? ' stat-card--' + modifier : '') + '">' +
          '<span class="stat-card__value">' + value + '</span>' +
          '<span class="stat-card__label">' + label + '</span>' +
        '</div>'
      );
    }

    return (
      '<div class="stats-bar stats-bar--validation">' +
        card('GL 分錄數', stats ? Ui.countText(stats.glRowCount) : '—') +
        card('傳票數', stats ? Ui.countText(stats.voucherCount) : '—') +
        card('借貸淨額（應為 0）', stats ? Ui.moneyDifference(stats.net) : '—') +
      '</div>'
    );
  }

  // 規則狀態徽章對應：未執行為灰、通過或未發現為綠、有命中為黃、
  // 需要處理為紅、彙總參考為藍、無法執行為虛線（原因顯示在滑鼠提示）。
  function ruleBadge(status) {
    if (!status) {
      return '<span class="rule-status rule-status--idle">未執行</span>';
    }
    return '<span class="rule-status rule-status--' + status.tone + '"' +
      (status.tip ? ' title="' + Ui.esc(status.tip) + '"' : '') + '>' + Ui.esc(status.text) + '</span>';
  }

  // 每條規則一列：標題與狀態，有明細時整列可點開。規則在做什麼不常駐在標題下方：滑鼠停在標題上時出現，
  // 點開後寫在明細最上方一次。
  // detailsBelow：並排的兩項彙總把明細接在整張清單下方、占滿整寬，展開一邊時另一邊不會被撐高。
  function ruleListHtml(items, runData, scope, options) {
    var view = detailView(detailRunKind(scope));
    var detailsBelow = !!(options && options.detailsBelow);
    var detailsAfterList = [];
    var rows = items.map(function (item, idx) {
      // status 為 null 代表這一列還沒有結果可顯示（尚未執行，或規則沒有回傳件數），這時不呼叫 detail，
      // 免得 detail 去讀缺少的子物件而丟出例外，讓整步畫不出來。只有規則確實有結果時才有明細。
      var status = item.status(runData);
      var detail = (status && item.detail) ? item.detail(runData) : null;
      var expanded = !!view.expanded[scope + '-' + idx];
      var head =
        '<span class="rule-item__main">' +
          '<span class="rule-item__title"' + (item.desc ? ' title="' + Ui.esc(item.desc) + '"' : '') + '>' + Ui.esc(item.title) + '</span>' +
        '</span>' +
        '<span class="rule-item__aside">' + ruleBadge(status) + '</span>';
      // 有明細的項目整列都能點開，箭頭放在字前面，不另外放「檢視」，讓就地展開和打開資料預覽兩種操作分得出來。
      // 沒有明細的項目在箭頭的位置留同樣寬的空位，標題才會上下對齊。
      var headHtml = detail
        ? '<button type="button" class="rule-item__head row-toggle" data-action="toggle-detail" data-scope="' + Ui.esc(scope) +
            '" data-idx="' + idx + '"' + Ui.disclosureAttributes(expanded, 'rule-detail-' + scope + '-' + idx) + '>' + head + '</button>'
        : '<div class="rule-item__head">' + head + '</div>';
      var detailContainer = detail
        ? '<div class="rule-detail" id="' + Ui.esc('rule-detail-' + scope + '-' + idx) + '" data-bind="rule-detail-' + Ui.esc(scope) + '-' + idx + '" data-collapsible' + (expanded ? '' : ' hidden') + '>' +
            (detailsBelow ? '<h4 class="rule-detail__title">' + Ui.esc(item.title) + '</h4>' : '') +
            (item.desc ? '<p class="rule-detail__about">' + Ui.esc(item.desc) + '</p>' : '') +
            detailHtml(detail, scope + '-' + idx) +
          '</div>'
        : '';
      if (detailsBelow) { detailsAfterList.push(detailContainer); }
      return (
        '<li class="rule-item">' + headHtml + (detailsBelow ? '' : detailContainer) + '</li>'
      );
    }).join('');
    return '<ul class="rule-list">' + rows + '</ul>' +
      detailsAfterList.join('');
  }

  function validationReportsHtml(state, v) {
    if (!v || !v.resultRef || !v.resultRef.resultId) { return ''; }
    var reports = Ui.currentReports(
      state,
      ['validationReport', 'infReport'],
      { validationResultId: v.resultRef.resultId });
    var complete = reports.length === 2;
    return (
      '<div class="report-output" data-motion-key="validation-output">' +
        '<div class="report-output__head">' +
          '<div>' +
            '<h4 class="report-output__title">驗證報告與抽樣清單</h4>' +
          '</div>' +
          '<div class="report-output__actions">' + Ui.reportFolderButtonHtml(reports) +
            '<button type="button" class="btn btn--ghost" data-action="export-validation-reports">' +
            (complete ? '重新產生報告與抽樣清單' : '產生報告與抽樣清單') + '</button></div>' +
        '</div>' +
        validationOutputStatusHtml('reports') +
        Ui.reportListHtml(reports, '尚未產生報告', { motion: 'validation' }) +
      '</div>'
    );
  }

  function validationOutputStatusHtml(kind) {
    var state = Store.getState();
    var output = state.validationOutput[kind];
    var validation = state.results.validate;
    if (!output || (kind !== 'template' && (!validation || output.resultId !== validation.resultRef.resultId))) { return ''; }
    var statusClass = output.status === 'failed' ? 'form-notice' : 'validation-output-status';
    return '<p class="' + statusClass + '" data-validation-output="' + kind + '" role="status">' +
      Ui.esc(output.message) + '</p>';
  }

  // 重新建立也不會成功的範本失敗：還沒有可建立範本的科目，或找不到案件資料夾。這兩種只寫原因，不放重試按鈕。
  // 檔案被其他程式開啟、沒有寫入權限或一時的錯誤，使用者處理好之後重試就能建立。
  var TEMPLATE_FAILURES_RETRY_CANNOT_FIX = ['gl_mapping_not_confirmed', 'project_not_found'];

  // 「在 JET 配對」分頁只在科目配對範本正在建立或建立失敗時顯示一行狀態。已建立或已保留時不顯示，
  // 以免打擾直接在 JET 配對的使用者。完整狀態與「建立科目配對範本」仍只在「用 Excel 配對」分頁。
  // data-validation-output="template" 保留給 Excel 分頁，這裡另用 data-account-template-status。
  function accountTemplateJetStatusHtml() {
    var output = Store.getState().validationOutput.template;
    if (!output) { return ''; }
    if (output.status === 'pending') {
      return '<p class="validation-output-status" data-account-template-status="pending" role="status">' +
        Ui.esc(output.message) + '</p>';
    }
    if (output.status !== 'failed') { return ''; }
    // 後端有給原因時接在冒號後面。重試就在這一行重新建立範本，不切換分頁。
    var retryable = TEMPLATE_FAILURES_RETRY_CANNOT_FIX.indexOf(output.code) < 0;
    return '<p class="form-notice" data-account-template-status="failed" role="status">科目配對範本建立失敗' +
      (output.reason ? '：' + Ui.esc(output.reason) : '') +
      (retryable ? ' <button type="button" class="btn btn--ghost btn--tiny" data-action="retry-account-template">重試</button>' : '') +
      '</p>';
  }

  // 抽樣筆數的預設值與上限照開啟案件時後端送來的 infSampling。還沒收到時，輸入框與「執行驗證」都不能按。
  var sampleDraftProject = null, sampleDraftResult = null, sampleDraftSampling = null, sampleDraftValue = '';
  function validationCardHtml(v, ready, state, eligibility) {
    var resultId = v && v.resultRef && v.resultRef.resultId;
    var sampling = state.ruleDefaults.infSampling;
    if (sampleDraftProject !== state.project || sampleDraftResult !== resultId || sampleDraftSampling !== sampling) {
      sampleDraftProject = state.project;
      sampleDraftResult = resultId;
      sampleDraftSampling = sampling;
      var requested = v && v.infSamplingTest && v.infSamplingTest.requestedSampleSize || (sampling && sampling.defaultSampleSize);
      sampleDraftValue = requested ? String(requested) : '';
    }
    ready = ready && !!sampling;
    return (
      '<section class="rule-card" aria-labelledby="validation-title">' +
        '<div class="rule-card__head">' +
          '<h3 class="rule-card__title" id="validation-title">資料驗證</h3>' +
          '<div class="form__field validation-sample-size">' +
            '<label class="form__label" for="inf-sample-size">資料可靠性測試抽樣筆數</label>' +
            '<input class="form__input" id="inf-sample-size" data-focus-key="inf-sample-size" type="number" min="1"' +
              (sampling ? ' max="' + sampling.maximumSampleSize + '"' : '') + ' step="1" required value="' +
              Ui.esc(sampleDraftValue) + '" aria-describedby="inf-sample-hint"' + (ready ? '' : ' disabled') + '>' +
            '<p class="form__hint" id="inf-sample-hint">' + (sampling ? '預設 ' + sampling.defaultSampleSize + ' 筆，' : '') + '分錄不足時全部抽出</p>' +
          '</div>' +
          // 每個工作面只有一把藍色主要按鈕。已經有結果、結果也沒有過期時，重新執行改成白色次要按鈕，
          // 藍色留給現在該按的那一把。
          '<button type="button" class="btn' + (eligibility.isEligible && !(state.staleState && state.staleState.validation) ? ' btn--ghost' : '') +
            '" data-action="run-validate"' + (ready ? '' : ' disabled') +
            '>' + (v ? '重新執行驗證' : '執行驗證') + '</button>' +
        '</div>' +
        ruleListHtml(VALIDATION_ITEMS, v, 'v') +
        validationReportsHtml(state, v) +
      '</section>'
    );
  }

  // 科目配對匯入區塊：排在「資料驗證」（含完整性測試）之後、「預篩選」之前。
  // 預篩選的「未預期出現之特定借貸組合」依賴科目配對，因此先提供匯入入口。
  //
  // 匯入和重新匯入鈕只看 GL 欄位配對是否已確認（mappingReady），不必先執行資料驗證。
  // 完整性測試有差異時仍然可以篩選。只有驗證結果缺少、過期或損壞時才要求重新驗證，差異不必先歸零。
  // 只要已匯入（含重開案件），就一律顯示已儲存的科目數與「資料預覽」。
  // 前端只做操作引導，未預期借貸組合是否能執行仍由後端預篩選判定。
  // 分類留白的科目在投影時已照舊版的做法視為 Others，所以篩選不受影響。這裡只讓使用者看到哪些科目沒填，
  // 想改分類時到範本 C 欄填好再重新匯入。清單用 query.accountMappingBlankPage 分頁讀取，每頁筆數有上限。
  // 整列點開的清單和下面兩份差異清單一樣記在 mappingDifferenceView：整段重繪後照原樣打開，
  // 已讀的列也從同一份分頁狀態接回。
  // 單位和下面兩份清單一樣寫「個科目」：分類留白數的是配對檔裡沒填分類的科目。
  function blankCategoryRowHtml(info) {
    if (!info || !(info.blankCategoryCount > 0)) { return ''; }
    var open = !!mappingDifferenceView(info).expanded.blank;
    return '<li data-bind="blank-category-notice">' +
        '<button type="button" class="excel-mapping__result row-toggle" data-action="list-blank-categories"' +
          Ui.disclosureAttributes(open, 'blank-category-list') + '>' +
          '<span class="excel-mapping__label">分類留白，視為 Others</span>' +
          '<span class="excel-mapping__value">' + Ui.countText(info.blankCategoryCount) + ' 個科目</span></button>' +
        '<div class="excel-mapping__detail" id="blank-category-list" data-bind="blank-category-list" data-motion-key="blank-category-list" data-collapsible' +
          (open ? '' : ' hidden') + '>' +
          '<div data-bind="blank-category-rows-host"></div>' +
        '</div>' +
      '</li>';
  }

  // 清單晚到的第一頁走 JetMotion，讓清單從「正在讀取資料…」的高度沿彈簧平順長到列出來的高度。
  // 清單本身有 data-motion-key。整段重繪時接回已讀的列不走這裡，
  // 那時重繪本身就在比對（容器帶 data-motion-rendering）。
  // 清單還在展開的高度轉場中（剛點開清單，本機第一頁常在轉場結束前就回來，或重新打開時同步接回已讀的列）
  // 直接放進去：[data-collapsible] 的轉場會自己長到新的高度。這時再走 JetMotion，量到的是轉場到一半的高度，
  // 轉場一結束清單會先縮回那個高度再跳開。
  function collapsibleHeightTransitionRunning(list) {
    if (typeof list.getAnimations !== 'function') { return false; }
    return list.getAnimations().some(function (animation) {
      return animation.transitionProperty === 'height' && animation.playState === 'running';
    });
  }

  function morphCheckList(list, fill) {
    if (global.JetMotion && typeof global.JetMotion.morph === 'function' && list.isConnected && !list.hidden &&
        !list.closest('[data-motion-rendering]') && !collapsibleHeightTransitionRunning(list)) {
      global.JetMotion.morph(list, fill);
    } else {
      fill();
    }
  }

  var accountDifferenceView = null;
  function mappingDifferenceView(info) {
    var state = Store.getState();
    if (!accountDifferenceView || accountDifferenceView.project !== state.project ||
        accountDifferenceView.generation !== state.dataGeneration || accountDifferenceView.info !== info) {
      accountDifferenceView = { project: state.project, generation: state.dataGeneration, info: info,
        counts: {}, expanded: {}, pages: {}, countNodes: {} };
    }
    return accountDifferenceView;
  }

  // 重開案件時兩份清單先寫「尚未核對」，不會自動重新掃描 GL，點開清單時才取得這次的科目數。
  function mappingDifferenceCountText(count) {
    return count == null ? '尚未核對' : Ui.countText(count) + ' 個科目';
  }

  function setMappingDifferenceCount(node, count) {
    node.textContent = mappingDifferenceCountText(count);
    node.classList.toggle('excel-mapping__value--muted', count == null);
  }

  function mappingDifferenceRowsHtml(info) {
    if (!info) { return ''; }
    var view = mappingDifferenceView(info);
    // 兩份清單只留名稱與科目數，免得說明太多。
    return ['mappingOnly', 'unmapped'].map(function (kind) {
      var count = view.counts[kind];
      return '<li>' +
          '<button type="button" class="excel-mapping__result row-toggle" data-mapping-difference="' + kind + '"' +
            Ui.disclosureAttributes(!!view.expanded[kind], 'difference-list-' + kind) + '>' +
            '<span class="excel-mapping__label">' + (kind === 'mappingOnly' ? '本案沒有的科目' : '配對檔未列的科目') + '</span>' +
            '<span class="excel-mapping__value' + (count == null ? ' excel-mapping__value--muted' : '') +
              '" data-difference-count="' + kind + '">' + mappingDifferenceCountText(count) + '</span></button>' +
          '<div class="excel-mapping__detail" id="difference-list-' + kind + '" data-difference-list="' + kind +
            '" data-motion-key="difference-list-' + kind + '" data-collapsible' + (view.expanded[kind] ? '' : ' hidden') + '></div>' +
        '</li>';
    }).join('');
  }

  function bindMappingDifferenceLists(container) {
    var view = mappingDifferenceView(Store.getState().importState.accountMapping);
    ['mappingOnly', 'unmapped'].forEach(function (kind) {
      var button = container.querySelector('[data-mapping-difference="' + kind + '"]');
      var list = container.querySelector('[data-difference-list="' + kind + '"]');
      if (!button || !list) { return; }
      view.countNodes[kind] = container.querySelector('[data-difference-count="' + kind + '"]');
      function mount() {
        list.innerHTML = '<ul class="kv-list" data-difference-rows></ul>';
        var rows = list.querySelector('[data-difference-rows]');
        var listed = 0;
        var page = view.pages[kind] || (view.pages[kind] = {});
        Ui.bindPagedTable(list, {
          autoLoad: true, viewState: page,
          fetchPage: function (cursor) {
            return global.JetApi.queryAccountMappingDifferencePage({ kind: kind, cursor: cursor, pageSize: 200 }).then(function (data) {
              if (mappingDifferenceView(Store.getState().importState.accountMapping) === view && view.pages[kind] === page && data.totalCount != null) {
                view.counts[kind] = data.totalCount;
                if (view.countNodes[kind]) { setMappingDifferenceCount(view.countNodes[kind], data.totalCount); }
              }
              return data;
            });
          },
          appendRows: function (items) {
            function fill() {
              rows.insertAdjacentHTML('beforeend', items.map(function (row) {
                return '<li>' + Ui.esc(row.accountNumber || '（空白科目編號）') + (row.accountName ? '　' + Ui.esc(row.accountName) : '') + '</li>';
              }).join(''));
            }
            // 第一次放入列時走 JetMotion，之後讀到的頁直接接在後面。
            if (listed === 0) { morphCheckList(list, fill); } else { fill(); }
            listed += items.length;
          },
          clearRows: function () { rows.innerHTML = ''; }
        });
      }
      if (view.expanded[kind]) { mount(); }
      button.addEventListener('click', function () {
        view.expanded[kind] = !view.expanded[kind];
        list.hidden = !view.expanded[kind]; button.setAttribute('aria-expanded', String(view.expanded[kind]));
        if (view.expanded[kind]) { view.pages[kind] = {}; mount(); }
      });
    });
  }

  // 「用 Excel 配對」是一個托盤：上面一排操作照做事的順序排，下面一張白紙列出匯入的結果。
  // 主要的藍色按鈕只在還沒匯入時給「匯入科目配對範本」。會清空分類的「重建科目配對範本」收進「更多」。
  // 科目配對需要已整理好的科目，但不依賴驗證結果。GL 還沒確認配對時沒有科目可列，所以托盤只寫要先做的事。
  function accountMappingCardHtml(info, mappingReady, projectId) {
    if (!mappingReady) {
      return '<section class="excel-mapping" data-bind="account-mapping-card" tabindex="-1">' +
          '<p class="excel-mapping__gate">GL 尚未確認配對</p>' +
        '</section>';
    }
    if (accountSheetPick && accountSheetPick.projectId !== projectId) { accountSheetPick = null; }
    if (accountMappingOpenElsewhere && accountMappingOpenElsewhere.projectId !== projectId) { accountMappingOpenElsewhere = null; }
    var pick = accountSheetPick;
    // 檔案還開著的提醒一個檔案一則，只在目前的匯入結果還是那一批時才畫。動態識別用提醒文字本身，
    // 換成別的檔案時舊的收起、新的長出。
    var openElsewhereCurrent = accountMappingOpenElsewhere && info && info.batchId === accountMappingOpenElsewhere.batchId;
    var openElsewhereNotices = (openElsewhereCurrent ? accountMappingOpenElsewhere.warnings : []).map(function (text) {
      return '<p class="form-notice form-notice--warning" role="status" data-open-elsewhere="accountMapping" ' +
        'data-motion-key="' + Ui.esc('open-elsewhere-account-mapping|' + text) + '">' + Ui.esc(text) + '</p>';
    }).join('');
    // 選工作表時，藍色的主要按鈕交給「匯入這個工作表」，上面那顆暫時改成一般按鈕。
    var importPrimary = !info && !pick;
    var actions =
      '<div class="excel-mapping__actions">' +
        '<button type="button" class="btn btn--ghost" data-action="ensure-account-mapping-template">建立科目配對範本</button>' +
        '<button type="button" class="btn btn--ghost" data-action="open-account-mapping-folder">開啟資料夾</button>' +
        '<span class="excel-mapping__sep" aria-hidden="true"></span>' +
        '<button type="button" class="btn' + (importPrimary ? '' : ' btn--ghost') + '" data-action="import-account-mapping">' +
          (info ? '重新匯入科目配對範本' : '匯入科目配對範本') + '</button>' +
        '<span class="excel-mapping__spacer" aria-hidden="true"></span>' +
        '<span class="jet-menu">' +
          '<button type="button" class="btn btn--ghost jet-menu__toggle" aria-haspopup="menu" aria-expanded="false" ' +
            'aria-controls="account-mapping-more" aria-label="更多科目配對範本操作">更多</button>' +
          '<div class="jet-menu__items" id="account-mapping-more" role="menu" aria-label="更多科目配對範本操作" hidden>' +
            '<button type="button" class="jet-menu__item jet-menu__item--danger" role="menuitem" tabindex="-1" ' +
              'data-action="download-account-mapping-template">重建科目配對範本' +
              '<span class="jet-menu__item-note">會清空檔案內已填的分類</span></button>' +
          '</div>' +
        '</span>' +
      '</div>';
    var hint = '<p class="excel-mapping__hint">分類填在「Standardized Account Name*」欄' +
      (info ? '，重新匯入會覆蓋全部配對' : '') + '</p>';
    // 已匯入時一律可從右側資料預覽看已儲存的配對。「資料預覽」緊接在名稱後面，科目數和下面幾列一樣靠右對齊。
    var saved = '<li><div class="excel-mapping__result">' +
        '<span class="excel-mapping__label">已儲存的科目配對</span>' +
        (info
          ? '<button type="button" class="jet-view jet-view--preview" data-action="preview-account-mapping" aria-label="資料預覽：科目配對">資料預覽</button>' +
            '<span class="excel-mapping__value">' + Ui.countText(info.rowCount) + ' 個科目</span>'
          : '<span class="excel-mapping__value excel-mapping__value--muted">尚未匯入</span>') +
      '</div></li>';
    var sheetPick = pick
      ? '<div class="excel-mapping__sheet-pick" data-bind="account-mapping-sheet-pick" data-motion-key="account-mapping-sheet-pick">' +
          '<p class="excel-mapping__hint">「' + Ui.esc(pick.fileName) + '」有多個工作表，請選擇科目配對所在的工作表。</p>' +
          '<div class="excel-mapping__actions">' +
            '<label class="excel-mapping__sheet-label">工作表 <select data-account-mapping-sheet>' +
              pick.sheets.map(function (name) {
                return '<option value="' + Ui.esc(name) + '"' + (name === pick.sheetName ? ' selected' : '') + '>' + Ui.esc(name) + '</option>';
              }).join('') +
            '</select></label>' +
            '<button type="button" class="btn" data-action="import-account-mapping-sheet">匯入這個工作表</button>' +
            '<button type="button" class="btn btn--ghost" data-action="cancel-account-mapping-sheet">取消</button>' +
          '</div>' +
        '</div>'
      : '';
    return (
      '<section class="excel-mapping" data-bind="account-mapping-card" tabindex="-1">' +
        actions + sheetPick + hint + validationOutputStatusHtml('template') + openElsewhereNotices +
        '<ul class="excel-mapping__results" data-motion-key="account-mapping-results">' +
          saved + blankCategoryRowHtml(info) + mappingDifferenceRowsHtml(info) +
        '</ul>' +
      '</section>'
    );
  }

  /* ---- 科目分類編輯器 --------------------------------------------- */

  // 目前顯示用的分類清單：有本地草稿時用草稿，沒有時照後端 snapshot 列出。
  // 後端 revision 換版時丟棄草稿，避免把舊版覆寫回較新的分類設定。
  function categoryRows(state) {
    var snapshot = state.accountCategory;
    var revision = snapshot ? snapshot.revision : null;
    if (categoryDraft && categoryDraftRevision === revision) { return categoryDraft; }
    categoryDraft = null;
    if (categoryDraftRevision !== revision) { categoryRemoval = null; }
    categoryDraftRevision = revision;
    return Ui.accountCategories(state).map(function (category) {
      return {
        rowId: category.categoryId,
        categoryId: category.categoryId,
        label: category.label,
        semanticRole: category.semanticRole,
        parentCategoryId: category.parentCategoryId || null,
        isBuiltIn: category.isBuiltIn
      };
    });
  }

  function startCategoryDraft(state) {
    if (!categoryDraft) {
      categoryDraft = categoryRows(state).map(function (row) { return Object.assign({}, row); });
      categoryDraftRevision = state.accountCategory ? state.accountCategory.revision : null;
    }
    return categoryDraft;
  }

  function unnamedNewCategory(row) { return !!row.isNew && !String(row.label || '').trim(); }

  // 焦點交給這一列的名稱欄，並捲到看得到的地方。
  function focusCategoryDraftRow(rowId) {
    if (global.JetFocus) { global.JetFocus.defer(function () {
      var target = document.querySelector('[data-category-label="' + rowId + '"]');
      if (target) { target.scrollIntoView({ block: 'nearest', inline: 'nearest' }); }
      return target;
    }); }
  }

  // 在草稿最後加一列還沒命名的分類，焦點交給它的名稱欄。
  function addCategoryDraftRow() {
    var rows = startCategoryDraft(Store.getState());
    categoryDraftSeq++;
    var rowId = 'draft-' + categoryDraftSeq;
    rows.push({ rowId: rowId, categoryId: rowId, label: '', semanticRole: 'others', isNew: true, parentCategoryId: null, isBuiltIn: false });
    Store.touch();
    focusCategoryDraftRow(rowId);
  }

  // 從「在 JET 配對」的「新增分類」按鈕打開分類設定。草稿裡已經有還沒命名的新分類時沿用最後那一列，
  // 不然每按一次就多一列空白分類，全部填完或移除之前都不能儲存。那一列不一定在最後：匯入新增的分類會接在它後面。
  function openNewCategoryFromMapping() {
    categoryOpen = true;
    categoryReturnToMapping = true;
    var unnamed = startCategoryDraft(Store.getState()).filter(unnamedNewCategory);
    if (unnamed.length) { Store.touch(); focusCategoryDraftRow(unnamed[unnamed.length - 1].rowId); }
    else { addCategoryDraftRow(); }
  }

  // 沒有草稿，或草稿和這份已儲存的分類逐項相同時回傳 true。名稱先去掉頭尾空白再比，和後端儲存前的整理一致。
  function categoryDraftMatches(saved) {
    if (!categoryDraft) { return true; }
    return categoryDraft.length === saved.length && categoryDraft.every(function (row, index) {
      var category = saved[index];
      return !row.isNew && row.categoryId === category.categoryId && String(row.label || '').trim() === category.label &&
        row.semanticRole === category.semanticRole && (row.parentCategoryId || null) === (category.parentCategoryId || null);
    });
  }

  // 草稿和這份已儲存的分類完全相同時放掉草稿：分類設定不再顯示還有修改沒儲存，也不會送出一次沒有差異的儲存。
  function releaseCategoryDraftIfSameAs(saved) {
    if (categoryDraft && categoryDraftMatches(saved)) { categoryDraft = null; categoryRemoval = null; }
  }

  // 從「新增分類」按鈕進來、沒有命名就返回科目配對時，把還沒命名的新列拿掉，分類設定不會留著不能儲存的空白分類。
  // 掛在那一列底下的分類改接到它的上一層，和移除分類時的做法相同。
  function dropUnnamedNewCategories(state) {
    if (!categoryDraft) { return; }
    var parentOfDropped = Object.create(null);
    categoryDraft.forEach(function (row) {
      if (unnamedNewCategory(row)) { parentOfDropped[row.rowId] = row.parentCategoryId || null; }
    });
    categoryDraft = categoryDraft.filter(function (row) { return !(row.rowId in parentOfDropped); });
    categoryDraft.forEach(function (row) {
      while (row.parentCategoryId && row.parentCategoryId in parentOfDropped) {
        row.parentCategoryId = parentOfDropped[row.parentCategoryId];
      }
    });
    if (categoryRemoval && categoryRemoval in parentOfDropped) { categoryRemoval = null; }
    releaseCategoryDraftIfSameAs(Ui.accountCategories(state));
  }

  // 科目配對匯入的回應帶著匯入後案件的分類清單。檔案裡有案件還沒有的分類名稱時，後端已在同一次匯入新增成自訂分類。
  // 這裡換上新的清單，回傳這次新增的分類名稱。分類設定裡還沒儲存的草稿會接上新分類並換到新版本，草稿本身照樣保留。
  function adoptImportedCategories(snapshot) {
    var state = Store.getState();
    var revision = state.accountCategory ? state.accountCategory.revision : null;
    if (!snapshot || snapshot.revision === revision) { return []; }
    var known = Object.create(null);
    Ui.accountCategories(state).forEach(function (category) { known[category.categoryId] = true; });
    var added = snapshot.categories.filter(function (category) { return !known[category.categoryId]; });
    if (categoryDraft && categoryDraftRevision === revision) {
      added.forEach(function (category) {
        var row = { rowId: category.categoryId, categoryId: category.categoryId, label: category.label,
          semanticRole: category.semanticRole, parentCategoryId: category.parentCategoryId || null, isBuiltIn: category.isBuiltIn };
        // 草稿裡還沒儲存的新列和匯入新增的分類同名（比法和名稱不可重複的檢查相同）時，兩者是同一個分類：
        // 那一列換成已經存好的分類，不另外多出一列同名的分類。以那一列為上層的分類，上層也一起換成存好的分類。
        var key = category.label.trim().toUpperCase();
        var index = categoryDraft.findIndex(function (draft) {
          return !!draft.isNew && String(draft.label || '').trim().toUpperCase() === key;
        });
        if (index < 0) { categoryDraft.push(row); return; }
        var draftId = categoryDraft[index].rowId;
        categoryDraft[index] = row;
        categoryDraft.forEach(function (draft) {
          if (draft.parentCategoryId === draftId) { draft.parentCategoryId = category.categoryId; }
        });
      });
      categoryDraftRevision = snapshot.revision;
      releaseCategoryDraftIfSameAs(snapshot.categories);
    }
    Store.setCategoryAfterSave(snapshot);
    return added.map(function (category) { return category.label; });
  }

  // 前端先做的檢查：分類名稱必填、不可重複（不分大小寫），也不能超過長度上限。最後的長度與身分規則仍由系統端判定。
  function categoryProblems(rows) {
    var problems = [];
    if (rows.some(function (row) { return !row.label || !row.label.trim(); })) {
      problems.push('每個分類都需要分類名稱');
    }
    var seen = {};
    var duplicated = rows.some(function (row) {
      var key = String(row.label || '').trim().toUpperCase();
      if (!key) { return false; }
      if (seen[key]) { return true; }
      seen[key] = true;
      return false;
    });
    if (duplicated) { problems.push('分類名稱不可重複'); }
    if (rows.some(function (row) {
      return (row.label || '').trim().length > Ui.CATEGORY_MAX_LABEL_LENGTH;
    })) {
      problems.push('分類名稱最多 ' + Ui.CATEGORY_MAX_LABEL_LENGTH + ' 個字');
    }
    return problems;
  }

  function categoryCardHtml(state) {
    var rows = categoryRows(state);
    var problems = categoryProblems(rows);
    var dirty = !categoryDraftMatches(Ui.accountCategories(state));

    var tree = Ui.categoryTree({ accountCategory: { categories: rows } });
    // 上下層的連接線：每一層一格。上層後面還有同一層的分類時畫直線，自己這一層畫 ├，是最後一個時畫 └。
    // 這裡只計算畫面要畫的線，分類資料不會被修改。
    function treeGuidesHtml(index) {
      var depth = tree[index].depth;
      if (!depth) { return ''; }
      function continues(level) {
        for (var next = index + 1; next < tree.length; next += 1) {
          if (tree[next].depth <= level) { return tree[next].depth === level; }
        }
        return false;
      }
      var cells = '';
      for (var level = 1; level < depth; level += 1) { cells += '<i' + (continues(level) ? ' class="is-through"' : '') + '></i>'; }
      return '<span class="category-row__tree" aria-hidden="true">' + cells +
        '<i class="' + (continues(depth) ? 'is-branch' : 'is-last') + '"></i></span>';
    }
    // 科目分類的上下層級與分類用途由 Ui.FEATURES.categoryHierarchy 控制：關著時不畫「進階設定」、分類用途與上層分類，
    // 分類設定只填名稱，和舊版 JET 的科目配對一樣。新增的分類沒有上層，用途是 others。開關是 true 時畫出這些欄位。
    // 開關關著時，已有上下層的分類也畫出縮排與連接線，移除有下層的分類也先確認。
    var advancedAvailable = !!Ui.FEATURES.categoryHierarchy;
    var advanced = advancedAvailable && categoryAdvanced;
    var items = tree.map(function (row, index) {
      var advancedFields = '';
      if (advancedAvailable) {
        var roleOptions = Ui.ACCOUNT_CATEGORY_ROLES.map(function (role) {
          return '<option value="' + role.value + '"' +
            (row.semanticRole === role.value ? ' selected' : '') + '>' + role.label + '</option>';
        }).join('');
        var descendants = Ui.categorySelectionCategories({ accountCategory: { categories: rows } }, [row.categoryId], 'subtree');
        advancedFields =
          '<div class="category-row__field category-row__advanced" data-motion="fade" data-motion-key="' + Ui.esc('category-role-' + row.rowId) + '"' + (advanced ? '' : ' hidden') + '><label for="category-role-' + index + '">分類用途</label>' +
          '<select id="category-role-' + index + '" aria-describedby="category-role-help" data-category-role="' + Ui.esc(row.rowId) + '"' +
            ' data-focus-key="category-role-' + Ui.esc(row.rowId) + '"' +
            (row.isBuiltIn ? ' disabled aria-disabled="true"' : '') + '>' + roleOptions + '</select></div>' +
          '<label class="category-row__field category-row__advanced" data-motion="fade" data-motion-key="' + Ui.esc('category-parent-' + row.rowId) + '"' + (advanced ? '' : ' hidden') + '>上層分類<select aria-describedby="category-parent-help" data-category-parent="' + Ui.esc(row.rowId) + '" data-focus-key="category-parent-' + Ui.esc(row.rowId) + '"><option value="">無（最上層）</option>' +
            tree.filter(function (candidate) { return !descendants.some(function (descendant) { return descendant.categoryId === candidate.categoryId; }); }).map(function (candidate) {
              return '<option value="' + Ui.esc(candidate.categoryId) + '"' + (row.parentCategoryId === candidate.categoryId ? ' selected' : '') + '>' +
                Ui.esc('　'.repeat(candidate.depth) + (candidate.depth ? '└ ' : '') + (candidate.label || '尚未命名的分類')) + '</option>';
            }).join('') + '</select></label>';
      }
      return '<li class="category-row' + (row.isBuiltIn ? ' is-builtin' : '') + '" data-motion-key="' + Ui.esc('category-' + row.rowId) + '" data-category-depth="' + row.depth +
        '" style="--category-depth:' + row.depth + '">' + treeGuidesHtml(index) +
        (row.isBuiltIn ? builtInNameHtml(row) :
          '<div class="category-row__field"><label for="category-label-' + index + '">分類名稱</label>' +
          '<input class="form__input category-row__label" type="text" id="category-label-' + index + '" aria-describedby="category-name-help"' +
            ' data-category-label="' + Ui.esc(row.rowId) + '" data-focus-key="category-label-' + Ui.esc(row.rowId) + '" value="' + Ui.esc(row.label) +
            '" maxlength="' + Ui.CATEGORY_MAX_LABEL_LENGTH + '"></div>') +
        advancedFields +
        (row.isBuiltIn ? '<span class="category-row__badge">內建</span>' : '') +
        '<div class="category-row__actions">' +
        (row.isBuiltIn ? '' : '<button type="button" class="btn btn--ghost btn--tiny" data-category-remove="' + Ui.esc(row.rowId) + '"' +
          // 螢幕報讀軟體會唸出是哪一個分類，還沒命名的新列只唸「移除分類」。
          (String(row.label || '').trim() ? ' aria-label="' + Ui.esc('移除分類 ' + String(row.label).trim()) + '"' : '') + '>移除分類</button>') + '</div>' +
        '</li>';
    }).join('');

    return (
      '<section class="account-classification' + (advanced ? ' is-advanced' : '') + '" data-bind="account-category-card" data-motion-key="account-category">' +
        '<div class="rule-card__head"><h4 class="rule-card__title">分類設定</h4>' +
        (advancedAvailable ? '<button type="button" class="btn btn--ghost btn--tiny jet-disclosure" data-action="toggle-category-advanced" data-focus-key="category-advanced"' +
          Ui.disclosureAttributes(categoryAdvanced, 'category-guide') + '>進階設定</button>' : '') + '</div>' +
        // 開關關著時，說明只留分類名稱這一句。它在畫面上不展開，只供螢幕報讀軟體當作名稱欄的說明。
        '<dl class="category-guide" id="category-guide" data-motion-key="category-guide"' + (advanced ? '' : ' hidden') + '>' +
          '<div><dt>分類名稱</dt><dd id="category-name-help">用於配對檔與篩選條件，內建分類的名稱不能修改</dd></div>' +
          (advancedAvailable ?
            '<div><dt>分類用途</dt><dd id="category-role-help">自訂分類需要參與收入與現金等借貸組合檢查時才設定。</dd></div>' +
            '<div><dt>上層分類</dt><dd id="category-parent-help">需要將多個分類一起篩選時，可歸入同一上層。</dd></div>' : '') +
        '</dl>' +
        categoryRemovalHtml(rows) +
        '<ul class="category-list" data-preserve-scroll="category-list" data-motion-list="category">' + items + '</ul>' +
        '<p class="form-notice" data-bind="category-problems" data-collapsible' + (problems.length ? '' : ' hidden') + '>' +
          (problems.length ? '尚需補齊：' + problems.map(Ui.esc).join('、') : '') + '</p>' +
        '<div class="import-card__actions">' +
          '<button type="button" class="btn btn--ghost btn--add" data-action="add-category" data-focus-key="category-add">新增分類</button>' +
          '<button type="button" class="btn" data-action="save-category"' +
            (dirty && problems.length === 0 ? '' : ' disabled') + '>儲存分類設定</button>' +
          '<button type="button" class="btn btn--ghost" data-action="reset-category" data-collapsible-inline' +
            (dirty ? '' : ' hidden') + '>取消變更</button>' +
        '</div>' +
        '<p class="rule-card__gate" data-bind="category-dirty-notice" data-collapsible' + (dirty ? '' : ' hidden') +
          '>分類設定尚未儲存</p>' +
      '</section>'
    );
  }

  function builtInOriginalLabel(row) {
    var builtIn = Ui.ACCOUNT_CATEGORY_BUILT_INS.find(function (item) { return item.categoryId === row.categoryId; });
    return builtIn ? builtIn.label : row.label;
  }

  // 內建分類的名稱不能改，畫成文字。後端的規則只認分類本身，名稱一換，使用者就看不出它原本是哪一個分類。
  // 案件裡已經存著改過的名稱時照樣顯示，旁邊寫出它是哪一個內建分類，並提供改回的按鈕。
  // 現在的畫面不能改內建分類的名稱，所以改過的名稱只會來自以前的版本。
  function builtInNameHtml(row) {
    var original = builtInOriginalLabel(row);
    var renamed = row.label !== original;
    return '<div class="category-row__field"><span class="category-row__field-name">分類名稱</span>' +
      '<span class="category-row__label category-row__fixed-name" data-category-name="' + Ui.esc(row.rowId) + '">' + Ui.esc(row.label) + '</span>' +
      (renamed ? '<span class="category-row__original" data-category-original="' + Ui.esc(row.rowId) + '">原名「' + Ui.esc(original) + '」' +
        '<button type="button" class="btn btn--ghost btn--tiny" data-category-restore="' + Ui.esc(row.rowId) + '"' +
          ' data-focus-key="category-restore-' + Ui.esc(row.rowId) + '">改回 ' + Ui.esc(original) + '</button></span>' : '') +
      '</div>';
  }

  function categoryRemovalHtml(rows) {
    var removed = categoryRemoval && rows.find(function (row) { return row.rowId === categoryRemoval; });
    if (!removed) { return ''; }
    var children = rows.filter(function (row) { return row.parentCategoryId === removed.categoryId; });
    var parent = rows.find(function (row) { return row.categoryId === removed.parentCategoryId; });
    // 這段是請使用者確認移除後果的提示，並非錯誤，所以用代表「需要注意」的琥珀色。
    return '<div class="form-notice form-notice--warning" data-motion-key="category-removal" role="alert">移除「' + Ui.esc(removed.label) + '」後，它下面的「' +
      children.map(function (row) { return Ui.esc(row.label || '尚未命名的分類'); }).join('、') + '」會改放到' +
      (parent ? '「' + Ui.esc(parent.label) + '」底下' : '最上層') + '。' +
      '<button type="button" class="btn btn--ghost btn--tiny" data-action="confirm-category-remove">確認移除分類</button>' +
      '<button type="button" class="btn btn--ghost btn--tiny" data-action="cancel-category-remove">取消</button></div>';
  }

  function removeCategoryRow(rowId) {
    var rows = startCategoryDraft(Store.getState());
    var removed = rows.find(function (row) { return row.rowId === rowId; });
    if (!removed) { return; }
    categoryDraft = rows.filter(function (row) { return row !== removed; }).map(function (row) {
      return row.parentCategoryId === removed.categoryId
        ? Object.assign({}, row, { parentCategoryId: removed.parentCategoryId || null }) : row;
    });
    categoryRemoval = null; Store.touch();
  }

  function bindCategoryCard(container) {
    var card = container.querySelector('[data-bind="account-category-card"]');
    if (!card) { return; }

    card.querySelectorAll('[data-category-label]').forEach(function (input) {
      input.addEventListener('input', function () {
        var rowId = input.getAttribute('data-category-label');
        var rows = startCategoryDraft(Store.getState());
        rows.forEach(function (row) {
          if (row.rowId === rowId) { row.label = input.value; }
        });
        // 草稿只存在這個編輯器裡。打字時就地更新衍生的提示，正在組字或移動游標的 input 不會被換掉。
        // 儲存、取消、新增與移除仍走完整重繪，儲存前也會重新檢查同一份草稿。
        // 名稱改回和已儲存的內容相同時，不算有修改，提示與「取消變更」收起，儲存鈕停用。這裡不放掉草稿，
        // 因為放掉草稿會一併清掉「確認移除分類」的狀態，而畫面沒有重繪。
        // 提示與「取消變更」原地收放（data-collapsible、data-collapsible-inline）。收起時保留原來的字，
        // 使用者才看得到它收回去，而不是先變成空白再消失。
        var problems = categoryProblems(rows);
        var dirty = !categoryDraftMatches(Ui.accountCategories(Store.getState()));
        var notice = card.querySelector('[data-bind="category-problems"]');
        if (problems.length) { notice.textContent = '尚需補齊：' + problems.join('、'); }
        notice.hidden = problems.length === 0;
        card.querySelector('[data-action="save-category"]').disabled = problems.length > 0 || !dirty;
        card.querySelector('[data-action="reset-category"]').hidden = !dirty;
        card.querySelector('[data-bind="category-dirty-notice"]').hidden = !dirty;
      });
    });

    card.querySelectorAll('[data-category-restore]').forEach(function (button) {
      button.addEventListener('click', function () {
        var rowId = button.getAttribute('data-category-restore');
        var rows = startCategoryDraft(Store.getState());
        var row = rows.find(function (item) { return item.rowId === rowId && item.isBuiltIn; });
        if (!row) { return; }
        row.label = builtInOriginalLabel(row);
        // 改回原名後這個按鈕會消失，焦點交給接下來要按的「儲存分類設定」。
        if (global.JetFocus && global.JetFocus.deferFirst) {
          global.JetFocus.deferFirst(['[data-action="save-category"]']);
        }
        Store.touch();
      });
    });

    card.querySelectorAll('[data-category-role]').forEach(function (select) {
      select.addEventListener('change', function () {
        var rowId = select.getAttribute('data-category-role');
        var rows = startCategoryDraft(Store.getState());
        rows.forEach(function (row) {
          if (row.rowId === rowId && !row.isBuiltIn) { row.semanticRole = select.value; row.roleExplicit = true; }
        });
        Store.touch();
      });
    });

    card.querySelectorAll('[data-category-parent]').forEach(function (select) {
      select.addEventListener('change', function () {
        var rows = startCategoryDraft(Store.getState());
        var row = rows.find(function (item) { return item.rowId === select.getAttribute('data-category-parent'); });
        if (row) {
          row.parentCategoryId = select.value || null;
          var parent = rows.find(function (item) { return item.categoryId === row.parentCategoryId; });
          if (row.isNew && !row.roleExplicit) { row.semanticRole = parent ? parent.semanticRole : 'others'; }
          Store.touch();
        }
      });
    });

    card.querySelectorAll('[data-category-remove]').forEach(function (button) {
      button.addEventListener('click', function () {
        var rowId = button.getAttribute('data-category-remove');
        var rows = categoryRows(Store.getState());
        var removed = rows.find(function (row) { return row.rowId === rowId; });
        if (removed && rows.some(function (row) { return row.parentCategoryId === removed.categoryId; })) {
          categoryRemoval = rowId; Store.touch();
        } else { removeCategoryRow(rowId); }
      });
    });
    var confirmRemove = card.querySelector('[data-action="confirm-category-remove"]');
    if (confirmRemove) {
      confirmRemove.addEventListener('click', function () {
        // 確認移除後，那一列先輕微快速地晃一下再收起來，讓使用者知道哪一個分類被拿掉。
        // 確認提示本身只收起來，晃動只用在被移除的那一列。直接按「移除分類」（沒有下層）的情況由 app.js 統一處理。
        if (categoryRemoval && global.JetMotion && typeof global.JetMotion.removing === 'function') {
          global.JetMotion.removing({ keys: ['category-' + categoryRemoval] });
        }
        removeCategoryRow(categoryRemoval);
      });
    }
    var cancelRemove = card.querySelector('[data-action="cancel-category-remove"]');
    if (cancelRemove) { cancelRemove.addEventListener('click', function () { categoryRemoval = null; Store.touch(); }); }

    var addBtn = card.querySelector('[data-action="add-category"]');
    if (addBtn) {
      addBtn.addEventListener('click', addCategoryDraftRow);
    }

    var resetBtn = card.querySelector('[data-action="reset-category"]');
    if (resetBtn) {
      resetBtn.addEventListener('click', function () {
        categoryDraft = null;
        categoryRemoval = null;
        Store.touch();
      });
    }

    var saveBtn = card.querySelector('[data-action="save-category"]');
    if (saveBtn) {
      saveBtn.addEventListener('click', function () {
        var state = Store.getState();
        var rows = categoryRows(state);
        if (categoryProblems(rows).length) { return; }
        if (categoryDraftMatches(Ui.accountCategories(state))) { return; }
        Ui.run('儲存分類設定', function () {
          // 新分類之間以 draft-N 互相參照，後端在同一次儲存時配置正式 ID，暫時 ID 不會留在資料庫。
          var categories = rows.map(function (row, index) {
            var item = {
              label: String(row.label || '').trim(),
              ordinal: index,
              semanticRole: row.semanticRole,
              parentCategoryId: row.parentCategoryId || null
            };
            if (row.categoryId) { item.categoryId = row.categoryId; }
            return item;
          });
          return global.JetApi.accountCategorySave({
            revision: state.accountCategory ? state.accountCategory.revision : 1,
            categories: categories
          }).then(function (data) {
            categoryDraft = null;
            categoryRemoval = null;
            categoryDraftRevision = data.revision;
            // 從「在 JET 配對」的「新增分類」按鈕進來時，存好就回到科目配對。這次剛好新增一個分類時，直接選進「套用分類」。
            var returning = categoryReturnToMapping;
            if (returning) {
              var known = Object.create(null);
              Ui.accountCategories(state).forEach(function (category) { known[category.categoryId] = true; });
              var created = data.categories.filter(function (category) { return !known[category.categoryId]; });
              categoryReturnToMapping = false;
              categoryOpen = false;
              if (created.length === 1) { Ui.accountMappingEditor.selectCategory(created[0].categoryId); }
            }
            // 儲存後新分類換成正式 ID，但畫面上還是同一列，所以直接替換，不做成移除再加入的動態。
            var apply = function () { Store.setCategoryAfterSave(data); Store.applyMutationEffects(data); };
            if (global.JetMotion && !returning) { global.JetMotion.still(apply); } else { apply(); }
            // 回到科目配對後，「儲存分類設定」已經不在畫面上，所以焦點交給接下來要按的地方：
            // 有勾選科目時是「套用至已選科目」，不能按時是「套用分類」選單。
            if (returning && global.JetFocus && global.JetFocus.deferFirst) {
              global.JetFocus.deferFirst(['[data-account-apply]', '[data-account-bulk-category]']);
            }
            return data;
          });
        }, { completionMessage: function (data) {
          // Ui.run 會在完成句後面接上耗時再記成一則訊息，成功時只留這一則。
          return data ? '科目分類已更新，共 ' + Ui.countText(data.categories.length) + ' 類。' : '';
        } });
      });
    }
  }

  function exportValidationReports(runData) {
    var resultId = runData && runData.resultRef ? runData.resultRef.resultId : null;
    if (!resultId) { return Promise.reject(new Error('尚無資料驗證結果，請按「執行驗證」')); }
    return performValidationOutput('reports', resultId, function () {
      return global.JetApi.exportValidationReports({ resultId: resultId });
    }, function (data) {
      Store.applyReportExport(data);
      return '驗證報告與抽樣清單已產生';
    });
  }

  // 單獨產生驗證報告時，這句是整個操作的完成句。和執行驗證一起產生時，它是驗證完成前的一則紀錄。
  function validationReportsMessage(data) {
    return data ? '已在案件資料夾產生驗證階段的 ' + (data.publishedReports || []).length + ' 份報告。' : '';
  }

  function requireValidationOutputActive(projectId, resultId, requiresValidation) {
    var state = Store.getState();
    var validation = state.results.validate;
    if (state.cancellationRequested || !state.project || state.project.projectId !== projectId
        || (requiresValidation && (!validation || validation.resultRef.resultId !== resultId))) {
      var error = new Error('後續檔案產生已取消');
      error.code = 'operation_cancelled';
      throw error;
    }
  }

  function performValidationOutput(kind, resultId, action, onSuccess) {
    var start = Store.getState(), project = start.project, generation = start.dataGeneration;
    var projectId = project.projectId;
    requireValidationOutputActive(projectId, resultId, kind !== 'template');
    var earlier = start.validationOutput[kind];
    var pending = { resultId: resultId, status: 'pending', message: kind === 'template' ? '正在建立科目配對範本…' : '正在產生報告與抽樣清單…' };
    Store.setValidationOutput(kind, pending);
    function active() {
      var current = Store.getState(), run = current.results.validate;
      return current.project === project && current.dataGeneration === generation && current.validationOutput[kind] === pending &&
        (kind === 'template' || run && run.resultRef && run.resultRef.resultId === resultId);
    }
    return action().then(function (data) {
      // 已經完成的 action 照實顯示結果，取消只會影響下一個還沒開始的 action。
      if (!active()) { return null; }
      Store.setValidationOutput(kind, { resultId: resultId, status: 'ready', message: onSuccess(data) });
      return data;
    }).catch(function (error) {
      if (!active()) { return null; }
      if (Ui.isCancelledOrInProgress(error)) {
        // 使用者取消或另一項作業還在進行，都不算產生失敗，所以這一區的狀態回到開始前的樣子，不顯示「尚未產生」。
        Store.setValidationOutput(kind, earlier);
      } else {
        Store.setValidationOutput(kind, { resultId: resultId, status: 'failed', code: (error && error.code) || null,
          reason: Ui.errorText(error, ''),
          message: (kind === 'template' ? '範本建立失敗：' : '報告產生失敗：') + Ui.errorText(error) });
      }
      throw error;
    });
  }

  // 報告與科目配對檔失敗時，區塊內已寫「報告產生失敗」「範本建立失敗」與原因，就不再另外顯示步驟提示框。
  function reportsFailureShown() { return outputFailureShown('reports'); }
  function templateFailureShown() { return outputFailureShown('template'); }
  function outputFailureShown(kind) {
    var output = Store.getState().validationOutput[kind];
    return !!output && output.status === 'failed';
  }

  function exportAccountMappingTemplate(runData, onlyIfMissing) {
    var resultId = runData && runData.resultRef ? runData.resultRef.resultId : null;
    return performValidationOutput('template', resultId, function () {
      return global.JetApi.exportAccountMappingTemplate({ resultId: resultId, onlyIfMissing: onlyIfMissing });
    }, function (data) {
      return data.disposition === 'kept'
        ? '案件資料夾已有 ' + data.fileName
        : '已建立 ' + data.fileName + '（' + Ui.countText(data.rowCount) + ' 個科目）';
    });
  }

  function exportValidationOutputs(runData) {
    var start = Store.getState(), project = start.project, generation = start.dataGeneration, failures = [];
    function active() {
      var current = Store.getState();
      return current.project === project && current.dataGeneration === generation && current.results.validate === runData;
    }
    function preserveFailure(error) {
      // 產生報告時被取消，或遇到另一項作業還在進行時，把錯誤原樣交出去，不算成有檔案尚未產生，也不接著送出下一個檔案。
      if (Ui.isCancelledOrInProgress(error)) { throw error; }
      failures.push(error);
    }
    return exportValidationReports(runData).then(function (data) {
      var sentence = validationReportsMessage(data);
      if (sentence) { Store.addMessage(sentence, 'info'); }
    }).catch(preserveFailure).then(function () {
      if (!active()) { return null; }
      return exportAccountMappingTemplate(runData, true).catch(preserveFailure);
    }).then(function () {
      if (!active()) { return null; }
      if (failures.length) {
        throw new Error('資料驗證已完成，部分檔案尚未產生，請在對應區塊重試。');
      }
      return runData;
    });
  }

  function exportPrescreenReport(runData) {
    var resultId = runData && runData.resultRef ? runData.resultRef.resultId : null;
    if (!resultId) { return Promise.reject(new Error('找不到可匯出的預篩選結果。')); }
    var state = Store.getState(), project = state.project, generation = state.dataGeneration;
    function active() {
      var current = Store.getState(), run = current.results.prescreen;
      return current.project === project && current.dataGeneration === generation && run && run.resultRef && run.resultRef.resultId === resultId;
    }
    return global.JetApi.exportPrescreenReport({ resultId: resultId }).then(function (data) {
      if (!active()) { return null; }
      Store.applyReportExport(data);
      return data;
    }).catch(function (error) {
      if (!active()) { return null; }
      throw error;
    });
  }

  // 科目配對區塊的綁定使用共用的 action、store 與資料預覽契約。
  // 已匯入就可以預覽。匯入鈕只在 GL 欄位配對已確認時才會畫出來，
  // 這裡先檢查按鈕是否存在再綁定，所以 bind 不必重複判斷條件。
  function bindAccountMappingCard(container) {
    bindMappingDifferenceLists(container);
    // 「更多」是共用選單，開關與鍵盤由 Ui.bindMenus 處理，這裡只處理按下「重建科目配對範本」。
    var card = container.querySelector('[data-bind="account-mapping-card"]');
    if (card) { Ui.bindMenus(card); }
    var folderBtn = container.querySelector('[data-action="open-account-mapping-folder"]');
    if (folderBtn) {
      folderBtn.addEventListener('click', function () {
        Ui.run('開啟資料夾', function () {
          return global.JetApi.hostOpenFolder({ target: 'projectFolder' });
        });
      });
    }
    var blankBtn = container.querySelector('[data-action="list-blank-categories"]');
    var blankList = container.querySelector('[data-bind="blank-category-list"]');
    if (blankBtn && blankList) {
      var blankView = mappingDifferenceView(Store.getState().importState.accountMapping);
      // 第一次打開時才讀第一頁。之後收起再打開，或整段重繪時，都從 blankView.pages.blank 接回已讀的列，不再重新讀取。
      var mountBlank = function () {
        blankList.dataset.loaded = '1';
        // 說明句留在清單上方，列與分頁放進下面的容器。
        var rowsHost = blankList.querySelector('[data-bind="blank-category-rows-host"]');
        rowsHost.innerHTML = '<ul class="kv-list" data-bind="blank-category-rows"></ul>';
        var rowsEl = rowsHost.querySelector('[data-bind="blank-category-rows"]');
        var listed = 0;
        // 掛上時從 blankView.pages.blank 同步接回的已讀列直接放進去：這時清單剛取消 hidden，
        // 走 JetMotion 會在列放進去前先量高度，展開區反而朝空清單的高度長。只有晚到的第一頁才走 JetMotion。
        var mounting = true;
        function appendRows(rows) {
          function fill() {
            rowsEl.insertAdjacentHTML('beforeend', rows.map(function (row) {
              return '<li>' + Ui.esc(row.accountNumber) + (row.accountName ? '　' + Ui.esc(row.accountName) : '') + '</li>';
            }).join(''));
          }
          if (listed === 0 && !mounting) { morphCheckList(blankList, fill); } else { fill(); }
          listed += rows.length;
        }
        try {
          Ui.bindPagedTable(rowsHost, {
            autoLoad: true,
            viewState: blankView.pages.blank || (blankView.pages.blank = {}),
            fetchPage: function (cursor) { return global.JetApi.queryAccountMappingBlankPage({ cursor: cursor, pageSize: 200 }); },
            appendRows: appendRows,
            clearRows: function () { rowsEl.innerHTML = ''; }
          });
        } finally {
          mounting = false;
        }
      };
      if (blankView.expanded.blank) { mountBlank(); }
      blankBtn.addEventListener('click', function () {
        if (!blankList.hidden) {
          blankView.expanded.blank = false;
          blankList.hidden = true; blankBtn.setAttribute('aria-expanded', 'false'); return;
        }
        blankView.expanded.blank = true;
        blankList.hidden = false; blankBtn.setAttribute('aria-expanded', 'true');
        if (!blankList.dataset.loaded) { mountBlank(); }
      });
    }

    var previewBtn = container.querySelector('[data-action="preview-account-mapping"]');
    if (previewBtn && Ui.openDataPreview) {
      previewBtn.addEventListener('click', function () {
        Ui.openDataPreview('accountMapping');
      });
    }

    // 後端依目前的科目產生工作檔，使用者建立或重建科目配對範本時，不受驗證結果限制。
    var templateBtn = container.querySelector('[data-action="download-account-mapping-template"]');
    if (templateBtn) {
      templateBtn.addEventListener('click', function () {
        // 操作名稱和按鈕一樣。失敗原因寫在區塊內的狀態，步驟上方不另外顯示。
        Ui.run('重建科目配對範本', function () {
          return exportAccountMappingTemplate(Store.getState().results.validate, false);
        }, { logCompletion: true, inlineError: templateFailureShown });
      });
    }

    var ensureTemplateBtn = container.querySelector('[data-action="ensure-account-mapping-template"]');
    if (ensureTemplateBtn) {
      ensureTemplateBtn.addEventListener('click', function () {
        Ui.run('建立科目配對範本', function () {
          return exportAccountMappingTemplate(Store.getState().results.validate, true);
        }, { inlineError: templateFailureShown });
      });
    }

    var btn = container.querySelector('[data-action="import-account-mapping"]');
    if (!btn) { return; }

    // 匯入科目配對檔會取代第四步的科目分類，所以還有沒儲存的分類時，選檔前與匯入選好的工作表前都先詢問使用者。
    // 選檔後仍可切回「在 JET 配對」改分類，因此只在選檔前詢問不夠。詢問期間案件或選好的檔案換掉時，使用者同意的已不是眼前這一份，所以不繼續。
    function confirmAccountMappingImport(proceed) {
      if (!Ui.pendingAccountCategoryCount()) { proceed(); return; }
      var project = Store.getState().project, pick = accountSheetPick;
      Ui.confirmPendingAccountCategories('匯入會取代全部科目分類，包含 {count} 個科目尚未儲存的變更', '繼續匯入', { saveable: false })
        .then(function (confirmed) {
          if (confirmed && Store.getState().project === project && accountSheetPick === pick) { proceed(); }
        });
    }

    btn.addEventListener('click', function () { confirmAccountMappingImport(importAccountMappingFile); });

    var sheetSelect = container.querySelector('[data-account-mapping-sheet]');
    if (sheetSelect) {
      sheetSelect.addEventListener('change', function () {
        if (accountSheetPick) { accountSheetPick.sheetName = sheetSelect.value; }
      });
    }
    var sheetImport = container.querySelector('[data-action="import-account-mapping-sheet"]');
    if (sheetImport) {
      sheetImport.addEventListener('click', function () {
        var pick = accountSheetPick;
        if (!pick) { return; }
        confirmAccountMappingImport(function () {
          Ui.run('匯入科目配對範本', function () {
            return importAccountMappingSource({ filePath: pick.filePath, fileName: pick.fileName, sheetName: pick.sheetName })
              .then(function (data) {
                // 匯入失敗時保留這次的選擇，讓使用者改選工作表再試，匯入成功後才收起來。
                if (accountSheetPick === pick) { accountSheetPick = null; Store.touch(); }
                return data;
              });
          }, { completionMessage: accountMappingCompletion });
        });
      });
    }
    var sheetCancel = container.querySelector('[data-action="cancel-account-mapping-sheet"]');
    if (sheetCancel) {
      sheetCancel.addEventListener('click', function () {
        accountSheetPick = null;
        Store.touch();
      });
    }

    // 這次匯入新增的分類名稱，寫進完成句。
    var importedNewCategories = [];
    // Ui.run 會在完成句後面接上耗時再記成一則訊息，成功時只留這一則。沒有選檔，或改成先選工作表時不記。
    function accountMappingCompletion(data) {
      if (!data) { return ''; }
      var added = importedNewCategories;
      return '科目配對匯入完成，共 ' + Ui.countText(data.rowCount) + ' 個科目' +
        (added.length ? '，新增 ' + Ui.countText(added.length) + ' 個分類（' + added.slice(0, 5).join('、') +
          (added.length > 5 ? '等' : '') + '）' : '') + '。';
    }

    // 選了 Excel 檔時先看有幾個有欄名的工作表：只有一個就直接匯入它，有多個時在托盤列出來請使用者選，
    // 有工作底稿的「自動化工具-科目配對資訊」時預先選它。
    // JET 匯出的報告都有一張隱藏的中繼資料工作表，使用者在 Excel 看不到，所以不列進選單。
    // JET 自己的科目配對範本另有一張分類清單，這時直接匯入範本那一張，不再多問一次，
    // 按「建立科目配對範本」再匯入回來的主要路徑才不會多一步。
    function importAccountMappingFile() {
      var projectId = Store.getState().project && Store.getState().project.projectId;
      Ui.run('匯入科目配對範本', function () {
        return global.JetApi.hostSelectFile({
          title: '選擇科目配對範本或工作底稿（科目編號、科目名稱、科目分類）',
          extensions: ['.xlsx', '.csv']
        }).then(function (file) {
          if (!file.filePath) { return; }
          accountSheetPick = null;
          if (!/\.xlsx$/i.test(file.filePath)) {
            return importAccountMappingSource({ filePath: file.filePath, fileName: file.fileName });
          }
          return global.JetApi.importInspectFile({ filePath: file.filePath }).then(function (inspected) {
            var visible = (inspected.worksheets || []).filter(function (sheet) { return sheet.name !== REPORT_METADATA_SHEET; });
            var names = visible.map(function (sheet) { return sheet.name; });
            var sheets = visible.filter(function (sheet) { return sheet.columns.length > 0; }).map(function (sheet) { return sheet.name; });
            // 範本依工作表名稱辨認，不看第一列有沒有字，因為範本的欄名不在第一列。
            var template = names.indexOf(ACCOUNT_MAPPING_TEMPLATE_SHEET) >= 0 && names.indexOf(WORKING_PAPER_ACCOUNT_MAPPING_SHEET) < 0;
            if (template || sheets.length <= 1) {
              return importAccountMappingSource({ filePath: file.filePath, fileName: file.fileName, sheetName: template ? ACCOUNT_MAPPING_TEMPLATE_SHEET : sheets[0] });
            }
            accountSheetPick = {
              projectId: projectId, filePath: file.filePath, fileName: file.fileName, sheets: sheets,
              sheetName: sheets.indexOf(WORKING_PAPER_ACCOUNT_MAPPING_SHEET) >= 0 ? WORKING_PAPER_ACCOUNT_MAPPING_SHEET : sheets[0]
            };
            Store.touch();
            return null;
          });
        });
      }, { completionMessage: accountMappingCompletion });
    }

    function importAccountMappingSource(source) {
      return global.JetApi.importAccountMappingFromFile(source).then(function (data) {
        // 檔案正被 Excel 開著時，照樣匯入最後一次存檔的內容。提醒先記下來，下面寫入狀態的那次重繪就會畫在結果上方。
        // 後端的 warnings 也含有同一則提醒，下面會把它記進訊息面板。
        var opened = Array.isArray(data.openElsewhereWarnings) ? data.openElsewhereWarnings : [];
        var current = Store.getState().project;
        accountMappingOpenElsewhere = opened.length && current
          ? { projectId: current.projectId, batchId: data.batchId, warnings: opened.slice() } : null;
        importedNewCategories = adoptImportedCategories(data.accountCategory);
        Store.setAccountMappingState({
          batchId: data.batchId,
          rowCount: data.rowCount,
          fileName: data.fileName,
          importedUtc: data.importedUtc,
          hasAnyCategory: data.hasAnyCategory,
          hasRevenue: data.hasRevenue,
          hasCounterpart: data.hasCounterpart,
          blankCategoryCount: data.blankCategoryCount
        });
        if (data.columnMappingWarning) { Store.addMessage(data.columnMappingWarning, 'warn'); }
        // 文字檔欄位內含換行、有公式卻沒有存計算結果的儲存格等提醒，和 GL、TB 匯入同一句、同一種顯示方式。
        (data.warnings || []).forEach(function (warning) { Store.addMessage(warning, 'warn'); });
        Store.applyMutationEffects(data);
        var differences = mappingDifferenceView(Store.getState().importState.accountMapping);
        differences.counts = { mappingOnly: data.mappingOnlyCount, unmapped: data.unmappedCount };
        Store.touch();
        return data;
      });
    }
  }

  function prescreenReportHtml(state, p, positioning) {
    if (!p || !p.resultRef || !p.resultRef.resultId) { return ''; }
    var reports = Ui.currentReports(
      state, ['prescreenReport'], { prescreenResultId: p.resultRef.resultId });
    return (
      '<div class="report-output" data-motion-key="prescreen-output">' +
        '<div class="report-output__head">' +
          '<div><h4 class="report-output__title">預篩選報告</h4></div>' +
          '<div class="report-output__actions">' + Ui.reportFolderButtonHtml(reports) +
            '<button type="button" class="btn btn--ghost" data-action="export-prescreen-report">' +
            (reports.length ? '重新產生報告' : '產生報告') + '</button></div>' +
        '</div>' +
        Ui.reportListHtml(reports, '尚未產生報告', { motion: 'prescreen' }) +
      '</div>'
    );
  }

  // p 是 prescreen.run 的結果，畫 PRESCREEN_ITEMS。v 是 validate.run 的結果，畫這張卡裡的兩個空值子項。
  // 兩個空值子項雖然列在這張卡，資料卻來自 validate.run，所以另外用 scope 'pn' 畫出來並傳入 v，和用 p 畫出的 'pa' 與 'ps' 兩張清單分開。
  function prescreenCardHtml(p, v, ready, state, eligibility) {
    var canRun = ready && eligibility.isEligible;
    var positioning = Ui.prescreenPositioningCopy(p);
    var gate = ready && !eligibility.isEligible
      ? '<p class="rule-card__gate">' + Ui.esc(eligibility.reason) + '</p>'
      : '';
    return (
      '<section class="rule-card rule-card--prescreen">' +
        '<div class="rule-card__head">' +
          '<h3 class="rule-card__title" id="prescreen-primary-title">預篩選</h3>' +
          // 和資料驗證同一個做法：已經有結果、結果也沒有過期時，重新執行預篩選是白色次要按鈕。
          '<button type="button" class="btn' + (p && !(state.staleState && state.staleState.prescreen) ? ' btn--ghost' : '') +
            '" data-action="run-prescreen"' + (canRun ? '' : ' disabled') +
            '>' + (p ? '重新執行預篩選' : '執行預篩選') + '</button>' +
        '</div>' +
        gate +
        '<section class="prescreen-primary" aria-labelledby="prescreen-primary-title">' +
          ruleListHtml(PRESCREEN_AGGREGATE_ITEMS, p, 'pa', { detailsBelow: true }) +
        '</section>' +
        '<details class="prescreen-signals"' + (prescreenSignalsOpen ? ' open' : '') + '>' +
          '<summary class="prescreen-signals__summary">' +
            '<span>篩選結果</span><span class="prescreen-signals__hint">展開</span>' +
          '</summary>' +
          '<div class="prescreen-signals__content">' +
            '<p class="prescreen-signals__guidance">' + Ui.esc(positioning.signalGuidance) + '</p>' +
            ruleListHtml(PRESCREEN_SIGNAL_ITEMS, p, 'ps') +
            '<h5 class="prescreen-signals__secondary-title">資料缺漏輔助檢視</h5>' +
            ruleListHtml(BLANK_PRESCREEN_ITEMS, v, 'pn') +
          '</div>' +
        '</details>' +
        prescreenReportHtml(state, p, positioning) +
      '</section>'
    );
  }

  // 依後端欄位定義產生結果表，所有頁面沿用同一份欄位定義。
  // 欄序、欄名與每格的取值鍵都來自 response，畫面不重建這份 schema。
  function renderDynamicPage(body, data, spec) {
    var columns = (data && data.columns) || [];
    var cells = Ui.dynamicColumnCells(columns);
    var pageKey = detailPageKey(body, 'dynamic-' + body.parentElement.getAttribute('data-dynamic-page'));
    body.innerHTML =
      Ui.pageSearchHtml('依傳票號碼查看') +
      '<div class="preview-table__wrap" data-preserve-scroll="' + Ui.esc(pageKey) + '">' +
        '<table class="preview-table"><thead>' + Ui.dynamicColumnHeadHtml(columns) + '</thead>' +
        '<tbody data-dynamic-body></tbody></table>' +
      '</div>';

    var tbody = body.querySelector('[data-dynamic-body]');
    Ui.appendRowsToTbody(tbody, (data && data.rows) || [], cells);

    // 第一次點排序，或改變排序、搜尋時，先清掉一開始顯示的資料列，再從資料庫端的第一頁接續，避免兩種順序混在一起。
    Ui.bindPagedTable(body, {
      initialPage: data,
      sourceKind: 'validate',
      viewState: detailPageState('validate', pageKey),
      fetchPage: function (cursor, sort, search) { return spec.fetchPage(cursor, sort, search); },
      appendRows: function (rows) { Ui.appendRowsToTbody(tbody, rows, cells); },
      clearRows: function () { tbody.innerHTML = ''; },
      table: body.querySelector('.preview-table'),
      search: body.querySelector('[data-page-search]')
    });
  }

  function bind(container, ready) {
    Ui.accountMappingEditor.bind(container, { addCategory: openNewCategoryFromMapping });
    [['toggle-category', function () {
      if (categoryOpen && categoryReturnToMapping) { dropUnnamedNewCategories(Store.getState()); }
      categoryOpen = !categoryOpen; categoryReturnToMapping = false;
    }],
      ['toggle-category-advanced', function () { categoryAdvanced = !categoryAdvanced; }],
      ['select-account-jet', function () { accountExcelOpen = false; }],
      ['toggle-account-excel', function () { accountExcelOpen = true; }]].forEach(function (item) {
      var button = container.querySelector('[data-action="' + item[0] + '"]');
      if (button) { button.addEventListener('click', function () { item[1](); Store.touch(); }); }
    });
    // 兩個配對方式頁籤的左右鍵、Home、End 由 ui-core.js 的共用頁籤處理，換到那一頁等於按下它。
    Ui.bindTabs(container);
    // 「在 JET 配對」分頁的失敗狀態：和「建立科目配對範本」一樣，案件資料夾還沒有範本時才建立，不切換分頁。
    var retryTemplate = container.querySelector('[data-action="retry-account-template"]');
    if (retryTemplate) {
      retryTemplate.addEventListener('click', function () {
        Ui.run('建立科目配對範本', function () {
          return exportAccountMappingTemplate(Store.getState().results.validate, true);
        }, { inlineError: templateFailureShown });
      });
    }
    Ui.bindReports(container);
    Ui.bindStepFooter(container);
    var signals = container.querySelector('.prescreen-signals');
    if (signals) { signals.addEventListener('toggle', function () { prescreenSignalsOpen = signals.open; }); }

    bindCategoryCard(container);
    bindAccountMappingCard(container);

    var validationExportBtn = container.querySelector('[data-action="export-validation-reports"]');
    if (validationExportBtn) {
      validationExportBtn.addEventListener('click', function () {
        Ui.run('產生驗證階段報告', function () {
          return exportValidationReports(Store.getState().results.validate);
        }, { completionMessage: validationReportsMessage, inlineError: reportsFailureShown });
      });
    }

    var prescreenExportBtn = container.querySelector('[data-action="export-prescreen-report"]');
    if (prescreenExportBtn) {
      prescreenExportBtn.addEventListener('click', function () {
        Ui.run('產生預篩選報告', function () {
          return exportPrescreenReport(Store.getState().results.prescreen);
        }, { completionMessage: function (data) { return data ? '已在案件資料夾產生預篩選報告。' : ''; } });
      });
    }

    // 每一種明細各有自己的查詢、排序、搜尋與游標，兩類空值資料不會混在一起。
    container.querySelectorAll('[data-page-query]').forEach(function (tbody) {
      var id = tbody.getAttribute('data-page-query');
      var spec = DETAIL_PAGE_SPECS[id];
      if (!spec) { return; }
      var detail = tbody.closest('.rule-detail');
      if (!detail) { return; }
      var controller = Ui.bindPagedTable(detail, {
          sourceKind: 'validate',
          viewState: detailPageState('validate', detailPageKey(detail, id)),
          fetchPage: spec.fetchPage,
          appendRows: function (rows) { Ui.appendRowsToTbody(tbody, rows, spec.columns); },
          clearRows: function () { tbody.innerHTML = ''; },
          table: tbody.closest('table'),
          scrollElement: tbody.closest('.preview-table__wrap'),
          search: detail.querySelector('[data-page-search]')
      });
      detail._loadPage = controller.ensureLoaded;
    });

    // 展開與收起規則明細。
    // prescreenPreview 類型在第一次展開時才抓取資料，之後只切換 hidden。
    // 一般明細表第一次展開時也會透過 _loadPage 讀取第一頁，reason 類型則只顯示文字。
    container.querySelectorAll('[data-action="toggle-detail"]').forEach(function (btn) {
      var scope = btn.getAttribute('data-scope');
      var idx = btn.getAttribute('data-idx');
      var panel = container.querySelector('[data-bind="rule-detail-' + scope + '-' + idx + '"]');
      if (!panel) { return; }
      function showExpandedDetail() {
        // 只在面板展開時才抓取資料，面板裡的 prescreenPreview 與 dynamicPage 子區塊各自載入。
        if (panel.hidden) { return; }
        if (panel._loadPage) { panel._loadPage(); }

        // 從目前的 store 狀態取得 resultId，作為快取鍵的一部分。
        var state = Store.getState();
        var presRun = state.results.prescreen;
        var resultId = presRun && presRun.resultRef ? presRun.resultRef.resultId : null;

        var validationResult = state.results.validate;
        var validationResultId = validationResult && validationResult.resultRef
          ? validationResult.resultRef.resultId : null;

        panel.querySelectorAll('[data-dynamic-page]').forEach(function (block) {
          var pageKey = block.getAttribute('data-dynamic-page');
          var spec = DYNAMIC_PAGE_SPECS[pageKey];
          if (!spec) { return; }
          var cacheKey = (validationResultId || 'unknown') + '|' + pageKey;
          var body = block.querySelector('.rule-detail__preview-body');

          loadDetailPreview(body, cacheKey, 'validate', validationResult,
            function () { return spec.fetchPage(null); },
            function (data) { renderDynamicPage(body, data, spec); });
        });

        panel.querySelectorAll('[data-prescreen-key]').forEach(function (block) {
          var key = block.getAttribute('data-prescreen-key');
          var cacheKey = (resultId || 'unknown') + '|' + key;

          var bodyEl = block.querySelector('.rule-detail__preview-body');
          loadDetailPreview(bodyEl, cacheKey, 'prescreen', presRun,
            function () { return global.JetApi.queryPrescreenPage({ ruleKey: key, pageSize: Ui.TABLE_PAGE_SIZE }); },
            function (data) {
              bodyEl.innerHTML = prescreenPageHtml(data, detailPageKey(block, 'prescreen-' + key));
              bindPrescreenTable(block, key, data);
            });
        });
      }
      btn.addEventListener('click', function () {
        panel.hidden = !panel.hidden;
        detailView(detailRunKind(scope)).expanded[scope + '-' + idx] = !panel.hidden;
        btn.setAttribute('aria-expanded', String(!panel.hidden));
        showExpandedDetail();
      });
      if (!panel.hidden) { showExpandedDetail(); }
    });

    if (!ready) { return; }

    container.querySelector('#inf-sample-size').addEventListener('input', function (event) {
      sampleDraftValue = event.target.value;
    });
    container.querySelector('[data-action="run-validate"]').addEventListener('click', function () {
      var sampleInput = container.querySelector('#inf-sample-size');
      var sampleSize = Number(sampleInput.value);
      var sampling = Store.getState().ruleDefaults.infSampling;
      if (!sampling) { return; }
      var maximum = sampling.maximumSampleSize;
      if (!Number.isInteger(sampleSize) || sampleSize < 1 || sampleSize > maximum) {
        Store.addMessage('抽樣筆數請填入 1 到 ' + maximum + ' 的整數。', 'warn');
        sampleInput.focus();
        return;
      }
      Ui.run('執行驗證並產生報告', function () {
        return global.JetApi.validateRun({ sampleSize: sampleSize }).then(function (data) {
          Store.setResult('validate', data);
          return exportValidationOutputs(data);
        });
      }, { completionMessage: function (data) {
        // Ui.run 會在驗證結果的完成句後面接上整個操作的耗時，再記成一則訊息，成功時只留這一則。
        // 報告與範本是這個操作的一部分，各自記自己的紀錄。
        // 各項筆數已寫在下方的結果，完成句只寫一句。
        return data ? '資料驗證完成' : '';
      } });
    });

    container.querySelector('[data-action="run-prescreen"]').addEventListener('click', function () {
      var eligibility = Ui.completenessEligibility(Store.getState().results.validate);
      if (!eligibility.isEligible) {
        Store.addMessage('預篩選尚無法執行：' + eligibility.reason, 'warn');
        return;
      }
      if (!Ui.pendingAccountCategoryCount()) { runPrescreen(); return; }
      Ui.confirmPendingAccountCategories('不儲存就執行預篩選會沿用 {count} 個科目原本的分類', '先不儲存')
        .then(function (proceed) { if (proceed) { runPrescreen(); } });
    });

    function runPrescreen() {
      Ui.run('執行預篩選', function () {
        return global.JetApi.prescreenRun({}).then(function (data) {
          Store.setResult('prescreen', data);
          return data;
        });
      }, { completionMessage: function (data) {
        // Ui.run 會在完成句後面接上耗時再記成一則訊息，成功時只留這一則。
        // 各項筆數已寫在下方的結果，完成句只寫一句。
        return data ? '預篩選已更新' : '';
      } });
    }
  }

  Ui.registerStep('validate', render);
})(window);
