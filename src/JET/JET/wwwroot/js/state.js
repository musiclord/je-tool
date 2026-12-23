/*
  Frontend UI state boundary.
  Keep transient view state here; do not store GL/TB row populations.
*/
(function (global) {
  'use strict';

  // 流程階段定義只在前端用於導覽與畫面呈現，後端不依賴這份定義。
  // 流程共六步。validation 先確認 GL 可以使用，選用的 prescreen 和它同在「資料驗證與測試」這一步，
  // 但進入進階條件篩選之前不必先做 prescreen。
  var STEPS = [
    { id: 'create', label: '建立案件' },
    { id: 'import', label: '匯入資料' },
    { id: 'mapping', label: '欄位配對' },
    { id: 'validate', label: '資料驗證與測試' },
    { id: 'filter', label: '進階條件篩選' },
    { id: 'export', label: '匯出底稿' }
  ];

  // 這裡只保存輕量的畫面狀態，不可以存放完整的 GL 或 TB 資料列。
  var state = {
    view: 'picker',            // 'picker' | 'workflow'
    currentStepIndex: 0,
    bridgeReady: false,
    devToolsEnabled: false,    // 由 system.ping 回報。Release 組建是 false，開發面板會隱藏
    // system.whoAmI 回報的目前使用者身分 { principal, shortName }，只用來顯示右上角的身分徽章。
    // 它只靠 notify 更新畫面，不呼叫 bump，也不會儲存。resetWorkflow 不清除它，送往後端的 payload 也不包含它。
    currentUser: null,
    caseId: null,
    caseClient: null,
    accountMappingGeneration: 0, // 後端清除科目配對時，連尚未儲存的編輯草稿一併作廢。
    messages: [],
    messagesPanelOpen: false,  // 「狀態與訊息」預設收合，左欄底部只留「訊息」那一列
    messagesUnseen: 0,         // 收合期間新增的訊息數（展開時與離開案件時歸零）
    stepFlowCollapsed: false,  // 文件流的目前步驟是否被手動收合。只用於畫面，不儲存也不送到後端
    dataPreviewCollapsed: false, // 右欄常駐資料預覽是否收合。和 stepFlowCollapsed 一樣只用於畫面，不儲存也不送到後端
    overviewOpen: false,       // 流程總覽視窗是否開啟。只靠 notify 更新畫面，不呼叫 bump，不儲存也不送到後端，resetWorkflow 也不清除
    busy: false,
    busyLabel: null,           // 進行中作業的顯示標籤，取自 Ui.run 的 label。只用於畫面，不呼叫 bump，不儲存也不送到後端
    busyDetail: null,          // 長時間作業的進度事件帶來的簡短文字，只用來在畫面上提示，作業結果仍以回應為準
    activeRequestId: null,     // 正在進行、可以取消的請求的 bridge requestId，只給取消鈕的 operation.cancel 使用。請求結束後是 null
    cancellationRequested: false, // 使用者是否已對這項作業按過取消。取消鈕要取消的請求換成另一個時重設，作業結束時清掉
    projects: [],              // picker 最近一次收到的本機案件清單快照
    pickerFeedback: null,      // 直接顯示在 picker 上的錯誤，因為訊息面板位在 workflow 的 app-body 裡，停在 picker 時看不到
    pickerFeedbackContext: null, // { projectId, errorCode, correlationId, devExportedPath }，只在 Debug 組建匯出 DEV 診斷日誌時使用
    // 案件清單操作列「輸出支援日誌」最近一次輸出的檔案位置，只在案件清單畫面顯示，不儲存也不送到後端。
    pickerSupportLogPath: null,
    // 值是 'error' 或 'warning'。刪除案件成功、但資料夾沒刪乾淨時是 'warning'，
    // 案件清單會用琥珀色的「需要注意」提示代替「無法完成操作」。
    pickerFeedbackLevel: 'error',
    // 使用者自己按下的操作失敗或被擋下，而且那個操作沒有自己的就地錯誤框時，在目前步驟標題下方顯示一次
    // { id, label, message, level: 'error' | 'warn', stepIndex, waiting }。它只用於畫面，不儲存也不送到後端。
    // 每次 Ui.run 開始、開始離開案件、換步驟、開啟案件、切換案件或回案件清單時都會清掉。
    // waiting 表示提示只是請使用者等候，背景讀取都做完時也會清掉。
    operationFailure: null,
    project: null,             // 目前案件的 metadata，由 project.load 或 create 回傳
    // project.load 回傳的抽樣筆數預設值與上限 infSampling { defaultSampleSize, maximumSampleSize }，
    // 摘要的預設關鍵字 suspiciousKeywordDefaults 和欄位值比較規則 fieldValueOptions。收到 project.load 之前是 null。畫面直接讀這裡的值，沒有另外保存的副本。
    ruleDefaults: { infSampling: null, suspiciousKeywordDefaults: null, fieldValueOptions: null },
    importState: {
      gl: null,                // { batchId, rowCount, columns, fileName, sources: [...] }
      tb: null,
      accountMapping: null,    // { batchId, rowCount, fileName, importedUtc, hasAnyCategory, hasRevenue, hasCounterpart }
      // 匯入與 project.load 都含有效人數、原始列數、空白與重複數及 GL 比對人數。
      // 名單沒有儲存原始統計時，這些統計是 null。matchedPreparerCount 為 null 表示 GL 尚未確認建立人員配對。
      authorizedPreparer: null,
      calendar: null           // { holidayCount, makeupDayCount, calendarImported, nonWorkingDays, nonWorkingDaysConfigured }
    },
    // committed 是已提交的快照 { projectedRowCount, committedUtc, mapping, mode }。projectedRowCount 是確認配對時寫入的筆數，重新開啟案件時由後端帶回。
    // GL 另帶 options 與後端算好的 availableGlFields（第五步依它停用用到未配對欄位的入口），
    // 以及 neverBlankGlFields（GL 中每一筆都有值的欄位，第五步不替它們提供「空白」的選項）。
    // invalidatedByImport 表示來源變更讓配對失效，畫面會顯示說明橫幅，重新提交後解除。
    // droppedFields 是來源變更後草稿裡被拿掉的欄位（新資料沒有那個來源欄），用來提示使用者重新選。
    //   由底稿匯入欄位時對不上的欄位也放這裡，標上 fromReport，只列在第三步上方的托盤。
    // options 是 GL 專有的投影政策草稿，包括核准日三態、過帳狀態政策、人工與自動代碼、攸關資料元素欄位與往下填補的欄位。
    mapping: {
      gl: {
        draft: {}, amountMode: 'dual', options: freshGlOptions(),
        committed: null, invalidatedByImport: false, reimportDraftOrigin: null, droppedFields: []
      },
      tb: { draft: {}, changeMode: 'debitCredit', committed: null, invalidatedByImport: false, reimportDraftOrigin: null, droppedFields: [] }
    },
    // 案件科目分類（project.load.accountCategory）的 { revision, categories }，尚未載入時為 null。
    accountCategory: null,
    // 後端判定的結果過期狀態 project.load.staleState，是三個各自獨立的布林值。
    // 不可以拿 validationResult、prescreenResult 是不是 null，或報告的 stale 來推算。
    staleState: { validation: false, prescreen: false, filter: false },
    // 欄位配對畫面的版面偏好，整個 session 都有效，resetWorkflow 不會清掉。
    // 值是 'classic'（預設的三欄表）或 'grid'（二維表）。
    mappingUiMode: 'classic',
    // 最近一次 validate.run 與 prescreen.run 的回應，重新開啟案件時從 project.load 的 validationResult 與 prescreenResult 還原。
    results: { validate: null, prescreen: null },
    // 篩選結果版本與案件內的報告索引，重新開啟案件時從 project.load 還原。
    // 報告只保留回應裡的中繼資料，絕對路徑與報告內容都不放在這裡。
    filterResultRef: null,
    // 開啟案件或寫入時檢查已儲存情境的結果。它只用來說明下一步，可否匯出仍看情境版本。
    filterScenarioCheck: null,
    // 情境已通過檢查，但寫入後讀不到結果狀態時，請使用者重新開啟案件。
    filterScenarioNeedsReload: false,
    reports: [],
    validationOutput: { reports: null, template: null },
    // 進階條件篩選：populationScope 是尚未提交的篩選範圍選擇，已提交的篩選範圍只從
    // filterResultRef.populationScope 讀取，兩者不可以混成同一個狀態。AST 草稿一律是物件。
    filter: {
      populationScope: 'auditPeriod',
      draft: { name: '', rationale: '', groups: [] },
      preview: null,
      savedScenarios: []
    },
    // 畫面資料的版本號，app.js 依它判斷要不要重建中央面板。
    contentVersion: 0,
    // 底層資料的版本號：只在後端寫入成功、而且改變某個可預覽資料集時加一，例如匯入、配對提交，
    // 以及科目配對、授權清單與行事曆的匯入。contentVersion 在切模式、指派欄、編草稿這類畫面資料變動時都會加一，
    // 看不出資料是否真的變了。dataGeneration 只在資料真的寫入時加一，資料預覽面板依它決定要不要丟掉快取重新讀取，
    // 不必每個 action 都重讀大量資料。
    dataGeneration: 0,
    // 後端回報篩選命中失效的次數。第五步據此清掉已載入的命中。修改案件資料不會換掉 project 物件，
    // 所以不能靠「換了案件」順便清掉。
    filterResultGeneration: 0
  };

  // GL 投影政策草稿的初始值，和後端 mapping.commit.gl 的預設相同：核准日未配對、沒有過帳狀態政策、
  // 人工代碼 1 與自動代碼 0，也沒有選任何攸關資料元素欄位。
  function freshManualAutoPolicy() {
    return { manualValues: ['1'], automaticValues: ['0'] };
  }

  function freshGlOptions() {
    return {
      approvalDateMode: 'unmapped',
      postingStatusPolicy: null,
      manualAutoPolicy: freshManualAutoPolicy(),
      rdeFields: [],
      fillDownFields: []
    };
  }

  // 人工與自動代碼是用來解讀某一個來源欄的值，取消配對或換欄之後不可以沿用到另一個欄位。
  function resetManualAutoPolicyIfSourceChanged(previousSource) {
    var currentSource = state.mapping.gl.draft.isManual || null;
    if ((previousSource || null) !== currentSource) {
      state.mapping.gl.options.manualAutoPolicy = freshManualAutoPolicy();
    }
  }

  function resetPostingStatusPolicyIfSourceChanged(previousSource) {
    if ((previousSource || null) !== (state.mapping.gl.draft.postingStatus || null)) {
      state.mapping.gl.options.postingStatusPolicy = null;
    }
  }

  // 核心配對已占用的 GL 來源欄。這是「哪些欄還能當攸關資料元素」的唯一規則來源，
  // 畫面的候選清單與全選都只呼叫它。借方與貸方代碼存的是代碼本身而不是欄名，所以不算在內。
  function usedGlSourceColumns() {
    var used = Object.create(null);
    var draft = state.mapping.gl.draft;
    Object.keys(draft).forEach(function (key) {
      var value = draft[key];
      if (key !== 'drCrDebitCode' && key !== 'drCrCreditCode' && value) { used[value] = true; }
    });
    return used;
  }

  // 核心欄位與攸關資料元素不能共用同一來源欄。配對改變時立即清掉已被核心欄位使用的 RDE，
  // 避免畫面把它藏起來後仍送出一份後端必定拒絕的草稿。
  function removeCoreMappedRdeFields() {
    var used = usedGlSourceColumns();
    state.mapping.gl.options.rdeFields = (state.mapping.gl.options.rdeFields || []).filter(function (field) {
      return !used[field.sourceColumn];
    });
  }

  // 往下填補只對有來源欄的欄位有意義，所以欄位的來源欄被拿掉時，它的勾選也跟著拿掉。
  // 借方與貸方代碼是字面值，這份清單裡不會有它們。
  function removeUnmappedFillDownFields() {
    var draft = state.mapping.gl.draft;
    state.mapping.gl.options.fillDownFields = (state.mapping.gl.options.fillDownFields || []).filter(function (key) {
      return key !== 'drCrDebitCode' && key !== 'drCrCreditCode' && !!draft[key];
    });
  }

  // 往下填補是對來源欄做的，依來源欄成組，畫面上和已勾欄位配同一個來源欄的欄位也顯示勾選。
  // 改某個欄位的來源欄之前，先把清單補成畫面上看到的勾選，這樣勾選才會跟著那個欄位走，
  // 結果也不會因為先勾哪一個欄位而不同。借方與貸方代碼是字面值，這裡把它們排除在來源欄之外。
  function expandFillDownFieldsByColumn() {
    var draft = state.mapping.gl.draft;
    var keys = (state.mapping.gl.options.fillDownFields || []).slice();
    var columns = Object.create(null);
    keys.forEach(function (key) { if (draft[key]) { columns[draft[key]] = true; } });
    Object.keys(draft).forEach(function (key) {
      if (key !== 'drCrDebitCode' && key !== 'drCrCreditCode' && draft[key] && columns[draft[key]] && keys.indexOf(key) < 0) {
        keys.push(key);
      }
    });
    state.mapping.gl.options.fillDownFields = keys;
  }

  function syncApprovalSource() {
    var gl = state.mapping.gl;
    if (gl.draft.approvalDate) {
      gl.options.approvalDateMode = 'mapped';
    } else if (gl.options.approvalDateMode === 'mapped') {
      gl.options.approvalDateMode = 'unmapped';
    }
  }

  // 整份換掉配對草稿，並讓核准日、人工與自動代碼以及過帳狀態的設定跟著來源欄調整。
  // 這個函式只改狀態，由呼叫端負責 bump。
  function applyMappingDraft(kind, draft) {
    var previousManualSource = kind === 'gl' ? state.mapping.gl.draft.isManual : null;
    var previousPostingSource = kind === 'gl' ? state.mapping.gl.draft.postingStatus : null;
    state.mapping[kind].draft = Object.assign({}, draft || {});
    if (kind === 'gl') {
      syncApprovalSource();
      resetManualAutoPolicyIfSourceChanged(previousManualSource);
      resetPostingStatusPolicyIfSourceChanged(previousPostingSource);
      removeCoreMappedRdeFields();
      removeUnmappedFillDownFields();
    }
  }

  function applyMappingMode(kind, mode) {
    if (kind === 'gl') {
      state.mapping.gl.amountMode = mode;
    } else {
      state.mapping.tb.changeMode = mode;
    }
  }

  // 來源資料換過之後，草稿只留下新資料還有的來源欄，拿掉的欄位記在 droppedFields，配對畫面依它請使用者重新選。
  // 借方與貸方代碼是字面值，來源欄改變不影響它們。人工與自動分錄欄位或過帳狀態欄位的來源欄被拿掉時，
  // 對應的代碼設定也一起清掉，結果和使用者自己取消那個欄位一樣。
  function reconcileDraftWithColumns(kind, columns) {
    var available = Object.create(null);
    (columns || []).forEach(function (column) { available[column] = true; });
    var mapping = state.mapping[kind];
    var dropped = [];
    var previousManualSource = kind === 'gl' ? mapping.draft.isManual : null;
    var previousPostingSource = kind === 'gl' ? mapping.draft.postingStatus : null;
    Object.keys(mapping.draft).forEach(function (key) {
      var column = mapping.draft[key];
      if (key === 'drCrDebitCode' || key === 'drCrCreditCode' || !column || available[column]) { return; }
      dropped.push({ key: key, column: column });
      delete mapping.draft[key];
    });
    if (kind === 'gl') {
      syncApprovalSource();
      resetManualAutoPolicyIfSourceChanged(previousManualSource);
      resetPostingStatusPolicyIfSourceChanged(previousPostingSource);
      mapping.options.rdeFields = (mapping.options.rdeFields || []).filter(function (field) {
        if (available[field.sourceColumn]) { return true; }
        dropped.push({ rde: true, column: field.sourceColumn, label: field.label });
        return false;
      });
      removeUnmappedFillDownFields();
    }
    mapping.droppedFields = dropped;
  }

  var listeners = [];

  // 訊息流水號。畫面只補上新訊息時，靠它分辨哪些訊息是新加入的。
  var messageSeq = 0;

  // 訊息的三個等級，和後端 log.append 的允許值一致（MessageLogHandlers.cs 的 AllowedLevels）。
  var MESSAGE_LEVELS = ['info', 'warn', 'error'];

  // 步驟失敗提示的流水號：同一句失敗再發生一次時，畫面仍當成新的提示（重新捲到看得見的位置）。
  var operationFailureSeq = 0;

  // 篩選草稿的版本號，草稿內容每變動一次就加一。filter-step 檢查預覽回應時用它：
  // 送出預覽請求前先記下當時的版本，收到回應時再比對。篩選範圍固定是 auditPeriod。
  // 這個數字只增不減，resetWorkflow 也不歸零，因為歸零會讓舊案件還在途中的請求和新案件的請求拿到同一個版本號。
  var filterDraftRev = 0;

  // 整個前端都照這個通知慣例：只要寫入會改變任何衍生畫面，就呼叫 bump()，讓 contentVersion 加一並重建面板。
  // 只呼叫 notify() 的情況限於連續文字輸入（input 事件），而且畫面上唯一要跟著變的就是使用者正在編輯的那個控制項。
  // 這時必須在 blur 時補一次延遲的 bump，讓按鈕可用性、清單與提示等衍生畫面在互動結束時跟上。
  // select、radio 與 checkbox 每次變更都是一次完成的選擇，一律直接 bump。
  // 重建後的輸入焦點與捲動位置由 app.js 的 renderContent 依焦點識別屬性與 data-preserve-scroll 統一還原，
  // 步驟模組不可以各自另做保留機制。例外有兩處：filter-step 的規則值編輯用 patchFilterCondition
  // 搭配 softRefreshReadback 與 softExpirePreviewPane，因為它是連續輸入，而且重建的成本高。
  // 另一處是欄位配對的借方代碼與攸關資料元素顯示名稱（setMappingLiteralQuiet、patchGlMappingOptionsQuiet）。
  // 這兩個輸入框每次 input 都就地更新表格上方的必填欄位那一行、提示與「確認配對」可用性，失焦時也不重建。
  // 原因是滑鼠按下確認鈕會先讓輸入框失焦，如果這時重建，按鈕會在按下與放開之間被換掉，第一次點擊就送不出去。
  function notify() {
    for (var i = 0; i < listeners.length; i++) {
      listeners[i](state);
    }
  }

  function bump() {
    state.contentVersion++;
    notify();
  }

  // 資料寫入後專用的 bump：dataGeneration 加一讓資料預覽丟掉快取，contentVersion 加一重建面板，只 notify 一次。
  // 只有後端寫入成功、而且改變了可預覽資料集時，setter 才呼叫它，詳見 dataGeneration 的說明。
  function bumpData() {
    state.dataGeneration++;
    bump();
  }

  // 空的條件組與自動產生的文字不算使用者輸入的內容。手寫的名稱或動機在清空條件後仍要保留。
  function filterDraftIsBlank(draft) {
    function written(text, dirty) { return !!dirty && !!String(text || '').trim(); }
    return !draft || ((draft.groups || []).every(function (group) { return !(group.conditions || []).length; }) &&
      !written(draft.name, draft.__nameDirty) && !written(draft.rationale, draft.__rationaleDirty));
  }

  // 前面各步驟的畫面、科目分類對話框與清除後的訊息共用同一個判斷。已儲存情境和未儲存的草稿都有時只回傳 saved，
  // 使用者只會看到一則提醒。
  function filterWorkToClear(filter) {
    if (!filter) { return null; }
    if ((filter.savedScenarios || []).length > 0) { return 'saved'; }
    return filterDraftIsBlank(filter.draft) ? null : 'draft';
  }

  // 後端會回傳這次案件資料變更讓哪些畫面快取失效，這裡依回應清掉對應的快取與結果。
  function invalidateDerivedResults(options) {
    if (options && options.accountMapping) {
      state.importState.accountMapping = null;
      state.accountMappingGeneration++;
    }
    var clearValidation = !!(options && options.validation);
    var clearPrescreen = !!(options && options.prescreen);
    var clearFilter = !!(options && options.filter);
    if (clearValidation) {
      state.results.validate = null;
      // 科目配對檔的狀態描述的是上一次驗證準備的檔案，驗證清掉後一起收起。
      state.validationOutput = { reports: null, template: null };
    }
    if (clearPrescreen) { state.results.prescreen = null; }
    // 只有命中失效時清掉預覽。已儲存情境是否一起清除，由後端的 filterScenarios 決定。
    // WorkingPaper 會記錄 filterDataRevision，所以只重算部分情境時，不必假裝整個案件都更新過。
    if (clearFilter) {
      state.filter.preview = null;
      filterDraftRev++;
      state.filterResultGeneration++;
    }
    // 上游修改會清除後面步驟的篩選情境，第五步回到預設狀態。
    if (options && options.filterScenarios) {
      var cleared = filterWorkToClear(state.filter);
      state.filter.savedScenarios = [];
      state.filter.draft = { name: '', rationale: '', groups: [] };
      state.filter.preview = null;
      state.filter.previewExpired = false;
      state.filterResultRef = null;
      state.filterScenarioCheck = null;
      state.filterScenarioNeedsReload = false;
      filterDraftRev++;
      // 使用者必須回第五步重做，所以訊息用「需要注意」這一級。
      if (cleared) {
        Store.addMessage(cleared === 'saved'
          ? '篩選情境已隨前面步驟的更改清除，請重新設定'
          : '篩選草稿已隨前面步驟的更改清除，請重新設定', 'warn');
      }
    }
  }

  var Store = {
    STEPS: STEPS,
    filterDraftIsBlank: filterDraftIsBlank,
    filterWorkToClear: filterWorkToClear,

    getState: function () {
      return state;
    },

    subscribe: function (fn) {
      if (typeof fn === 'function') {
        listeners.push(fn);
      }
    },

    setStepIndex: function (index) {
      if (index < 0 || index >= STEPS.length) {
        return;
      }
      if (index !== state.currentStepIndex) { state.operationFailure = null; }
      state.currentStepIndex = index;
      notify();
    },

    // 寫入操作失敗的步驟提示，格式見 state.operationFailure。level 只會是 error 或 warn。
    // 多半由 Ui.run 呼叫。離開案件失敗，以及第六步儲存科目分類後停止匯出，不是 Ui.run 判定的失敗，由各自的流程呼叫。
    setOperationFailure: function (failure) {
      state.operationFailure = failure ? {
        id: ++operationFailureSeq,
        label: failure.label || '',
        message: failure.message || '',
        level: failure.level === 'warn' ? 'warn' : 'error',
        stepIndex: failure.stepIndex,
        waiting: !!failure.waiting
      } : null;
      notify();
    },

    clearOperationFailure: function () {
      if (!state.operationFailure) { return; }
      state.operationFailure = null;
      notify();
    },

    setBridgeReady: function (ready) {
      state.bridgeReady = !!ready;
      notify();
    },

    setDevToolsEnabled: function (enabled) {
      state.devToolsEnabled = !!enabled;
      notify();
    },

    // 把 system.whoAmI 的結果寫入 state，只用來顯示右上角的身分徽章與 picker 上的註記。
    // 換案件時保留目前帳號，不隨案件儲存或送到後端。
    setCurrentUser: function (user) {
      state.currentUser = user || null;
      notify();
    },

    setView: function (view) {
      if (view !== state.view) { state.operationFailure = null; }
      state.view = view;
      bump();
    },

    setBusy: function (busy, label, requestId) {
      state.busy = !!busy;
      state.busyLabel = busy ? (label || null) : null;
      state.busyDetail = null;
      state.activeRequestId = busy ? (requestId || null) : null;
      state.cancellationRequested = false;
      notify();
    },

    // 取消鈕對準的請求。換成另一個請求時，上一個請求按過的取消不沿用，新的請求可以再按一次取消。
    // 請求結束時傳 null 只清掉對象：「已要求取消」留到整項作業結束，串接的作業才能在下一段開始前停下來。
    setBusyRequest: function (requestId) {
      if (!state.busy) { return; }
      var next = requestId || null;
      if (next && next !== state.activeRequestId) { state.cancellationRequested = false; }
      state.activeRequestId = next;
      notify();
    },

    setBusyDetail: function (detail) {
      if (!state.busy) { return; }
      state.busyDetail = detail || null;
      notify();
    },

    setCancellationRequested: function (requested) {
      if (!state.busy) { return; }
      state.cancellationRequested = !!requested;
      notify();
    },

    setProjects: function (projects) {
      state.projects = projects || [];
      bump();
    },

    // level 省略時是錯誤。'warning' 只用在操作已成功、但留下要使用者自己處理的事（例如刪除案件後資料夾沒刪乾淨）。
    setPickerFeedback: function (message, context, level) {
      state.pickerFeedback = message || null;
      state.pickerFeedbackLevel = message && level === 'warning' ? 'warning' : 'error';
      state.pickerFeedbackContext = message && context ? {
        projectId: context.projectId || null,
        errorCode: context.errorCode || null,
        correlationId: context.correlationId || null,
        devExportedPath: context.devExportedPath || null
      } : null;
      // 這是只在 picker 畫面使用的狀態。renderPicker 的 memo key 直接包含這個值，所以不必 bump workflow 的 contentVersion。
      notify();
    },

    // 案件清單「輸出支援日誌」完成後的檔案位置，和 pickerFeedback 一樣只呼叫 notify。
    setPickerSupportLogPath: function (filePath) {
      state.pickerSupportLogPath = filePath || null;
      notify();
    },

    setRuleDefaults: function (defaults) {
      state.ruleDefaults = {
        infSampling: defaults && defaults.infSampling || null,
        suspiciousKeywordDefaults: defaults && Array.isArray(defaults.suspiciousKeywordDefaults) ? defaults.suspiciousKeywordDefaults.slice() : null,
        fieldValueOptions: defaults && defaults.fieldValueOptions || null
      };
      bump();
    },

    setProject: function (project) {
      state.project = project;
      // 案件名稱是唯一必要的識別。案件編號是選填、可能空白，所以頂部不用它當主要識別。
      state.caseId = project ? project.projectId : null;
      state.caseClient = project ? project.clientName : null;
      bump();
    },

    // 修改案件資料只更新後端回傳的摘要與失效狀態，不套用開啟案件的流程。
    // 篩選情境與未儲存的篩選草稿要不要清掉，照後端回應的失效清單決定，前端不自行判斷。
    updateProjectMetadata: function (result) {
      // 同一個案件只更新原本 project 物件的欄位。各步驟以物件身分判斷「是否換了案件」，
      // 換掉物件會把值摘要、已載入的明細與展開的結果都當成舊案件清掉。該清的結果由下方依後端失效清單處理。
      var current = state.project;
      var metadataChanged = false;
      if (current && result.project && current.projectId === result.project.projectId) {
        metadataChanged = ['projectCode', 'clientName', 'prepStartDate'].some(function (key) { return current[key] !== result.project[key]; });
        Object.keys(current).forEach(function (key) {
          if (!Object.prototype.hasOwnProperty.call(result.project, key)) { delete current[key]; }
        });
        Object.assign(current, result.project);
        result = Object.assign({}, result, { project: current });
      }
      state.project = result.project;
      state.caseId = result.project.projectId;
      state.caseClient = result.project.clientName;
      Store.applyMutationEffects(result, metadataChanged);
    },

    applyMutationEffects: function (result, metadataChanged) {
      result = result || {};
      var invalidated = result.invalidatedResults || {};
      invalidateDerivedResults(invalidated);
      if (result.staleState) {
        state.staleState = { validation: !!result.staleState.validation,
          prescreen: !!result.staleState.prescreen, filter: !!result.staleState.filter };
      }
      if (Array.isArray(result.reports)) { state.reports = result.reports.slice(); }
      else if (result.reportWarning && (metadataChanged || invalidated.filter)) {
        // 清單讀不回來時仍保留歷史。即使沒有儲存情境，底稿也會隨篩選資料版本一起過期。
        state.reports = state.reports.map(function (report) {
          if (!metadataChanged && report.kind !== 'workingPaper' && report.kind !== 'criteriaSelectionReport') { return report; }
          return Object.assign({}, report, { stale: true });
        });
      }
      if (result.reportWarning) { Store.addMessage(result.reportWarning, 'warn'); }
      if (invalidated.validation || invalidated.prescreen || invalidated.filter) { bumpData(); } else { bump(); }
    },

    // 離開案件時（回到 picker 或建立新案件）清空 workflow 狀態，
    // 避免上一個案件的資料殘留在建立案件等步驟。訊息面板的訊息與未讀數字也一起清空。
    // messageSeq 不歸零，因為訊息清單的重繪與寫入佇列都靠一直遞增的編號判斷哪些是新訊息。
    resetWorkflow: function () {
      state.project = null;
      state.caseId = null;
      state.caseClient = null;
      state.importState = { gl: null, tb: null, accountMapping: null, authorizedPreparer: null, calendar: null };
      state.mapping = {
        gl: {
          draft: {}, amountMode: 'dual', options: freshGlOptions(),
          committed: null, invalidatedByImport: false, reimportDraftOrigin: null, droppedFields: []
        },
        tb: { draft: {}, changeMode: 'debitCredit', committed: null, invalidatedByImport: false, reimportDraftOrigin: null, droppedFields: [] }
      };
      state.accountCategory = null;
      state.staleState = { validation: false, prescreen: false, filter: false };
      state.results = { validate: null, prescreen: null };
      state.filterResultRef = null;
      state.filterScenarioCheck = null;
      state.filterScenarioNeedsReload = false;
      state.reports = [];
      state.validationOutput = { reports: null, template: null };
      state.filter = {
        populationScope: 'auditPeriod',
        draft: { name: '', rationale: '', groups: [] },
        preview: null,
        savedScenarios: []
      };
      filterDraftRev++; // 草稿被整份重置，在途的預覽回應一併作廢
      state.currentStepIndex = 0;
      state.stepFlowCollapsed = false;
      state.operationFailure = null;
      state.messages = [];
      state.messagesUnseen = 0;
      bump();
    },

    setImportResult: function (kind, info) {
      // 匯入（replace 或 append）會讓後端已提交的配對失效，前端也同步清掉 committed。
      // 原本已經提交過時，記下失效原因，讓配對步驟顯示「來源資料已變更」橫幅。
      // 草稿會保留，只拿掉新資料沒有的來源欄。
      state.mapping[kind].invalidatedByImport = !!state.mapping[kind].committed || state.mapping[kind].invalidatedByImport;
      state.mapping[kind].reimportDraftOrigin = state.importState[kind] ? 'current' : null;
      state.importState[kind] = info;
      state.mapping[kind].committed = null;
      if (kind === 'gl' && state.importState.authorizedPreparer) {
        state.importState.authorizedPreparer = Object.assign({}, state.importState.authorizedPreparer,
          { matchedPreparerCount: null });
      }
      if (info && Array.isArray(info.columns)) {
        reconcileDraftWithColumns(kind, info.columns);
      } else {
        state.mapping[kind].droppedFields = [];
      }
      bumpData(); // 匯入已寫入，PBC-GL、PBC-TB 的預覽內容改變了
    },

    // 模組區域狀態（如匯入精靈的待匯入清單）變動時觸發面板重建。
    touch: function () {
      bump();
    },

    setCalendarState: function (info) {
      state.importState.calendar = info;
      bumpData(); // 假日、補班與非工作日的設定改變，calendar 的預覽內容也跟著改變
    },

    // 科目配對沒有欄位配對步驟，匯入後直接投影，也不影響 GL 與 TB 的配對狀態。
    setAccountMappingState: function (info) {
      state.importState.accountMapping = info;
      bumpData(); // 科目配對已匯入，accountMapping 的預覽內容改變了
    },

    // 授權編製人員清單是整份替換的設定檔，匯入後立即生效，也不影響 GL 與 TB 的配對狀態。
    setAuthorizedPreparerState: function (info) {
      state.importState.authorizedPreparer = info;
      bumpData(); // 授權編製人員清單已匯入，authorizedPreparer 的預覽內容改變了
    },

    // 套用 GL 配對回傳的最新比對摘要。名單內容沒有改變，所以依賴它的計算結果不必清除。
    refreshAuthorizedPreparerState: function (info) {
      state.importState.authorizedPreparer = info;
      bump();
    },

    // 執行完成時只清掉自己那一項的過期旗標，對應後端的 ResultStaleStateSql.ClearResultWithinAsync 與 ClearFilterWithinAsync。
    // 執行的回應本身就是後端儲存的結果摘要，裡面沒有 staleState。開啟案件時才由 setStaleState 套用後端讀回的旗標。
    setResult: function (kind, summary) {
      state.results[kind] = summary || null;
      if (summary) { state.staleState[kind === 'validate' ? 'validation' : kind] = false; }
      bump();
    },

    setFilterResultRef: function (resultRef) {
      state.filterResultRef = resultRef || null;
      state.filterScenarioNeedsReload = false;
      state.staleState.filter = false;
      bump();
    },

    setFilterScenarioCheck: function (check) {
      state.filterScenarioCheck = check || null;
      bump();
    },

    setReports: function (reports) {
      state.reports = (reports || []).slice();
      bump();
    },

    setValidationOutput: function (kind, result) {
      state.validationOutput[kind] = result;
      bump();
    },

      applyReportExport: function (data) {
        var published = data.publishedReports || (data.publishedReport ? [data.publishedReport] : []);
        // Only the just-published report proves successful calculation; a catalog may contain old files.
        published.forEach(function (report) {
          if (report.stale) { return; }
          if (report.kind === 'criteriaSelectionReport' ||
              (report.kind === 'workingPaper' && data.filterResultsCurrent !== false)) { state.staleState.filter = false; }
        if (report.kind === 'prescreenReport') { state.staleState.prescreen = false; }
      });
        var catalogComplete = Array.isArray(data.reports) && published.every(function (report) {
          return data.reports.some(function (item) { return item.reportId === report.reportId; });
        });
        if (catalogComplete) {
          Store.setReports(data.reports);
        } else {
          var warning = data.reportWarning || (Array.isArray(data.reports)
            ? '檔案已產生，但報告清單沒有更新，重新開啟案件就會更新。' : '');
          Store.upsertReports(published.map(function (report, index) {
            return index === 0 && warning
              ? Object.assign({}, report, { catalogWarning: warning }) : report;
          }));
      }
        // 報告已經產生時，回應的 warnings 列出要提醒的事，也就是有儲存格文字超過 Excel 上限而被截斷，
        // 或操作紀錄寫不進去。這種情況照樣回報成功，再逐條加上提醒。
        (data.warnings || []).forEach(function (text) { Store.addMessage(text, 'warn'); });
    },

    // 一般報告會同名覆蓋，所以清單裡同一種類只留最新的一份。工作底稿每次產生新版本，只取代 reportId 相同的那一筆。
    upsertReports: function (reports) {
      var incoming = (reports || []).filter(Boolean);
      if (incoming.length === 0) { return; }

      var incomingKinds = {};
      var incomingIds = {};
      incoming.forEach(function (report) {
        if (report.kind !== 'workingPaper') { incomingKinds[report.kind] = true; }
        incomingIds[report.reportId] = true;
      });

      var next = state.reports
        .filter(function (report) {
          return !incomingKinds[report.kind] && !incomingIds[report.reportId];
        })
        .concat(incoming);

      state.reports = next;
      bump();
    },

    setFilterDraft: function (draft) {
      // 同一份草稿改了條件才提示「條件已變更」。換成新草稿（新增情境、取消編輯、編輯已儲存情境）
      // 時重新開始，不沿用上一份草稿的預覽狀態。
      var sameDraft = !!draft && draft === state.filter.draft;
      state.filter.draft = draft || { name: '', rationale: '', groups: [] };
      state.filter.previewExpired = sameDraft && (!!state.filter.preview || !!state.filter.previewExpired);
      state.filter.preview = null; // 草稿結構變動使預覽失效
      filterDraftRev++;
      bump();
    },

    // 規則值的編輯（input 與 select）只呼叫 notify，不重建面板，以免輸入焦點跑掉。
    // 改值同樣會改變命中結果，所以舊預覽立即清空，版本號也加一，讓還在途中的預覽回應作廢。
    patchFilterCondition: function (groupIndex, ruleIndex, patch) {
      var draft = state.filter.draft;
      if (!draft.groups[groupIndex] || !draft.groups[groupIndex].conditions[ruleIndex]) {
        return;
      }
      Object.assign(draft.groups[groupIndex].conditions[ruleIndex], patch);
      state.filter.previewExpired = !!state.filter.preview || !!state.filter.previewExpired;
      state.filter.preview = null;
      filterDraftRev++;
      notify();
    },

    // 編輯名稱與動機這類中繼資料不影響命中結果，所以不清空預覽，版本號也不變。
    patchFilterDraftMeta: function (patch) {
      Object.assign(state.filter.draft, patch);
      notify();
    },

    getFilterDraftRev: function () {
      return filterDraftRev;
    },

    setFilterPreview: function (preview) {
      state.filter.preview = preview;
      state.filter.previewExpired = false;
      bump();
    },

    setSavedScenarios: function (list) {
      state.filter.savedScenarios = list || [];
      bump();
    },

    // 成功儲存或移除後，一次更新清單、結果與編輯狀態，避免重繪時看到彼此不一致的版本。
    applyFilterCommit: function (data, draftPatch, clearDraft) {
      state.filter.savedScenarios = data.scenarios || [];
      state.filterResultRef = state.filter.savedScenarios.length ? data.resultRef || null : null;
      // 一次只存或刪一個情境時，後端回傳寫入後的待修正清單與結果狀態。還有情境要修改時 resultRef 是 null，
      // 高風險條件彙總、報告與第六步照樣鎖住。回應沒有這兩項時，視為全部情境都通過檢查、篩選結果沒有過期。
      // staleState 是 null 表示變更已儲存、但讀不回結果狀態，保留原旗標並顯示後端提醒。
      // 回應帶回的報告清單已依新的情境版本標好先前的版本。是陣列時就換掉，null 或沒有時保留原清單。
      state.filterScenarioCheck = data.filterScenarioCheck || null;
      var check = state.filterScenarioCheck;
      state.filterScenarioNeedsReload = state.filter.savedScenarios.length > 0 && data.resultRef === null &&
        data.staleState === null && !!check && check.status === 'current' && !(check.problems || []).length;
      if (data.staleState) { state.staleState.filter = !!data.staleState.filter; }
      else if (!Object.prototype.hasOwnProperty.call(data, 'staleState')) { state.staleState.filter = false; }
      if (clearDraft) {
        state.filter.draft = { name: '', rationale: '', groups: [] };
        state.filter.preview = null;
        state.filter.previewExpired = false;
        filterDraftRev++;
      } else if (draftPatch) { Object.assign(state.filter.draft, draftPatch); }
      if (Array.isArray(data.reports)) { state.reports = data.reports.slice(); }
      if (data.reportWarning) { Store.addMessage(data.reportWarning, 'warn'); }
      bump();
    },

    // 可以當攸關資料元素的 GL 來源欄，也就是匯入的欄位扣掉核心配對已經占用的欄，順序照匯入時的欄序。
    availableGlRdeColumns: function () {
      var importInfo = state.importState.gl;
      var used = usedGlSourceColumns();
      return ((importInfo && importInfo.columns) || []).filter(function (column) { return !used[column]; });
    },

    // 修改 GL 投影政策草稿，包括核准日三態、過帳狀態政策、人工與自動代碼與攸關資料元素欄位。
    // 這裡只 patch 使用者正在編輯的欄位。送出的格式由 mapping-step 組裝，內容是否有效由後端判定。
    patchGlMappingOptions: function (patch) {
      Object.assign(state.mapping.gl.options, patch);
      if (Object.prototype.hasOwnProperty.call(patch, 'approvalDateMode')
          && patch.approvalDateMode !== 'mapped') {
        delete state.mapping.gl.draft.approvalDate;
      }
      bump();
    },

    // 只改值、不改結構時使用，例如輸入框連續輸入。這時不重建面板，才能保住輸入焦點。
    patchGlMappingOptionsQuiet: function (patch) {
      Object.assign(state.mapping.gl.options, patch);
      notify();
    },

    replaceGlMappingOptions: function (options) {
      state.mapping.gl.options = options || freshGlOptions();
      bump();
    },

    // 直接照抄 project.load.accountCategory。修改科目分類只會讓 prescreen 與 filter 的命中失效。
    setCategory: function (snapshot) {
      state.accountCategory = snapshot || null;
      bump();
    },

    setCategoryAfterSave: function (snapshot) {
      state.accountCategory = snapshot || null;
      bumpData(); // 科目分類改變後，科目配對預覽顯示的分類也跟著改變
    },

    // 直接照抄 project.load.staleState，前端不自行推測。
    setStaleState: function (staleState) {
      state.staleState = {
        validation: !!(staleState && staleState.validation),
        prescreen: !!(staleState && staleState.prescreen),
        filter: !!(staleState && staleState.filter)
      };
      bump();
    },

    // 給字面值欄（借方代碼）連續輸入時使用：只寫入草稿並呼叫 notify，不重建面板。呼叫端必須在同一次輸入裡
    // 就地更新衍生畫面，也就是 mapping-step 的 refreshMappingDerived。字面值不是來源欄名，不會影響核准日、
    // 人工與自動代碼、過帳狀態政策或攸關資料元素欄位，所以不需要 setMappingDraft 那些連動處理。
    setMappingLiteralQuiet: function (kind, key, value) {
      if (value) {
        state.mapping[kind].draft[key] = value;
      } else {
        delete state.mapping[kind].draft[key];
      }
      notify();
    },

    setMappingDraft: function (kind, key, column) {
      var previousManualSource = kind === 'gl' ? state.mapping.gl.draft.isManual : null;
      var previousPostingSource = kind === 'gl' ? state.mapping.gl.draft.postingStatus : null;
      if (kind === 'gl') { expandFillDownFieldsByColumn(); }
      if (column) {
        state.mapping[kind].draft[key] = column;
      } else {
        delete state.mapping[kind].draft[key];
      }
      if (kind === 'gl') {
        if (key === 'approvalDate') { syncApprovalSource(); }
        resetManualAutoPolicyIfSourceChanged(previousManualSource);
        resetPostingStatusPolicyIfSourceChanged(previousPostingSource);
        removeCoreMappedRdeFields();
        removeUnmappedFillDownFields();
      }
      // 必填標示、「確認配對」可用性與 GL 政策區要顯示哪些選項都依草稿決定，依通知慣例必須 bump。
      // 重繪後的焦點與捲動由 renderContent 統一還原，所以這裡不必為了保住焦點而延後更新衍生畫面。
      bump();
    },

    // 給對照表格使用：把某個來源欄指派給某個 JET 欄位，fieldKey 空白表示這一欄不對應任何欄位。
    // 為了維持一對一，先解除所有已指向這一欄的欄位再指派。設定 draft[fieldKey] 時會直接蓋掉那個欄位原本指向的來源欄。
    assignColumnToField: function (kind, column, fieldKey, literalKeys) {
      var skip = literalKeys || [];
      var draft = state.mapping[kind].draft;
      var previousApprovalColumn = draft.approvalDate;
      var previousManualSource = kind === 'gl' ? draft.isManual : null;
      var previousPostingSource = kind === 'gl' ? draft.postingStatus : null;
      if (kind === 'gl') { expandFillDownFieldsByColumn(); }
      Object.keys(draft).forEach(function (k) {
        if (skip.indexOf(k) < 0 && draft[k] === column) { delete draft[k]; }
      });
      if (fieldKey) { draft[fieldKey] = column; }
      if (kind === 'gl') {
        if (previousApprovalColumn !== draft.approvalDate) { syncApprovalSource(); }
        resetManualAutoPolicyIfSourceChanged(previousManualSource);
        resetPostingStatusPolicyIfSourceChanged(previousPostingSource);
        removeCoreMappedRdeFields();
        removeUnmappedFillDownFields();
      }
      bump(); // 指派會影響其他標頭的選取狀態，所以要重建面板
    },

    replaceMappingDraft: function (kind, draft) {
      applyMappingDraft(kind, draft);
      bump();
    },

    restoreCommittedMapping: function (kind) {
      var mapping = state.mapping[kind];
      var committed = mapping.committed;
      if (!committed || !committed.mapping) { return; }
      mapping.draft = Object.assign({}, committed.mapping);
      if (kind === 'gl') {
        mapping.amountMode = committed.mode;
        mapping.options = committed.options
          ? JSON.parse(JSON.stringify(committed.options)) : freshGlOptions();
        if (!committed.options) { syncApprovalSource(); }
      } else {
        mapping.changeMode = committed.mode;
      }
      bump();
    },

    // 第三步「由底稿匯入欄位」帶入的欄位配對草稿：後端已把檔案裡的配對和目前的 import columns 核對完畢，
    // 找不到的來源欄已經拿掉，前端只要一次整份照抄。既有的 committed 與 invalidated 狀態刻意保留，
    // 讓這份草稿不會被當成已生效的配對。
    // 沒有匯入 TB，或檔案裡沒有可帶入的 TB 配對時，bundle.tb 是 null，TB 的草稿照舊。
    // 這時拿掉上一份檔案留下的 TB 重選項目，托盤只列這一份檔案的結果。重新匯入 TB 留下的項目仍然保留。
    // dropped 是檔案裡選了、但目前資料找不到的欄位，格式和 droppedFields 相同並標上 fromReport，托盤依它請使用者重新選擇。
    restoreMappingDrafts: function (bundle, dropped) {
      state.mapping.gl.draft = Object.assign({}, bundle.gl.mapping || {});
      state.mapping.gl.droppedFields = (dropped && dropped.gl) || [];
      state.mapping.gl.amountMode = bundle.gl.amountMode;
      // v2 草稿另外帶有核准日三態、過帳狀態政策、人工與自動代碼與攸關資料元素定義。
      // 後端回傳的草稿一定是 v2 格式，所以這裡整份照抄一次，不必逐欄推導。
      state.mapping.gl.options = {
        approvalDateMode: bundle.gl.approvalDateMode || 'unmapped',
        postingStatusPolicy: bundle.gl.postingStatusPolicy || null,
        manualAutoPolicy: bundle.gl.manualAutoPolicy || {
          manualValues: ['1'], automaticValues: ['0']
        },
        rdeFields: (bundle.gl.rdeFields || []).slice(),
        fillDownFields: (bundle.gl.fillDownFields || []).slice()
      };
      if (bundle.tb) {
        state.mapping.tb.draft = Object.assign({}, bundle.tb.mapping || {});
        state.mapping.tb.changeMode = bundle.tb.changeMode;
        state.mapping.tb.droppedFields = (dropped && dropped.tb) || [];
      } else {
        state.mapping.tb.droppedFields = (state.mapping.tb.droppedFields || []).filter(function (item) { return !item.fromReport; });
      }
      bump();
    },

    setMappingMode: function (kind, mode) {
      applyMappingMode(kind, mode);
      bump();
    },

    // 換金額欄位格式：清掉不適用新格式的欄位指派與換格式是同一個操作，只 bump 一次。
    // 分成兩次寫入時，同一次點擊會整段重繪兩次，主執行緒多卡一倍，切換的動態也晚一拍才開始。
    changeMappingMode: function (kind, draft, mode) {
      applyMappingDraft(kind, draft);
      applyMappingMode(kind, mode);
      bump();
    },

    setMappingUiMode: function (uiMode) {
      state.mappingUiMode = uiMode === 'grid' ? 'grid' : 'classic';
      bump();
    },

    // 重開案件時，重新匯入後還沒重新確認的配對：把 project.load 帶回的上次確認配對當草稿，
    // 只留新資料仍有的來源欄，並和同一次開啟中重新匯入時一樣標成「來源資料已變更」。這份草稿還不是已生效的配對。
    // previous 是 { mapping, mode, options }，只有 GL 有 options。
    restorePreviousMapping: function (kind, previous, columns) {
      var mapping = state.mapping[kind];
      mapping.draft = Object.assign({}, previous.mapping || {});
      if (kind === 'gl') {
        mapping.amountMode = previous.mode || 'dual';
        mapping.options = previous.options
          ? JSON.parse(JSON.stringify(previous.options)) : freshGlOptions();
        removeCoreMappedRdeFields();
      } else {
        mapping.changeMode = previous.mode || 'debitCredit';
      }
      reconcileDraftWithColumns(kind, columns);
      mapping.invalidatedByImport = true;
      mapping.reimportDraftOrigin = 'previous';
      bump();
    },

    // 失效旗標只由 setImportResult 與 restorePreviousMapping 設定。任何明確設定提交狀態的呼叫，
    // 包括重新開啟案件時設成 null，都會解除它。
    setMappingCommitted: function (kind, result) {
      // 載入案件時，草稿與提交結果可能來自同一份 JSON，所以這裡另存一份獨立的快照，編輯草稿時才不會改到還原用的內容。
      state.mapping[kind].committed = result ? JSON.parse(JSON.stringify(result)) : null;
      state.mapping[kind].invalidatedByImport = false;
      state.mapping[kind].reimportDraftOrigin = null;
      state.mapping[kind].droppedFields = [];
      bumpData(); // 配對提交或載入還原後，GL 與 TB 預覽（gl、tb）的內容改變了
    },

    // 訊息分三級：error 是操作失敗，warn 是需要注意，info 是一般說明與完成紀錄。
    // 其他等級值、不是文字或只有空白的內容不加入。
    addMessage: function (text, level) {
      if (level === undefined) { level = 'info'; }
      if (MESSAGE_LEVELS.indexOf(level) < 0 || typeof text !== 'string' || !text.trim()) { return; }
      state.messages.unshift({
        id: ++messageSeq,
        text: text,
        level: level,
        time: new Date().toLocaleTimeString('zh-Hant', { hour12: false })
      });
      // 只保留最近 30 則訊息，避免無限累積。完整歷史存在案件資料庫的 message_log。
      state.messages = state.messages.slice(0, 30);

      if (!state.messagesPanelOpen) {
        state.messagesUnseen++;
      }

      notify();
    },

    toggleMessagesPanel: function () {
      state.messagesPanelOpen = !state.messagesPanelOpen;
      if (state.messagesPanelOpen) {
        state.messagesUnseen = 0;
      }
      notify();
    },

    // 不打開訊息就把未讀的數字清掉，訊息照樣留在清單裡。
    markMessagesRead: function () {
      state.messagesUnseen = 0;
      notify();
    },

    // 展開或收合文件流的目前步驟。這只影響畫面，不重建資料，只呼叫 notify 讓 app.js 切換排版。
    setStepFlowCollapsed: function (collapsed) {
      state.stepFlowCollapsed = !!collapsed;
      notify();
    },

    // 展開或收合右欄的常駐資料預覽。這只影響畫面，只呼叫 notify 讓 app.js 切換 .data-preview--collapsed。
    setDataPreviewCollapsed: function (collapsed) {
      state.dataPreviewCollapsed = !!collapsed;
      notify();
    },

    // 開啟或關閉流程總覽視窗。這只影響畫面，只呼叫 notify 讓 app.js 切換 .overview-modal 的顯示並繪製內容。
    setOverviewOpen: function (open) {
      state.overviewOpen = !!open;
      notify();
    },

    // 用案件資料庫裡的歷史訊息（log.recent，由新到舊）取代目前的訊息清單，讓 project.load 之後還原訊息面板。
    // fromLog 標記讓負責寫入資料庫的訂閱者跳過這些訊息，避免重複寫入。
    // id 由舊到新依序指派，因為畫面只補上新訊息的做法，要求清單第一筆的 id 最大。
    seedMessages: function (entries) {
      var source = (entries || []).slice(0, 30);
      var mapped = new Array(source.length);

      for (var i = source.length - 1; i >= 0; i--) {
        mapped[i] = {
          id: ++messageSeq,
          text: source[i].text,
          // 不認得的等級一律當成一般說明，避免把未知的字串拼進 class。
          level: MESSAGE_LEVELS.indexOf(source[i].level) >= 0 ? source[i].level : 'info',
          time: new Date(source[i].occurredUtc).toLocaleTimeString('zh-Hant', { hour12: false }),
          fromLog: true
        };
      }

      state.messages = mapped;
      state.messagesUnseen = 0;
      notify();
    }
  };

  global.JetStore = Store;
})(window);
