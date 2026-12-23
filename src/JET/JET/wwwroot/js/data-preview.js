/*
  資料預覽（query.dataPreview）。
  讓使用者隨時查看目前操作的資料內容：
  - 欄位配對時方便對照欄名與實際內容（PBC-GL、PBC-TB）
  - 進階篩選前掌握數值、日期與摘要的大致樣貌（GL、TB 與概況統計）
  每頁最多 200 列，以分頁讀取完整資料，所有計算結果一律以後端為準。
  畫面採常駐右欄面板，以頁籤切換資料表並搭配橫向捲動表格：
  - PBC 與標準化後的 GL、TB 以及科目配對用主頁籤直接顯示，其餘資料集收進「其他資料」選單。
    openDataPreview 可以定位並載入任何一個支援的資料集。
  - 使用者切換頁籤、按下步驟內的按鈕（openDataPreview）、換頁、切換未納入原因或按「重新載入」時，會呼叫 query.dataPreview。
    除此之外只在兩種情況自動抓取。一種是進入 workflow 畫面且已有案件時載入一次，
    離開後再進入也一樣，例如從案件清單開啟案件或切換案件。另一種是資料世代變動時重新抓取（見下一項）。
  - 後端寫入成功、而且改變了可以預覽的資料集時，state.dataGeneration 會遞增。
    例如匯入完成、確認配對，或匯入科目配對、授權編製人員清單、國定假日與補班日。
    面板據此作廢快取：面板可見時立即重新抓取目前的資料集，收合時等展開後再抓。
    世代訊號只在資料真的寫入時遞增，一般 action 不會觸發，所以不會對大量資料反覆重讀（見 initDataPreview 的訂閱者）。
  - 分頁使用 query.dataPreview 的 limit 與 offset。
    GL(未納入測試) 可以另外帶 exclusionReason，只看一種未納入原因，換頁時沿用同一種。
  - GL 與 GL(未納入測試) 的欄位由後端依已確認的配對決定，欄名與型別取自回應的 columnDetails，
    金額固定顯示四位小數。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;

  // 後端鍵值與顯示名稱的對照表。DATASETS 逐字對應 Domain 的 DataPreviewDatasetLabels.All，MAIN_TABS 逐字對應 .MainTabs。
  // 資料名稱全系統統一，改名時兩邊要一起改。
  var DATASETS = [
    { value: 'pbcGl', label: 'PBC-GL' },
    { value: 'pbcTb', label: 'PBC-TB' },
    { value: 'gl', label: 'GL' },
    { value: 'glExcluded', label: 'GL(未納入測試)' },
    { value: 'tb', label: 'TB' },
    { value: 'accountMapping', label: '科目配對' },
    { value: 'authorizedPreparer', label: '授權編製人員清單' },
    { value: 'calendar', label: '國定假日與補班日' },
    { value: 'schemaOverview', label: '資料表摘要' }
  ];

  // 內容是 GL、TB 的分錄或科目的資料集，筆數單位用「筆」，其餘資料集用「列」。
  var ENTRY_DATASETS = ['gl', 'glExcluded', 'tb', 'accountMapping'];

  // PBC 原始資料與標準化後的資料成對放在頁籤上。科目配對是資料驗證與測試這一步的主要工作資料，也直接放在頁籤上，
  // 使用者從這一步按「資料預覽」打開它時，才看得出目前顯示的是科目配對，不會只看到「其他資料」被標示。
  var MAIN_TABS = [
    { value: 'pbcGl', label: 'PBC-GL' },
    { value: 'gl', label: 'GL' },
    { value: 'pbcTb', label: 'PBC-TB' },
    { value: 'tb', label: 'TB' },
    { value: 'accountMapping', label: '科目配對' }
  ];

  // 主頁籤以外的資料集全部收進「其他資料」選單，使用相同的業務名稱。
  var MORE = DATASETS.filter(function (d) {
    return !MAIN_TABS.some(function (t) { return t.value === d.value; });
  });

  // 沒有 columnDetails 的資料集，用這份固定的欄位鍵值與顯示名稱對照表（query.dataPreview）。GL 兩頁、TB、科目配對與 PBC 兩頁的欄名
  // 由回應的 columnDetails 提供，所以這裡不另外列。GL 兩頁與 TB 用報告上的名稱，例如「過帳碼_JE」。
  var COLUMN_LABELS = {
    preparerName: '人員代號或姓名',
    // calendar
    date: '日期',
    dayType: '類別',
    dayName: '說明',
    // schemaOverview（結構總覽，rows 來自 catalog metadata）
    canonicalName: '正規名',
    physicalName: '實體名',
    layer: '層',
    audience: '用途',
    browsable: '可瀏覽'
  };

  // calendar 的 dayType 原始值（holiday 或 makeup）對應的中文顯示名稱
  var DAY_TYPE_LABELS = { holiday: '假日', makeup: '補班' };

  // GL(未納入測試) 的未納入原因（後端固定代碼）對應的中文顯示名稱與統計鍵，對照表裡沒有的值照原樣顯示。
  // 日期不符分成四種原因，加上過帳狀態不符共五種。每種原因各自計數，資料預覽可以只看其中一種。
  // 原因欄、下方統計列與篩選選項都用這一組名稱。
  var EXCLUSION_REASONS = [
    { value: 'blankGlDate', label: '總帳日期空白', countKey: 'blankGlDateCount' },
    { value: 'unrecognizedGlDate', label: '總帳日期無法辨識', countKey: 'unrecognizedGlDateCount' },
    { value: 'beforePeriod', label: '早於查核期間', countKey: 'beforePeriodCount' },
    { value: 'afterPeriod', label: '晚於查核期間', countKey: 'afterPeriodCount' },
    { value: 'postingStatus', label: '過帳狀態不符', countKey: 'postingStatusCount' }
  ];
  var EXCLUSION_REASON_LABELS = {};
  EXCLUSION_REASONS.forEach(function (reason) { EXCLUSION_REASON_LABELS[reason.value] = reason.label; });
  var EXCLUSION_REASON_FILTER_LABEL = '未納入原因';

  function isGlDataset(dataset) { return dataset === 'gl' || dataset === 'glExcluded'; }
  function isPbcDataset(dataset) { return dataset === 'pbcGl' || dataset === 'pbcTb'; }

  // 資料預覽的金額固定顯示四位小數加千分位，例如 1,234.5000。其他畫面維持 Ui.money 的兩位小數。
  // 後端照存下的整數換算成精確的十進位字串，這裡只補零與加千分位，不轉成數字，所以超大金額的第四位小數也不會跑掉。
  function previewMoney(value) {
    if (value === null || value === undefined || value === '') { return '—'; }
    var text = String(value);
    var match = /^(-?)(\d+)(?:\.(\d+))?$/.exec(text);
    if (!match) { return text; }
    var fraction = match[3] || '';
    if (fraction.length < 4) { fraction += '0000'.slice(fraction.length); }
    return match[1] + match[2].replace(/\B(?=(\d{3})+(?!\d))/g, ',') + '.' + fraction;
  }

  // 這裡只調整儲存格顯示的文字，後端資料本身不變：代碼換成中文，金額欄補成四位小數並加千分位。
  // detail 是回應 columnDetails 裡的那一欄，沒有欄位型別的資料集沒有。
  function displayCell(dataset, column, cell, detail) {
    if (cell === null) { return null; }
    if (isGlDataset(dataset) && column === 'manualAuto') { return { manual: '人工', automatic: '自動' }[cell] || cell; }
    // 借貸別和結果表格一樣顯示「借」「貸」，畫面上不出現資料庫存的英文值。
    if (isGlDataset(dataset) && column === 'drCr') { return { DEBIT: '借', CREDIT: '貸' }[cell] || cell; }
    if (dataset === 'calendar' && column === 'dayType') {
      return DAY_TYPE_LABELS[cell] || cell;
    }
    if (dataset === 'glExcluded' && column === 'exclusionReason') {
      return EXCLUSION_REASON_LABELS[cell] || cell;
    }
    // 金額欄看回應標示的型別，含攸關資料元素的金額欄與 TB 的變動金額。
    // PBC-GL 與 PBC-TB 的金額欄只靠右，數值照來源文字呈現。
    if (detail && detail.valueType === 'amount' && !isPbcDataset(dataset)) {
      return previewMoney(cell);
    }
    return cell;
  }

  // 面板節點在 init 時快取，都是 index.html 裡的靜態子節點。
  var elAside = null;
  var elTabs = null;
  var elBody = null;   // == Ui.$('data-preview-body')
  var elNote = null;
  var elFilter = null; // GL(未納入測試) 的未納入原因篩選列
  var elResize = null; // 左邊界拖曳把手

  var RESIZE_MIN = 300; // 可拖到的最窄寬度，要更窄就用收合鈕。預設 436，上限依視窗寬度推算。

  var activeDataset = MAIN_TABS[0].value; // 預設 PBC-GL
  var activeExclusionReason = '';         // GL(未納入測試) 只看哪一種原因，空字串是全部
  var activePage = 1;
  var successfulPreview = null;
  var previewBusy = false;
  var retryPage = 1;
  var compactMediaQuery = null;           // 視窗寬度在 1360px 以下時自動收合面板，只用這一個 viewport 條件判斷
  var autoCollapsed = false;              // 只有系統自動收合的面板，回到寬螢幕時才自動展開
  var loadedOnce = false;                 // 進入流程畫面後是否已經自動載入過，用來避免重複載入
  var lastDataGeneration = 0;             // 上次已反映的 state.dataGeneration（底層資料世代基準）
  var lastCollapsed = false;              // 上次的收合狀態（用來偵測由收合切換成展開的時機）
  var dirty = false;                      // 收合期間發生資料世代變動，展開時補抓一次
  var refreshQueued = false;              // microtask 合併旗標：同一同步輪的多次觸發只抓一次
  var previewResponseGuard = Ui.createLatestResponseGuard();

  function resetDataPreviewState() {
    previewResponseGuard.invalidate();
    activeDataset = MAIN_TABS[0].value;
    activeExclusionReason = '';
    activePage = 1;
    successfulPreview = null;
    previewBusy = false;
    retryPage = 1;
    loadedOnce = false;
    lastDataGeneration = 0;
    lastCollapsed = false;
    dirty = false;
    refreshQueued = false;
    if (elTabs) { Ui.closeMenus(elTabs); }
    if (elBody) {
      elBody.removeAttribute('aria-busy');
      elBody.removeAttribute('data-preview-state');
      elBody.innerHTML = '<p class="data-preview__hint">正在切換案件</p>';
    }
    if (elNote) { elNote.innerHTML = ''; }
    syncTabs();
    syncFilter();
  }

  Ui.registerWorkflowReset(resetDataPreviewState);

  // 訂閱者不直接呼叫 refresh，而是排進 microtask，並用 refreshQueued 合併重複的觸發。
  // 因為 applyLoadedProject 是同步函式，會連續呼叫 setProject 與 6 個 bumpData setter。建立案件後進入時
  // view 已經是 'workflow'，每次 notify 都會同步通知訂閱者。如果直接呼叫 refresh，一次進案會連發約 7 次
  // query.dataPreview，前面幾次都會被後面取代，等於白白重抓。
  // 合併後同一同步輪只執行一次 flush，flush 時再讀一次最新的 state 決定要不要抓：
  // 已離開 workflow 或沒有開啟案件時直接放棄，在案件清單畫面不呼叫後端。
  // 面板收合時只標記 dirty，等展開再抓。面板可見時呼叫 refresh()，由它清除 dirty。
  // 同一世代不重複抓取仍由訂閱者的 lastDataGeneration 檢查，flush 本身不更動世代基準。
  function scheduleRefresh() {
    if (refreshQueued) { return; }
    refreshQueued = true;
    Promise.resolve().then(function () {
      refreshQueued = false;
      var state = Store.getState();
      if (state.view !== 'workflow' || !state.project) { return; }
      if (state.dataPreviewCollapsed) { dirty = true; return; }
      refresh();
    });
  }

  function initDataPreview() {
    elAside = Ui.$('data-preview');
    if (!elAside) { return; }
    elTabs = elAside.querySelector('.data-preview__tabs');
    elBody = Ui.$('data-preview-body');
    elNote = elAside.querySelector('.data-preview__note');
    elFilter = Ui.$('data-preview-filter');

    renderTabs();
    if (elTabs) {
      Ui.bindTabs(elTabs);
      Ui.bindMenus(elTabs);
    }
    renderFilter();

    initPreviewResize();
    initCompactPreviewMode();

    // 按收合按鈕會收合面板，按窄豎條會展開面板。這只影響畫面，經由 Store 讓 app.js 切換 class。
    var collapseBtn = elAside.querySelector('.data-preview__collapse');
    if (collapseBtn) {
      collapseBtn.addEventListener('click', function () { setPreviewCollapsedByUser(true); });
    }
    var rail = elAside.querySelector('.data-preview__rail');
    if (rail) {
      rail.addEventListener('click', function () { setPreviewCollapsedByUser(false); });
      rail.addEventListener('keydown', function (e) {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); setPreviewCollapsedByUser(false); }
      });
    }

    // 頁籤與「其他資料」選單的項目以事件委派處理。DOM 只建立一次，開關時不替換目前焦點節點。
    // 頁籤的方向鍵、選單的開關與鍵盤由 ui-core.js 的共用頁籤與選單處理。
    if (elTabs) {
      elTabs.addEventListener('click', onTabsClick);
    }
    if (elBody) {
      elBody.addEventListener('click', function (event) {
        var retry = event.target.closest('[data-action="retry-data-preview"]');
        if (!retry || retry.getAttribute('data-dataset') !== activeDataset) { return; }
        refresh(retryPage);
      });
    }

    // 資料預覽在下面三種時機更新：
    //  1) 進入 workflow 且已有案件，包括從案件清單開啟案件與切換案件後重新進入：自動載入一次，並同步世代基準。
    //  2) 底層資料世代（state.dataGeneration）變動，例如匯入完成或配對提交等後端寫入成功後：
    //     作廢資料快取，面板可見時自動重新抓取目前的資料集，收合時則標記成等展開後再抓。
    //     世代訊號只在資料真的寫入時遞增，一般 action 不會觸發，所以不會對大量資料反覆重讀。
    //  3) 由收合切換為展開，而且收合期間曾發生世代變動：補抓一次，確保展開後看到的是最新資料。
    // 三種觸發都經由 scheduleRefresh 用 microtask 合併，同一同步輪不論來了幾次 notify 或世代遞增，
    // 都只向後端抓一次。從案件清單開啟案件時的 applyLoadedProject，以及 view 已是 workflow 時建立案件，
    // 也都只抓一次。
    Store.subscribe(function (state) {
      // 不在 workflow 或尚未開啟案件時（例如在案件清單或載入中），重置節制旗標，下次進入 workflow 由首次載入的分支重抓一次。
      // 從案件清單呼叫 applyLoadedProject 期間，dataGeneration 會連續遞增但 view 仍是 picker，
      // 所以在這裡略過。建立案件時 view 已是 workflow，連續的變動靠 scheduleRefresh 合併。
      if (state.view !== 'workflow' || !state.project) {
        loadedOnce = false;
        dirty = false;
        lastCollapsed = state.dataPreviewCollapsed;
        return;
      }

      // 第一次進入 workflow，或切換案件後重新進入：同步世代基準並排一次載入。
      // loadedOnce 在這裡立刻設定，不等 flush，讓同一同步輪後續的 notify 直接走世代分支，只更新基準而不重複排程。
      if (!loadedOnce) {
        loadedOnce = true;
        lastDataGeneration = state.dataGeneration;
        lastCollapsed = state.dataPreviewCollapsed;
        scheduleRefresh();
        return;
      }

      // 底層資料世代變動：作廢資料快取並排程重抓，面板可不可見由 flush 當下的狀態決定。
      if (state.dataGeneration !== lastDataGeneration) {
        lastDataGeneration = state.dataGeneration;
        scheduleRefresh();
      }

      // 由收合切換為展開，而且收合期間曾發生世代變動：補抓一次，確保展開後看到的是新資料。
      if (lastCollapsed && !state.dataPreviewCollapsed && dirty) {
        scheduleRefresh();
      }
      lastCollapsed = state.dataPreviewCollapsed;
    });
  }

  function initCompactPreviewMode() {
    if (typeof global.matchMedia !== 'function') { return; }
    compactMediaQuery = global.matchMedia('(max-width: 1360px)');

    function applyCompactState(isCompact) {
      if (isCompact) {
        // 使用者自己收合的面板不改記成系統收合。其他情況記為系統收合，回到寬螢幕時才會自動展開。
        if (!Store.getState().dataPreviewCollapsed) {
          autoCollapsed = true;
          Store.setDataPreviewCollapsed(true);
        }
        return;
      }
      if (autoCollapsed) {
        autoCollapsed = false;
        Store.setDataPreviewCollapsed(false);
      }
    }

    applyCompactState(compactMediaQuery.matches);
    compactMediaQuery.addEventListener('change', function (event) {
      applyCompactState(event.matches);
    });
  }

  function setPreviewCollapsedByUser(collapsed) {
    autoCollapsed = false;
    Store.setDataPreviewCollapsed(collapsed);
  }

  // 寬度上限是視窗寬度扣掉約 420px，留給左欄目錄與中欄內容，但不小於 300px。拖曳的寬度限制在 300px 到這個上限之間。
  function clampPreviewWidth(px) {
    var max = Math.max(RESIZE_MIN, window.innerWidth - 420);
    return Math.min(max, Math.max(RESIZE_MIN, Math.round(px)));
  }

  // 左邊界的拖曳把手：拖曳時調整 inline 樣式的 --data-preview-width。這只影響畫面，不會寫進 state 或送到後端。
  // 面板在右側，所以把手往左拖是加寬。使用 pointer capture，游標移出把手後仍會持續追蹤。
  // 雙擊把手會移除 inline 變數，還原成 CSS 預設的 436px 寬度。
  function initPreviewResize() {
    if (!elAside) { return; }
    elResize = elAside.querySelector('.data-preview__resize');
    if (!elResize) { return; }

    // 讓表格直接收到滑鼠事件，面板只在分隔線範圍內接手主按鍵調寬。
    function onEdge(event) {
      if (Store.getState().dataPreviewCollapsed || event.target.closest('table')) { return false; }
      var edge = elResize.getBoundingClientRect();
      return event.clientX >= Math.round(edge.left) && event.clientX < Math.round(edge.right);
    }

    function markEdge(active) {
      if (elAside.classList.contains('is-over-preview-edge') === active) { return; }
      elAside.classList.toggle('is-over-preview-edge', active);
      if (active) { elAside.title = elResize.title; }
      else { elAside.removeAttribute('title'); }
    }
    elAside.addEventListener('pointermove', function (event) {
      markEdge(onEdge(event));
    });
    elAside.addEventListener('pointerleave', function () {
      markEdge(false);
    });

    Ui.bindWidthDrag(elAside, 'is-resizing-preview', function (event) {
      if (!onEdge(event)) { return; }
      return elAside.getBoundingClientRect().width;
    }, function (startWidth, delta) {
      var next = clampPreviewWidth(startWidth - delta);
      elAside.style.setProperty('--data-preview-width', next + 'px');
    });

    elAside.addEventListener('dblclick', function (event) {
      if (onEdge(event)) { elAside.style.removeProperty('--data-preview-width'); }
    });
  }

  // 按下頁籤或選單裡的資料表。選單裡的項目先由共用選單關閉選單、把焦點交回「其他資料」，才到這裡。
  function onTabsClick(e) {
    var item = e.target.closest('[data-ds]');
    if (item) { selectDataset(item.getAttribute('data-ds')); }
  }

  // 切換目前的資料集：更新頁籤狀態並載入這份資料集，只有使用者操作時才呼叫後端。
  // 未納入原因只屬於 GL(未納入測試)，換到別的資料表再回來時，從「全部」開始。
  function selectDataset(dataset) {
    if (!dataset) { return; }
    if (dataset !== activeDataset) { activeExclusionReason = ''; }
    activeDataset = dataset;
    syncTabs();
    syncFilter();
    refresh();
  }

  // GL(未納入測試) 的未納入原因篩選。下拉選單只建立一次，之後只切換顯示與目前的值。
  function renderFilter() {
    if (!elFilter) { return; }
    var options = '<option value="">全部</option>' + EXCLUSION_REASONS.map(function (reason) {
      return '<option value="' + reason.value + '">' + Ui.esc(reason.label) + '</option>';
    }).join('');
    elFilter.innerHTML =
      '<label class="data-preview__filter-label" for="data-preview-exclusion-reason">' + Ui.esc(EXCLUSION_REASON_FILTER_LABEL) + '</label>' +
      '<select id="data-preview-exclusion-reason">' + options + '</select>';
    var select = elFilter.querySelector('select');
    select.addEventListener('change', function () {
      activeExclusionReason = select.value;
      refresh();
    });
    syncFilter();
  }

  function syncFilter() {
    if (!elFilter) { return; }
    elFilter.hidden = activeDataset !== 'glExcluded';
    var select = elFilter.querySelector('select');
    if (select) { select.value = activeExclusionReason; }
  }

  // 主要資料表是一組頁籤，其餘的放在「其他資料」選單裡。正在看選單裡的資料表時，沒有頁籤是選中的，
  // 「其他資料」畫上和選中頁籤一樣的底線，選單裡那一項加粗。頁籤與選單的外觀與鍵盤都是共用的一套。
  function renderTabs() {
    if (!elTabs) { return; }

    var mainHtml = MAIN_TABS.map(function (t) {
      return '<button type="button" class="data-preview__tab" data-ds="' + t.value + '"' +
        Ui.tabAttributes(t.value === activeDataset) + '>' + Ui.esc(t.label) + '</button>';
    }).join('');

    var moreActive = MORE.some(function (d) { return d.value === activeDataset; });
    var menuHtml = MORE.map(function (d) {
      var active = d.value === activeDataset ? ' is-active' : '';
      return '<button type="button" class="jet-menu__item data-preview__menu-item' + active +
        '" data-ds="' + d.value + '" role="menuitem" tabindex="-1">' + Ui.esc(d.label) + '</button>';
    }).join('');

    var moreHtml =
      '<span class="jet-menu data-preview__more">' +
        '<button type="button" class="jet-menu__toggle data-preview__tab data-preview__tab--more' + (moreActive ? ' is-active' : '') +
          '" data-more-toggle aria-haspopup="menu" aria-controls="data-preview-other-menu" aria-expanded="false">其他資料</button>' +
        '<div class="jet-menu__items data-preview__menu" id="data-preview-other-menu" role="menu" aria-label="其他資料" hidden>' +
          menuHtml + '</div>' +
      '</span>';

    elTabs.innerHTML = '<div class="data-preview__tablist" role="tablist" aria-label="資料預覽資料表">' + mainHtml + '</div>' + moreHtml;
  }

  function syncTabs() {
    if (!elTabs) { return; }
    var tabs = Array.prototype.slice.call(elTabs.querySelectorAll('[role="tab"]'));
    var selected = tabs.filter(function (tab) { return tab.getAttribute('data-ds') === activeDataset; })[0];
    if (selected) {
      Ui.selectTab(selected);
    } else {
      // 正在看選單裡的資料表：頁籤都不選，第一個頁籤留在 Tab 鍵順序裡。
      tabs.forEach(function (tab, index) {
        tab.setAttribute('aria-selected', 'false');
        tab.setAttribute('tabindex', index === 0 ? '0' : '-1');
      });
    }
    elTabs.querySelectorAll('[role="menuitem"]').forEach(function (item) {
      item.classList.toggle('is-active', item.getAttribute('data-ds') === activeDataset);
    });
    var moreActive = MORE.some(function (dataset) { return dataset.value === activeDataset; });
    var toggle = elTabs.querySelector('[data-more-toggle]');
    if (toggle) { toggle.classList.toggle('is-active', moreActive); }
  }

  // 步驟內「資料預覽」按鈕的入口：展開右欄，切到對應的資料集並載入。
  // steps/*.js 用 dataset key 呼叫，主頁籤與「其他資料」合起來涵蓋全部的 key。
  function openDataPreview(dataset) {
    if (!elAside) { return; }
    setPreviewCollapsedByUser(false);
    selectDataset(dataset);
  }

  function previewDatasetLabel(dataset) {
    var direct = MAIN_TABS.find(function (item) { return item.value === dataset; });
    if (direct) { return direct.label; }
    var known = DATASETS.find(function (item) { return item.value === dataset; });
    return known ? known.label : dataset;
  }

  function clearPreviewRequestState() {
    if (!elBody) { return; }
    elBody.removeAttribute('aria-busy');
    elBody.removeAttribute('data-preview-state');
  }

  function renderPreviewLoading(dataset) {
    if (!elBody) { return; }
    elBody.setAttribute('aria-busy', 'true');
    elBody.setAttribute('data-preview-state', 'loading');
    elBody.innerHTML =
      '<div class="data-preview__status" role="status">' +
        '<strong>正在載入「' + Ui.esc(previewDatasetLabel(dataset)) + '」</strong>' +
      '</div>';
    if (elNote) { elNote.innerHTML = ''; }
  }

  // 讀取被取消或被另一項作業擋下時不算失敗。這時用和「正在載入」相同的一般樣式，在原位置寫出原因並附上「重新載入」。
  function renderPreviewError(dataset, error) {
    if (!elBody) { return; }
    clearPreviewRequestState();
    elBody.setAttribute('data-preview-state', 'error');
    var interruption = Ui.readInterruptionText(error);
    var retry = '<button type="button" class="btn btn--ghost btn--tiny" data-action="retry-data-preview" ' +
      'data-dataset="' + Ui.esc(dataset) + '">重新載入</button>';
    elBody.innerHTML = interruption
      ? '<div class="data-preview__status" role="status">' +
          '<strong>' + Ui.esc(interruption) + '</strong>' + retry +
        '</div>'
      : '<div class="data-preview__status data-preview__status--error" role="alert">' +
          '<strong>載入失敗</strong>' +
          '<span>' + Ui.esc(Ui.errorText(error, '無法讀取資料預覽')) + '</span>' + retry +
        '</div>';
    if (elNote) { elNote.innerHTML = ''; }
  }

  // 換頁沒有讀到時，保留上一頁的內容，在下方寫出原因並附上「重新載入」。被取消或被另一項作業擋下時用一般樣式。
  function appendPageReadError(dataset, error) {
    var interruption = Ui.readInterruptionText(error);
    var block = document.createElement('div');
    block.className = interruption ? 'data-preview__status' : 'data-preview__status data-preview__status--error';
    block.setAttribute('role', interruption ? 'status' : 'alert');
    block.innerHTML = '<span>' + Ui.esc(interruption || Ui.errorText(error, '換頁失敗')) + '</span>' +
      '<button type="button" class="btn btn--ghost btn--tiny" data-action="retry-data-preview" data-dataset="' + Ui.esc(dataset) + '">重新載入</button>';
    elBody.appendChild(block);
  }

  // 換頁的回應不再採用、之後也沒有送出新的讀取時，拿掉讀取中的記號，並用目前顯示的那一頁重畫頁碼列，讓換頁鈕恢復可按。
  // 面板收合期間資料更新時會這樣，面板展開時照 dirty 的做法重新讀取。
  // 還沒有顯示任何一頁時，畫面維持「正在載入」，等那次重新讀取。
  function settleDroppedRead(previous) {
    previewBusy = false;
    if (!elBody || !previous) { return; }
    elBody.removeAttribute('aria-busy');
    renderNote(previous.data);
  }

  function refresh(page) {
    var requestedPage = typeof page === 'number' ? page : 1;
    if (!Store.getState().project) {
      loadedOnce = false; // 還沒有案件，等有案件時再由訂閱者自動載入一次
      if (elBody) {
        clearPreviewRequestState();
        elBody.innerHTML = '<p class="data-preview__hint">尚未開啟案件</p>';
      }
      if (elNote) { elNote.innerHTML = ''; }
      return;
    }

    loadedOnce = true; // 立刻設定，避免訂閱者重複進入
    dirty = false;     // 這次已經抓最新的資料，清掉待補抓標記
    var dataset = activeDataset;
    var exclusionReason = dataset === 'glExcluded' ? activeExclusionReason : '';
    var requestState = Store.getState();
    var projectId = requestState.project.projectId;
    var dataGeneration = requestState.dataGeneration;
    var previous = successfulPreview && successfulPreview.dataset === dataset && successfulPreview.exclusionReason === exclusionReason &&
      successfulPreview.projectId === projectId && successfulPreview.dataGeneration === dataGeneration && typeof page === 'number'
      ? successfulPreview : null;
    previewBusy = true;
    retryPage = requestedPage;
    var acceptResponse = previewResponseGuard.issue(function () {
      var latest = Store.getState();
      return latest.view === 'workflow' && !!latest.project &&
        latest.project.projectId === projectId &&
        latest.dataGeneration === dataGeneration &&
        activeDataset === dataset && activeExclusionReason === exclusionReason;
    });
    if (previous) {
      renderPreview(dataset, previous.data);
      elBody.setAttribute('aria-busy', 'true');
    } else {
      activePage = requestedPage;
      successfulPreview = null;
      renderPreviewLoading(dataset);
    }

    // 這是唯讀、可以併行的背景讀取，所以走 runBackground 而不是 run。資料預覽隨世代自動更新的時機，
    // 會落在某個變更型作業的 run 還在 busy 的期間，例如匯入、配對提交或載入案件完成後的 bumpData。
    // 如果走 run，會被 single-flight 靜默略過，畫面停在舊的預覽。後端 query.dataPreview 可以安全併行。
    // 使用者切換頁籤只會在不 busy 時發生，因為作業進行中右欄已被 inert 擋住，所以這條路徑一律不顯示整個介面的遮罩。
    var request = { dataset: dataset, limit: Ui.TABLE_PAGE_SIZE, offset: (requestedPage - 1) * Ui.TABLE_PAGE_SIZE };
    if (exclusionReason) { request.exclusionReason = exclusionReason; }
    Ui.runBackground('載入資料預覽', function () {
      return global.JetApi.queryDataPreview(request).then(function (data) {
        if (acceptResponse()) {
          previewBusy = false;
          activePage = requestedPage;
          // 後端只在第一頁計算總列數與概況統計，所以換頁時沿用同一資料集、同一種未納入原因第一頁的數字。
          if (previous && data && data.totalCount == null) {
            data = Object.assign({}, data, { totalCount: previous.data.totalCount, stats: previous.data.stats });
          }
          successfulPreview = { dataset: dataset, exclusionReason: exclusionReason, projectId: projectId, dataGeneration: dataGeneration, data: data };
          renderPreview(dataset, data);
          elBody.scrollTop = 0;
        } else if (acceptResponse.isLatest()) {
          settleDroppedRead(previous);
        }
      }).catch(function (error) {
        // 跨案件或跨世代的舊請求失敗時直接忽略，以免錯誤出現在目前案件的訊息裡。只有目前有效的請求失敗時，才交給 runBackground 顯示。
        if (acceptResponse()) {
          previewBusy = false;
          if (previous) {
            renderPreview(dataset, previous.data);
            appendPageReadError(dataset, error);
          } else { renderPreviewError(dataset, error); }
          throw error;
        }
        if (acceptResponse.isLatest()) { settleDroppedRead(previous); }
      });
    });
  }

  function renderPreview(dataset, data) {
    if (!elBody) { return; }
    clearPreviewRequestState();

    var columns = (data && data.columns) || [];
    var rows = (data && data.rows) || [];

    if (!data || data.totalCount === 0) {
      elBody.innerHTML = '<p class="data-preview__hint">' + Ui.esc(emptyHint(dataset)) + '</p>';
      renderNote(data);
      return;
    }

    // 欄名與對齊讀回應的 columnDetails（和 columns 同順序）：只有金額欄靠右，項次、科目編號這類看起來像數字的文字照樣靠左。
    // 不逐格猜哪一欄是數字，換頁時對齊也不會跟著變。沒有欄位型別的資料集全部靠左。
    var details = Array.isArray(data.columnDetails) ? data.columnDetails : null;
    var numeric = columns.map(function (c, i) { return !!(details && details[i] && details[i].valueType === 'amount'); });

    // 每一欄以後端的欄位鍵識別，使用者調整過的欄寬在翻頁與換資料表再回來時照樣套用（見 Ui.bindColumnResize）。
    var head = '<tr>' + columns.map(function (c, i) {
      var label = details ? (details[i] && details[i].label) || c : COLUMN_LABELS[c] || c;
      return '<th' + (numeric[i] ? ' class="num"' : '') + ' data-column-key="' + Ui.esc(c) + '">' + Ui.esc(label) + '</th>';
    }).join('') + '</tr>';

    var body = rows.map(function (row) {
      return '<tr>' + row.map(function (cell, i) {
        var shown = displayCell(dataset, columns[i], cell, details && details[i]);
        if (shown === null || shown === undefined) {
          return '<td class="is-null' + (numeric[i] ? ' num' : '') + '">—</td>';
        }
        return '<td' + (numeric[i] ? ' class="num"' : '') + '>' + Ui.esc(shown) + '</td>';
      }).join('') + '</tr>';
    }).join('');

    elBody.innerHTML =
      '<span class="data-preview__gutter" aria-hidden="true"></span>' +
      '<table class="data-preview__table"><thead>' + head + '</thead><tbody>' + body + '</tbody></table>';
    Ui.bindColumnResize(elBody.querySelector('table'));

    renderNote(data);
  }

  // 底部註記顯示實際列數與欄數。GL 有概況統計時會另補一列，方便進階篩選前掌握數值與日期區間。
  function renderNote(data) {
    if (!elNote) { return; }
    if (!data) { elNote.innerHTML = ''; return; }

    var total = Ui.countText(data.totalCount || 0);
    var cols = (data.columns && data.columns.length) || 0;
    // GL 與 TB 的分錄、科目用「筆」，來源檔與其他清單用「列」。
    var unit = ENTRY_DATASETS.indexOf(activeDataset) >= 0 ? ' 筆' : ' 列';
    var count = '共 ' + total + unit + '，全 ' + Ui.countText(cols) + ' 欄';

    // stats 的形狀依資料集而異，由後端決定：GL 回金額、日期與傳票概況，
    // GL(未納入測試) 回五種未納入原因各自的筆數，只看一種原因時仍是全部未納入測試分錄的筆數。
    // 畫面只顯示後端給的欄位，不跨資料集猜欄位，也不在畫面上相加或相減。
    var statsHtml = '';
    if (data.stats && data.stats.postingStatusCount != null) {
      statsHtml = statsRowHtml(EXCLUSION_REASONS.map(function (reason) {
        var value = data.stats[reason.countKey];
        return reason.label + ' ' + (value == null ? '—' : Ui.countText(value)) + ' 筆';
      }));
    } else if (data.stats) {
      var parts = ['金額（絕對值）' + previewMoney(data.stats.amountAbsMin) +
        ' ～ ' + previewMoney(data.stats.amountAbsMax)];
      if (data.stats.glDateMin) {
        parts.push('總帳日期 ' + data.stats.glDateMin + ' ～ ' + data.stats.glDateMax);
      }
      parts.push('傳票 ' + Ui.countText(data.stats.voucherCount) + ' 張');
      statsHtml = statsRowHtml(parts);
    }

    elNote.innerHTML =
      Ui.pageControlsHtml(activePage, data.totalCount, { busy: previewBusy }) + statsHtml +
      '<div class="data-preview__note-row">' +
        '<span class="data-preview__count">' + Ui.esc(count) + '</span>' +
      '</div>';
    elNote.querySelector('[data-page-previous]').addEventListener('click', function () { refresh(Math.max(1, activePage - 1)); });
    elNote.querySelector('[data-page-next]').addEventListener('click', function () { refresh(activePage + 1); });
  }

  // 統計列的每一項包成一段，「｜」接在前一項後面。欄窄時整項移到下一行，
  // 名稱、金額與日期不從中間斷開（見 app.css 的 .data-preview__stat）。
  function statsRowHtml(parts) {
    return '<div class="data-preview__stats">' + parts.map(function (part, index) {
      return '<span class="data-preview__stat">' + Ui.esc(index < parts.length - 1 ? part + ' ｜' : part) + '</span>';
    }).join(' ') + '</div>';
  }

  function emptyHint(dataset) {
    switch (dataset) {
      case 'glExcluded':
        if (activeExclusionReason) {
          return 'GL(未納入測試) 沒有「' + EXCLUSION_REASON_LABELS[activeExclusionReason] + '」的分錄';
        }
        return 'GL(未納入測試) 沒有分錄';
      case 'pbcGl': return '尚未匯入 PBC-GL';
      case 'pbcTb': return '尚未匯入 PBC-TB';
      case 'gl': return '尚未確認 GL 欄位配對';
      case 'tb': return '尚未確認 TB 欄位配對';
      case 'accountMapping': return '尚未儲存科目配對';
      case 'authorizedPreparer': return '尚未匯入授權編製人員清單';
      case 'calendar': return '尚未上傳國定假日清單與補班日清單';
      default: return '沒有資料';
    }
  }

  Ui.initDataPreview = initDataPreview;
  Ui.openDataPreview = openDataPreview;
})(window);
