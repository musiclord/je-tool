/* 命中傳票清單只呼叫後端分頁，命中判斷與排序都不在前端計算，表頭排序與依傳票號碼查看也交給資料庫處理。 */
(function (global) {
  'use strict';
  var Ui = global.JetUi, Api = global.JetApi;
  function positionsText(positions) {
    return positions.map(function (position) { return '第 ' + position.group + ' 組第 ' + position.rule + ' 條'; }).join('、');
  }
  function matchLabel(row) {
    return row.isHit ? (row.voucherConditionOnly ? '整張傳票條件成立' : '符合條件的分錄') : '參考分錄';
  }

  // 展開分錄時只列出當頁出現的狀態。即使右側的符合情形欄還看不到，也能從列首辨認。
  function entryLegendHtml(detail) {
    if (!detail || !detail.rows.length) { return ''; }
    var hit = detail.rows.find(function (entry) { return entry.isHit; });
    var reference = detail.rows.find(function (entry) { return !entry.isHit; });
    return '<div class="voucher-table__legend">' +
      (hit ? '<span class="voucher-table__key voucher-table__key--hit">' + matchLabel(hit) + '</span>' : '') +
      (reference ? '<span class="voucher-table__key">' + matchLabel(reference) + '</span>' : '') +
      '</div>';
  }

  // 狀態欄只寫符合哪一組的哪一條，條件的完整讀回放在滑鼠停留時的提示裡，避免和上方的篩選條件重複，
  // 也不另外寫常駐說明。位置與說明都來自後端，畫面不自己判斷命中。
  // 名稱和位置排在同一行，太長時以省略號收尾，讓分錄列和傳票列一樣高。使用者點一下被截斷的那一格，才在原地換行顯示全文。
  // 標籤照後端給的 isHit 與 voucherConditionOnly 決定。voucherConditionOnly 表示整個情境只有整張傳票的條件。
  // 滑鼠提示照原樣放後端的說明，說明裡每一段與每一條各占一行。
  function matchStatusHtml(row) {
    var label = matchLabel(row);
    // 「分錄」是逐筆判斷的條件，「傳票」是整張傳票的條件。
    var where = [['分錄', row.primaryConditions], ['傳票', row.voucherConditions]]
      .filter(function (pair) { return pair[1] && pair[1].length; })
      .map(function (pair) { return pair[0] + '：' + positionsText(pair[1]); });
    var detail = where.length ? where.join('，') : (row.matchDescription || '');
    if (detail.indexOf(label) >= 0) { detail = ''; }
    if (!detail && !row.matchDescription) { return label; }
    var tip = row.matchDescription || label + '，' + detail;
    return '<span class="filter-match-reason" title="' + Ui.esc(tip) + '"><strong>' + label + '</strong>' +
      (detail ? '<span class="filter-match-reason__where">' + Ui.esc(detail) + '</span>' : '') + '</span>';
  }
  // 照過去底稿的做法，分開顯示「符合條件的傳票數量」與「符合條件的分錄筆數」。分錄筆數用後端的
  // summaryRowCount，計算方式和條件篩選報告的摘要相同。只用「未預期借貸組合」一個條件時，這個數字是整張傳票的分錄數，畫面不自己換算。
  // 統計列的數字用 18px。情境之間由整列標題與下凹的底槽分開，所以即使數字比標題大，也看得出屬於哪個情境。
  // 分錄筆數的計算方式只寫在那一格的提示裡，畫面上沒有另外的常駐說明。
  var WHOLE_VOUCHER_ROWS_NOTE = '只用「未預期借貸組合」一個條件時，分錄筆數包含整張傳票的分錄';
  // 「資料庫條件式」是後端把這個情境實際送進資料庫的條件寫成的文字，跟著傳票清單的第一頁一起回來，畫面只負責照原樣顯示這段文字。
  // 這一塊預設收合，放在統計數字上方。展開後保留換行與縮排，太長時在框內捲動。「複製」會把同一段文字放進剪貼簿。
  // 開合狀態記在這份預覽結果上，整段重繪後維持原樣。後端沒有帶這段文字時就不畫這一塊。
  function conditionSqlHtml(preview) {
    var sql = preview.voucherPage && preview.voucherPage.conditionSql;
    if (!sql) { return ''; }
    var open = !!preview.__conditionSqlOpen, panelId = motionId(preview) + '-condition-sql';
    return '<div class="condition-sql" data-condition-sql>' +
      '<button type="button" class="jet-view jet-view--expand" data-condition-sql-toggle' + Ui.disclosureAttributes(open, panelId) + '>資料庫條件式</button>' +
      '<div class="condition-sql__panel" id="' + Ui.esc(panelId) + '" data-condition-sql-panel data-collapsible' + (open ? '' : ' hidden') + '>' +
        '<pre class="condition-sql__text" tabindex="0">' + Ui.esc(sql) + '</pre>' +
        '<button type="button" class="btn btn--ghost btn--tiny" data-condition-sql-copy>複製</button>' +
      '</div></div>';
  }
  function bindConditionSql(host, preview) {
    var block = host.parentNode && host.parentNode.querySelector('[data-condition-sql]');
    if (!block) { return; }
    var toggle = block.querySelector('[data-condition-sql-toggle]');
    var panel = block.querySelector('[data-condition-sql-panel]');
    var copy = block.querySelector('[data-condition-sql-copy]');
    var feedbackTimer = null;
    toggle.onclick = function () {
      preview.__conditionSqlOpen = !preview.__conditionSqlOpen;
      toggle.setAttribute('aria-expanded', preview.__conditionSqlOpen ? 'true' : 'false');
      panel.hidden = !preview.__conditionSqlOpen;
    };
    // 複製的結果寫在按鈕上，過一會兒改回「複製」。剪貼簿不能用時，文字仍可以在框內選取。
    function feedback(text) {
      global.clearTimeout(feedbackTimer);
      copy.textContent = text;
      feedbackTimer = global.setTimeout(function () { copy.textContent = '複製'; }, 2200);
    }
    copy.onclick = function () {
      Ui.writeClipboardText(preview.voucherPage.conditionSql).then(function () { feedback('已複製'); }, function () { feedback('複製失敗'); });
    };
  }
  function summary(preview) {
    function stat(label, value, tip) {
      return '<div class="stat-card"' + (tip ? ' title="' + Ui.esc(tip) + '"' : '') + '><span class="stat-card__value">' + Ui.countText(value || 0) + '</span>' +
        '<span class="stat-card__label">' + label + '</span></div>';
    }
    return conditionSqlHtml(preview) +
      '<div class="stats-bar stats-bar--flush stats-bar--compact">' + stat('符合條件的傳票數量', preview.voucherCount) +
      stat('符合條件的分錄筆數', preview.summaryRowCount,
        preview.countsWholeVoucherRows ? WHOLE_VOUCHER_ROWS_NOTE : '參考分錄不計入分錄筆數') + '</div>' +
      '<div class="filter-voucher-host"></div>';
  }
  // 給 app.js 的 JetMotion 比對用的識別。識別跟著同一份預覽結果走，不依位置決定，因為草稿預覽與各個已儲存情境的清單可能同時在畫面上，各自要有一組識別。
  var motionIds = new WeakMap();
  var motionSerial = 0;
  function motionId(preview) {
    if (!motionIds.has(preview)) { motionSerial += 1; motionIds.set(preview, 'vouchers-' + motionSerial); }
    return motionIds.get(preview);
  }
  // stillCurrent 由呼叫端提供，用來判斷這份預覽結果是否仍是畫面上正在用的那一份。換了案件、已儲存的情境清單、版本或條件之後就不是了，
  // 這時才回來的換頁與分錄讀取結果一律丟掉。同一份結果重畫時不必再提供，會沿用第一次掛上時給的函式。
  function mount(host, preview, stillCurrent) {
    if (!host || !preview || !preview.voucherPage) { return; }
    var view = preview.__voucherView || { page: preview.voucherPage, cursor: null, history: [], open: null, opening: null, detail: null, detailCursor: null, detailHistory: [], sort: null, search: '' };
    preview.__voucherView = view;
    if (!Object.prototype.hasOwnProperty.call(view, 'appliedSort')) {
      view.appliedSort = view.sort; view.appliedSearch = view.search;
    }
    if (stillCurrent) { view.stillCurrent = stillCurrent; }
    var id = motionId(preview);
    bindConditionSql(host, preview);
    if (host.setAttribute &&!(host.getAttribute && host.getAttribute('data-motion-key'))) { host.setAttribute('data-motion-key', id); }
    // 為了讓展開與收合的動態一致，換頁、展開或收合分錄時只重畫這一塊，並交給 JetMotion.morph 處理。
    // 分錄明細會從表格下方長出來、收合時收回，換頁時高度以彈簧動態改變。第一次掛上時由整段重繪一起比對，這裡不另外播放動態。
    function redraw() {
      if (global.JetMotion && typeof global.JetMotion.morph === 'function') { global.JetMotion.morph(host, draw); } else { draw(); }
    }
    view.refresh = function () { if (host.isConnected) { redraw(); } };
    // 換開另一張傳票時，舊的分錄明細會留一份正在收回的副本（inert），排在新明細前面。
    // 焦點要跳過這份副本，否則會落空。搜尋範圍只限這一塊，因為草稿預覽與儲存情境各有自己的一塊。
    function focus(selector) {
      if (global.JetFocus) {
        global.JetFocus.defer(function () {
          return Array.prototype.find.call(host.querySelectorAll(selector), function (el) {
            return !(el.closest && el.closest('[data-motion-leaving], [inert]'));
          }) || null;
        });
      }
    }
    // 同一份結果一次只讀一頁。讀取中送出的搜尋或清除只保留最後一次，換掉預覽時一併捨棄。
    // 已經不在使用時，不論成功或失敗都不寫進清單，也不留訊息，並把讀取中的記號與還沒套用的排序、搜尋改回送出前的樣子。
    function dropped() {
      if (!view.stillCurrent || view.stillCurrent()) { return false; }
      view.queuedSearch = null;
      view.loading = false; view.opening = null;
      view.sort = view.appliedSort; view.search = view.appliedSearch;
      return true;
    }
    function read(method, payload, accept) {
      if (view.loading) { return; }
      view.loading = true; view.error = ''; view.interruption = ''; view.refresh();
      Ui.runBackground('讀取篩選傳票', function () {
        return method(payload).then(function (page) {
          if (dropped()) { return; }
          view.loading = false;
          accept(page); view.appliedSort = view.sort; view.appliedSearch = view.search; view.retry = null; view.refresh();
        }).catch(function (error) {
          if (dropped()) { return; }
          view.loading = false; view.opening = null;
          view.sort = view.appliedSort; view.search = view.appliedSearch;
          // error 只放真的失敗。被取消或被另一項作業擋下時不算失敗，放進 interruption，用一般提示畫出來。
          view.interruption = Ui.readInterruptionText(error);
          view.error = view.interruption ? '' : Ui.errorText(error, '讀取失敗');
          view.retry = function () {
            if (method === Api.queryFilterVoucherPage) { view.sort = payload.sort; view.search = payload.search || ''; }
            read(method, payload, accept);
          };
          view.refresh();
          throw error;
        });
      }).then(function () {
        if (view.queuedSearch == null || dropped()) { return; }
        search(view.queuedSearch);
      });
    }
    function search(text) {
      if (view.loading) {
        view.queuedSearch = text;
        updateSearchBox();
        return;
      }
      view.queuedSearch = null;
      view.search = text;
      restart();
    }
    function voucherPage(cursor, backwards) {
      read(Api.queryFilterVoucherPage, Object.assign({}, preview.voucherRequest, { cursor: cursor, pageSize: Ui.TABLE_PAGE_SIZE, queryRevision: view.page.queryRevision,
        sort: view.sort, search: view.search || null }), function (page) {
        if (!backwards) { view.history.push(view.cursor); }
        else if (cursor === null) { view.history = []; }
        else { view.history.pop(); }
        // 後端只在第一頁計算總數，換頁時沿用同一查詢第一頁的數字。
        if (page && page.totalCount == null && view.page) { page = Object.assign({}, page, { totalCount: view.page.totalCount }); }
        view.cursor = cursor; view.page = page; view.open = null; view.detail = null; view.opening = null;
        focus('[data-voucher-open="0"]');
      });
    }
    // 換排序或搜尋時清掉上一頁紀錄，從第一頁重讀，因為游標和排序綁在一起，換了就不能沿用。
    function restart() { voucherPage(null, true); }
    function rowIndexOf(voucherNumber) {
      return view.page.rows.findIndex(function (row) { return row.voucherNumber === voucherNumber; });
    }
    // 展開一張傳票時，箭頭先轉過去並顯示「正在讀取分錄…」，分錄讀回來後接在這張傳票下方。同時只會展開一張，焦點留在這一列的開關上。
    function details(voucherNumber, cursor, backwards) {
      view.opening = voucherNumber;
      read(Api.queryFilterVoucherRowsPage, Object.assign({}, preview.voucherRequest, { voucherNumber: voucherNumber,
        cursor: cursor, pageSize: Ui.TABLE_PAGE_SIZE, queryRevision: view.page.queryRevision }), function (page) {
        if (view.open !== voucherNumber) { view.detailHistory = []; }
        else if (!backwards) { view.detailHistory.push(view.detailCursor); }
        else if (cursor === null) { view.detailHistory = []; }
        else { view.detailHistory.pop(); }
        if (page && page.totalCount == null && view.detail && view.open === voucherNumber) {
          page = Object.assign({}, page, { totalCount: view.detail.totalCount });
        }
        view.open = voucherNumber; view.detail = page; view.detailCursor = cursor; view.opening = null;
        focus('[data-voucher-open="' + rowIndexOf(voucherNumber) + '"]');
      });
    }
    function closeDetails() {
      var index = rowIndexOf(view.open);
      view.open = null; view.detail = null; view.opening = null; redraw();
      if (index >= 0) { focus('[data-voucher-open="' + index + '"]'); }
    }
    function entriesId(index) { return id + '-entries-' + index; }
    // 傳票與分錄放在同一張表。傳票是粗體的分組列，點整列就會在下面展開這張傳票的分錄，分錄和傳票共用同一組欄位。
    // 表內不另放「查看分錄」按鈕，也不在表外另開一張分錄表。
    // 欄位依序是傳票號碼、傳票文件項次、總帳日期、傳票核准日、會計科目、傳票摘要、符合情形、金額，後面再接攸關資料元素的自訂欄。
    // 已配對的欄寫配對後的名稱。會計科目把編號與名稱放在同一格，金額在傳票列是借方總額、在分錄列是分錄金額，
    // 符合情形是 JET 算出來的。這三欄都沒有單一的配對後名稱，所以用固定欄名。
    // 金額與金額型自訂欄都用共用的 Ui.money 格式化（兩位小數加千分位），和傳票總額的格式相同。
    // 每一列都只占一行。只有分錄才有內容的欄由表頭先留好寬度，文字太長時以省略號收尾，滑鼠移過去可以看全文。
    // 這樣展開或收合分錄時，列高與欄寬都不變，其他傳票不會被擠開。分錄被截斷的格子點一下會在原地換行，那一列才變高。
    function extraClass(column) { return column.valueType === 'amount' ? 'preview-table__amount voucher-table__amount' : 'voucher-table__extra'; }
    function headHtml(extra) {
      var cells = Ui.sortableHeadCellsHtml('query.filterVoucherPage', [
        { key: null, label: '', className: 'voucher-table__toggle' },
        { key: 'voucherNumber', label: Ui.glFieldReportName('voucherNumber') },
        { key: null, label: Ui.glFieldReportName('lineItem'), className: 'voucher-table__line' },
        { key: 'glDate', label: Ui.glFieldReportName('glDate'), className: 'voucher-table__date' },
        { key: null, label: Ui.glFieldReportName('approvalDate'), className: 'voucher-table__date' },
        { key: null, label: '會計科目', className: 'voucher-table__account' },
        { key: null, label: Ui.glFieldReportName('description'), className: 'voucher-table__description' },
        { key: 'hitRowCount', label: '符合情形', className: 'voucher-table__match' },
        { key: 'voucherTotal', label: '金額', className: 'preview-table__amount voucher-table__amount' }
      ].concat(extra.map(function (column) {
        return { key: null, columnKey: column.key, label: column.label, className: extraClass(column) };
      })));
      return '<tr>' + cells + '</tr>';
    }
    function cellHtml(text, className) {
      return '<td' + (className ? ' class="' + className + '"' : '') + '>' + Ui.esc(text == null ? '' : text) + '</td>';
    }
    function clipCellHtml(text, className) {
      var value = text == null ? '' : String(text);
      return '<td class="' + className + '"><span class="voucher-table__clip"' + (value ? ' title="' + Ui.esc(value) + '"' : '') + '>' +
        Ui.esc(value) + '</span></td>';
    }
    function groupRowHtml(row, index, extra) {
      var open = view.open === row.voucherNumber && !!view.detail;
      var expanded = open || view.opening === row.voucherNumber;
      return '<tr class="voucher-table__group' + (expanded ? ' voucher-table__group--open' : '') + '" data-voucher-row="' + index + '" data-motion-key="' +
          Ui.esc(id + '-voucher-' + row.voucherNumber) + '">' +
        '<td class="voucher-table__toggle"><button type="button" class="voucher-table__open" data-voucher-open="' + index + '"' +
          Ui.disclosureAttributes(expanded, expanded ? entriesId(index) : null) + ' aria-label="傳票 ' + Ui.esc(row.voucherNumber) + ' 的分錄">' +
          '<span class="voucher-table__chevron" aria-hidden="true"></span></button></td>' +
        cellHtml(row.voucherNumber) + '<td></td>' + cellHtml(row.glDate || '') + '<td></td>' +
        '<td class="voucher-table__sub">共 ' + Ui.countText(row.totalRowCount || 0) + ' 筆分錄</td><td></td>' +
        '<td>符合 ' + Ui.countText(row.hitRowCount || 0) + ' 筆</td>' +
        cellHtml(Ui.money(row.voucherTotal), 'preview-table__amount') +
        extra.map(function () { return '<td></td>'; }).join('') +
      '</tr>';
    }
    // 產生展開中那張傳票的分錄列。分錄超過一頁時，分頁列放在這張傳票的最後一列。
    function entryRowsHtml(row, index, extra) {
      var columnCount = 9 + extra.length;
      if (view.opening === row.voucherNumber && !(view.open === row.voucherNumber && view.detail)) {
        return '<tr class="voucher-table__entry voucher-table__entry--last" id="' + Ui.esc(entriesId(index)) + '"><td></td>' +
          '<td class="voucher-table__sub" colspan="' + (columnCount - 1) + '">正在讀取分錄…</td></tr>';
      }
      if (view.open !== row.voucherNumber || !view.detail) { return ''; }
      var extraCells = Ui.dynamicColumnCells(extra);
      var entries = view.detail.rows;
      var pager = Ui.pageControlsHtml(view.detailHistory.length + 1, view.detail.totalCount, {
        previousAttribute: 'data-detail-previous', nextAttribute: 'data-detail-next', canNext: !!view.detail.nextCursor, busy: view.loading
      });
      var paged = view.detailHistory.length > 0 || !!view.detail.nextCursor;
      return entries.map(function (entry, entryIndex) {
        var last = !paged && entryIndex === entries.length - 1;
        return '<tr class="voucher-table__entry' + (entry.isHit ? ' voucher-table__entry--hit' : '') + (last ? ' voucher-table__entry--last' : '') + '"' +
            (entryIndex === 0 ? ' id="' + Ui.esc(entriesId(index)) + '"' : '') +
            ' data-motion-key="' + Ui.esc(id + '-entry-' + row.voucherNumber + '-' + (view.detailHistory.length + 1) + '-' + entryIndex) + '">' +
          (entry.isHit ? '<td class="voucher-table__hit-mark"></td>' : '<td></td>') + '<td></td>' +
          // 傳票文件項次自成一欄，分錄列只寫數字，傳票號碼那一格留白。
          cellHtml(entry.lineItem, 'voucher-table__line') +
          cellHtml(entry.glDate) + cellHtml(entry.approvalDate) +
          clipCellHtml([entry.accountNumber, entry.accountName].filter(function (value) { return value; }).join(' '), 'voucher-table__account') +
          clipCellHtml(entry.description, 'voucher-table__description') +
          '<td class="voucher-table__match">' + matchStatusHtml(entry) + '</td>' +
          cellHtml(Ui.money(entry.amount), 'preview-table__amount') +
          extraCells.map(function (column, extraIndex) {
            return column.className ? cellHtml(column.cell(entry), column.className) : clipCellHtml(column.cell(entry), extraClass(extra[extraIndex]));
          }).join('') +
        '</tr>';
      }).join('') +
        (paged ? '<tr class="voucher-table__entry voucher-table__entry--last voucher-table__pager"><td></td>' +
          '<td colspan="' + (columnCount - 1) + '">' + pager + '</td></tr>' : '');
    }
    function updateSearchBox() {
      var queued = view.queuedSearch != null;
      var input = host.querySelector('[data-page-search-input]');
      input.value = queued ? view.queuedSearch : (view.search || '');
      host.querySelector('[data-page-search-clear]').hidden = !input.value;
      var status = host.querySelector('[data-page-status]');
      status.hidden = !queued;
      if (queued) { status.textContent = Ui.queuedSearchHint(!view.queuedSearch); }
    }
    function bindSortAndSearch() {
      host.querySelectorAll('th[data-sort-key]').forEach(function (th) {
        var key = th.getAttribute('data-sort-key');
        if (view.sort && view.sort.key === key) { th.setAttribute('aria-sort', view.sort.direction === 'asc' ? 'ascending' : 'descending'); }
        th.querySelector('.th-sort').onclick = function () {
          if (view.loading) { return; }
          var direction = view.sort && view.sort.key === key && view.sort.direction === 'asc' ? 'desc' : 'asc';
          view.sort = { key: key, direction: direction };
          restart();
        };
      });
      var form = host.querySelector('[data-page-search]');
      if (!form) { return; }
      var input = form.querySelector('[data-page-search-input]');
      var clear = form.querySelector('[data-page-search-clear]');
      updateSearchBox();
      input.addEventListener('input', function () { clear.hidden = !input.value; });
      form.onsubmit = function (event) { event.preventDefault(); search((input.value || '').trim()); };
      clear.onclick = function () {
        // 清除時先輕微快速地晃一下。輸入框本身不會被拿掉，只是被清空，所以直接晃輸入框。
        if (global.JetMotion && typeof global.JetMotion.shake === 'function') { global.JetMotion.shake(input); }
        search('');
      };
    }
    function draw() {
      var page = view.page;
      var searchHtml = '<div class="voucher-table__tools">' + Ui.pageSearchHtml('依傳票號碼查看') +
        entryLegendHtml(view.detail) + '</div>' +
        '<p class="page-status" data-page-status role="status" hidden></p>';
      var errorHtml = view.error ? '<p class="form-notice" role="alert">' + Ui.esc(view.error) +
        '</p><button type="button" class="btn btn--ghost btn--tiny" data-voucher-retry>重新載入</button>'
        : view.interruption ? Ui.loadInterruptionHtml(view.interruption, { 'data-voucher-retry': true }) : '';
      if (!page.rows.length) {
        host.innerHTML = (view.search ? searchHtml : '') + errorHtml + '<p class="empty-state" data-motion-key="' + Ui.esc(id + '-empty') + '">' + (view.search ? '沒有符合「' + Ui.esc(view.search) + '」的傳票' : '沒有符合的傳票') + '</p>';
        bindSortAndSearch();
        var emptyRetry = host.querySelector('[data-voucher-retry]');
        if (emptyRetry) { emptyRetry.onclick = view.retry; }
        return;
      }
      var extra = (page.columns || []).filter(function (column) { return column.isCustom; });
      host.innerHTML = searchHtml + errorHtml +
        '<div class="preview-table__wrap" data-motion-key="' + Ui.esc(id + '-page') + '"><table class="preview-table voucher-table" aria-busy="' + !!view.loading + '"><thead>' +
          headHtml(extra) + '</thead><tbody>' +
        // 筆數與金額靠右，表頭統一靠左。
        page.rows.map(function (row, index) { return groupRowHtml(row, index, extra) + entryRowsHtml(row, index, extra); }).join('') +
        '</tbody></table></div>' + Ui.pageControlsHtml(view.history.length + 1, page.totalCount, {
          previousAttribute: 'data-voucher-previous', nextAttribute: 'data-voucher-next', canNext: !!page.nextCursor, busy: view.loading
        });
      bindSortAndSearch();
      // 欄寬可以拖曳表頭右緣調整，換頁、展開分錄與重畫後沿用同一組寬度。
      Ui.bindColumnResize(host.querySelector('table.voucher-table'));
      var retry = host.querySelector('[data-voucher-retry]');
      if (retry) { retry.onclick = view.retry; }
      // 點傳票那一列的任何地方都是同一個開關。列首的按鈕給鍵盤與螢幕報讀軟體使用，按下時一樣會冒泡到這一列。
      host.querySelectorAll('[data-voucher-row]').forEach(function (tr) {
        tr.onclick = function () {
          if (view.loading) { return; }
          var voucherNumber = page.rows[Number(tr.getAttribute('data-voucher-row'))].voucherNumber;
          if (view.detail && view.open === voucherNumber) { closeDetails(); return; }
          details(voucherNumber, null, true);
        };
      });
      host.querySelector('[data-voucher-next]').onclick = function () { voucherPage(page.nextCursor, false); };
      host.querySelector('[data-voucher-previous]').onclick = function () { voucherPage(view.history[view.history.length - 1], true); };
      if (view.detail) {
        var detailNext = host.querySelector('[data-detail-next]');
        var detailPrevious = host.querySelector('[data-detail-previous]');
        if (detailNext) { detailNext.onclick = function () { details(view.open, view.detail.nextCursor, false); }; }
        if (detailPrevious) { detailPrevious.onclick = function () { details(view.open, view.detailHistory[view.detailHistory.length - 1], true); }; }
      }
    }
    draw();
  }
  Ui.FilterVouchers = { summary: summary, mount: mount };
})(window);
