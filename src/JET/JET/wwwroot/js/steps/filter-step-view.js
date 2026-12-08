/*
  第五步：進階條件篩選的檢視狀態與資料世代。
  管理純檢視狀態（頁籤、摺疊、選取中的條件）、重繪動態用的識別、篩選範圍與欄位錯誤提示，
  並在案件、已儲存的情境清單、資料或結果版本改變時重新對齊檢視狀態。這些狀態只放在畫面上，不寫進草稿，也不送往後端。
  第五步分成五個檔案，說明見 filter-step.js 開頭。各檔把自己的函式掛在 JetUi.FilterStep，其他檔案透過它呼叫。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;
  // 第五步五個檔案共用的函式與檢視狀態，各檔在結尾把自己的函式掛上去。
  var FilterStep = Ui.FilterStep = Ui.FilterStep || {};
  // 其他檔案定義的函式，呼叫時才到 FilterStep 取用，所以和載入順序無關。
  function forward(name) { return function () { return FilterStep[name].apply(null, arguments); }; }
  var ruleValueControl = forward('ruleValueControl');
  var ensureScenarioPreview = forward('ensureScenarioPreview');
  var ensureHighRiskSummaryContent = forward('ensureHighRiskSummaryContent');

  FilterStep.selectedRule = null;

  var categoryPickerViews = new WeakMap();

  function categoryPickerView(rule, key) {
    if (!categoryPickerViews.has(rule)) { categoryPickerViews.set(rule, {}); }
    var views = categoryPickerViews.get(rule);
    if (!views[key]) { views[key] = { search: '', collapsed: {} }; }
    return views[key];
  }

  // 給 app.js 的 JetMotion 用的識別。同一個條件或條件組物件在每次重繪時都用同一個 data-motion-key，
  // 讓加入的條件長出來、移除與清除的條件收起來。這些識別只放在畫面上，不寫進草稿，也不送出。
  // 還沒有條件組時畫出的空白第 1 組，和之後真正建立的第 1 組是同一塊，所以建組時會接手它的識別。
  var motionKeys = new WeakMap();

  var motionSerial = 0;

  var EMPTY_FIRST_GROUP = {};

  function motionKey(object, prefix) {
    if (!motionKeys.has(object)) { motionSerial += 1; motionKeys.set(object, prefix + '-' + motionSerial); }
    return motionKeys.get(object);
  }

  function groupMotionKey(group) {
    return motionKey(group || EMPTY_FIRST_GROUP, 'set');
  }

  // 換掉的物件仍是畫面上同一個東西時（清除條件組、換條件的對象），新的物件接手舊的識別。
  function keepMotionKey(previous, next) {
    if (previous && next && motionKeys.has(previous)) { motionKeys.set(next, motionKeys.get(previous)); }
  }

  // 頁籤底下的窗格在原地切換，切換時不會閃爍。新的窗格從舊窗格的高度平順變成自己的高度，舊的那一份疊在底下淡出，
  // 下面的內容跟著移動。裡面原本就打開的展開區，不會因為窗格重新出現而再長一次（app.js 的 JetMotion.swap）。
  // chosen 挑出要顯示的窗格，fill 在窗格顯示之後、量高度之前補上還沒畫的內容。
  function showOnly(panes, chosen, fill) {
    var list = Array.prototype.slice.call(panes).filter(Boolean);
    var to = list.filter(chosen)[0] || null;
    var from = list.filter(function (pane) { return pane !== to && !pane.hidden; })[0] || null;
    list.forEach(function (pane) { if (pane !== to && pane !== from) { pane.hidden = true; } });
    if (to && global.JetMotion && global.JetMotion.swap) { global.JetMotion.swap(from, to, fill); return; }
    if (from) { from.hidden = true; }
    if (to) { to.hidden = false; }
    if (fill) { fill(); }
  }

  // focusValue 為真時，起訖或門檻留空的條件會把焦點直接移到要填的值。
  // 加入的條件正由標籤帶過去時，中欄會跟著標籤平順捲到這一列（app.js 的 JetMotion），所以這裡不直接跳過去，移動焦點時也不捲動。
  function revealAddedRule(rule, focusValue) {
    FilterStep.selectedRule = rule;
    global.JetFocus.defer(function () {
      var draft = Store.getState().filter.draft;
      var gi = draft.groups.findIndex(function (group) { return group.conditions.indexOf(rule) >= 0; });
      if (gi < 0) { return null; }
      var ri = draft.groups[gi].conditions.indexOf(rule);
      var row = document.querySelector('.filter-workspace .rule-row[data-gi="' + gi + '"][data-ri="' + ri + '"]');
      if (!row || !row.getClientRects().length) { return null; }
      var carried = !!(global.JetMotion && global.JetMotion.carries && global.JetMotion.carries(row));
      if (!carried) { row.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' }); }
      var value = focusValue ? ruleValueControl(gi, [ri]) : null;
      var control = value || Array.from(row.querySelectorAll('.rule-row__controls input:not([disabled]), .rule-row__controls select:not([disabled]), .rule-row__controls textarea:not([disabled]), .rule-row__controls button:not([disabled])'))
        .find(function (control) { return control.getClientRects().length > 0; });
      if (carried && control) {
        global.JetFocus.move(control, { preventScroll: true });
        return null;
      }
      return control;
    });
  }

  var POPULATION_SCOPE_AUDIT = 'auditPeriod';
  var POPULATION_SCOPE_DEFINITION = '總帳日期在查核期間內、過帳狀態符合設定的分錄列入 GL，其餘列入 GL(未納入測試)';

  function selectedPopulationScope() {
    return POPULATION_SCOPE_AUDIT;
  }

  // 已儲存的情境有可用版本時，回傳那個版本的範圍，否則回傳 null。是否可用由 Ui.currentFilterResultRef 判斷。
  function committedPopulationScope(state) {
    return Ui.currentFilterResultRef(state) ? POPULATION_SCOPE_AUDIT : null;
  }

  /* ---- 欄位驗證提示 -------------
     錯誤訊息直接顯示在欄位旁，使用者不必到可收合的訊息欄另外找。提示同時用紅框和紅字，不只靠顏色區分。
     這裡只負責呈現，在欄位加上紅框，並在欄位所在的 form__row 下方插入一行紅字，驗證結果以後端為準。
     整個前端只有第五步用到，所以放在本檔。 */

  // 在欄位上加紅框，並在欄位所在的 form__row 下方顯示一行訊息。省略 message 時沿用原本的文字。
  function setFieldError(input, message) {
    if (!input) { return; }
    input.classList.add('form__input--error');
    input.setAttribute('aria-invalid', 'true');
    var row = input.parentNode;
    if (!row) { return; }
    // 正在收起的舊訊息不沿用。新的一行訊息從欄位下方長出來，清掉時收回去，出現與消失都有動態。
    var err = row.querySelector('.field-error:not([data-motion-folding])');
    if (!err) {
      err = document.createElement('span');
      err.className = 'field-error';
      err.setAttribute('role', 'alert');
      if (message != null) { err.textContent = message; }
      row.appendChild(err);
      if (global.JetMotion && typeof global.JetMotion.enter === 'function') { global.JetMotion.enter(err); }
      return;
    }
    if (message != null) { err.textContent = message; }
  }

  // 清掉欄位的錯誤狀態，包括紅框與訊息。使用者一修正欄位就呼叫，避免錯誤提示一直掛著。訊息會先收回欄位下方再移除。
  function clearFieldError(input) {
    if (!input) { return; }
    input.classList.remove('form__input--error');
    input.removeAttribute('aria-invalid');
    var row = input.parentNode;
    var err = row ? row.querySelector('.field-error:not([data-motion-folding])') : null;
    if (!err) { return; }
    var drop = function () { if (err.parentNode) { err.parentNode.removeChild(err); } };
    if (global.JetMotion && typeof global.JetMotion.fold === 'function') { global.JetMotion.fold(err, drop); } else { drop(); }
  }

  /* ============================================================================
     檢視狀態只存在模組內，不會寫入 draft，也不會送到後端。
     草稿每次有結構變更都會經過 setFilterDraft，再由 bump 全部重繪。如果展開狀態只存在 DOM，使用者每加一條
     條件，挑選區就會收回，已儲存情境詳情也會收合，並丟掉已載入的預覽，每改一次都要重新打開。所以把這些
     純檢視狀態放在重繪之外。放在模組層而不放進 Store，是比照匯入精靈「模組區域狀態」的慣例
     （見 state.js 的 touch() 註解），Store 不需要知道單一步驟的展開細節。生命週期由本模組在每次
     render 時用 syncViewState 自行對齊。
       openScenarios：已儲存情境詳情的展開狀態對照表（以 index 對應 true）。
       scenarioPreviews：已儲存情境命中預覽的快取（以 index 對應第一頁傳票與符合的傳票數、分錄筆數），
                         只有在已儲存版本可用時才快取。草稿編輯不會影響已儲存情境的命中（已儲存的定義只在 commit 時變更），
                         因此跨草稿編輯保留快取是安全的。
       highRiskSummaryOpen 與 highRiskSummaryData：高風險條件彙總的展開狀態，以及情境摘要（highRiskSummaryScenarios）快取。
       renamingIndex、renameDraft 與 renameNotice：正在就地改名稱與動機的情境位置、欄位裡打到一半的內容，以及儲存失敗的原因。
                      放在這裡，重畫時才不會丟掉打到一半的內容。已儲存的情境清單被替換時收起。
       cleanDraftKey：換成目前這份草稿後第一次畫好時的內容。之後內容不同才算有尚未儲存的修改。
                      換草稿時清成 null，下一次 bind 在自動名稱與卡片身分收斂後補記。
       ruleErrors：後端回報且對應得到條件列的錯誤，每一則記錄是哪一條條件、原因，以及那條條件送出時的內容。
       saveNotice：儲存按鈕上方提示框目前顯示的提示，沒有時為 null。
                   這兩項會跟著草稿走，換成另一份草稿就清掉。畫到畫面上與各自收起的時機見 filter-step.js。
     重置時機（依影響範圍由大到小分為四種訊號）：
       1. 案件切換或同案重新載入（project 參照改變）：全部重置。
       2. 已儲存的情境清單被替換（savedScenarios 參照改變，發生在 commit 成功、移除情境、開啟案件時還原或 resetWorkflow 時）：
          重置詳情與彙總，因為 index 對應與命中結果都可能已經改變。
       3. 已儲存結果的 resultRef 換版（revision 或 scope 改變）：只作廢資料快取，保留展開狀態。
       4. 底層資料世代變動（GL、科目配對、授權編製人員清單與行事曆的匯入狀態，已確認的 GL 欄位配對與科目分類，以及後端回報命中失效的次數）：
          只作廢資料快取。已儲存的定義沒有變，展開狀態也保留，但命中是用舊資料算的，所以由 restore 就地重新讀取。
          哪些上游修改會讓命中失效由後端回應的失效清單決定，TB 與 GL 的處理方式相同，
          前端收到後遞增 filterResultGeneration，就會觸發這個訊號。
     ============================================================================ */
  function freshViewState() {
    return {
      workspacePane: 'filter',
      conditionSource: 'common',
      lastSavedName: null,
      savedDraftKey: null,
      disclosures: {},
      highRiskSummaryView: 'scenarios',
      openScenarios: {},
      scenarioPreviews: {},
      highRiskSummaryOpen: false,
      highRiskSummaryData: null,
      pendingRemovalIndex: null,
      renamingIndex: null,
      renameDraft: null,
      renameNotice: null,
      cleanDraftKey: null,
      ruleErrors: [],
      saveNotice: null
    };
  }

  FilterStep.viewState = freshViewState();

  // 第五步目前顯示在畫面上的那一塊，由 render 記下。中央面板每次重畫都會換一塊新的，所以等後端回應後才要改畫面的程式
  // 一律從這裡取，因為送出當時的那一塊可能已經不在畫面上。
  FilterStep.shownContainer = null;

  var viewProjectKey = null;

  var viewProjectRef = null;

  var viewSavedRef = null;

  var viewDraftRef = null;

  var viewDataGen = null;

  var viewResultKey = null;

  var draftResponseGuard = Ui.createLatestResponseGuard();

  var highRiskSummaryResponseGuard = Ui.createLatestResponseGuard();

  var scenarioResponseGuards = {};

  function scenarioResponseGuard(index) {
    if (!scenarioResponseGuards[index]) {
      scenarioResponseGuards[index] = Ui.createLatestResponseGuard();
    }
    return scenarioResponseGuards[index];
  }

  function invalidateScenarioResponseGuards() {
    Object.keys(scenarioResponseGuards).forEach(function (key) {
      scenarioResponseGuards[key].invalidate();
    });
    scenarioResponseGuards = {};
  }

  // 底層資料世代追蹤 GL、科目配對、授權編製人員清單與行事曆的匯入狀態，已確認的 GL 欄位配對與科目分類，再加上後端回報命中失效的次數。
  // 上游修改（包括 TB）要不要作廢命中，由後端回應的失效清單決定，前端不自己判斷。草稿編輯完全不會動到這些參照。
  function dataGeneration(state) {
    var imp = state.importState;
    // filterResultGeneration 在後端回報篩選命中失效時遞增，例如修改準備日之後。
    return [imp.gl, imp.accountMapping, imp.authorizedPreparer, imp.calendar,
      state.mapping.gl.committed, state.accountCategory, state.filterResultGeneration];
  }

  function resultKey(state) {
    var resultRef = state.filterResultRef;
    return resultRef && resultRef.revision
      ? resultRef.revision + '|' + (resultRef.populationScope || '')
      : '';
  }

  function sameGeneration(a, b) {
    if (!a || !b || a.length !== b.length) { return false; }
    for (var i = 0; i < a.length; i++) {
      if (a[i] !== b[i]) { return false; }
    }
    return true;
  }

  function syncViewState(state) {
    var key = state.project ? state.project.projectId : null;
    var gen = dataGeneration(state);
    if (key !== viewProjectKey || state.project !== viewProjectRef) {
      draftResponseGuard.invalidate();
      invalidateScenarioResponseGuards();
      highRiskSummaryResponseGuard.invalidate();
      viewProjectKey = key;
      viewProjectRef = state.project;
      FilterStep.selectedRule = null;
      viewSavedRef = state.filter.savedScenarios;
      viewDraftRef = state.filter.draft;
      viewDataGen = gen;
      viewResultKey = resultKey(state);
      FilterStep.viewState = freshViewState();
      return;
    }
    // 換成另一份草稿後，等下一次畫好再記下它沒有修改時的內容。
    if (state.filter.draft !== viewDraftRef) {
      viewDraftRef = state.filter.draft;
      FilterStep.viewState.cleanDraftKey = null;
      // 條件列的錯誤與儲存鈕上方的提示都屬於上一份草稿，所以一併清掉。
      FilterStep.viewState.ruleErrors = [];
      FilterStep.viewState.saveNotice = null;
    }
    if (state.filter.savedScenarios !== viewSavedRef) {
      invalidateScenarioResponseGuards();
      highRiskSummaryResponseGuard.invalidate();
      viewSavedRef = state.filter.savedScenarios;
      FilterStep.viewState.openScenarios = {};
      FilterStep.viewState.scenarioPreviews = {};
      FilterStep.viewState.highRiskSummaryOpen = false;
      FilterStep.viewState.highRiskSummaryData = null;
      FilterStep.viewState.pendingRemovalIndex = null;
      closeScenarioRename();
      // 儲存情境 A 之後的「已儲存」提示，只在 A 仍是已儲存情境時顯示。上游修改清掉情境，或 A 被刪除後，這個提示就收起。
      if (FilterStep.viewState.lastSavedName && !state.filter.savedScenarios.some(function (scenario) { return scenario.name === FilterStep.viewState.lastSavedName; })) {
        FilterStep.viewState.lastSavedName = null;
      }
    }
    var nextResultKey = resultKey(state);
    if (nextResultKey !== viewResultKey) {
      invalidateScenarioResponseGuards();
      highRiskSummaryResponseGuard.invalidate();
      viewResultKey = nextResultKey;
      FilterStep.viewState.scenarioPreviews = {};
      FilterStep.viewState.highRiskSummaryData = null;
    }
    if (!sameGeneration(gen, viewDataGen)) {
      invalidateScenarioResponseGuards();
      highRiskSummaryResponseGuard.invalidate();
      viewDataGen = gen;
      FilterStep.viewState.scenarioPreviews = {};
      FilterStep.viewState.highRiskSummaryData = null;
    }
  }

  function closeScenarioRename() {
    FilterStep.viewState.renamingIndex = null;
    FilterStep.viewState.renameDraft = null;
    FilterStep.viewState.renameNotice = null;
  }

  // 只改情境名稱與動機時，清單與版本識別換新，但每個情境的條件和命中都沒有變，所以不走上面「清單被替換」的重置。
  // 展開的情境與高風險條件彙總維持打開。沒有改名的情境，版本和已經讀到的傳票都還有效，所以原樣留著，
  // 只把它認定「還是目前這一份」的清單與版本換成新的，之後換頁與展開分錄照樣可以用。
  // 改名的那個情境版本換了，它的快取清掉，重畫後依新版本讀回存好的結果。高風險條件彙總印著情境名稱，也重新讀取。這些都不重新計算。
  function keepScenarioViewsAfterRename(nextSaved, nextResultRef, renamedIndex) {
    var previews = FilterStep.viewState.scenarioPreviews, kept = {};
    Object.keys(previews).forEach(function (key) {
      var preview = previews[key];
      if (Number(key) === renamedIndex || !preview || !preview.__binding) { return; }
      preview.__binding.savedRef = nextSaved;
      preview.__binding.resultRef = nextSaved.length ? nextResultRef || null : null;
      kept[key] = preview;
    });
    Object.keys(scenarioResponseGuards).forEach(function (key) {
      if (kept[key]) { return; }
      scenarioResponseGuards[key].invalidate();
      delete scenarioResponseGuards[key];
    });
    highRiskSummaryResponseGuard.invalidate();
    viewSavedRef = nextSaved;
    viewResultKey = resultKey({ filterResultRef: nextSaved.length ? nextResultRef || null : null });
    FilterStep.viewState.scenarioPreviews = kept;
    FilterStep.viewState.highRiskSummaryData = null;
    FilterStep.viewState.pendingRemovalIndex = null;
    closeScenarioRename();
  }

  // 回傳一組條件還缺哪些前置條件，沒有缺項時是空字串。判斷與句子都寫在 ui-core.js 的規則需求表，這份表逐項對應後端，驗證以後端為準。
  // 欄位條件的欄位與常用查法、常用篩選條件的卡片、預篩選分頁與條件卡片都讀這個函式。第五步不能使用 GL 沒有配對的欄位。
  function requirementNote(rules) {
    return Ui.ruleRequirementNote(Store.getState(), rules);
  }

  // 回傳一條條件本身還缺什麼，不含子條件，因為子條件在畫面上各有自己的卡片。
  function ownRequirementNote(rule) {
    return Ui.ruleRequirementNote(Store.getState(), [rule], true);
  }

  // 要拿掉的條件先輕微快速地晃一下再收起來（app.js 的 JetMotion.removing）。
  // 移除鈕在條件列裡時，由 app.js 的 REMOVAL_SOURCES 處理。按鈕不在要拿掉的條件裡時（例如再按一次常用篩選條件的卡片），由這裡指出要拿掉哪幾條。
  function announceRemoval(rules) {
    if (!rules.length || !global.JetMotion || typeof global.JetMotion.removing !== 'function') { return; }
    global.JetMotion.removing({ keys: rules.map(function (rule) { return motionKey(rule, 'rule'); }) });
  }

  // 清空整個條件組合（取消編輯、新增情境）時，組合裡要拿掉的條件組與條件同樣先晃一下再收起。
  function announceClearedComposition() {
    if (!global.JetMotion || typeof global.JetMotion.removing !== 'function') { return; }
    global.JetMotion.removing({ within: ['filter-panel'], only: '.scenario-set, .rule-row' });
  }

  // 晚一點才讀回來的內容（例如打開已儲存情境後才載入的傳票），整塊從原本的高度平順變成新的高度，
  // 避免讀回來的那一刻突然撐開。element 要有 data-motion-key，app.js 的 JetMotion 才認得是同一塊。
  function fillSmoothly(element, fill) {
    if (element && global.JetMotion && typeof global.JetMotion.morph === 'function' && element.hasAttribute('data-motion-key')) {
      global.JetMotion.morph(element, fill);
      return;
    }
    fill();
  }

  // 動態被系統設定關掉時（減少動態、高對比佈景），捲動也直接到位。
  function smoothScroll() {
    return !!global.JetMotion && typeof global.JetMotion.allowed === 'function' && global.JetMotion.allowed() ? 'smooth' : 'auto';
  }

  function populationScopeHtml(state) {
    var committed = committedPopulationScope(state);
    var savedCount = state.filter.savedScenarios.length;
    var needsResave = savedCount > 0 && !committed;
    var statusClass = needsResave
      ? 'population-scope__status population-scope__status--pending'
      : 'population-scope__status';
    // 狀態條只在有已儲存情境、卻還沒有可用的已儲存版本時顯示，內容是逐筆列出的原因和重新檢查的按鈕。


    return (
      '<section class="population-scope" aria-labelledby="population-scope-heading">' +
        '<div class="population-scope__head">' +
          '<div>' +
            // GL 的定義放在標題的滑鼠提示裡，常駐文字只有狀態與下一步。
            '<h3 class="population-scope__title" id="population-scope-heading" title="' + Ui.esc(POPULATION_SCOPE_DEFINITION) + '">GL：查核期間內的分錄</h3>' +
          '</div>' +
        '</div>' +
        '<div class="' + statusClass + '"' + (needsResave ? '' : ' hidden') + '>' +
          (needsResave
            ? Ui.filterScenarioProblemsHtml(state) +
              '<button type="button" class="btn btn--ghost btn--tiny" data-action="resave-scenarios">' +
                '重新檢查並儲存情境</button>'
            : '') +
        '</div>' +
      '</section>'
    );
  }

  // 第五步的三組頁籤（工作區、條件來源、彙總檢視）都用共用的頁籤寫法（Ui.tabAttributes），選中的寫 aria-selected。
  function paneButton(key, label) {
    return '<button type="button" data-filter-pane-select="' + key + '"' +
      Ui.tabAttributes(FilterStep.viewState.workspacePane === key, 'filter-pane-' + key, 'filter-tab-' + key) + '>' + Ui.esc(label) + '</button>';
  }

  // bump 全部重繪後，回填已展開的延遲載入面板內容。hidden 狀態與按鈕文字已在產生 HTML 時還原，這裡只補上內容。
  // 已儲存情境詳情與彙總優先用 viewState 快取回填，沒有快取才重新讀取，見 ensureScenarioPreview 與 ensureHighRiskSummaryContent。
  function restoreViewState(container) {
    var draftPreview = Store.getState().filter.preview;
    if (draftPreview && draftPreview.voucherPage) {
      // 條件改了、換了案件或重新預覽之後，Store 裡的預覽就不是這一份。
      Ui.FilterVouchers.mount(container.querySelector('[data-bind="preview-pane-body"] .filter-voucher-host'), draftPreview,
        function () { return Store.getState().filter.preview === draftPreview; });
    }
    if (FilterStep.viewState.workspacePane === 'saved') { restoreSavedViews(container); }
  }

  function restoreSavedViews(container) {
    Object.keys(FilterStep.viewState.openScenarios).forEach(function (k) {
      if (FilterStep.viewState.openScenarios[k]) { ensureScenarioPreview(container, Number(k)); }
    });
    if (FilterStep.viewState.highRiskSummaryOpen) { ensureHighRiskSummaryContent(container); }
  }

  // 移除或取消移除情境後，焦點回到看得見的情境標題按鈕，不停在已收起的操作選單上。原本那一列消失後，焦點移到同一位置的下一列，
  // 移除的是最後一列時就回到前一列。清單清空時回到清單標題，避免焦點落回 document body。
  function restoreScenarioRemovalFocus(container, index) {
    function target() {
      var current = document.querySelector('.filter-workspace') || container;
      var buttons = Array.prototype.slice.call(current.querySelectorAll(
        '[data-action="toggle-scenario"]'));
      if (buttons.length > 0) { return buttons[Math.min(index, buttons.length - 1)]; }
      return current.querySelector('[data-bind="saved-scenarios-title"]');
    }

    if (global.JetFocus) {
      global.JetFocus.defer(target);
    } else {
      global.setTimeout(function () {
        var element = target();
        if (element) { element.focus(); }
      }, 0);
    }
  }

  // 頁籤與摺疊區的檢視狀態。
  function bindWorkspacePanes(container) {
    container.querySelectorAll('[data-filter-pane-select]').forEach(function (button) {
      button.addEventListener('click', function () {
        FilterStep.viewState.workspacePane = button.dataset.filterPaneSelect;
        Ui.selectTab(button);
        showOnly(container.querySelectorAll('[data-filter-pane]'), function (pane) { return pane.dataset.filterPane === FilterStep.viewState.workspacePane; },
          function () { if (FilterStep.viewState.workspacePane === 'saved') { restoreSavedViews(container); } });
      });
    });
    container.querySelectorAll('[data-condition-source]').forEach(function (button) {
      button.addEventListener('click', function () {
        FilterStep.viewState.conditionSource = button.dataset.conditionSource;
        showOnly(container.querySelectorAll('[data-condition-pane]'), function (pane) { return pane.dataset.conditionPane === FilterStep.viewState.conditionSource; });
        Ui.selectTab(button);
      });
    });
    container.querySelectorAll('[data-filter-disclosure]').forEach(function (details) {
      details.addEventListener('toggle', function () { FilterStep.viewState.disclosures[details.dataset.filterDisclosure] = details.open; });
    });
  }

  // 掛到共用的 FilterStep，供其他檔案與測試取用。
  FilterStep.categoryPickerViews = categoryPickerViews;
  FilterStep.categoryPickerView = categoryPickerView;
  FilterStep.motionKeys = motionKeys;
  FilterStep.EMPTY_FIRST_GROUP = EMPTY_FIRST_GROUP;
  FilterStep.motionKey = motionKey;
  FilterStep.groupMotionKey = groupMotionKey;
  FilterStep.keepMotionKey = keepMotionKey;
  FilterStep.showOnly = showOnly;
  FilterStep.revealAddedRule = revealAddedRule;
  FilterStep.POPULATION_SCOPE_AUDIT = POPULATION_SCOPE_AUDIT;
  FilterStep.selectedPopulationScope = selectedPopulationScope;
  FilterStep.committedPopulationScope = committedPopulationScope;
  FilterStep.setFieldError = setFieldError;
  FilterStep.clearFieldError = clearFieldError;
  FilterStep.freshViewState = freshViewState;
  FilterStep.draftResponseGuard = draftResponseGuard;
  FilterStep.highRiskSummaryResponseGuard = highRiskSummaryResponseGuard;
  FilterStep.scenarioResponseGuard = scenarioResponseGuard;
  FilterStep.invalidateScenarioResponseGuards = invalidateScenarioResponseGuards;
  FilterStep.dataGeneration = dataGeneration;
  FilterStep.resultKey = resultKey;
  FilterStep.sameGeneration = sameGeneration;
  FilterStep.syncViewState = syncViewState;
  FilterStep.closeScenarioRename = closeScenarioRename;
  FilterStep.keepScenarioViewsAfterRename = keepScenarioViewsAfterRename;
  FilterStep.requirementNote = requirementNote;
  FilterStep.ownRequirementNote = ownRequirementNote;
  FilterStep.announceRemoval = announceRemoval;
  FilterStep.announceClearedComposition = announceClearedComposition;
  FilterStep.fillSmoothly = fillSmoothly;
  FilterStep.smoothScroll = smoothScroll;
  FilterStep.populationScopeHtml = populationScopeHtml;
  FilterStep.paneButton = paneButton;
  FilterStep.restoreViewState = restoreViewState;
  FilterStep.restoreSavedViews = restoreSavedViews;
  FilterStep.restoreScenarioRemovalFocus = restoreScenarioRemovalFocus;
  FilterStep.bindWorkspacePanes = bindWorkspacePanes;
})(window);
