/*
  前端共用核心（JetUi 命名空間）。
  這裡放 DOM 輔助函式、run() 執行包裝、流程的進入條件與導航、統一的步驟頁尾、
  步驟畫面模組的註冊表，以及和後端契約對應的共用常數。
  各步驟的畫面模組放在獨立檔案（js/steps/*.js）並自行註冊。這個檔案不放業務規則，業務規則以後端為準。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;

  // 畫面功能開關。categoryHierarchy 是科目分類的上下層級與進階設定：第四步分類設定的「進階設定」（分類用途、上層分類）
  // 與第五步科目分類條件的「選取依據」。開關關著時，分類設定只填名稱，和舊版 JET 的科目配對一樣。
  // 開關只決定畫面要不要畫出這些設定，相關的前端程式、後端與資料都保留。分類樹的縮排與展開箭頭，以及科目樹與條件讀回裡的「包含下層分類」，
  // 是依案件資料決定，和這個開關無關：有分類設了上層才會出現，所以開關關著時，新案件看不到它們。
  var FEATURES = { categoryHierarchy: false };

  // 步驟可以單獨載入。有 JetMotion 時交給殼層的 findLive 查找，排除正在淡出的複本，否則改用一般的 querySelector。
  function findLive(root, selector) {
    return global.JetMotion && global.JetMotion.findLive ? global.JetMotion.findLive(root, selector) :
      (root ? root.querySelector(selector) : null);
  }

  // 所有日期輸入都沿用建立案件用的原生日期框，條件清單裡的多種日期寫法則仍由貼上清單處理。
  // 上限固定是 9999-12-31，呼叫端不能改，因為後端只接受四位數年份的日期，沒有上限時年份欄可以打出六位數。
  function dateInputHtml(attributes) {
    return '<input type="date" class="form__input date-input"' +
      controlAttributes(Object.assign({}, attributes, { max: '9999-12-31' })) + '>';
  }

  function controlAttributes(attributes) {
    return Object.keys(attributes || {}).map(function (key) {
      var value = attributes[key];
      return value === false || value == null ? '' : ' ' + key + (value === true ? '' : '="' + esc(value) + '"');
    }).join('');
  }

  function loadFailureHtml(message, retryAttributes, attributes) {
    return '<div class="form-notice" data-load-failure role="alert"' + controlAttributes(attributes) + '><span>' + esc(message) + '</span>' +
      (retryAttributes ? ' <button type="button" class="btn btn--ghost btn--tiny"' + controlAttributes(retryAttributes) + '>重新載入</button>' : '') + '</div>';
  }

  // 讀取被取消或被另一項作業擋下時，在原本放失敗說明的位置改用一般提示，不用警示，按鈕同樣是「重新載入」。
  // message 用 readInterruptionText 給的那一句。
  function loadInterruptionHtml(message, retryAttributes, attributes) {
    return '<div class="form-notice form-notice--info" data-load-interruption role="status"' + controlAttributes(attributes) + '><span>' + esc(message) + '</span>' +
      (retryAttributes ? ' <button type="button" class="btn btn--ghost btn--tiny"' + controlAttributes(retryAttributes) + '>重新載入</button>' : '') + '</div>';
  }

  function searchBoxHtml(label, options) {
    options = options || {};
    return '<form class="page-search' + (options.className ? ' ' + esc(options.className) : '') + '" data-search-box' + controlAttributes(options.attributes) + '>' +
      '<label class="page-search__label"><span>' + esc(label) + '</span>' +
      '<input type="search" class="form__input page-search__input" data-search-input maxlength="' + (options.maxLength || 200) +
      '" placeholder="輸入部分文字" value="' + esc(options.value || '') + '"' + controlAttributes(options.inputAttributes) + '></label>' +
      '<button type="submit" class="btn btn--ghost btn--tiny"' + (options.disabled ? ' disabled' : '') + '>搜尋</button>' +
      '<button type="button" class="btn btn--ghost btn--tiny" data-search-clear data-collapsible-inline' + controlAttributes(options.clearAttributes) +
      (options.value ? '' : ' hidden') + (options.disabled ? ' disabled' : '') + '>清除</button></form>';
  }

  function bindSearchBox(form, submit, inputChanged) {
    if (!form) { return; }
    var input = form.querySelector('[data-search-input]'), clear = form.querySelector('[data-search-clear]');
    form.addEventListener('submit', function (event) {
      event.preventDefault(); submit(input.value.trim(), false);
    });
    input.addEventListener('input', function () {
      clear.hidden = !input.value;
      if (inputChanged) { inputChanged(input.value); }
    });
    clear.addEventListener('click', function () {
      if (global.JetMotion && typeof global.JetMotion.shake === 'function') { global.JetMotion.shake(input); }
      input.value = ''; clear.hidden = true;
      if (inputChanged) { inputChanged(''); }
      submit('', true);
    });
  }

  /* ---- 共用契約鏡像（key 與 label 對齊後端 action 契約） ------ */

  // GL 的借方代碼與貸方代碼標成 literal，使用者在文字框直接填代碼值，沒有選來源欄位的下拉選單。
  // amount: true 對應後端 JetFieldCatalog.AmountMappingKeys。配到這些位置的來源欄是金額，第三步的來源表只依這個標記把它們靠右對齊。
  // report 是這個配對位置所屬欄位在報告與資料預覽上的名稱，對應後端 JetFieldCatalog 的 LegacyFieldName。
  // 金額的各種配對位置屬於同一個欄位，在報告上合成一欄，所以名稱相同。
  var GL_FIELDS = [
    { key: 'voucherNumber', label: '傳票號碼', req: 'always', report: '傳票號碼_JE' },
    { key: 'lineItem', label: '傳票文件項次', req: 'optional', report: '傳票文件項次_JE_S' },
    { key: 'glDate', label: '總帳日期', req: 'always', report: '總帳日期_JE' },
    { key: 'approvalDate', label: '傳票核准日', req: 'optional', report: '傳票核准日_JE' },
    { key: 'accountNumber', label: '會計科目編號', req: 'always', report: '會計科目編號_JE' },
    { key: 'accountName', label: '會計科目名稱', req: 'always', report: '會計科目名稱_JE' },
    { key: 'description', label: '傳票摘要', req: 'always', report: '傳票摘要_JE' },
    { key: 'sourceModule', label: '分錄來源模組', req: 'optional', report: '分錄來源模組_JE' },
    { key: 'createdBy', label: '傳票建立人員', req: 'optional', report: '傳票建立人員_JE' },
    { key: 'approvedBy', label: '傳票核准人員', req: 'optional', report: '傳票核准人員_JE' },
    { key: 'isManual', label: '人工/自動分錄', req: 'optional', report: '人工傳票否_JE_S' },
    { key: 'amount', label: '金額', req: ['signed', 'side', 'flag'], amount: true, report: '傳票金額_JE' },
    { key: 'debitAmount', label: '借方金額', req: ['dual'], amount: true, report: '傳票金額_JE' },
    { key: 'creditAmount', label: '貸方金額', req: ['dual'], amount: true, report: '傳票金額_JE' },
    { key: 'drCr', label: '借貸別', req: ['side', 'flag'], report: '傳票金額_JE' },
    { key: 'drCrDebitCode', label: '借方代碼', req: ['side', 'flag'], literal: true, report: '傳票金額_JE' },
    { key: 'drCrCreditCode', label: '貸方代碼', req: ['side', 'flag'], literal: true, report: '傳票金額_JE' },
    { key: 'postingStatus', label: '過帳狀態', req: 'optional', report: '過帳碼_JE' }
  ];

  var TB_FIELDS = [
    { key: 'accountNumber', label: '會計科目編號', req: 'always', report: '會計科目編號_TB' },
    { key: 'accountName', label: '會計科目名稱', req: 'always', report: '會計科目名稱_TB' },
    { key: 'changeAmount', label: '年度變動金額', req: ['direct'], amount: true, report: '試算表變動金額_TB' },
    { key: 'debitAmount', label: '借方金額', req: ['debitCredit'], amount: true, report: '試算表變動金額_TB' },
    { key: 'creditAmount', label: '貸方金額', req: ['debitCredit'], amount: true, report: '試算表變動金額_TB' },
    { key: 'openingBalance', label: '期初餘額', req: ['openClose'], amount: true, report: '試算表變動金額_TB' },
    { key: 'closingBalance', label: '期末餘額', req: ['openClose'], amount: true, report: '試算表變動金額_TB' },
    { key: 'openingDebitBalance', label: '期初借方', req: ['openCloseBySide'], amount: true, report: '試算表變動金額_TB' },
    { key: 'openingCreditBalance', label: '期初貸方', req: ['openCloseBySide'], amount: true, report: '試算表變動金額_TB' },
    { key: 'closingDebitBalance', label: '期末借方', req: ['openCloseBySide'], amount: true, report: '試算表變動金額_TB' },
    { key: 'closingCreditBalance', label: '期末貸方', req: ['openCloseBySide'], amount: true, report: '試算表變動金額_TB' }
  ];

  // GL 核准日的三種狀態，值是後端 mapping.commit.gl 接受的 approvalDateMode 固定值。
  // mapped 必須配上「傳票核准日」來源欄，而且只能配這一欄。sameAsGlDate 直接沿用標準化後的總帳日期。
  // 兩者不能同時使用，前端會在操作的地方提示，最後仍以後端 mapping.commit.gl 的檢查為準。
  var GL_APPROVAL_DATE_MODES = [
    { value: 'unmapped', label: '—' },
    { value: 'mapped', label: '由來源欄提供' },
    { value: 'sameAsGlDate', label: '與總帳日期相同' }
  ];

  // 攸關資料元素（RDE）欄位型別（後端接受的 rdeFields.valueType 固定值）。
  var RDE_VALUE_TYPES = [
    { value: 'text', label: '文字' },
    { value: 'date', label: '日期' },
    { value: 'amount', label: '金額' }
  ];

  // 攸關資料元素欄位顯示名稱在畫面上的字數上限，和後端 GlRdeStorageLimits.LabelUtf16CodeUnits 相同，以後端為準。
  var RDE_MAX_LABEL_LENGTH = 400;

  // 人工與自動代碼的後端預設值（manualAutoPolicy 未提供時使用）。
  var MANUAL_AUTO_DEFAULTS = { manualValues: ['1'], automaticValues: ['0'] };

  // mapping.valueProfile 每次取樣的上限（action 的 limit 允許 1 到 100）。
  var VALUE_PROFILE_LIMIT = 50;
  // 一次送去比對的來源值上限，和後端 MappingValueProfileHandler.MaxLimit 相同，以後端為準。
  var VALUE_PROFILE_MAX_VALUES = 100;
  // 搜尋文字輸入框的字數上限，和後端 TextStorageLimits.TextUtf16CodeUnits 相同，以後端為準。
  var SEARCH_TEXT_MAX_LENGTH = 400;
  // 既定門檻只用來提供預設值與畫面說明，前端不用它判斷哪些分錄符合條件。
  // preparerMaxEntries 與 accountMaxEntries 是第五步欄位條件裡「編製分錄較少的人員」「較少使用的科目」加入時預設的筆數，
  // 使用者可以改。第四步照舊版不挑出 11 筆以下的人員與科目。
  // 「分錄金額中有連續 0 的尾數」的 0 的個數不是固定值，由後端依 GL 的借方平均算出，見下面的 trailingZeroDigits。
  var PRESCREEN_DEFAULTS = { preparerMaxEntries: 11, accountMaxEntries: 11 };
  // 三種顯示用的筆數各自命名，和後端 query.*Page 預設的 200 列分開定義，也不和上面的既定門檻共用。
  var RESULT_PREVIEW_PAGE_SIZE = 50;
  var TABLE_PAGE_SIZE = 200;
  var REPORT_HISTORY_PAGE_SIZE = 50;

  // 金額方式的名稱不用加號連接，以免被讀成相加。TB 沿用舊版的按鈕名稱，GL 只有雙欄方式沿用舊版名稱。
  // note 是選取後顯示的計算說明。要相減、依正負號判斷借貸，或依借貸別決定正負號的方式才有，直接取用一欄的方式沒有。
  var GL_MODES = [
    { value: 'dual', label: '分別設定借貸金額', note: '以借方減去貸方，計算金額。' },
    { value: 'signed', label: '單一帶號金額欄', note: '正數視為借方，負數視為貸方。' },
    { value: 'side', label: '金額與借貸別', note: '依借貸別決定正負號，借方為正數，貸方為負數。' }
  ];

  var TB_MODES = [
    { value: 'debitCredit', label: '設定借方與貸方金額', note: '以借方減去貸方，計算本期變動金額。' },
    { value: 'direct', label: '設定年度變動金額' },
    { value: 'openClose', label: '設定期初與期末金額', note: '以期末減去期初，計算本期變動金額。' },
    { value: 'openCloseBySide', label: '設定借方貸方之期初期末金額',
      note: '期初與期末各以借方減去貸方，再以期末減去期初，計算本期變動金額。' }
  ];

  // 進階篩選的條件型別。label 逐鍵對應 Domain FilterConditionLabels.RuleTypes，
  // group 是前端呈現用的 metadata。
  // 每種型別需要的前置條件寫在下面的 FILTER_RULE_PREREQUISITES。
  // group 只有 'common' 會用到，用來認出常用篩選條件專用的型別，決定條件列的標題與樣態下拉選單列出哪些條件。條件列的家族分組用的是 filter-step-rules.js 的 RULE_FAMILIES 四個家族，
  // 其他 group 值畫面不會讀。value 是 AST 型別鍵，屬於前後端的傳輸契約，調整標籤時不能跟著改。
  var FILTER_RULE_TYPES = [
    { value: 'fieldValue', label: '欄位值比較', group: 'field' },
    { value: 'accountSide', label: '科目分類', group: 'nature' },
    { value: 'prescreen', label: '預篩選', group: 'risk' },
    { value: 'drCrOnly', label: '借貸限定', group: 'nature' },
    { value: 'manualAuto', label: '人工/自動分錄', group: 'nature' },
    // 借貸科目組合在畫面上只有一張卡，預設的後端型別是 specialAccountCategoryPair。卡上的五種白話模式分屬兩個
    // 後端型別，見 ACCOUNT_COMBINATION_OPTIONS。使用者在卡片的「查找方式」選了查看對方科目的模式，或讀回已儲存的這種條件時，才會用到 accountPair。
    { value: 'accountPair', label: '借貸科目組合（看對方科目）', group: 'pattern', pickerHidden: true },
    { value: 'specialAccountCategoryPair', label: '借貸科目組合', group: 'pattern' },
    { value: 'entityFrequency', label: '科目與人員統計', group: 'pattern' },
    { value: 'group', label: '子條件組', group: 'compound' },
    { value: 'voucher', label: '整張傳票條件', group: 'compound' },
    // 常用篩選條件專用的四種型別，group 是 common，不和其他型別同組。特定尾數則用 FILTER_COMMON_PRESETS 裡欄位條件的預設值。
    // 型別標籤沿用卡片上的用語。
    { value: 'revenueDebitNearQuarterEnd', label: '在該季度前 X 天借記收入', group: 'common' },
    { value: 'revenueWithoutNormalCounterpart', label: '貸方為收入但借方非一般對方科目', group: 'common' },
    { value: 'manualRevenueEntry', label: '收入之人工分錄', group: 'common' },
    { value: 'preparerEqualsApprover', label: '編製人員與核准人員相同', group: 'common' }
  ];

  // 常用篩選條件裡有五張卡重用既有型別：特定人員、特定摘要、空白摘要、特定尾數與非營業日。點卡片會帶入既有型別的預填規則，
  // 沒有另外定義後端型別，以免和後端已有的述詞重複，條件的意思以後端述詞為準。overrides 套在 newFilterCondition 之上，加入時整份深拷貝。
  // 非營業日直接加入一條「總帳日期 在非營業日」，條件會排除補班日，和其他卡片一樣加入目前的條件組。
  // legacyOverrides 是只有這一條的子條件組，只用來認出已儲存情境裡的這張卡，按卡片時不會加入。
  // 摘要的預設關鍵字由 project.load 送來，常用篩選條件的卡片與欄位條件分頁傳票摘要底下的「含特定字詞」都用它預填。
  // 每次都回傳新的陣列，多次加入時不會共用同一份。開啟案件前是空陣列。
  function suspiciousKeywordDefaults() {
    var words = Store.getState().ruleDefaults.suspiciousKeywordDefaults;
    return words ? words.slice() : [];
  }

  function fieldValueOptions() {
    return Store.getState().ruleDefaults.fieldValueOptions;
  }

  var FILTER_COMMON_PRESETS = [
    { key: 'specificPreparer', label: '特定人員建立之分錄',
      overrides: { type: 'fieldValue', field: 'createdBy', operator: 'in', values: [] } },
    { key: 'specificKeywords', label: '特定摘要',
      get overrides() { return { type: 'fieldValue', field: 'description', operator: 'contains', values: suspiciousKeywordDefaults() }; } },
    { key: 'blankDescription', label: '空白摘要',
      overrides: { type: 'fieldValue', field: 'description', operator: 'isBlank' } },
    { key: 'specificTrailingDigits', label: '特定金額尾數',
      get overrides() { return { type: 'fieldValue', field: 'amount', operator: 'endsWithDigits', value: '000000', amountBasis: fieldValueOptions().amountBases.absolute }; } },
    { key: 'nonBusinessDay', label: '非營業日分錄',
      overrides: { type: 'fieldValue', field: 'glDate', operator: 'isNonBusinessDay' },
      legacyOverrides: [{ type: 'group', conditions: [
        { type: 'fieldValue', field: 'glDate', operator: 'isNonBusinessDay', join: 'AND' }
      ] }] }
  ];

  // 已儲存情境裡只有一條「總帳日期 在非營業日」的子條件組，讀回時顯示成「非營業日」，條件樹本身保持原樣。
  // 正本是 Domain FilterConditionLabels.NonBusinessDayAtom，
  // 後端 FilterConditionRenderer 以同一規則辨識。
  var FILTER_COMMON_ATOM_LABELS = {
    nonBusinessDay: '非營業日'
  };

  // 常用篩選條件的十張卡片：「常用篩選條件」分頁的十顆按鈕都由這份資料產生，新增卡片只要加一筆資料。
  // 每筆只是指向既有述詞的標記：
  //   key：卡片代號。條件上的身分標記與案件檔的編輯來源都記這個值，畫面上看不到。
  //   kind:'type'：ref 是既有 FILTER_RULE_TYPES 的 value，點選時帶入一條 newFilterCondition(ref)。
  //   kind:'preset'：ref 是既有 FILTER_COMMON_PRESETS 的 key，點選時帶入這個預設的一條規則。
  //   kind:'spec'：使用明確的覆寫值，固定資產與費用的組合不預選分類。
  // label 是卡片上顯示的文字，沿用常用篩選條件清單的原文。陣列順序就是畫面、自動名稱與動機的順序。
  // 每張卡都可以複選。選取時把規格轉成規則併入草稿，並在每條規則加上 __commonCard 身分標記，
  // 這個標記只給畫面用，送往後端前會拿掉。取消選取時移除帶這個標記的規則，送出時由標記推導出 source:'common'。
  // 名稱與動機可以沿用自動值、自己修改或留白，留白時後端會補上同樣的自動文字。後端對應的是 FilterCommonConditions，兩邊的文字逐字相同。
  // 已儲存情境的 source 由 project.load 讀回，重新儲存時要沿用，不能遺失。
  // 這裡不引入任何新的後端型別或述詞，十張卡全部重用既有的 type 與 preset。
  var FILTER_COMMON_CONDITIONS = [
    { key: 'revenueDebitNearQuarterEnd', defaultRationale: "期末前 X天內收入科目有迴轉分錄，表示收入認列過程中可能存在不適當的調整或更正(案件團隊須提供天數)", kind: 'type', ref: 'revenueDebitNearQuarterEnd', label: '在該季度前 X 天借記收入的會計分錄' },
    { key: 'fixedAssetDebitExpenseCredit', defaultRationale: "借記固定資產科目(如不動產、廠房和設備(PPE))但貸記營業費用或維修費用等費用科目之分錄組合不符合公司營業流程的瞭解，因此屬於為非預期的過帳，可能為舞弊類型分錄及其他調整的特質。", kind: 'spec', ref: 'specialAccountCategoryPair', overrides: { type: 'specialAccountCategoryPair', pairMode: 'drAndCr', categorySelection: 'subtree', debitCategoryIds: [], creditCategoryIds: [] },
      description: '借方選固定資產，貸方選營業費用。',
      label: '借記固定資產(PPE，不含在建)且貸記費用之分錄' },
    { key: 'revenueWithoutNormalCounterpart', defaultRationale: "查核團隊已發現與收入科目相關的未預期或不尋常過帳(貸方為收入，但借方科目非為應收票據/帳款、預收貨款/合約負債)", description: '現金不算一般對方科目。', kind: 'type', ref: 'revenueWithoutNormalCounterpart', label: '貸方為收入但借方非一般對方科目之分錄' },
    { key: 'manualRevenueEntry', defaultRationale: "根據查核核團隊的瞭解，收入科目的過帳一般是自動產生，如為人工分錄非屬正常營業流程的會計分錄", kind: 'type', ref: 'manualRevenueEntry', label: '收入之人工分錄' },
    { key: 'specificPreparer', defaultRationale: "執行長、財務長及高階主管通常不預期會經手會計分錄編製或過帳。且因高階主管所處的位置常有能力能直接或間接操縱會計記錄來進行財務報表舞弊。誘因或壓力愈大，則愈有可能合理化其舞弊行為。", kind: 'preset', ref: 'specificPreparer', label: '特定人員(財務長/執行長/高階主管等)建立之分錄' },
    { key: 'specificKeywords', kind: 'preset', ref: 'specificKeywords', label: '特定摘要(如迴轉、調整等)' },
    { key: 'blankDescription', kind: 'preset', ref: 'blankDescription', label: '空白摘要' },
    { key: 'specificTrailingDigits', kind: 'preset', ref: 'specificTrailingDigits', label: '特定尾數(如 999999/000000 結尾)' },
    { key: 'nonBusinessDay', kind: 'preset', ref: 'nonBusinessDay', label: '非營業日之分錄' },
    { key: 'preparerEqualsApprover', kind: 'type', ref: 'preparerEqualsApprover', label: '編製人員與核准人員相同' }
  ];

  // 十條逐筆預篩選規則在畫面上的對應定義，每條規則一筆。後端正本是 Domain PrescreenRuleDefinitions：
  //   value 與 label 對應 Domain FilterConditionLabels.PrescreenKeys，由 FilterConditionLabelMirrorTests 雙向核對。
  //   prerequisites 逐項對應 Domain JetRuleRequirements，順序相同，由 FilterBackendRuleMirrorFrontendTests 逐項比對。
  //   'gl:' 開頭的是 GL 語意欄位，其他是案件資料。description 是第四步卡片與第五步條件共用的說明。
  // 述詞與需求的正本都在後端。第五步欄位條件的欄位與常用查法、常用篩選條件的卡片、預篩選分頁與條件卡片，都依需求和後端算好的
  // 可用欄位決定是否停用並寫出原因，所以第五步不能用 GL 沒有配對的欄位。這些判斷前端不自己推算。
  var PRESCREEN_RULES = [
    { value: 'prepPeriodApproval', label: '財報準備日起核准', prerequisites: ['gl:approvalDate', 'prepStartDate'],
      description: '傳票核准日在期末財報準備日當日或之後。' },
    { value: 'suspiciousKeywords', label: '摘要特定描述', prerequisites: ['gl:description'],
      // 字詞個數照開啟案件時收到的預設清單計算，還沒收到清單時不寫個數。
      get description() {
        var count = suspiciousKeywordDefaults().length;
        return '摘要包含預設的' + (count ? ' ' + count + ' 個' : '') + '中英文關鍵字之一。';
      } },
    { value: 'unexpectedAccountPair', label: '未預期借貸組合', prerequisites: ['accountMapping', 'revenueCategory', 'counterpartCategory'],
      description: '貸方為收入的分錄，同張傳票沒有應收款項、現金或預收款借方，但至少有一筆借方金額大於 0 的分錄。' },
    // label 是還不知道 0 的個數時用的規則名稱。知道個數後，prescreenConditionLabel 會寫成「金額尾數連續 N 個 0」。
    // 算法寫在 calculation。第四步把它接在 description 後面一起顯示，第五步條件列常駐的小字只寫 description，算法放在滑鼠提示。
    { value: 'trailingZeros', label: '分錄金額中有連續 0 的尾數', prerequisites: ['gl:amount'],
      description: '分錄金額整數部分以連續多個 0 結尾，0 的個數依 GL 平均金額的位數算出。',
      calculation: '借方金額合計除以 GL 分錄數（借方、貸方分錄都算）得到平均，取平均整數的位數減一，例如平均 2,391,281 是 7 位數，取 6 個 0。' },
    { value: 'weekendPosting', label: '週末過帳', prerequisites: ['gl:glDate'],
      description: '總帳日期在每週休息日，補班日照算' },
    { value: 'weekendApproval', label: '週末核准', prerequisites: ['gl:approvalDate'],
      description: '傳票核准日在每週休息日，補班日照算' },
    { value: 'holidayPosting', label: '假日過帳', prerequisites: ['holidayCalendar', 'gl:glDate'],
      description: '總帳日期落在國定假日' },
    { value: 'holidayApproval', label: '假日核准', prerequisites: ['holidayCalendar', 'gl:approvalDate'],
      description: '傳票核准日落在國定假日' },
    { value: 'blankDescription', label: '空白摘要', prerequisites: ['gl:description'],
      description: '摘要欄位空白的分錄。' },
    { value: 'nonAuthorizedPreparer', label: '非授權編製人員', prerequisites: ['authorizedPreparer', 'gl:createdBy'],
      description: '傳票建立人員不在授權編製人員清單裡的分錄。' }
  ];
  function prescreenRule(key) { return PRESCREEN_RULES.find(function (item) { return item.value === key; }); }
  function prescreenConditionDescription(key) { var rule = prescreenRule(key); return rule ? rule.description + (rule.calculation || '') : ''; }
  // 第五步條件列常駐的小字只寫 description，算法另外放在滑鼠提示。
  function prescreenConditionHint(key) {
    var rule = prescreenRule(key);
    return rule ? { text: rule.description, calculation: rule.calculation || '' } : { text: '', calculation: '' };
  }
  function prescreenConditionLabel(key) {
    var zeros = key === 'trailingZeros' ? trailingZeroDigits() : null;
    if (zeros) { return '金額尾數連續 ' + zeros + ' 個 0'; }
    var rule = prescreenRule(key); return rule ? rule.label : key;
  }
  // 「分錄金額中有連續 0 的尾數」的 0 的個數，由後端照舊版用 GL 借方金額合計除以全部分錄筆數算出。
  // 這個值放在已確認的 GL 配對裡，第五步加入「尾數連續多個 0」時也預設用這個個數。還沒確認 GL 配對時回傳 null。
  function trailingZeroDigits() {
    var state = Store.getState();
    var committed = state && state.mapping && state.mapping.gl ? state.mapping.gl.committed : null;
    var zeros = committed ? Number(committed.zerosThreshold) : NaN;
    return zeros >= 1 && zeros <= TAIL_DIGITS_MAX ? zeros : null;
  }

  // 每種條件型別需要的資料，逐項對應後端 Domain JetRuleRequirements.ForFilterCondition。正本在後端，由 FilterBackendRuleMirrorFrontendTests 逐項比對，順序也相同。
  // 'gl:' 開頭的是 GL 語意欄位，其他是案件資料。預篩選條件的需求寫在上面 PRESCREEN_RULES 的 prerequisites。
  var FILTER_RULE_PREREQUISITES = {
    drCrOnly: ['gl:amount'],
    manualAuto: ['gl:isManual'],
    accountSide: ['anyAccountCategory'],
    accountPair: ['anyAccountCategory'],
    specialAccountCategoryPair: ['anyAccountCategory'],
    revenueDebitNearQuarterEnd: ['revenueCategory'],
    revenueWithoutNormalCounterpart: ['revenueCategory', 'counterpartCategory'],
    manualRevenueEntry: ['revenueCategory', 'gl:isManual'],
    preparerEqualsApprover: ['gl:createdBy', 'gl:approvedBy']
  };
  // 這兩種條件需要的是條件自己選的 GL 欄位。如果欄位值比較用的是攸關資料元素欄位，或欄位已不在欄位目錄裡，原因由各自的檢查說明。
  var FILTER_FIELD_RULE_TYPES = ['fieldValue', 'entityFrequency'];
  // 欄位目錄的 GL 語意欄位（後端 JetFieldCatalog.GlFields），依目錄順序。
  var GL_SEMANTIC_FIELDS = ['voucherNumber', 'lineItem', 'glDate', 'approvalDate', 'accountNumber', 'accountName', 'description', 'sourceModule',
    'createdBy', 'approvedBy', 'isManual', 'amount', 'postingStatus'];
  // GL 欄位的原因句。後端的原因句不帶下一步，停用說明再接上下一步，逐字照後端 JetRuleRequirements.GlFieldNextStep。
  var GL_FIELD_UNMAPPED = '尚未選擇來源欄';
  var GL_FIELD_NEXT_STEP = '，請回「欄位配對」補上';

  // AuditCore PrescreenPositioningRenderer 的逐字鏡像。有預篩選結果時一律用後端回傳的 positioning，回放已存的摘要時後端也會補上。
  // 還沒有預篩選結果時，例如流程總覽、第四步卡片與匯出畫面，就用這份相同的文字。文字由對照測試逐欄核對，前端不能自行改寫。
  var PRESCREEN_POSITIONING_COPY = {
    aggregateGuidance: '查看編製人員與較少使用科目的分錄筆數及金額。',
    signalGuidance: '符合條件的分錄供初步查核',
    reportGuidance: '可在此產生預篩選報告，或在匯出底稿時一併產生。'
  };

  function prescreenPositioningCopy(p) {
    return p && p.positioning && typeof p.positioning === 'object' ? p.positioning : PRESCREEN_POSITIONING_COPY;
  }

  // 科目配對分析的三種模式。
  var ACCOUNT_PAIR_MODE_OPTIONS = [
    { value: 'exact', label: '借方是 A 且貸方是 B' },
    { value: 'debitAnchor', label: '借方是 A，看它的對方科目' },
    { value: 'creditAnchor', label: '貸方是 B，看它的對方科目' }
  ];

  // 借貸科目組合卡的模式選單。這只是前端的呈現方式，送往後端的仍是 accountPair 與 specialAccountCategoryPair 兩種型別。
  // accountPair 的 exact 與 specialAccountCategoryPair 的 drAndCr 述詞相同，新加入的條件只用後者，exact 只在讀回已儲存的這種條件時使用。
  var ACCOUNT_COMBINATION_OPTIONS = [
    { type: 'specialAccountCategoryPair', mode: 'drAndCr', label: '借方是 A 且貸方是 B' },
    // 兩個否定模式照舊版的做法，把同一張傳票對方那一側的分錄一起輸出。
    { type: 'specialAccountCategoryPair', mode: 'drNotCr', label: '借方是 A 且整張傳票沒有 B 貸方' },
    { type: 'specialAccountCategoryPair', mode: 'notDrCr', label: '貸方是 B 且整張傳票沒有 A 借方' },
    { type: 'accountPair', mode: 'debitAnchor', label: '借方是 A，看它的對方科目' },
    { type: 'accountPair', mode: 'creditAnchor', label: '貸方是 B，看它的對方科目' },
    { type: 'accountPair', mode: 'exact', label: '借方是 A 且貸方是 B（舊格式）', legacy: true }
  ];

  // 第五步「欄位條件」分頁裡每個欄位的常用查法。依欄位分組，收在欄位的「加入」按鈕打開的選單裡，
  // 按下時只把 conditions 這一條加入目前作用中的條件組。
  // 每個項目掛在各自的欄位底下，常數與相關函式的名稱都用常用查法的字根 shortcut。
  // 型別與比較方式都是後端既有的。前置條件由 filter-step 依條件內容查規則需求表。
  // __periodEndDays 是往前算的天數，加入時由查核截止日往前算出起訖日期。label 是選單裡顯示的短名稱，name 是完整名稱，
  // 用在螢幕報讀與滑鼠提示。field 是欄位條件分頁的欄位識別，accountCategory 是欄位條件分頁「類別」那一組裡「科目分類」的入口。
  var FIELD_SHORTCUT_GROUPS = [
    { key: 'glDate', field: 'glDate', checks: [
      { key: 'glDateWeekend', label: '週末', name: '總帳日期在週末', conditions: [{ type: 'fieldValue', field: 'glDate', operator: 'isWeekend' }] },
      { key: 'glDateHoliday', label: '國定假日', name: '總帳日期在國定假日', conditions: [{ type: 'fieldValue', field: 'glDate', operator: 'isHoliday' }] },
      { key: 'glDateNonBusinessDay', label: '非營業日', name: '總帳日期在非營業日', conditions: [{ type: 'fieldValue', field: 'glDate', operator: 'isNonBusinessDay' }] },
      { key: 'glDateRange', label: '日期區間', name: '總帳日期在指定日期區間', focusValue: true, conditions: [{ type: 'fieldValue', field: 'glDate', operator: 'between', from: '', to: '' }] },
      { key: 'periodEndDays', label: '期末最後幾天', name: '查核期末最後幾天', conditions: [{ type: 'fieldValue', field: 'glDate', operator: 'between', from: '', to: '', __periodEndDays: 7 }] }
    ] },
    { key: 'approvalDate', field: 'approvalDate', checks: [
      { key: 'approvalDateWeekend', label: '週末', name: '傳票核准日在週末', conditions: [{ type: 'fieldValue', field: 'approvalDate', operator: 'isWeekend' }] },
      { key: 'approvalDateHoliday', label: '國定假日', name: '傳票核准日在國定假日', conditions: [{ type: 'fieldValue', field: 'approvalDate', operator: 'isHoliday' }] },
      { key: 'approvalDateNonBusinessDay', label: '非營業日', name: '傳票核准日在非營業日', conditions: [{ type: 'fieldValue', field: 'approvalDate', operator: 'isNonBusinessDay' }] },
      { key: 'approvalDateRange', label: '日期區間', name: '傳票核准日在指定日期區間', focusValue: true, conditions: [{ type: 'fieldValue', field: 'approvalDate', operator: 'between', from: '', to: '' }] },
      { key: 'prepPeriodApproval', label: '財報準備日起核准', name: '財報準備日起核准的分錄', conditions: [{ type: 'prescreen', prescreenKey: 'prepPeriodApproval' }] }
    ] },
    { key: 'amount', field: 'amount', checks: [
      // 內建的金額門檻一律含門檻本身。
      { key: 'largeAmount', label: '大額', name: '大額分錄', focusValue: true,
        get conditions() { return [{ type: 'fieldValue', field: 'amount', operator: 'greaterThanOrEqual', value: '', amountBasis: fieldValueOptions().amountBases.absolute }]; } },
      // 加入的是一條條件，已儲存情境裡「整數尾數符合 000000 且金額絕對值大於或等於 1」的子條件組也讀得回來。
      // 個數先留空，加入時帶入由 GL 算出的個數，見 FilterValues.zeroRunDefault。
      { key: 'trailingZeros', label: '尾數連續多個 0', name: '金額尾數連續多個 0',
        get conditions() { return [{ type: 'fieldValue', field: 'amount', operator: 'endsWithZeros', value: '', amountBasis: fieldValueOptions().amountBases.absolute }]; } }
    ] },
    { key: 'description', field: 'description', checks: [
      { key: 'descriptionKeywords', label: '含特定字詞', name: '摘要含特定字詞',
        get conditions() { return [{ type: 'fieldValue', field: 'description', operator: 'contains', values: suspiciousKeywordDefaults() }]; } },
      { key: 'blankDescription', label: '空白', name: '空白摘要', conditions: [{ type: 'fieldValue', field: 'description', operator: 'isBlank' }] }
    ] },
    { key: 'accountNumber', field: 'accountNumber', checks: [
      { key: 'rareAccounts', label: '較少使用的科目', name: '較少使用的科目', conditions: [{ type: 'entityFrequency', field: 'accountNumber', countUnit: 'entries', countOperator: 'lessThanOrEqual',
        countFrom: String(PRESCREEN_DEFAULTS.accountMaxEntries) }] }
    ] },
    { key: 'createdBy', field: 'createdBy', checks: [
      { key: 'rarePreparers', label: '編製分錄較少的人員', name: '編製分錄較少的人員', conditions: [{ type: 'entityFrequency', field: 'createdBy', countUnit: 'entries',
        countOperator: 'lessThanOrEqual', countFrom: String(PRESCREEN_DEFAULTS.preparerMaxEntries) }] }
    ] },
    { key: 'accountCategory', field: 'accountCategory', checks: [
      { key: 'categoryPair', label: '借方與貸方分類組合', name: '借方與貸方分類組合', conditions: [{ type: 'specialAccountCategoryPair' }] }
    ] }
  ];

  // 特殊科目類別配對（specialAccountCategoryPair）的三種模式，A 是借方類別，B 是貸方類別。
  // 三種模式都要同時填 A 與 B，否定模式也需要另一側才能判定「不存在」。這點和 accountPair 的錨定模式不同，
  // 所以每種模式都顯示借方與貸方兩個 categorySelect，標籤也明確寫出借貸方向與否定的意思。
  var SPECIAL_PAIR_MODE_OPTIONS = [
    { value: 'drAndCr', label: '借方是 A 且貸方是 B' },
    { value: 'drNotCr', label: '借方是 A 且整張傳票沒有 B 貸方' },
    { value: 'notDrCr', label: '貸方是 B 且整張傳票沒有 A 借方' }
  ];

  // 借貸科目分類（accountSide）的兩種模式。標籤鏡像 Domain FilterConditionLabels。
  var ACCOUNT_SIDE_MODE_OPTIONS = [
    { value: 'is', label: '科目屬於指定分類' },
    { value: 'isNot', label: '科目不屬於指定分類' }
  ];

  // 科目配對的單側多選分類在讀回文字裡用的分隔字元。正本是 Domain FilterConditionLabels.CategoryListSeparator。
  // 讀回文字以後端 renderer 的輸出為準，前端讀回只沿用同一個分隔字元，其他呈現方式都跟著後端。
  var FILTER_CATEGORY_LIST_SEPARATOR = '、';

  // 每個案件可儲存的篩選情境數，和後端 FilterScenarioLimits.MaxSavedScenarios 相同，以後端為準。
  var FILTER_MAX_SAVED_SCENARIOS = 10;
  // 情境名稱的長度上限，和後端 FilterScenarioLimits.MaxNameLength 相同，輸入框直接用它限制字數。
  var FILTER_MAX_SCENARIO_NAME_LENGTH = 400;

  // 欄位值條件每條值清單的上限，和後端相同，可放 1 到 100 個值，以後端為準。
  var TYPED_SET_MAX_VALUES = 100;

  // 尾數比對每組的位數上限，和後端 TrailingZeroThreshold.MaxCustomDigits 相同，以後端為準。
  var TAIL_DIGITS_MAX = 12;

  // 遇到認不得的預篩選條件、借貸組合方式或條件類型時，畫面顯示這個名稱代替程式代號。
  var RETIRED_CONDITION_LABEL = '已停用的條件';

  // 條件內容損毀時寫在那一條條件下方的句子，逐字照後端 FilterScenarioCorruption.RuleMessage。
  var CORRUPT_CONDITION_NOTE = '此條件內容有誤，請刪除後重新設定';

  // 科目分類 semantic role 的固定選項，對應 Domain AccountCategoryBuiltIns 的 role。
  // 業務判斷只看 role，不看顯示名稱，所以自訂分類只要指定和內建分類相同的 role，就會納入同一個結果。
  var ACCOUNT_CATEGORY_ROLES = [
    { value: 'revenue', label: '收入' },
    { value: 'receivables', label: '應收款項' },
    { value: 'cash', label: '現金' },
    { value: 'receipt_in_advance', label: '預收款項' },
    { value: 'others', label: '其他' }
  ];

  // 內建分類的固定身分與顯示名稱，對應 Domain AccountCategoryBuiltIns。身分、role 與顯示名稱都不能改。
  // 案件裡存著改過的名稱時，分類設定拿這裡的名稱當作可以改回的原名。
  var ACCOUNT_CATEGORY_BUILT_INS = [
    { categoryId: 'builtin.revenue', label: 'Revenue', ordinal: 0, semanticRole: 'revenue', isBuiltIn: true },
    { categoryId: 'builtin.receivables', label: 'Receivables', ordinal: 1, semanticRole: 'receivables', isBuiltIn: true },
    { categoryId: 'builtin.cash', label: 'Cash', ordinal: 2, semanticRole: 'cash', isBuiltIn: true },
    { categoryId: 'builtin.receipt_in_advance', label: 'Receipt in advance', ordinal: 3, semanticRole: 'receipt_in_advance', isBuiltIn: true },
    { categoryId: 'builtin.others', label: 'Others', ordinal: 4, semanticRole: 'others', isBuiltIn: true }
  ];

  var CATEGORY_MAX_LABEL_LENGTH = 400;

  // 可以當作文字或日期條件的邏輯欄位，是後端白名單在前端的副本，驗證以後端為準。
  var FILTER_TEXT_FIELDS = ['voucherNumber', 'lineItem', 'accountNumber', 'accountName', 'description', 'sourceModule', 'createdBy', 'approvedBy'];
  var FILTER_DATE_FIELDS = ['glDate', 'approvalDate'];

  /* ---- DOM 輔助 ------------------------------------------------------------ */

  function $(bind) {
    return document.querySelector('[data-bind="' + bind + '"]');
  }

  function setText(bind, text) {
    var el = $(bind);
    if (el) { el.textContent = text; }
  }

  function esc(text) {
    var div = document.createElement('div');
    div.textContent = text == null ? '' : String(text);
    return div.innerHTML
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  // 把文字放進剪貼簿，訊息區的「複製紀錄」與資料庫條件式的「複製」共用。先用 navigator.clipboard，
  // 沒有或被拒絕時，改放進畫面外的暫時輸入框，用 execCommand('copy') 複製。兩種都不行時回傳失敗的 Promise。
  function writeClipboardText(value) {
    function fallback() {
      try {
        var textarea = document.createElement('textarea');
        textarea.value = value;
        textarea.setAttribute('readonly', '');
        textarea.style.position = 'fixed';
        textarea.style.left = '-9999px';
        textarea.style.opacity = '0';
        document.body.appendChild(textarea);
        try {
          textarea.focus();
          textarea.select();
          return document.execCommand('copy')
            ? Promise.resolve()
            : Promise.reject(new Error('clipboard copy was rejected'));
        } finally {
          textarea.remove();
        }
      } catch (error) {
        return Promise.reject(error);
      }
    }

    if (global.navigator && global.navigator.clipboard && global.navigator.clipboard.writeText) {
      return global.navigator.clipboard.writeText(value).catch(fallback);
    }
    return fallback();
  }

  // 畫面上金額的共用顯示格式：兩位小數加千分位，各畫面都一樣，但報表與底稿不用這個格式。
  // 唯一的例外是右側資料預覽，那裡的金額固定顯示四位小數，
  // 由 data-preview.js 的 previewMoney 依後端給的十進位字串補零，不會經過這裡。
  // 這裡只處理顯示格式，不做計算，前端不能計算金額。
  // 輸入框、篩選條件值與送給後端的值也不經過這裡。
  // null、undefined、空字串、NaN 這類空值或無效值一律顯示 '—'。其他值一律顯示兩位小數，例如 0 顯示為 0.00，35920.33 顯示為 35,920.33。
  function money(value) {
    if (value === null || value === undefined || value === '') { return '—'; }
    var n = Number(value);
    return isNaN(n)
      ? '—'
      : n.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
  }

  // 畫面上數量的唯一寫法：筆數、列數這類數量加千分位。Excel 列號、第幾組第幾條與頁碼這類位置，
  // 以及年份、日期、傳票號碼與科目代號這類代碼都不是數量，不用這個函式。空值或無效值寫「—」。
  // 後端訊息裡的數量由 Domain 的 CountText.Format 處理，兩邊寫法相同。
  function countText(value) {
    return (value == null || isNaN(value)) ? '—' : Number(value).toLocaleString('en-US');
  }

  // 只有差額與淨額用這個顯示方式：金額不是 0、但四捨五入後顯示成 0.00 時，改寫「不足 0.01」，負數寫「負值，不足 0.01」。
  // 這只影響畫面，後端的值與報表的精度都不變。
  function moneyDifference(value) {
    var formatted = money(value), number = Number(value);
    if (number !== 0 && (formatted === '0.00' || formatted === '-0.00')) {
      return number < 0 ? '負值，不足 0.01' : '不足 0.01';
    }
    return formatted;
  }

  // 把後端的 UTC ISO 時間轉成當地的年月日時分，用 24 小時制。流程總覽與步驟清單共用這一個格式。
  // 沒有時間或無法解析時回傳固定的說明，不把原始字串直接顯示給使用者。
  function formatDateTime(iso) {
    if (!iso) { return '尚無紀錄'; }
    var date = new Date(iso);
    if (isNaN(date.getTime())) { return '時間未提供'; }
    return date.toLocaleString('zh-Hant', {
      year: 'numeric', month: '2-digit', day: '2-digit',
      hour: '2-digit', minute: '2-digit', hour12: false
    });
  }

  // 非同步讀取共用的檢查，確認收到的是最新一次請求的回應。每次呼叫 issue 都會讓上一張 ticket 失效，呼叫端也可以另外提供
  // 自己的狀態判斷函式，例如檢查案件、資料世代、草稿 revision 或 savedScenarios 參照。workflow 重設或快取作廢時呼叫 invalidate。
  // issue 回傳的函式另外帶 isLatest()，只看這次是不是最後送出的請求，不看呼叫端的狀態判斷。
  // 回應因為狀態改變而不採用、之後也沒有再送出請求時，呼叫端用它判斷要不要把讀取中的記號拿掉。
  function createLatestResponseGuard() {
    var revision = 0;
    return {
      issue: function (stillCurrent) {
        var issuedRevision = ++revision;
        function isLatest() { return issuedRevision === revision; }
        function accept() { return isLatest() && (!stillCurrent || stillCurrent()); }
        accept.isLatest = isLatest;
        return accept;
      },
      invalidate: function () { revision++; }
    };
  }

  // 統一的 action 執行包裝：同一時間只執行一項作業（single-flight），管理 busy 狀態，並把錯誤寫進訊息區。
  // 進入時如果已經 busy，會留下看得到的提示，然後回傳 resolved no-op，不執行 factory。busy 只在這個入口判斷，各步驟不自己寫
  //   `if (busy) return`，鍵盤、頂列、目錄與預覽都不能另外開始第二項作業。
  // 錯誤在這裡吸收，因為已經顯示給使用者，也避免出現 unhandled rejection。後端回 operation_in_progress 時，照實顯示「另一項作業還在進行」。
  // 成功時只留一則完成訊息，耗時寫在同一則裡：
  // options.completionMessage(value) 回傳這個操作自己的完成句，Ui.run 記成「完成句，耗時 X。」，操作本身不用另外記完成句。
  // 回傳空字串表示這次其實沒有做事，例如沒有選檔，這時不記訊息。沒有 completionMessage 但有 logCompletion 時，
  // 記「操作名稱完成，耗時 X。」。logCompletionWhen 可以排除「檔案選擇已取消」這類 resolved no-op。
  // 失敗與取消會在括號裡附上總耗時，有 busyDetail 時再附上最後的進度。被擋下與「另一項作業還在進行」都還沒開始做事，所以不附耗時。
  // 失敗與被擋下時，一律在目前步驟顯示提示框（見 state.operationFailure），只有 options.inlineError 表示
  // 這個操作已經把錯誤寫在自己的就地錯誤框時例外。onError 只是收到錯誤後的額外處理，有沒有 onError 都不影響提示框。
  // 使用者自己取消與「另一項作業還在進行」也會呼叫 onError，但都不算失敗（見 isCancelledOrInProgress）。
  // 這兩種情況只在訊息面板記一則。呼叫端要把原因寫進錯誤框時，先用那個函式把它們排除。
  // options.refresh 是呼叫端宣告在完成後執行的更新動作。refreshWhen 可以是 success 或 settled，預設是 settled。
  // refresh 一律等主作業解除 busy 後才執行，更新失敗時只另外記一則訊息，主作業的結果維持不變。
  function monotonicNowMilliseconds() {
    if (global.performance && typeof global.performance.now === 'function') {
      return global.performance.now();
    }
    return Date.now();
  }

  // 耗時一律照這裡的寫法顯示，不寫成毫秒。不到 60 秒寫一位小數的秒，例如「4.2 秒」，
  // 60 秒以上寫「2 分 51 秒」，一小時以上寫「1 小時 3 分」。四捨五入是 0.0 秒時寫「不到 0.1 秒」。
  var UNDER_TENTH_SECOND = '不到 0.1 秒';
  function formatElapsed(milliseconds) {
    var value = Math.max(0, Number(milliseconds) || 0);
    var tenths = Math.round(value / 100);
    if (tenths === 0) { return UNDER_TENTH_SECOND; }
    if (tenths < 600) { return (tenths / 10).toFixed(1) + ' 秒'; }
    var seconds = Math.round(value / 1000);
    if (seconds < 3600) { return Math.floor(seconds / 60) + ' 分 ' + (seconds % 60) + ' 秒'; }
    var minutes = Math.floor(seconds / 60);
    return Math.floor(minutes / 60) + ' 小時 ' + (minutes % 60) + ' 分';
  }

  // 「耗時」「經過」接上時間的唯一寫法，例如「耗時 4.2 秒」。不到 0.1 秒時寫「耗時不到 0.1 秒」，中間不空格。
  function elapsedPhrase(prefix, milliseconds) {
    var text = formatElapsed(milliseconds);
    return prefix + (text === UNDER_TENTH_SECOND ? '' : ' ') + text;
  }

  // 成功時要記的那一句，不需要記時回傳空字串。
  function completionSentence(label, options, value) {
    if (typeof options.logCompletionWhen === 'function' && !options.logCompletionWhen(value)) { return ''; }
    if (typeof options.completionMessage === 'function') {
      return trimSentenceEnd(options.completionMessage(value));
    }
    return options.logCompletion ? label + '完成' : '';
  }

  // 「另一項作業還在進行」的唯一寫法。
  var OTHER_OPERATION_RUNNING = '另一項作業還在進行，請等它完成後再試。';

  // 讀取被使用者取消時，在原本放讀到內容的位置寫的那一句。
  var READ_CANCELLED = '讀取已取消';

  // 使用者自己取消，或 JET 回覆另一項作業還在進行，都不算這次操作失敗。這時不寫進錯誤框，也不標成失敗，
  // 畫面維持操作開始前的樣子，只由 Ui.run 在訊息面板記一則。要不要當成失敗只看這個函式，各處不要自己比對錯誤代碼。
  function isCancelledOrInProgress(error) {
    return !!error && (error.code === 'operation_cancelled' || error.code === 'operation_in_progress');
  }

  // 讀取沒有拿到資料時，在原位置要寫的那一句。取消時寫「讀取已取消」，被另一項作業擋下時寫「另一項作業還在進行」。
  // 真的失敗時回傳空字串，由呼叫端照舊寫失敗的原因。
  function readInterruptionText(error) {
    if (!isCancelledOrInProgress(error)) { return ''; }
    return error.code === 'operation_cancelled' ? READ_CANCELLED : OTHER_OPERATION_RUNNING;
  }

  // 取消與失敗在訊息面板的那一則，括號裡附上耗時與最後進度，括號後面以句號結尾。
  function elapsedNote(elapsedMilliseconds, lastProgress) {
    return '（' + elapsedPhrase('耗時', elapsedMilliseconds) + (lastProgress ? '，最後進度：' + lastProgress : '') + '）。';
  }

  // 取消與另一項作業還在進行時，訊息面板要記的那一則與等級，Ui.run 與 runBackground 共用。不是這兩種情形時回傳 null。
  // 另一項作業還在進行時，這次作業還沒開始，所以不附耗時，記成需要注意。取消時附上耗時與最後進度，記成一般說明。
  function interruptionMessage(label, error, elapsedMilliseconds, lastProgress) {
    if (!isCancelledOrInProgress(error)) { return null; }
    if (error.code === 'operation_in_progress') {
      return { text: trimSentenceEnd(OTHER_OPERATION_RUNNING) + '。', level: 'warn' };
    }
    return { text: label + '已取消' + elapsedNote(elapsedMilliseconds, lastProgress), level: 'info' };
  }

  // TypeError 這類 JavaScript 內建的程式錯誤是程式本身的問題，英文原文不顯示給使用者，畫面上也不出現系統用詞。
  // 這時和錯誤沒有訊息時一樣，改用呼叫端給的說明。呼叫端沒給時，用和後端非預期錯誤相同的那一句。
  // 後端回的錯誤與前端自己寫的說明照原句顯示。
  var UNEXPECTED_ERROR_MESSAGE = '發生非預期的錯誤，請再試一次。';

  // 用錯誤名稱判斷，這樣 iframe 或測試用的另一個執行環境丟出的內建錯誤也認得出來。
  var PROGRAM_ERROR_NAMES = ['TypeError', 'ReferenceError', 'RangeError', 'SyntaxError', 'EvalError', 'URIError'];

  function isProgramError(error) {
    return !!error && PROGRAM_ERROR_NAMES.indexOf(error.name) >= 0;
  }

  function errorText(error, fallback) {
    if (error && error.message && !isProgramError(error)) { return error.message; }
    return fallback == null ? UNEXPECTED_ERROR_MESSAGE : fallback;
  }

  // 進度接進訊息時，開頭「工作底稿：正在…」的冒號拿掉，免得一句出現兩個冒號。
  // 忙碌畫面上的進度保留原文，只有訊息面板用這個寫法。
  // 請使用者先取消或等候的提示和進度寫在忙碌畫面的同一行，但它不是進度，不接進訊息。
  function progressInMessage(detail) {
    if (detail === departureRetryMessage({ activeRequestId: true }) || detail === departureRetryMessage({})) { return ''; }
    return String(detail || '').replace(/^([^：，「」]+)：(?=正在)/, '$1');
  }

  // 最後進度不要重複寫耗時，所以拿掉進度文字結尾的「，經過 …」。
  function progressWithoutElapsed(detail) {
    return progressInMessage(detail).replace(/，經過[^，]*$/, '');
  }

  // 操作是否已把錯誤寫在自己的就地錯誤框。
  // inlineError 可以是布林值，或收到錯誤後回傳真假的函式。沒有設定 inlineError 的操作一律顯示步驟提示框。
  function showsErrorInline(options, error) {
    if (typeof options.inlineError === 'function') { return !!options.inlineError(error); }
    return !!options.inlineError;
  }

  // 整個畫面同一時間只跑一項作業。已經有作業在跑時，這次的 promiseFactory 不會執行，只記一則訊息，畫面要和按下前一樣。
  // 所以呼叫端自己的進行中記號、事件訂閱、要拿掉哪些東西的預告，以及清掉上一次錯誤，都寫在 promiseFactory 裡面，
  // 不要寫在呼叫 run 之前，因為 promiseFactory 只在這次作業真的開始時執行，寫在外面的東西在被擋下時沒有人收拾。
  // 作業開始時只通知忙碌狀態，中央面板不會重畫。記號要馬上畫出來時，由 promiseFactory 自己呼叫 Store.touch()。
  // 使用者已經改了畫面上的控制項（勾選、下拉選單、輸入框）才呼叫 run 時，用 options.onBlocked 把控制項改回去。
  // 它只在這次作業沒有開始時呼叫。
  function run(label, promiseFactory, options) {
    options = options || {};
    if (Store.getState().busy) {
      var current = Store.getState();
      Store.addMessage(
        current.busyLabel ? '「' + current.busyLabel + '」還在進行，請等它完成後再試。' : OTHER_OPERATION_RUNNING,
        'info');
      if (typeof options.onBlocked === 'function') {
        try {
          options.onBlocked();
        } catch (callbackError) {
          if (global.console) { global.console.error('JET action blocked callback failed:', callbackError); }
        }
      }
      return Promise.resolve();
    }
    var startedAt = monotonicNowMilliseconds();
    // 重試任何操作時，上一次的步驟失敗提示先拿掉。
    Store.clearOperationFailure();
    Store.setBusy(true, label);
    var operationSucceeded = false;
    var promise;
    try {
      promise = promiseFactory();
    } catch (error) {
      promise = Promise.reject(error);
    }
    // 取消目標只由 app.js 在請求送出時依可取消動作清單設定。這裡不用 promise 上的 requestId 補設，
    // 否則開啟資料夾這類不能取消的動作也會出現取消鈕。
    return Promise.resolve(promise)
      .then(function (value) {
        operationSucceeded = true;
        var sentence = completionSentence(label, options, value);
        if (sentence) {
          Store.addMessage(
            sentence + '，' + elapsedPhrase('耗時', monotonicNowMilliseconds() - startedAt) + '。',
            'info');
        }
        return value;
      })
      .catch(function (error) {
        // 訊息分成三級。操作失敗記為錯誤，被擋下與另一項作業還在進行記為需要注意，使用者自己取消則是一般說明。
        // 取消與另一項作業還在進行的寫法和背景讀取共用，見 interruptionMessage。
        var lastProgress = progressWithoutElapsed(Store.getState().busyDetail);
        var interruption = interruptionMessage(label, error, monotonicNowMilliseconds() - startedAt, lastProgress);
        var message;
        var level;
        var stepNotice;
        if (interruption) {
          message = interruption.text;
          level = interruption.level;
        } else if (error && (error.code === 'completeness_prerequisite_failed' || error.code === 'no_saved_scenario')) {
          // 沒有已儲存的情境也是前置條件不足，和尚無法執行用同一種寫法。這次作業還沒開始，所以不附耗時。
          stepNotice = label + '尚無法執行：' + trimSentenceEnd(errorText(error)) + '。';
          message = stepNotice;
          level = 'warn';
        } else {
          // 原因若以句號結尾，先拿掉，避免出現「。（」或「。。」。
          // 步驟提示框只寫動作與原因，耗時與最後進度只寫進訊息面板。
          var reason = label + '失敗：' + trimSentenceEnd(errorText(error));
          stepNotice = reason + '。';
          message = reason + elapsedNote(monotonicNowMilliseconds() - startedAt, lastProgress);
          level = 'error';
        }
        Store.addMessage(message, level);
        var current = Store.getState();
        if (!interruption && current.view === 'workflow' && !showsErrorInline(options, error)) {
          Store.setOperationFailure({ label: label, message: stepNotice, level: level, stepIndex: current.currentStepIndex });
        }
        if (typeof options.onError === 'function') {
          try {
            options.onError(message, error);
          } catch (callbackError) {
            if (global.console) { global.console.error('JET action error callback failed:', callbackError); }
          }
        }
      })
      .finally(function () {
        Store.setBusy(false);
      })
      .then(function (value) {
        if (!options.refresh || (options.refreshWhen === 'success' && !operationSucceeded)) {
          return value;
        }
        return Promise.resolve()
          .then(options.refresh)
          .catch(function (error) {
            Store.addMessage((options.refreshLabel || '重新整理') + '失敗：' + errorText(error), 'error');
          })
          .then(function () { return value; });
      });
  }

  // 在背景執行唯讀、可以併行的讀取：不占用 single-flight，也不設 busy，所以不會顯示整個介面的遮罩，只負責吸收錯誤。
  // 只用在後端已允許併行、不該被進行中作業的遮罩擋住的唯讀讀取，例如資料預覽在資料世代改變時的自動更新。
  // 這種更新會在某個變更型作業的 run 還在 busy 時觸發，如果走 run 會被 single-flight 擋掉，畫面就停留在舊的預覽。
  // 唯讀讀取也可能收到另一項作業還在進行。要讀的結果還沒算好時，後端會先補算。補算不能和寫入作業同時進行，
  // 所以有寫入作業在進行時，後端就這樣回覆。
  // 訊息面板的寫法和 Ui.run 相同：取消記成一般說明並附上耗時，另一項作業還在進行記成需要注意，其他錯誤記成錯誤。
  // promiseFactory 執行期間送出的請求都是背景讀取，app.js 用 isStartingBackgroundRead 認出它們，取消鈕不會改成對準這些請求。
  var startingBackgroundReads = 0;
  var runningBackgroundReads = 0;
  function runBackground(label, promiseFactory) {
    var startedAt = monotonicNowMilliseconds();
    var promise;
    startingBackgroundReads++;
    try {
      promise = promiseFactory();
    } finally {
      startingBackgroundReads--;
    }
    runningBackgroundReads++;
    return promise
      .catch(function (error) {
        var interruption = interruptionMessage(label, error, monotonicNowMilliseconds() - startedAt, '');
        if (interruption) {
          Store.addMessage(interruption.text, interruption.level);
          return;
        }
        Store.addMessage(label + '失敗：' + errorText(error), 'error');
      })
      .finally(function () {
        runningBackgroundReads--;
        // 背景讀取都做完後，請使用者等候的步驟提示就不成立了。
        var notice = Store.getState().operationFailure;
        if (!runningBackgroundReads && notice && notice.waiting) { Store.clearOperationFailure(); }
      });
  }

  // 目前是不是正在送出背景讀取的請求。請求開始的通知是同步送出的，所以在 runBackground 的 promiseFactory 裡為真。
  function isStartingBackgroundRead() {
    return startingBackgroundReads > 0;
  }

  /* ---- 案件鎖：離開案件時釋放 ------------------------ */
  // 實際離開案件時釋放案件鎖。這把鎖是本機的檔案鎖，不需要續租。這裡只把要求轉給後端，沒有業務邏輯。

  // 離開案件時直接等後端釋放鎖。這裡不能用會略過
  // operation_in_progress 的 runBackground，否則長時間的作業還在寫入時，畫面可能就先離開案件。
  function releaseProjectLease() {
    if (global.JetApi.isReady()) {
      return global.JetApi.projectReleaseLock({});
    }
    if (!Store.getState().project) {
      return Promise.resolve({ ok: true });
    }
    var unavailable = new Error(global.JetApi.NOT_READY_MESSAGE);
    unavailable.code = 'bridge_not_ready';
    return Promise.reject(unavailable);
  }

  // 句子不寫離開用的按鈕名稱，兩種離開動作用同一句。下面的 departure 參數只標明是哪一種離開動作。
  function departureRetryMessage(state) {
    return state.activeRequestId
      ? '作業還在進行，請先按「取消作業」。'
      : '作業還在進行，請等它完成後再試一次。';
  }

  // busy 時主畫面與訊息 rail 會被 overlay 遮住，所以提示也要同時寫進看得到的 busyDetail。
  function showBusyDepartureGuidance(departure) {
    var state = Store.getState();
    var message = departureRetryMessage(state);
    Store.setBusyDetail(message);
    reportDeparture(departure, message, 'warn');
  }

  // 沒有離開成功的原因記在訊息區。沒有忙碌遮罩時，也寫在目前步驟的標題下方，使用者才知道為什麼還留在原地。
  // 案件清單沒有步驟標題，只記在訊息區。
  function reportDeparture(departure, message, level) {
    var state = Store.getState();
    Store.addMessage(message, level);
    if (state.view === 'workflow' && !state.busy) {
      Store.setOperationFailure({ label: departure, message: message, level: level, stepIndex: state.currentStepIndex,
        waiting: level === 'warn' });
    }
  }

  function handleProjectDepartureFailure(error, departure) {
    if (error && error.code === 'operation_in_progress') {
      var state = Store.getState();
      var message = departureRetryMessage(state);
      if (state.activeRequestId) {
        Store.setBusyDetail(message);
      } else {
        Store.setBusy(false);
      }
      reportDeparture(departure, message, 'warn');
      return;
    }
    Store.setBusy(false);
    // 沒有原因時不寫「未知錯誤」。
    var reason = errorText(error, '') ? '無法離開案件：' + errorText(error, '') : '無法離開案件，請再試一次。';
    reportDeparture(departure, reason, 'error');
  }

  function isRequired(field, mode) {
    if (field.req === 'always') { return true; }
    if (Array.isArray(field.req)) { return field.req.indexOf(mode) >= 0; }
    return false;
  }

  function glFieldLabel(key) {
    var hit = GL_FIELDS.filter(function (f) { return f.key === key; })[0];
    return hit ? hit.label : key;
  }

  // 第四步與第五步結果表的欄名，和資料預覽、報告用同一個配對後的名稱，名稱只寫在 GL_FIELDS 與 TB_FIELDS。
  // 借貸別、借方金額這類金額組的位置，報告上的名稱都是傳票金額_JE，不能拿來命名借貸、借方、貸方欄。
  function glFieldReportName(key) {
    var hit = GL_FIELDS.filter(function (f) { return f.key === key; })[0];
    return hit ? hit.report : key;
  }

  function tbFieldReportName(key) {
    var hit = TB_FIELDS.filter(function (f) { return f.key === key; })[0];
    return hit ? hit.report : key;
  }

  // 條件用的欄位已不存在時，標題與讀回改用這裡回傳的名稱，代替程式代號。
  function missingConditionFieldName(state, rule, usage) {
    var readback = usage === 'readback';
    if (rule && rule.fieldId) { return '已不在欄位配對中的攸關資料元素欄位'; }
    return readback ? '已不存在的欄位' : '欄位已不存在';
  }

  // 文字條件、文字值清單與日期區間條件讀回時用的 GL 欄位名稱。欄位已不存在時，和上面一樣改用替代名稱。
  function glFieldReadback(state, key) {
    var hit = GL_FIELDS.filter(function (f) { return f.key === key; })[0];
    return hit ? hit.label : missingConditionFieldName(state, { field: key }, 'readback');
  }

  /* ---- 第五步條件的前置條件（鏡像後端 JetRuleRequirements，驗證以後端為準） -------------- */

  // 後端算好的可用 GL 欄位，也就是 project.load 與 mapping.commit.gl 回傳的 availableGlFields，存在已確認的 GL 配對上。
  // 沒有已確認的 GL 配對時是 null，這時不檢查欄位，和後端沒有清單時一樣。第五步要先確認 GL 配對才進得來。
  function availableGlFields(state) {
    var committed = state && state.mapping && state.mapping.gl ? state.mapping.gl.committed : null;
    return committed && Array.isArray(committed.availableGlFields) ? committed.availableGlFields : null;
  }

  // 後端算好的、GL 裡每一筆都有值的欄位，也就是 project.load 與 mapping.commit.gl 回傳的 neverBlankGlFields。
  // 第五步不替這些欄位提供「空白」的比較方式與「空白也列入」，讀回也不寫空白怎麼處理。這份清單只在後端算一次。
  // 沒有已確認的 GL 配對時是 null，和可用欄位一樣不做判斷。
  function neverBlankGlField(state, key) {
    var committed = state && state.mapping && state.mapping.gl ? state.mapping.gl.committed : null;
    return !!committed && Array.isArray(committed.neverBlankGlFields) && committed.neverBlankGlFields.indexOf(key) >= 0;
  }

  function glFieldAvailable(state, key) {
    var available = availableGlFields(state);
    return !available || available.indexOf(key) >= 0;
  }

  // 一條條件本身需要的前置條件，不包含子條件，和後端 JetRuleRequirements.ForFilterCondition 相同。
  function filterConditionPrerequisites(rule) {
    if (!rule) { return []; }
    if (rule.type === 'prescreen') { var prescreen = prescreenRule(rule.prescreenKey); return prescreen ? prescreen.prerequisites : []; }
    if (FILTER_FIELD_RULE_TYPES.indexOf(rule.type) >= 0) {
      // 國定假日與補班日的比較方式另外需要各自的清單，排在欄位之後。
      var lists = rule.type !== 'fieldValue' ? []
        : rule.operator === 'isHoliday' || rule.operator === 'isNotHoliday' ? ['holidayCalendar']
        : rule.operator === 'isMakeupDay' || rule.operator === 'isNotMakeupDay' ? ['makeupCalendar'] : [];
      if (rule.type === 'fieldValue' && rule.fieldId) { return lists; }
      return (GL_SEMANTIC_FIELDS.indexOf(rule.field) >= 0 ? ['gl:' + rule.field] : []).concat(lists);
    }
    return FILTER_RULE_PREREQUISITES[rule.type] || [];
  }

  // 檢查第五步需要的案件資料，和後端第五步相同。國定假日清單也會檢查，補班日清單比照國定假日。
  function rulePrerequisiteMet(state, prerequisite) {
    var imp = (state && state.importState) || {}, mapping = imp.accountMapping;
    if (prerequisite.indexOf('gl:') === 0) { return glFieldAvailable(state, prerequisite.slice(3)); }
    switch (prerequisite) {
      case 'prepStartDate': return !!(state && state.project && state.project.prepStartDate);
      case 'accountMapping': return !!mapping;
      case 'anyAccountCategory': return !!(mapping && mapping.hasAnyCategory);
      case 'revenueCategory': return !!(mapping && mapping.hasRevenue);
      case 'counterpartCategory': return !!(mapping && mapping.hasCounterpart);
      case 'authorizedPreparer': return !!imp.authorizedPreparer;
      case 'holidayCalendar': return Number(imp.calendar && imp.calendar.holidayCount) > 0;
      case 'makeupCalendar': return Number(imp.calendar && imp.calendar.makeupDayCount) > 0;
    }
    return true;
  }

  // 原因句逐字照後端 JetRuleRequirements.Reason，不含句號，到哪裡補寫步驟名稱。
  // 分類名稱用第四步分類設定裡，這個用途的內建分類目前的名稱。
  function rulePrerequisiteReason(state, prerequisite) {
    if (prerequisite.indexOf('gl:') === 0) { return '「' + glFieldLabel(prerequisite.slice(3)) + '」' + GL_FIELD_UNMAPPED; }
    function label(role) { return accountCategoryLabel(state, 'builtin.' + role); }
    switch (prerequisite) {
      case 'prepStartDate': return '尚未填寫期末財報準備日，請先到「建立案件」按「修改案件資料」填寫';
      case 'accountMapping':
      case 'anyAccountCategory': return '科目配對中尚無任何科目設定分類，請先到「資料驗證與測試」設定';
      case 'revenueCategory': return '科目配對中尚無歸類為「' + label('revenue') + '」的科目，請先到「資料驗證與測試」設定';
      case 'counterpartCategory':
        return '科目配對中尚無歸類為「' + label('receivables') + '」「' + label('cash') + '」或「' + label('receipt_in_advance') + '」的科目，請先到「資料驗證與測試」設定';
      case 'authorizedPreparer': return '尚未匯入授權編製人員清單，請先到「匯入資料」匯入';
      case 'holidayCalendar': return '尚未上傳國定假日清單，請先到「匯入資料」的「國定假日與補班日」上傳';
      case 'makeupCalendar': return '尚未上傳補班日清單，請先到「匯入資料」的「國定假日與補班日」上傳';
    }
    return '';
  }

  // 列出一組條件還缺哪些前置條件，沒有缺項時回傳空字串。括號與整張傳票條件會連同子條件一起查，ownOnly 時只查條件本身。
  // 每條條件照後端 Unmet 的做法：科目配對還沒匯入時只寫這一項，分類相關的缺項就不再寫。原因依出現的順序排列，同一項只寫一次，
  // 缺的 GL 欄位合寫成同一句，再接上 GL_FIELD_NEXT_STEP。
  function ruleRequirementNote(state, rules, ownOnly) {
    var unmet = [];
    function visit(rule) {
      var accountMappingMissing = false;
      filterConditionPrerequisites(rule).forEach(function (prerequisite) {
        if ((accountMappingMissing && /Category$/.test(prerequisite)) || rulePrerequisiteMet(state, prerequisite)) { return; }
        if (unmet.indexOf(prerequisite) < 0) { unmet.push(prerequisite); }
        if (prerequisite === 'accountMapping') { accountMappingMissing = true; }
      });
      if (!ownOnly && rule && Array.isArray(rule.conditions)) { rule.conditions.forEach(visit); }
    }
    (rules || []).forEach(visit);
    var fields = unmet.filter(function (prerequisite) { return prerequisite.indexOf('gl:') === 0; });
    var parts = [];
    unmet.forEach(function (prerequisite) {
      if (prerequisite.indexOf('gl:') !== 0) { parts.push(rulePrerequisiteReason(state, prerequisite)); return; }
      if (prerequisite !== fields[0]) { return; }
      parts.push(fields.map(function (field) { return '「' + glFieldLabel(field.slice(3)) + '」'; }).join('') + GL_FIELD_UNMAPPED + GL_FIELD_NEXT_STEP);
    });
    return parts.join('　');
  }

  /* ---- 案件層契約鏡像的讀取輔助（純讀取，不重算任何結果） -------------- */

  // 目前案件的科目分類。project.load 還沒回傳時先用內建的五類，讓畫面有可以顯示的初始值。
  // 這只是顯示用的備用值，儲存與判斷一律以後端科目分類的 revision 為準。
  function accountCategories(state) {
    var snapshot = state && state.accountCategory;
    var categories = snapshot && Array.isArray(snapshot.categories) ? snapshot.categories : [];
    return categories.length ? categories : ACCOUNT_CATEGORY_BUILT_INS;
  }

  // 分類身分只用在資料交換。已刪除的分類不拿內部代號當顯示名稱，改顯示「已刪除的分類，請重新選擇」。
  function accountCategoryLabel(state, categoryId) {
    var hit = accountCategories(state).filter(function (c) { return c.categoryId === categoryId; })[0];
    if (hit) { return hit.label; }
    var builtIn = ACCOUNT_CATEGORY_BUILT_INS.filter(function (c) {
      return c.categoryId === categoryId;
    })[0];
    return builtIn ? builtIn.label : '已刪除的分類，請重新選擇';
  }

  function categoryTree(state) {
    var categories = accountCategories(state), result = [], visited = {};
    function add(parent, depth) {
      categories.filter(function (c) { return (c.parentCategoryId || null) === parent; }).forEach(function (c) {
        if (visited[c.categoryId]) { return; }
        visited[c.categoryId] = true;
        result.push(Object.assign({}, c, { depth: depth })); add(c.categoryId, depth + 1);
      });
    }
    add(null, 0);
    categories.forEach(function (c) { if (!visited[c.categoryId]) { result.push(Object.assign({}, c, { depth: 0 })); } });
    return result;
  }

  // 只展開分類的中繼資料，讓條件說明能呈現選取範圍。哪些分錄符合仍由後端判斷。
  function categorySelectionCategories(state, ids, mode) {
    var categories = accountCategories(state).slice().sort(function (a, b) {
      return (a.ordinal || 0) - (b.ordinal || 0) || (a.categoryId < b.categoryId ? -1 : a.categoryId > b.categoryId ? 1 : 0);
    }), chosen = ids || [];
    var selected = categories.filter(function (category) { return chosen.indexOf(category.categoryId) >= 0; });
    if (mode === 'node') { return selected; }
    if (!mode || mode === 'role') {
      return categories.filter(function (category) {
        return selected.some(function (item) { return item.semanticRole === category.semanticRole; });
      });
    }
    return categories.filter(function (category) {
      var current = category, visited = {};
      while (current && !visited[current.categoryId]) {
        if (chosen.indexOf(current.categoryId) >= 0) { return true; }
        visited[current.categoryId] = true;
        current = categories.find(function (item) { return item.categoryId === current.parentCategoryId; });
      }
      return false;
    });
  }

  // 案件裡是否有分類掛在另一個分類底下，只有上層分類確實找得到時才算。
  function categoryHierarchyInUse(state) {
    var categories = accountCategories(state);
    return categories.some(function (category) {
      return !!category.parentCategoryId && categories.some(function (parent) { return parent.categoryId === category.parentCategoryId; });
    });
  }

  // 選的分類都沒有下層時，「包含下層分類」與「僅分類本身」選到的分類相同，條件讀回不必寫選取依據與實際納入的分類。
  // 分類都是平的一層時，這兩種選取依據的讀回就和舊版一樣只寫分類。「相同分類用途」會納入同用途的其他分類，所以一律寫出選取依據與實際納入的分類。
  // 後端 FilterConditionRenderer.CategorySelectionMatters 用的是同一個規則。
  function categorySelectionMatters(state, ids, mode) {
    if (mode !== 'subtree' && mode !== 'node') { return true; }
    var categories = accountCategories(state);
    return (ids || []).some(function (id) {
      return categories.some(function (category) { return category.parentCategoryId === id; });
    });
  }

  // 判斷分類節點是否被收合中的上層藏起來。畫面輸出與綁定後的 update 用同一套判斷，所以第一次綁定時不會再重播一次收起。
  function categoryNodeHidden(categories, collapsed, id) {
    var seen = {};
    var category = categories.find(function (item) { return item.categoryId === id; });
    while (category && category.parentCategoryId && !seen[category.parentCategoryId]) {
      var parentId = category.parentCategoryId;
      seen[parentId] = true;
      // 上層已不在清單裡的節點畫在最外層，沒有收合鈕可以打開，所以只看真的找得到的上層。
      var parent = categories.find(function (item) { return item.categoryId === parentId; });
      if (!parent) { break; }
      if ((collapsed || {})[parentId]) { return true; }
      category = parent;
    }
    return false;
  }

  function categoryTreeHtml(state, view, rowHtml) {
    var tree = categoryTree(state);
    var prefix = view.focusKey || 'category';
    var all = accountCategories(state);
    // 分類都是平的一層時，沒有展開箭頭需要對齊，所以不留空位。
    var branches = tree.some(function (category) { return tree.some(function (child) { return child.parentCategoryId === category.categoryId; }); });
    return '<div class="category-tree">' + tree.map(function (category) {
        var branch = tree.some(function (child) { return child.parentCategoryId === category.categoryId; });
        var open = !(view.collapsed || {})[category.categoryId];
        // 分類節點跟著上層收放，和其他展開區一樣標上 data-collapsible。一開始就藏起來的節點直接輸出 hidden。
        var hidden = categoryNodeHidden(all, view.collapsed, category.categoryId);
        return '<div class="category-tree__row" data-category-node="' + esc(category.categoryId) + '" data-collapsible' + (hidden ? ' hidden' : '') +
          ' style="margin-inline-start:' + category.depth + 'em">' +
          // 有下層的分類前面是展開箭頭，沒有下層的分類留同樣寬的空位，名稱才會對齊。
          (branch ? '<button type="button" class="category-tree__toggle jet-disclosure" data-category-toggle="' + esc(category.categoryId) +
            '" data-focus-key="' + esc(prefix + '-' + category.categoryId) + '" aria-label="' + esc(category.label) + '的下層分類"' +
            disclosureAttributes(open) + '></button>' : branches ? '<span class="category-tree__toggle" aria-hidden="true"></span>' : '') +
          rowHtml(category) + '</div>';
      }).join('') + '</div>';
  }

  function categoryPickerHtml(state, selected, key, legend, view) {
    var missing = (selected || []).some(function (id) { return !accountCategories(state).some(function (category) { return category.categoryId === id; }); });
    return '<fieldset class="category-select" data-category-picker="' + esc(key) + '"><legend class="category-select__legend">' + esc(legend) + '</legend>' +
      (missing ? '<p class="form-notice">已刪除的分類，請重新選擇。</p>' : '') +
      categoryTreeHtml(state, view, function (category) {
        return '<label class="category-option"><input type="checkbox" data-category-bind="' + esc(key) + '" value="' + esc(category.categoryId) + '"' +
          ((selected || []).indexOf(category.categoryId) >= 0 ? ' checked' : '') + '><span>' + esc(category.label) + '</span></label>';
      }) + '</fieldset>';
  }

  function bindCategoryPicker(root, state, view) {
    view.collapsed = view.collapsed || {};
    var categories = accountCategories(state);
    function update() {
      root.querySelectorAll('[data-category-node]').forEach(function (node) {
        var hidden = categoryNodeHidden(categories, view.collapsed, node.getAttribute('data-category-node'));
        if (node.hidden !== hidden) { node.hidden = hidden; }
      });
      root.querySelectorAll('[data-category-toggle]').forEach(function (button) {
        var open = !view.collapsed[button.getAttribute('data-category-toggle')];
        button.setAttribute('aria-expanded', String(open));
      });
    }
    root.querySelectorAll('[data-category-toggle]').forEach(function (button) {
      button.addEventListener('click', function () {
        var id = button.getAttribute('data-category-toggle'); view.collapsed[id] = !view.collapsed[id]; update();
      });
    });
    update();
  }

  // 目前已提交的 GL 配對裡的攸關資料元素欄位定義。還沒提交，或提交的配對沒有 rdeFields 時回傳空陣列。
  function committedRdeFields(state) {
    var committed = state && state.mapping ? state.mapping.gl.committed : null;
    var options = committed ? committed.options : null;
    return options && Array.isArray(options.rdeFields) ? options.rdeFields : [];
  }

  function rdeFieldLabel(state, fieldId) {
    var hit = committedRdeFields(state).filter(function (f) { return f.fieldId === fieldId; })[0];
    return hit ? hit.label : missingConditionFieldName(state, { fieldId: fieldId || 'missing' }, 'readback');
  }

  // 第五步選欄位時在名稱後面加註來源欄，讓兩個同名的攸關資料元素欄位也分得出來。這只改顯示，選項值仍是 fieldId。
  // 回傳未跳脫的文字，由呼叫端跳脫。
  function rdeFieldOptionLabel(field) {
    return field.label + (field.sourceColumn ? '（來源欄：' + field.sourceColumn + '）' : '');
  }

  /* ---- 後端欄位 metadata 驅動的結果表（動態欄） ---------------------------- */

  // columns 完全照後端給的內容（{ key, label, valueType, isCustom }），前端不自己決定欄序，也不補欄或改名。
  function dynamicColumnHeadHtml(columns) {
    // 後端在欄位定義標了 sortable 的固定欄可以點選排序，攸關資料元素欄位只顯示、不能排序。
    return '<tr>' + sortableHeadCellsHtml(null, (columns || []).map(function (col) {
      return { key: col.sortable ? col.key : null, columnKey: col.isCustom ? col.key : null,
        label: col.label, className: col.isCustom ? 'preview-table__custom' : '' };
    })) + '</tr>';
  }

  // 明細表表頭：有 key 的欄變成可點排序的按鈕（以 aria-sort 標示目前方向）。呼叫端把 action 名稱與鍵名寫死在同一個
  // 呼叫裡，由架構測試核對鍵名都在後端這個查詢的白名單內。action 只給測試對照用，畫面繪製用不到它。
  function sortableHeadCellsHtml(action, columns) {
    return (columns || []).map(function (col) {
      var cls = col.className ? ' class="' + esc(col.className) + '"' : '';
      if (!col.key) {
        // 攸關資料元素的報告欄名可能相同。用欄位識別碼記住各自的寬度，仍然不提供排序。
        var columnKeyAttribute = col.columnKey ? ' data-column-key="' + esc(col.columnKey) + '"' : '';
        return '<th' + cls + columnKeyAttribute + '>' + esc(col.label) + '</th>';
      }
      return '<th' + cls + ' data-sort-key="' + esc(col.key) + '" aria-sort="none">' +
        '<button type="button" class="th-sort" data-sort-key="' + esc(col.key) + '" title="排序">' +
        '<span class="th-sort__label">' + esc(col.label) + '</span><span class="th-sort__mark" aria-hidden="true"></span></button></th>';
    }).join('');
  }

  // 「依傳票號碼查看」或「依科目編號查看」的搜尋框。送出後從第一頁重新載入，比對在資料庫端完成，畫面上不另外過濾。
  function queuedSearchHint(cleared) {
    return cleared ? '讀取完成後接著清除' : '讀取完成後接著搜尋';
  }

  function pageSearchHtml(label) {
    return searchBoxHtml(label, { attributes: { 'data-page-search': true }, inputAttributes: { 'data-page-search-input': true },
      clearAttributes: { 'data-page-search-clear': true } });
  }

  // 只有一頁時不顯示分頁列，超過 200 筆才分頁。總筆數未知時，依是否有前一頁或下一頁判斷。
  function pagerNeeded(page, pages, canNext) {
    if (page > 1 || canNext) { return true; }
    return pages != null && pages > 1;
  }

  // 所有明細共用同一種頁碼。總筆數由後端依相同搜尋範圍計算，前端只保存當頁及已走過的游標。
  // pageSize 只給非明細清單（例如工作底稿版本紀錄）使用，明細一律每頁 TABLE_PAGE_SIZE 筆。
  function pageControlsHtml(page, totalCount, options) {
    var opts = options || {};
    var size = opts.pageSize || TABLE_PAGE_SIZE;
    var pages = totalCount == null ? null : Math.max(1, Math.ceil(Number(totalCount) / size));
    var previous = opts.previousAttribute || 'data-page-previous';
    var next = opts.nextAttribute || 'data-page-next';
    var canNext = opts.canNext !== undefined ? !!opts.canNext : pages != null && page < pages;
    return '<nav class="table-pager" aria-label="資料分頁"' + (pagerNeeded(page, pages, canNext) ? '' : ' hidden') +
      '><button type="button" class="btn btn--ghost btn--tiny table-pager__button" ' +
      previous + ' aria-label="上一頁"' + (page <= 1 || opts.busy ? ' disabled' : '') +
      '><span class="table-pager__arrow table-pager__arrow--previous" aria-hidden="true"></span></button>' +
      '<span class="table-pager__position" data-page-position aria-live="polite">' + page + '/' + (pages == null ? '—' : pages) + '</span>' +
      '<button type="button" class="btn btn--ghost btn--tiny table-pager__button" ' + next + ' aria-label="下一頁"' +
      (opts.busy || !canNext ? ' disabled' : '') +
      '><span class="table-pager__arrow table-pager__arrow--next" aria-hidden="true"></span></button></nav>';
  }

  // fetchPage(cursor, sort, search) 回傳 rows、nextCursor 與 totalCount。換搜尋或排序後回到第一頁，失敗時保留原本的頁面。
  function bindPagedTable(root, opts) {
    var persistent = !!opts.viewState;
    var state = opts.viewState || {};
    if (!state.initialized) {
      Object.assign(state, { initialized: true, cursor: null, sort: null, search: '', started: false, busy: false,
        rows: [], pageIndex: 0, pageCursors: [null], totalCount: null, retryRequest: null, queuedSearch: null, statusText: '' });
      if (opts.initialPage) {
        Object.assign(state, { rows: opts.initialPage.rows || [], cursor: opts.initialPage.nextCursor,
          totalCount: opts.initialPage.totalCount, started: true });
      }
    }
    var pager = document.createElement('div');
    pager.innerHTML = pageControlsHtml(1, state.totalCount);
    root.appendChild(pager);
    var pagerNav = pager.querySelector('.table-pager');
    var previousPage = pager.querySelector('[data-page-previous]');
    var nextPage = pager.querySelector('[data-page-next]');
    var position = pager.querySelector('[data-page-position]');
    var table = opts.table || null;
    var form = opts.search || null;
    var captured = Store.getState();
    var project = captured.project;
    var generation = captured.dataGeneration;
    function resultSource(s) {
      return opts.sourceKind === 'filter' ? s.filterResultRef : (opts.sourceKind ? s.results[opts.sourceKind] : null);
    }
    var source = resultSource(captured);
    function current() {
      var s = Store.getState();
      return (persistent || root.isConnected !== false) && s.project === project && s.dataGeneration === generation && resultSource(s) === source;
    }
    // 展開與收合的做法要一致：狀態列與重試按鈕原地收放，所以標上 data-collapsible。收起時保留原來的文字，
    // 讓收回的過程看得到，畫面不會先變成空白再消失。
    var status = document.createElement('p');
    status.className = 'page-status';
    status.setAttribute('data-collapsible', '');
    status.setAttribute('data-page-status', 'true');
    status.setAttribute('role', 'status');
    status.hidden = true;
    root.appendChild(status);
    var retry = document.createElement('button');
    retry.type = 'button'; retry.className = 'btn btn--ghost btn--tiny';
    retry.textContent = '重新載入'; retry.hidden = true; retry.setAttribute('data-collapsible', '');
    // 行內按鈕收高度時，所在的匿名行框還留一行高，收到最後會跳一下。改成區塊排版後，整行會跟著收。
    // [hidden] 的 display:none 帶 !important，這裡的行內樣式不會讓它藏不起來。
    if (retry.style) { retry.style.display = 'block'; retry.style.width = 'fit-content'; }
    root.appendChild(retry);
    var scrollElement = opts.scrollElement || (root.querySelector && root.querySelector('.preview-table__wrap'));

    // 表頭可能在第一次讀取後才依後端的欄位定義重建，所以排序標記在每次載入後重新套用，點擊則用事件委派處理。
    function applySortMarks() {
      if (!table) { return; }
      table.querySelectorAll('th[data-sort-key]').forEach(function (th) {
        var key = th.getAttribute('data-sort-key');
        th.setAttribute('aria-sort', state.sort && state.sort.key === key
          ? (state.sort.direction === 'asc' ? 'ascending' : 'descending') : 'none');
      });
    }

    var input = form ? form.querySelector('[data-page-search-input]') : null;
    var clear = form ? form.querySelector('[data-page-search-clear]') : null;
    function applySearchBox() {
      if (input) { input.value = state.search || ''; }
      if (clear) { clear.hidden = !state.search; }
    }

    // 還在等的請求回來後，更新的是同一份 viewState，再交給最新的 DOM 綁定呈現，所以舊節點不會收到晚到的資料。
    function refresh(replayRows) {
      if (!current() || root.isConnected === false || (persistent && state.refresh !== refresh)) { return; }
      if (replayRows && state.started) {
        var top = scrollElement ? scrollElement.scrollTop : 0, left = scrollElement ? scrollElement.scrollLeft : 0;
        opts.clearRows(); opts.appendRows(state.rows);
        if (table) { applyColumnWidths(table); }
        if (scrollElement) { scrollElement.scrollTop = top; scrollElement.scrollLeft = left; }
      }
      applySortMarks(); applySearchBox();
      var pages = state.totalCount == null ? null : Math.max(1, Math.ceil(state.totalCount / TABLE_PAGE_SIZE));
      previousPage.disabled = state.busy || !state.started || state.pageIndex === 0;
      nextPage.disabled = state.busy || !state.started || state.cursor == null;
      position.textContent = (state.pageIndex + 1) + '/' + (pages == null ? '—' : pages);
      pagerNav.hidden = !state.started || !pagerNeeded(state.pageIndex + 1, pages, state.cursor != null);
      if (table) { table.setAttribute('aria-busy', state.busy ? 'true' : 'false'); }
      if (state.statusText) { status.textContent = state.statusText; }
      status.hidden = !state.statusText;
      retry.hidden = !state.retryRequest || state.busy;
    }
    if (persistent) { state.refresh = refresh; }

    // 重新載入失敗時，把排序與搜尋退回上一次成功的狀態。表格裡還是舊的資料列，所以表頭與輸入框不能顯示成新的排序或搜尋。
    function fetch(reset, label, previous, targetPage) {
      if (state.busy || !current() || root.isConnected === false || (persistent && state.refresh !== refresh)) { return Promise.resolve(); }
      state.busy = true;
      var target = reset ? 0 : (targetPage == null ? state.pageIndex + 1 : targetPage);
      var cursor = reset ? null : (target === state.pageIndex + 1 ? state.cursor : state.pageCursors[target]);
      refresh(false);
      if (table) { table.setAttribute('aria-busy', 'true'); }
      status.hidden = false; status.textContent = '正在讀取資料…'; retry.hidden = true;
      state.statusText = status.textContent;
      var requested = { reset: reset, target: target, label: label, previous: previous, sort: state.sort, search: state.search };
      // 這些是有筆數上限的結果讀取，不會修改資料，所以讀取狀態不占用全畫面的 busy 狀態。
      var pending;
      try { pending = opts.fetchPage(cursor, requested.sort, requested.search); }
      catch (error) { pending = Promise.reject(error); }
      return Promise.resolve(pending).then(function (data) {
          if (!current()) { return; }
          var rows = (data && data.rows) || [];
          if (reset) { state.pageCursors = [null]; }
          state.pageCursors[target] = cursor;
          state.rows = rows; state.started = true; state.pageIndex = target;
          if (data && data.totalCount != null) { state.totalCount = data.totalCount; }
          state.cursor = data ? data.nextCursor : null;
          state.statusText = ''; state.retryRequest = null;
          if (persistent) { state.refresh(true); } else { refresh(true); }
          if (scrollElement) { scrollElement.scrollTop = 0; }
        }).catch(function (error) {
          if (!current()) { return; }
          if (previous) { state.sort = previous.sort; state.search = previous.search; applySortMarks(); applySearchBox(); }
          // 後端回 stale_result 表示手上的接續位置不能再用，原因句也會請使用者從第一頁重新載入，
          // 所以「重新載入」改讀第一頁，排序與搜尋不變。其他原因則照樣重送失敗的那一頁。
          state.retryRequest = !reset && error && error.code === 'stale_result'
            ? { reset: true, target: 0, label: label, previous: null, sort: requested.sort, search: requested.search } : requested;
          retry.hidden = false;
          var reason = errorText(error, '');
          status.textContent = readInterruptionText(error) || '讀取失敗' + (reason ? '：' + reason : '');
          state.statusText = status.textContent;
          if (persistent) { state.refresh(false); } else { refresh(false); }
        }).finally(function () {
          state.busy = false;
          if (table) { table.setAttribute('aria-busy', 'false'); }
          if (persistent) { state.refresh(false); } else { refresh(false); }
          // 不論讀取成功或失敗，讀取中按下的「搜尋」或「清除」都在這裡接著執行。
          if (persistent) { state.runQueuedSearch(); } else { runQueuedSearch(); }
        });
    }
    // 讀取中只記住最後一次要求的搜尋文字，不會逐次排隊，等目前的讀取結束後再執行。
    function search(text, queuedHint) {
      if (state.busy) {
        state.queuedSearch = text;
        status.hidden = false;
        status.textContent = queuedHint;
        state.statusText = queuedHint;
        return;
      }
      state.queuedSearch = null;
      var previous = snapshot();
      state.search = text;
      applySearchBox();
      fetch(true, '依號碼查看明細', previous);
    }
    function runQueuedSearch() {
      if (state.queuedSearch === null) { return; }
      var text = state.queuedSearch;
      state.queuedSearch = null;
      if (!current()) { return; }
      search(text, '');
    }
    if (persistent) { state.runQueuedSearch = runQueuedSearch; }
    retry.addEventListener('click', function () {
      if (!state.retryRequest || state.busy || !current()) { return; }
      var request = state.retryRequest;
      state.sort = request.sort; state.search = request.search; applySortMarks(); applySearchBox();
      fetch(request.reset, request.label, request.previous, request.target);
    });
    function snapshot() { return { sort: state.sort, search: state.search }; }

    previousPage.addEventListener('click', function () { if (state.pageIndex > 0) { fetch(false, '上一頁', null, state.pageIndex - 1); } });
    nextPage.addEventListener('click', function () { if (state.cursor != null) { fetch(false, '下一頁'); } });
    if (table) {
      table.addEventListener('click', function (event) {
        var button = event.target && event.target.closest ? event.target.closest('.th-sort') : null;
        if (!button || !table.contains(button) || state.busy) { return; }
        var previous = snapshot();
        var key = button.getAttribute('data-sort-key');
        var direction = state.sort && state.sort.key === key && state.sort.direction === 'asc' ? 'desc' : 'asc';
        state.sort = { key: key, direction: direction };
        applySortMarks();
        fetch(true, '重新排序明細', previous);
      });
    }
    bindSearchBox(form, function (text, cleared) {
      search(text, queuedSearchHint(cleared));
    });
    if (table) { bindColumnResize(table); }
    refresh(true);
    if (opts.autoLoad && !state.started && !state.busy) { fetch(true, '載入明細'); }
    return { reload: function () { return fetch(true, '載入明細'); },
      ensureLoaded: function () { return !state.started && !state.busy ? fetch(true, '載入明細') : Promise.resolve(); } };
  }

  /* ---- 共用：資料表的欄寬調整 ------------------------------------------------ */

  // 每個有名稱的表頭右緣放一個拖曳把手。使用者拖曳把手調整這一欄的寬度，聚焦把手後也可以用左右鍵調整，
  // 按兩下把手就回到瀏覽器原本排出的寬度。調整過的寬度只記在這個變數裡，同一種表格翻頁、重畫或切換步驟後照樣套用。
  // 寬度不寫進 Store，也不送後端，所以關掉程式再開就回到預設寬度。
  // 「同一種表格」以表頭各欄的識別依序串成的字串辨認，欄位組成相同的表格共用同一組寬度。
  // 第一次調整時保留每欄的實際寬度。表格比可見範圍窄時，末欄補足剩下的寬度，不移動左邊的分隔線。
  // 被截斷的格子點一下就在原地換行顯示全文，再點一次收回一行，見下面的 bindCellExpand。
  var COLUMN_MIN_WIDTH = 48;
  var COLUMN_MAX_WIDTH = 1600;
  var COLUMN_KEY_STEP = 16;
  var columnWidths = Object.create(null);
  var CELL_EXPANDED = 'is-cell-expanded';
  var cellExpandTables = new WeakSet();

  function columnHeadCells(table) {
    return Array.prototype.slice.call(table.querySelectorAll('thead th'));
  }

  // 欄名優先讀呼叫端指定的 data-column-label。表頭裡另有隱藏文字時，例如 C 欄的情境名稱，
  // 表頭文字會把代號和名稱黏在一起，所以呼叫端另外寫好欄名。
  function columnLabel(th) {
    return th.getAttribute('data-column-label') || (th.textContent || '').trim();
  }

  // 欄位識別依序取呼叫端指定的 data-column-key、排序鍵，最後才用表頭文字。
  function columnKey(th) {
    return th.getAttribute('data-column-key') || th.getAttribute('data-sort-key') || columnLabel(th);
  }

  // 瀏覽器自動排出的欄寬可能比 COLUMN_MIN_WIDTH 窄或比 COLUMN_MAX_WIDTH 寬。這時把上下限放寬到那個寬度，使用者剛開始調整時，欄寬才不會突然跳到上下限。
  function columnLimits(initial, minimum) {
    return { min: Math.max(Math.min(COLUMN_MIN_WIDTH, initial), minimum || 0),
      max: Math.max(COLUMN_MAX_WIDTH, initial, minimum || 0) };
  }

  function setHandleRange(handle, initial, width, minimum) {
    var limits = columnLimits(initial, minimum);
    handle.setAttribute('aria-valuemin', String(limits.min));
    handle.setAttribute('aria-valuemax', String(limits.max));
    if (width) { handle.setAttribute('aria-valuenow', String(width)); } else { handle.removeAttribute('aria-valuenow'); }
  }

  function visibleTableEnd(table) {
    var wrap = table.parentElement;
    if (!wrap || !wrap.clientWidth) { return 0; }
    // clientWidth 包含捲動區內距。預覽左側留給分隔線的空間不計入欄寬。
    var style = global.getComputedStyle && global.getComputedStyle(wrap);
    var padding = style ? (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0) : 0;
    return (wrap.scrollLeft || 0) + wrap.clientWidth - padding;
  }

  // 末欄至少要碰到可見範圍的右緣。補上的寬度只屬於這個畫面，不記到其他同欄位的表格。
  function columnMinimum(layout, index, visibleEnd) {
    if (index !== layout.initial.length - 1) { return layout.minimum; }
    for (var i = 0; i < layout.initial.length - 1; i++) {
      visibleEnd -= layout.adjusted[i] || layout.initial[i];
    }
    return Math.max(layout.minimum, visibleEnd);
  }

  function tableColumnMinimum(table) {
    var style = global.getComputedStyle && global.getComputedStyle(table);
    return style && style.getPropertyValue ? parseFloat(style.getPropertyValue('--column-min-width')) || 0 : 0;
  }

  function measuredWidth(th) {
    return th.getBoundingClientRect ? th.getBoundingClientRect().width : 0;
  }

  function currentColumnWidth(th) {
    return parseFloat(th.style.width) || measuredWidth(th) || COLUMN_MIN_WIDTH;
  }

  function isNumericCell(cell) {
    return cell.classList.contains('num') || cell.classList.contains('preview-table__amount');
  }

  // 固定版面後，翻頁時其他欄的數字也可能被截短。數字不能點開換行，保留全文提示。
  function setColumnCellWidth(cell, width, fixed) {
    if (!cell || !cell.style) { return; }
    var sized = !!width;
    if (sized || cell.classList.contains('is-column-sized')) {
      cell.classList.toggle('is-column-sized', sized);
      // 恢復原本寬度時，點開的格子一起收回一行。
      if (!sized) { cell.classList.remove(CELL_EXPANDED); }
      var value = sized ? width + 'px' : '';
      cell.style.width = value;
      cell.style.minWidth = value;
      cell.style.maxWidth = value;
    }
    if (sized || (fixed && isNumericCell(cell))) {
      var text = (cell.textContent || '').trim();
      if (text && !cell.hasAttribute('title') && !cell.querySelector('[title]')) {
        cell.setAttribute('title', text);
        cell.setAttribute('data-column-title', '');
      }
    } else if (cell.hasAttribute('data-column-title')) {
      cell.removeAttribute('title');
      cell.removeAttribute('data-column-title');
    }
  }

  // 表頭調整過寬度時，欄名可能以省略號收尾，所以補上完整欄名的滑鼠提示。可以排序的表頭整格是一顆按鈕，
  // 按鈕自己的提示是「排序」，所以補在按鈕裡的欄名上。欄名原有的配對說明接在完整欄名之後，還原欄寬時一併還原。
  function setColumnHeadTitle(th, sized) {
    var target = th.querySelector('.th-sort__label') || th;
    var original = target.getAttribute('data-column-title');
    if (sized) {
      var label = columnLabel(th);
      if (label && original === null) {
        var hint = target.getAttribute('title') || '';
        if (hint && hint !== target.getAttribute('aria-description')) { return; }
        target.setAttribute('data-column-title', hint);
        target.setAttribute('title', hint ? label + '\n' + hint : label);
      }
    } else if (original !== null) {
      if (original) { target.setAttribute('title', original); } else { target.removeAttribute('title'); }
      target.removeAttribute('data-column-title');
    }
  }

  // 切換資料預覽或調整視窗時，工作區寬度會改變。只重排表頭，不逐列改寫明細。
  var columnObserver = typeof global.ResizeObserver === 'function' ? new global.ResizeObserver(function (entries) {
    entries.forEach(function (entry) {
      var wrap = entry.target;
      var table = wrap.querySelector('table[data-column-kind]');
      if (!wrap.isConnected || !table || !table.classList.contains('has-column-widths')) {
        columnObserver.unobserve(wrap);
      } else if (wrap.clientWidth) {
        applyColumnWidths(table, null, true);
      }
    });
  }) : null;

  // 翻頁或補上新的資料列後也呼叫這裡。跨欄的分頁列與讀取提示不套用個別欄寬。
  function applyColumnWidths(table, drag, headersOnly) {
    if (!table || !table.querySelectorAll || !table.getAttribute('data-column-kind')) { return; }
    var layout = columnWidths[table.getAttribute('data-column-kind')];
    var sized = table.classList.contains('has-column-widths');
    if (!layout && !sized) { return; }
    var visibleEnd = drag ? drag.visibleEnd : visibleTableEnd(table);
    var heads = columnHeadCells(table);
    var perColumn = layout ? layout.adjusted : [];
    var total = 0;
    heads.forEach(function (th, index) {
      var floor = layout ? columnMinimum(layout, index, visibleEnd) : 0;
      var width = Math.max(perColumn[index] || (layout && layout.initial[index]) || 0, floor);
      total += width;
      th.style.width = width ? width + 'px' : '';
      th.classList.toggle('is-column-sized', !!perColumn[index]);
      if (drag) { return; }
      setColumnHeadTitle(th, !!perColumn[index]);
      var handle = th.querySelector('[data-column-resize]');
      if (handle) { setHandleRange(handle, layout && layout.initial[index] || COLUMN_MIN_WIDTH, width, floor); }
    });
    if (columnObserver && table.parentElement && sized !== !!layout) {
      if (layout) { columnObserver.observe(table.parentElement); }
      else { columnObserver.unobserve(table.parentElement); }
    }
    table.classList.toggle('has-column-widths', !!layout);
    table.style.tableLayout = layout ? 'fixed' : '';
    table.style.width = layout ? total + 'px' : '';
    table.style.minWidth = layout ? '0px' : '';
    // 固定版面由第一列決定各欄的寬度。放開把手後再補資料格的樣式與提示，拖曳途中不用逐列處理。
    if (drag || headersOnly) { return; }
    Array.prototype.forEach.call(table.querySelectorAll('tbody tr'), function (row) {
      var cells = row.children;
      if (!cells || cells.length !== heads.length) { return; }
      for (var i = 0; i < heads.length; i++) { setColumnCellWidth(cells[i], perColumn[i], !!layout); }
    });
  }

  // 拖曳中只重排正在拖的這張表，放開後才把新寬度套到畫面上其他同一種表格。
  function applyColumnWidthsToKind(kind, origin) {
    if (origin) { applyColumnWidths(origin); }
    if (!document.querySelectorAll) { return; }
    Array.prototype.forEach.call(document.querySelectorAll('table[data-column-kind]'), function (table) {
      if (table !== origin && table.getAttribute('data-column-kind') === kind) { applyColumnWidths(table); }
    });
  }

  function setColumnWidth(table, index, px, drag) {
    var kind = table.getAttribute('data-column-kind');
    var layout = columnWidths[kind] || { initial: columnHeadCells(table).map(measuredWidth),
      minimum: tableColumnMinimum(table), adjusted: Object.create(null) };
    var floor = columnMinimum(layout, index, drag ? drag.visibleEnd : visibleTableEnd(table));
    var limits = columnLimits(layout.initial[index] || COLUMN_MIN_WIDTH, floor);
    var width = Math.min(limits.max, Math.max(limits.min, Math.round(px)));
    if (floor > 0 && px <= floor && (layout.adjusted[index] || layout.initial[index]) < floor + 1) { return; }
    layout.adjusted[index] = width;
    columnWidths[kind] = layout;
    if (drag) { applyColumnWidths(table, drag); } else { applyColumnWidthsToKind(kind, table); }
  }

  function resetColumnWidth(table, index) {
    var kind = table.getAttribute('data-column-kind');
    var layout = columnWidths[kind];
    if (!layout) { return; }
    delete layout.adjusted[index];
    if (!Object.keys(layout.adjusted).length) { delete columnWidths[kind]; }
    applyColumnWidthsToKind(kind, table);
  }

  // WebView2 縮放後，瀏覽器內建的中鍵捲動可能捲到相鄰的表格，所以由這裡自己處理。捲動的是按下中鍵時滑鼠所在的表格，速度依滑鼠離按下的位置多遠計算。
  var stopTableScroll = null;
  function startTableScroll(event) {
    if (stopTableScroll) {
      stopTableScroll();
      if (event.button === 1) { event.preventDefault(); }
      return;
    }
    if (event.button !== 1 || event.defaultPrevented || event.target.closest('a[href], input, textarea, select, [contenteditable]')) { return; }
    var box = event.target.closest('.data-preview__body, .map-grid-wrap, .preview-table__wrap, .account-editor__table, .pending-preview__grid, .dev-panel__grid, .mapping-table-wrap');
    if (!box || box.scrollWidth <= box.clientWidth) { return; }
    event.preventDefault();

    var x = event.clientX, y = event.clientY, vx = 0, vy = 0, dragged = false;
    var frame, lastTime, remainderX = 0, remainderY = 0;
    var anchor = document.createElement('span');
    anchor.className = 'table-scroll-anchor';
    anchor.setAttribute('aria-hidden', 'true');
    anchor.style.left = x + 'px';
    anchor.style.top = y + 'px';
    document.body.appendChild(anchor);

    // 沿用 Chromium 的速度曲線。起點附近留出不捲動的範圍，方便停下來讀資料。
    function speed(distance) {
      return Math.abs(distance) <= 15 ? 0 : Math.sign(distance) * Math.min(4, Math.pow(Math.abs(distance), 2.2) * 0.00004);
    }
    function move(e) {
      vx = speed(e.clientX - x);
      vy = speed(e.clientY - y);
      if (vx || vy) { dragged = true; }
    }
    function advance(time) {
      if (!document.contains(box) || !box.clientWidth || box.scrollWidth <= box.clientWidth) { stop(); return; }
      var elapsed = lastTime == null ? 0 : Math.min(time - lastTime, 50);
      lastTime = time;
      remainderX += vx * elapsed;
      remainderY += vy * elapsed;
      box.scrollLeft += Math.trunc(remainderX);
      box.scrollTop += Math.trunc(remainderY);
      remainderX %= 1;
      remainderY %= 1;
      frame = global.requestAnimationFrame(advance);
    }
    // 使用者按一下中鍵就放開時，之後移動滑鼠仍會捲動。按住中鍵拖曳時，放開中鍵就停止。
    function release(e) {
      if (e.button === 1 && dragged) { stop(); }
    }
    function stop() {
      global.cancelAnimationFrame(frame);
      anchor.remove();
      document.removeEventListener('mousemove', move);
      document.removeEventListener('mouseup', release);
      document.removeEventListener('keydown', stop, true);
      document.removeEventListener('visibilitychange', stop);
      global.removeEventListener('blur', stop);
      stopTableScroll = null;
    }
    stopTableScroll = stop;
    document.addEventListener('mousemove', move);
    document.addEventListener('mouseup', release);
    document.addEventListener('keydown', stop, true);
    document.addEventListener('visibilitychange', stop);
    global.addEventListener('blur', stop);
    frame = global.requestAnimationFrame(advance);
  }
  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('mousedown', startTableScroll);
  }

  // 面板和表頭只用主按鍵調寬，其他指標不能接手或結束這次拖曳。
  function bindWidthDrag(handle, activeClass, start, move, finish) {
    var drag = null;
    var body = document.body;
    handle.addEventListener('pointerdown', function (event) {
      if (drag || event.button !== 0 || event.isPrimary === false) { return; }
      var state = start(event);
      if (!state) { return; }
      event.preventDefault();
      event.stopPropagation();
      drag = { id: event.pointerId, x: event.clientX, state: state };
      try { handle.setPointerCapture(event.pointerId); } catch (_) { /* 不支援 capture 時照一般拖曳處理 */ }
      if (body && body.classList) { body.classList.add(activeClass); }
      // 拖曳中表格可能被整個重畫，例如下一頁剛好讀回來。舊把手離開畫面後收不到放開滑鼠的事件，
      // 所以也在 document 上聽，畫面才不會一直停在拖曳中。
      if (document.addEventListener) {
        document.addEventListener('pointerup', endDrag);
        document.addEventListener('pointercancel', endDrag);
      }
      if (global.addEventListener) { global.addEventListener('blur', endDrag); }
    });
    handle.addEventListener('pointermove', function (event) {
      if (!drag || drag.id !== event.pointerId) { return; }
      move(drag.state, event.clientX - drag.x);
    });
    function endDrag(event) {
      if (!drag || (event.type !== 'blur' && drag.id !== event.pointerId)) { return; }
      var id = drag.id;
      drag = null;
      if (document.removeEventListener) {
        document.removeEventListener('pointerup', endDrag);
        document.removeEventListener('pointercancel', endDrag);
      }
      if (global.removeEventListener) { global.removeEventListener('blur', endDrag); }
      try { handle.releasePointerCapture(id); } catch (_) { /* 指標可能已放開。 */ }
      if (body && body.classList) { body.classList.remove(activeClass); }
      if (finish) { finish(); }
    }
    handle.addEventListener('pointerup', endDrag);
    handle.addEventListener('pointercancel', endDrag);
    handle.addEventListener('lostpointercapture', endDrag);
  }

  function bindColumnHandle(table, th, handle, index) {
    bindWidthDrag(handle, 'is-resizing-column', function () {
      return { width: currentColumnWidth(th), visibleEnd: visibleTableEnd(table) };
    }, function (start, delta) {
      setColumnWidth(table, index, start.width + delta, start);
    }, function () {
      applyColumnWidthsToKind(table.getAttribute('data-column-kind'), table);
    });
    // 把手在表頭裡，按下與按兩下都不往上傳，免得觸發表頭排序或整列的開關。
    handle.addEventListener('click', function (event) { event.stopPropagation(); });
    handle.addEventListener('dblclick', function (event) {
      event.preventDefault();
      event.stopPropagation();
      resetColumnWidth(table, index);
    });
    // 還沒調整過或剛恢復原本寬度的欄沒有記下寬度。聚焦時才量表頭目前的寬度，讓報讀軟體讀得到，不在每次畫表時量版面。
    handle.addEventListener('focus', function () {
      var layout = columnWidths[table.getAttribute('data-column-kind')];
      var width = currentColumnWidth(th);
      var floor = layout ? columnMinimum(layout, index, visibleTableEnd(table)) : tableColumnMinimum(table);
      setHandleRange(handle, layout && layout.initial[index] || width, width, floor);
    });
    handle.addEventListener('keydown', function (event) {
      var step = event.key === 'ArrowRight' ? COLUMN_KEY_STEP : event.key === 'ArrowLeft' ? -COLUMN_KEY_STEP : 0;
      if (!step) { return; }
      if (event.preventDefault) { event.preventDefault(); }
      if (event.stopPropagation) { event.stopPropagation(); }
      setColumnWidth(table, index, currentColumnWidth(th) + step);
    });
  }

  // 格子本身或格子裡的文字比看得到的寬，就是被截斷了。傳票表的分錄是格子裡的文字截在固定寬度內。
  function cellIsClipped(cell) {
    if (cell.scrollWidth > cell.clientWidth) { return true; }
    var inner = cell.querySelectorAll('*');
    for (var i = 0; i < inner.length; i++) {
      if (inner[i].scrollWidth > inner[i].clientWidth) { return true; }
    }
    return false;
  }

  // 點一下被截斷的格子，就在原地換行顯示全文，那一列跟著變高，欄寬不變。再點一次收回一行。
  // 展開只是格子上的一個 class，不加元素，也不記在其他地方，所以翻頁、排序或任何重畫重建資料列之後都回到一行。
  // 跨欄的列、按鈕、連結、輸入框，以及整列是開合開關的列，例如傳票列，點擊時都不切換。
  // 連點的第二下以後與拖曳選字結束時也不切換，免得選字時又收回。
  // 數字格不點開，因為在原本的欄寬內顯示全文就得從數字中間斷行。
  function toggleCellExpand(table, event) {
    if (!event || event.detail > 1) { return; }
    var target = event.target;
    var cell = target && target.closest ? target.closest('td') : null;
    if (!cell || cell.isConnected === false) { return; }
    var row = cell.parentElement;
    var body = row && row.parentElement;
    if (!body || body.tagName !== 'TBODY' || body.parentElement !== table) { return; }
    if (row.children.length !== columnHeadCells(table).length) { return; }
    if (target.closest('button, a, input, select, textarea, label')) { return; }
    if (row.querySelector('[aria-expanded]')) { return; }
    if (isNumericCell(cell)) { return; }
    var selection = typeof global.getSelection === 'function' ? global.getSelection() : null;
    if (selection && !selection.isCollapsed && String(selection)) { return; }
    if (cell.classList.contains(CELL_EXPANDED)) { cell.classList.remove(CELL_EXPANDED); return; }
    if (cellIsClipped(cell)) { cell.classList.add(CELL_EXPANDED); }
  }

  // 點擊監聽掛在表格上，每張表只掛一次。
  function bindCellExpand(table) {
    if (!table.addEventListener || cellExpandTables.has(table)) { return; }
    cellExpandTables.add(table);
    table.addEventListener('click', function (event) { toggleCellExpand(table, event); });
  }

  // 替表格的表頭加上拖曳把手，並套用已經記下的寬度。同一張表重複呼叫時不會加第二個把手。
  // 沒有名稱的表頭不加把手，例如第五步傳票表最前面的展開欄。被截斷的格子也在這裡一併變成可以點開。
  function bindColumnResize(table) {
    if (!table || !table.querySelectorAll) { return; }
    var heads = columnHeadCells(table);
    if (!table.getAttribute('data-column-kind')) {
      table.setAttribute('data-column-kind', JSON.stringify(heads.map(columnKey)));
    }
    heads.forEach(function (th, index) {
      var label = columnLabel(th);
      if (!label || th.querySelector('[data-column-resize]')) { return; }
      th.classList.add('has-column-resize');
      var handle = document.createElement('span');
      handle.className = 'column-resize';
      handle.setAttribute('data-column-resize', '');
      handle.setAttribute('role', 'separator');
      handle.setAttribute('aria-orientation', 'vertical');
      setHandleRange(handle, COLUMN_MIN_WIDTH);
      handle.setAttribute('tabindex', '0');
      handle.setAttribute('aria-label', '調整「' + label + '」的欄寬');
      handle.setAttribute('title', '拖曳調整欄寬，按兩下恢復原本的寬度');
      th.appendChild(handle);
      bindColumnHandle(table, th, handle, index);
    });
    applyColumnWidths(table);
    bindCellExpand(table);
  }

  // 單一儲存格的顯示文字。custom 欄一律讀 row.customValues[key]。customValues 的鍵和 custom columns 完全相同，
  // 沒有值時明確給 null。amount 沿用既有的固定小數格式，其他值照原樣呈現。前端不換算金額尺度。
  function dynamicCellText(col, row) {
    var raw = col.isCustom
      ? (row && row.customValues ? row.customValues[col.key] : null)
      : (row ? row[col.key] : null);
    if (raw == null || raw === '') { return ''; }
    if (!col.isCustom && col.key === 'drCr') { return raw === 'DEBIT' ? '借' : '貸'; }
    if (col.valueType === 'amount') { return money(raw); }
    return String(raw);
  }

  function dynamicColumnCells(columns) {
    return (columns || []).map(function (col) {
      return {
        className: col.valueType === 'amount' ? 'preview-table__amount' : null,
        cell: function (row) { return dynamicCellText(col, row); }
      };
    });
  }

  /* ---- 步驟畫面模組與 workflow 重設的註冊表 ------------------------------- */

  var stepRenderers = {};
  var workflowResets = [];

  function registerStep(stepId, renderer) {
    stepRenderers[stepId] = renderer;
  }

  // 步驟模組自己的狀態，例如待匯入清單，在離開或載入案件時清空。
  function registerWorkflowReset(fn) {
    workflowResets.push(fn);
  }

  function resetStepModules() {
    workflowResets.forEach(function (fn) { fn(); });
  }

  function renderStep(stepId, container, state) {
    var renderer = stepRenderers[stepId];
    if (renderer) { renderer(container, state); }
  }

  /* ---- 流程進入條件（依 state 判斷每一步的進入條件與缺少的項目） ------------------- */

  function resultId(run) {
    return run && run.resultRef ? run.resultRef.resultId : null;
  }

  var COMPLETENESS_RERUN_REASON = '請按「重新執行驗證」';
  var COMPLETENESS_FIRST_RUN_REASON = '請先按「執行驗證」';

  // 「可否繼續後續步驟」只照 validate.run 後端的判定 completenessTest.eligibility。摘要缺少這個欄位
  // 時一律當成不能繼續，並要求重新執行。前端不能用控制總數或逐科目比對的原始結果自己再算一份判定。
  // 從未執行資料驗證時沒有東西可以「重新」執行，所以改請使用者先執行。
  function completenessEligibility(validation) {
    if (!validation) {
      return { isEligible: false, reason: COMPLETENESS_FIRST_RUN_REASON };
    }
    var eligibility = validation && validation.completenessTest
      ? validation.completenessTest.eligibility
      : null;
    if (!eligibility || eligibility.isEligible !== true) {
      return {
        isEligible: false,
        reason: eligibility && eligibility.reason
          ? eligibility.reason
          : COMPLETENESS_RERUN_REASON
      };
    }
    return { isEligible: true, reason: null, warning: eligibility.warning || null };
  }

  // 步驟 index 的進入條件，missing 描述「還缺什麼」。資料驗證執行過但不能繼續時，缺少的項目是一句完整的原因，
  // 這句同時放在 reason，畫面照原句寫，不當成清單的一項。
  function stepGate(state, index) {
    var missing = [];
    var reason = null;
    switch (index) {
      case 1:
        if (!state.project) { missing.push('建立或開啟案件'); }
        break;
      // 沒有 TB 也能往下做，資料驗證會在逐科目比對寫出無法執行與原因。
      case 2:
        if (!state.importState.gl) { missing.push('匯入 PBC-GL'); }
        break;
      case 3:
        if (!state.mapping.gl.committed) { missing.push('確認 GL 欄位配對'); }
        break;
      case 4:
        var completeness = completenessEligibility(state.results.validate);
        if (!state.results.validate) {
          missing.push('按「執行驗證」');
        } else if (!completeness.isEligible) {
          reason = completeness.reason;
          missing.push(reason);
        }
        break;
      case 5:
        // 沒有已儲存的情境也能產生工作底稿，底稿的 step3 與 step4 留空。已儲存的情境沒有可用版本時，
        // 仍能進來查看已有的版本紀錄，但匯出按鈕停用。
        var unusable = unusableFilterScenarioReason(state);
        if (unusable && !hasWorkingPaperHistory(state)) { missing.push(unusable); }
        break;
    }
    return { ok: missing.length === 0, missing: missing, reason: reason };
  }

  // 把幾個進入條件缺少的項目寫成畫面上的一段文字，頁尾、左側目錄的滑鼠提示與步驟標題旁的提示共用。
  // 完整的原因句照原句放在前面，其餘要先完成的短語接在 itemsLead 後面，以「、」分隔。itemsLead 沒給時是「需先完成：」。
  // 重複的項目只寫一次。原因句和短語之間換行，所以原因句沒有句號時也不會和後面的字黏在一起。
  function stepGateMissingText(gates, itemsLead) {
    var reasons = [];
    var items = [];
    gates.forEach(function (gate) {
      gate.missing.forEach(function (item) {
        var list = item === gate.reason ? reasons : items;
        if (list.indexOf(item) < 0) { list.push(item); }
      });
    });
    if (items.length) { reasons.push((itemsLead == null ? '需先完成：' : itemsLead) + items.join('、')); }
    return reasons.join('\n');
  }

  // 第五步「進階條件篩選」算完成的條件：已儲存的情境齊備時回傳 null，否則回傳缺少的項目。
  function filterScenarioMissing(state) {
    if (state.filter.savedScenarios.length === 0) { return '儲存至少一個篩選情境'; }
    return unusableFilterScenarioReason(state);
  }

  // 目前可用的篩選版本。有已儲存的情境、後端給的版本有版本字串、範圍是查核期間時，回傳這個版本，否則回傳 null。
  // 進入第六步、找目前版本的底稿與報告、第五步讀存好的結果，以及流程總覽，都用這一個判斷，不各自比對版本欄位。
  // 情境要修改、版本不符或寫入後讀不到結果狀態時，後端都不給版本。
  // staleState 表示結果要重算，版本仍然可以用，匯出時才重算，所以這裡不看它。
  function currentFilterResultRef(state) {
    var resultRef = state.filterResultRef;
    if (state.filter.savedScenarios.length === 0 || !resultRef || !resultRef.revision ||
        resultRef.populationScope !== 'auditPeriod') {
      return null;
    }
    return resultRef;
  }

  // 已儲存的情境沒有可用版本時，流程與總覽都提示使用者下一步要做什麼。
  function unusableFilterScenarioReason(state) {
    if (state.filter.savedScenarios.length === 0 || currentFilterResultRef(state)) { return null; }
    return state.filterScenarioNeedsReload ? '重新開啟案件' : '修改無法套用目前規則的篩選情境';
  }

  function hasWorkingPaperHistory(state) {
    return reportHistory(state, 'workingPaper').length > 0;
  }

  // 目前版本的工作底稿：綁定目前的資料驗證結果與目前可用的情境版本，且後端沒有標成過期。
  // 第六步「案件流程已完成」、左側進度與流程總覽都用這一個判斷，三處不得各算一份。
  // 沒有已儲存的情境時，底稿的情境版本是 null，和沒有情境的底稿比對。
  function currentWorkingPaperReport(state) {
    var validationResultId = resultId(state.results.validate);
    var resultRef = currentFilterResultRef(state);
    var hasScenarios = state.filter.savedScenarios.length > 0;
    var revision = resultRef ? resultRef.revision : null;
    if (!validationResultId || (!revision && hasScenarios)) { return null; }
    return findCurrentReport(state, 'workingPaper', {
      validationResultId: validationResultId,
      scenarioRevision: revision
    });
  }

  // 步驟 index 是否完成。前四步沿用下一步的進入條件。第五步看情境是否齊備，第六步雖然可以只進去看版本紀錄，第五步不會因此算完成。
  // 但沒有情境就產生了目前版本的工作底稿時，第五步算完成，因為使用者已經選擇不篩選。
  // 最後一步看是否已有目前版本的工作底稿。
  function stepComplete(state, index) {
    // 重開案件時可能保留情境版本，但前面的驗證結果已無法沿用。
    if (!isStepReachable(state, index)) { return false; }
    var last = Store.STEPS.length - 1;
    if (index === last) { return !!currentWorkingPaperReport(state); }
    if (index === last - 1) { return !filterScenarioMissing(state) || !!currentWorkingPaperReport(state); }
    return stepGate(state, index + 1).ok;
  }

  // 步驟還沒完成時缺少什麼。最後一步由呼叫端依情境與底稿狀態另外說明。
  function stepCompletionMissing(state, index) {
    var last = Store.STEPS.length - 1;
    if (index === last - 1) {
      var scenarioMissing = stepComplete(state, index) ? null : filterScenarioMissing(state);
      return scenarioMissing ? [scenarioMissing] : [];
    }
    return index < last ? stepGate(state, index + 1).missing : [];
  }

  // 線性流程：進入 index 必須滿足沿路所有進入條件。
  function isStepReachable(state, index) {
    for (var i = 1; i <= index; i++) {
      if (!stepGate(state, i).ok) { return false; }
    }
    return true;
  }

  // 鎖定步驟的滑鼠提示：寫出沿路所有缺少的條件，重複的只寫一次。
  function lockedStepTip(state, index) {
    var gates = [];
    for (var i = 1; i <= index; i++) { gates.push(stepGate(state, i)); }
    return stepGateMissingText(gates);
  }

  // 鎖定步驟對使用者顯示的簡短前置條件。
  // 這只是顯示文字，能不能進入仍以 stepGate 與 isStepReachable 為準。
  var STEP_LOCKED_REASON = {
    1: '需先建立案件',
    2: '需先完成資料匯入',
    3: '需先確認配對',
    4: '需先完成資料驗證'
  };

  // 鎖定原因沿著流程找第一個未滿足的進入條件。進入第五步（索引 4）要看完整性，所以使用
  // 後端「可否繼續」判定給的原因。第六步寫情境的處理方式，其他步驟用 STEP_LOCKED_REASON 的固定短句。
  function lockedStepReason(state, index) {
    for (var i = 1; i <= index; i++) {
      var gate = stepGate(state, i);
      if (!gate.ok) {
        return i === 4 || i === 5
          ? gate.missing[0]
          : (STEP_LOCKED_REASON[i] || gate.missing[0] || '');
      }
    }
    return STEP_LOCKED_REASON[index] || '';
  }

  // 文件流與目錄的「呈現狀態」彙整：完全由上面的進入條件推導，本身不決定能否進入。
  // status 可為 'current'（目前步驟）、'done'（stepComplete 判定本步已完成）、
  // 'available'（可進入但未完成）或 'locked'（尚未符合進入條件）。
  // 「完成」一律由 stepComplete 判定，最後一步在有目前版本的工作底稿時算完成。
  function stepPresentation(state, index) {
    var status;
    if (index === state.currentStepIndex) {
      status = 'current';
    } else if (stepComplete(state, index)) {
      status = 'done';
    } else if (isStepReachable(state, index)) {
      status = 'available';
    } else {
      status = 'locked';
    }
    return {
      status: status,
      lockedReason: status === 'locked' ? lockedStepReason(state, index) : ''
    };
  }

  // 已完成步數（左側進度用）：六步都用 stepComplete 判定，與目錄勾選、流程總覽和第六步的完成摘要一致。
  function doneStepCount(state) {
    var steps = Store.STEPS;
    var count = 0;
    for (var i = 0; i < steps.length; i++) {
      if (stepComplete(state, i)) { count++; }
    }
    return count;
  }

  // 統一的導航入口：切換步驟，並把目前位置存進案件，重新開啟案件時回到這一步。
  function gotoStep(index, pendingConfirmed) {
    var state = Store.getState();
    if (index < 0 || index >= Store.STEPS.length || !isStepReachable(state, index)) {
      return;
    }
    var current = Store.STEPS[state.currentStepIndex];
    if (!pendingConfirmed && current && current.id === 'validate' && index !== state.currentStepIndex &&
        pendingAccountCategoryCount()) {
      // 第四步的科目分類還沒儲存時先問，選「先不儲存」也能離開。
      // 儲存會清除篩選情境，原本要去的步驟可能因此不能進入，這時改到最遠還能進入的一步。
      confirmPendingAccountCategories('', '先不儲存')
        .then(function (proceed) {
          if (!proceed) { return; }
          var latest = Store.getState();
          var target = index;
          while (target > latest.currentStepIndex && !isStepReachable(latest, target)) { target--; }
          if (target !== latest.currentStepIndex) { gotoStep(target, true); }
        });
      return;
    }
    Store.setStepIndex(index);
    persistProgress(index);
  }

  // 科目分類的待儲存改動只存在畫面上，沒有改動時直接通過。
  function pendingAccountCategoryCount() {
    var editor = global.JetUi && global.JetUi.accountMappingEditor;
    return editor && typeof editor.pendingCount === 'function' ? editor.pendingCount() : 0;
  }

  function confirmPendingAccountCategories(consequence, continueLabel, options) {
    if (!pendingAccountCategoryCount()) { return Promise.resolve(true); }
    return global.JetUi.accountMappingEditor.confirmPending(consequence, continueLabel, options);
  }

  // 「尚未儲存」對話框：第四步科目分類與第五步篩選情境共用這一個，同功能的元件只留一套。
  // 按鈕由左到右是「留在這裡」、不儲存也繼續、儲存並繼續。沒有 save 時只留前兩顆，第二顆改成主要按鈕。
  // 第二顆的字由呼叫端給：改動會留在畫面上時寫「先不儲存」，會被換掉或丟掉時寫「不儲存，直接…」。
  // 按 Esc 或點對話框外面等於留在這裡，焦點回到原本的按鈕。同一時間只開一個，開著或正在儲存時，新的要求當成留在這裡。
  // options：id、title、body、continueLabel、saveLabel、save（回傳 Promise，值為 true 表示存好了）、focusStay（預設焦點留在「留在這裡」）、
  // proceed（選了不儲存時當下執行，儲存成功後接著執行）。save 在按下時當下送出。
  // 回傳 Promise<boolean>：true 表示可以繼續（選了不儲存，或儲存成功）。儲存失敗時焦點回到原本的按鈕並回傳 false。
  var unsavedDialogOpen = false;
  function confirmUnsaved(options) {
    if (unsavedDialogOpen) { return Promise.resolve(false); }
    unsavedDialogOpen = true;
    var saveable = typeof options.save === 'function';
    var previousFocus = document.activeElement;
    var modal = document.createElement('div');
    modal.className = 'modal';
    modal.setAttribute('data-bind', options.id + '-modal');
    modal.innerHTML =
      '<div class="modal__backdrop" data-pending-choice="stay"></div>' +
      '<div class="modal__card" role="dialog" aria-modal="true" aria-labelledby="' + options.id + '-title" aria-describedby="' + options.id + '-body">' +
        '<h3 class="modal__title" id="' + options.id + '-title">' + esc(options.title) + '</h3>' +
        '<p class="modal__body" id="' + options.id + '-body">' + esc(options.body) + '</p>' +
        '<div class="modal__actions">' +
          '<button type="button" class="btn btn--ghost" data-pending-choice="stay">留在這裡</button>' +
          '<button type="button" class="' + (saveable ? 'btn btn--ghost' : 'btn') + '" data-pending-choice="continue">' + esc(options.continueLabel) + '</button>' +
          (saveable ? '<button type="button" class="btn" data-pending-choice="save">' + esc(options.saveLabel) + '</button>' : '') +
        '</div>' +
      '</div>';
    function returnFocus() {
      var target = focusTargetOutsideClosedMenu(previousFocus);
      if (target && target.isConnected && target.focus) { target.focus(); }
    }
    return new Promise(function (resolve) {
      function finish(result) {
        unsavedDialogOpen = false;
        resolve(result);
      }
      // 可以繼續時先執行後續動作再結束。後續動作丟出例外時也照樣結束，否則之後每一次詢問都會被當成對話框還開著。
      function proceedAndFinish() {
        try {
          if (options.proceed) { options.proceed(); }
        } finally {
          finish(true);
        }
      }
      var dialogEntry = null;
      function close() {
        // 有 app 殼層時從共用的對話框堆疊移除，沒有殼層時（只載入步驟模組的測試）拿掉自己掛的監聽。
        if (dialogEntry) { global.JetFocus.closeDialog(dialogEntry); dialogEntry = null; } else { document.removeEventListener('keydown', onKey, true); }
        // 對話框等淡出結束才移除（見 app.js 的 JetMotion.dismiss），所以不會一下子就消失。
        if (global.JetMotion) { global.JetMotion.dismiss(modal); } else { modal.remove(); }
      }
      function onKey(event) {
        if (event.key === 'Escape') { event.preventDefault(); close(); returnFocus(); finish(false); return; }
        var card = modal.querySelector('.modal__card');
        if (global.JetFocus && global.JetFocus.trapDialogTab && card) { global.JetFocus.trapDialogTab(card, event); }
      }
      modal.addEventListener('click', function (event) {
        var target = event.target.closest('[data-pending-choice]');
        if (!target) { return; }
        var choice = target.getAttribute('data-pending-choice');
        close();
        if (choice === 'stay') { returnFocus(); finish(false); return; }
        if (choice === 'continue') {
          returnFocus();
          proceedAndFinish();
          return;
        }
        // 儲存失敗或被擋下時留在原畫面，原因由各自的儲存流程顯示。
        var saving;
        try { saving = Promise.resolve(options.save()); } catch (error) { saving = Promise.reject(error); }
        saving.then(function (saved) { return !!saved; }, function () { return false; })
          .then(function (saved) {
            if (!saved) { returnFocus(); finish(false); return; }
            proceedAndFinish();
          });
      });
      document.body.appendChild(modal);
      // Escape 與 Tab 交給 app.js 的對話框堆疊，所以疊在總覽上面時，一次 Escape 只關這一層。
      // 沒有 app 殼層時退回自己在 document 接鍵盤（onKey）。
      if (global.JetFocus && typeof global.JetFocus.openDialog === 'function') {
        dialogEntry = global.JetFocus.openDialog({ element: modal.querySelector('.modal__card'),
          close: function () { close(); returnFocus(); finish(false); } });
      } else {
        document.addEventListener('keydown', onKey, true);
      }
      var primary = modal.querySelector(options.focusStay || !saveable
        ? '.modal__actions [data-pending-choice="stay"]' : '[data-pending-choice="save"]');
      if (primary) { primary.focus(); }
    });
  }

  // 展開與收合的按鈕文字固定，說明它控制的內容，並寫 aria-expanded 與 aria-controls。細箭頭收合時朝右、展開時朝下。
  // 只是檢視的展開（例如第二步的「預覽」與第五步的「查看彙總」）是淡底小標籤，箭頭在字前面（app.css 的 .jet-view--expand）。
  // 清單與表格的列整列可點（.row-toggle，例如規則清單、已儲存情境與傳票表），箭頭同樣在字前面，再點一次就收起。
  // 打開右側資料預覽不是就地展開，一律寫「資料預覽」，字後面接面板圖示（.jet-view--preview）。
  // 會改設定或資料的展開，例如「進階設定」與匯入工作的「匯入」「設定」「更改」，仍是按鍵，字後面接箭頭（.jet-disclosure）。
  // 同功能的元件只留一套。點傳票分錄的標題就能收合，兩種檢視用圖示區分。
  function disclosureAttributes(open, panelId) {
    return ' aria-expanded="' + (open ? 'true' : 'false') + '"' + (panelId ? ' aria-controls="' + esc(panelId) + '"' : '');
  }

  // 只用自訂條件時，第五步自動產生的情境動機只有這兩種開頭，內容是把篩選條件再念一次。產生動機的 automaticMetadata 與判斷用的
  // isGeneratedRationale 讀同一份。這種動機和篩選條件是同性質的說明，畫面上條件已經列出，所以不列它。
  var GENERATED_RATIONALE_PREFIXES = ['檢視符合以下條件的分錄：', '依已設定的條件組合篩選分錄，檢視'];
  function isGeneratedRationale(text) {
    var value = String(text || '');
    return !value || GENERATED_RATIONALE_PREFIXES.some(function (prefix) { return value.indexOf(prefix) === 0; });
  }

  // 第五步已儲存情境與第六步情境選項列出的動機，沒有要列的回傳空字串。存進情境與寫進底稿第三步的動機不變，這裡只決定畫面列什麼。
  // 有卡片時自動產生的動機只列前五張卡的評估說明，只寫卡片名稱或「自訂：」加條件的那幾行不列，
  // 因為下方已經列出條件。使用者改寫過的動機整段列出。動機是否自動產生看編輯來源的 rationaleIsAutomatic。
  function scenarioRationaleText(scenario) {
    var text = String((scenario && scenario.rationale) || '');
    if (isGeneratedRationale(text)) { return ''; }
    var origins = scenario.editorOrigins;
    var hasCard = !!origins && (origins.groups || []).some(function (group) {
      return (group.cards || []).some(function (card) { return !!card; });
    });
    if (!hasCard || origins.rationaleIsAutomatic !== true) { return text; }
    var cardLabels = FILTER_COMMON_CONDITIONS.map(function (item) { return item.label; });
    return text.split('\n').filter(function (line) {
      return line.indexOf('自訂：') !== 0 && cardLabels.indexOf(line) < 0;
    }).join('\n');
  }

  // 頁籤：同一組裡選一個、切換底下內容的控制項，外觀是底線頁籤或凹槽分段都一樣，同功能的元件只留一套。
  // 外層 role="tablist"，每個是 role="tab"，選中的寫 aria-selected="true"，只有它留在 Tab 鍵順序裡。
  // 畫面畫好後呼叫 Ui.bindTabs(範圍)：方向鍵左右、Home、End 直接換到那一個頁籤，等於按下它，所以各組只要處理按下。
  // 頁籤只決定畫面看哪一頁。要存進案件的設定（例如金額模式）用選項按鈕，開關式的選取（例如常用篩選條件的卡片）用 aria-pressed。
  function tabAttributes(selected, panelId, tabId) {
    return (tabId ? ' id="' + esc(tabId) + '"' : '') + ' role="tab"' +
      (panelId ? ' aria-controls="' + esc(panelId) + '"' : '') +
      ' aria-selected="' + (selected ? 'true' : 'false') + '" tabindex="' + (selected ? '0' : '-1') + '"';
  }

  function tabsIn(list) {
    return Array.prototype.filter.call(list.querySelectorAll('[role="tab"]'), function (tab) {
      return tab.closest('[role="tablist"]') === list && !tab.disabled;
    });
  }

  // 換頁籤後更新同一組的選取與 Tab 鍵順序。
  function selectTab(tab) {
    var list = tab && tab.closest ? tab.closest('[role="tablist"]') : null;
    if (!list) { return; }
    tabsIn(list).forEach(function (item) {
      var selected = item === tab;
      item.setAttribute('aria-selected', selected ? 'true' : 'false');
      item.setAttribute('tabindex', selected ? '0' : '-1');
    });
  }

  function onTabKeydown(event) {
    if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].indexOf(event.key) < 0 || event.altKey || event.ctrlKey || event.metaKey) { return; }
    var tab = event.target && event.target.closest ? event.target.closest('[role="tab"]') : null;
    var list = tab ? tab.closest('[role="tablist"]') : null;
    if (!list) { return; }
    var tabs = tabsIn(list);
    var index = tabs.indexOf(tab);
    if (index < 0) { return; }
    event.preventDefault();
    var next = event.key === 'Home' ? 0 : event.key === 'End' ? tabs.length - 1
      : (index + (event.key === 'ArrowRight' ? 1 : tabs.length - 1)) % tabs.length;
    if (next === index) { return; }
    tabs[next].focus();
    tabs[next].click();
  }

  // 範圍內的每一組頁籤都接上鍵盤操作。同一組只接一次，重新繪製出來的新組才再接。
  function bindTabs(root) {
    if (!root || typeof root.querySelectorAll !== 'function') { return; }
    var lists = Array.prototype.slice.call(root.querySelectorAll('[role="tablist"]'));
    if (root.matches && root.matches('[role="tablist"]')) { lists.unshift(root); }
    lists.forEach(function (list) {
      if (list.jetTabsBound) { return; }
      list.jetTabsBound = true;
      list.addEventListener('keydown', onTabKeydown);
    });
  }

  // 選單：按一個按鈕打開的一串選擇，例如已儲存情境的「操作」與資料預覽的「其他資料」。同功能的元件只留一套。
  // 外層是 .jet-menu。按鈕 .jet-menu__toggle 要寫 aria-haspopup="menu"、aria-expanded 與 aria-controls。
  // 選單 .jet-menu__items 是 role="menu"，關閉時 hidden，每一項是 role="menuitem"、tabindex="-1" 的按鈕。
  // 畫面畫好後呼叫 Ui.bindMenus(範圍)。開關、鍵盤與點外面關閉都在這裡處理，各畫面只處理按下項目：
  // 在按鈕上按方向鍵下或上，會打開選單並停在第一或最後一項。項目之間用方向鍵上下循環，Home、End 跳到第一與最後一項。
  // 按 Esc 關閉並回到按鈕，按 Tab 或焦點移出選單時也會關閉。按下項目後選單關閉，如果焦點原本在選單裡就回到按鈕。
  // 同一時間只開一個選單。
  function menuToggle(menu) { return menu.querySelector('.jet-menu__toggle'); }
  function menuList(menu) { return menu.querySelector('.jet-menu__items'); }

  function menuItems(menu) {
    var list = menuList(menu);
    return list ? Array.prototype.filter.call(list.querySelectorAll('[role="menuitem"]'), function (item) {
      return !item.disabled && !item.hidden;
    }) : [];
  }

  function isMenuOpen(menu) {
    var toggle = menuToggle(menu);
    return !!toggle && toggle.getAttribute('aria-expanded') === 'true';
  }

  function setMenuOpen(menu, open) {
    var toggle = menuToggle(menu);
    var list = menuList(menu);
    if (!toggle || !list) { return; }
    toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
    list.hidden = !open;
  }

  function openMenusIn(root) {
    if (!root || typeof root.querySelectorAll !== 'function') { return []; }
    return Array.prototype.map.call(root.querySelectorAll('.jet-menu__toggle[aria-expanded="true"]'), function (toggle) {
      return toggle.closest('.jet-menu');
    }).filter(Boolean);
  }

  function focusMenuItem(menu, index) {
    var items = menuItems(menu);
    if (items.length > 0) { items[(index + items.length) % items.length].focus(); }
  }

  // 按鈕所在的可見範圍：視窗，再扣掉每一層會裁切內容的捲動區。捲動區的 scroll-padding 標出被固定標題列蓋住的那一段，
  // 那一段雖然在捲動區裡，選單長到那裡仍會被蓋住，所以不算可用空間。
  function visibleBand(element) {
    var top = 0;
    var bottom = typeof global.innerHeight === 'number' ? global.innerHeight : Infinity;
    for (var node = element.parentElement; node && node !== document.body; node = node.parentElement) {
      if (typeof node.getBoundingClientRect !== 'function') { continue; }
      var style = global.getComputedStyle(node);
      if (!/^(auto|scroll|hidden|clip)$/.test(style.overflowY || '')) { continue; }
      var inner = node.getBoundingClientRect().top + (node.clientTop || 0);
      top = Math.max(top, inner + (parseFloat(style.scrollPaddingTop) || 0));
      bottom = Math.min(bottom, inner + node.clientHeight - (parseFloat(style.scrollPaddingBottom) || 0));
    }
    return { top: top, bottom: bottom };
  }

  // 選單預設從按鈕下方長出來，下方放不下、上方空間又比較多時，改從按鈕上方長出來。
  // 第五步已儲存情境靠近捲動區底邊的那幾列，不這樣做的話「操作」選單的最後一項會被底邊切掉。
  // 量的是剛打開、還沒加 jet-menu--up 的位置。打開的動畫以上緣為原點縮放，所以上緣的位置不受影響。
  function placeMenu(menu) {
    var toggle = menuToggle(menu);
    var list = menuList(menu);
    menu.classList.remove('jet-menu--up');
    if (!toggle || !list || typeof global.getComputedStyle !== 'function' ||
      typeof toggle.getBoundingClientRect !== 'function' || typeof list.getBoundingClientRect !== 'function') { return; }
    var anchor = toggle.getBoundingClientRect();
    var band = visibleBand(menu);
    var overflowsBelow = list.getBoundingClientRect().top + (list.offsetHeight || 0) > band.bottom;
    if (overflowsBelow && anchor.top - band.top > band.bottom - anchor.bottom) { menu.classList.add('jet-menu--up'); }
  }

  function openMenu(menu, focusIndex) {
    openMenusIn(document).forEach(function (other) { if (other !== menu) { setMenuOpen(other, false); } });
    setMenuOpen(menu, true);
    // 先決定方向再移動焦點：焦點落在被切掉的項目上時，瀏覽器會把捲動區捲過去。
    placeMenu(menu);
    if (typeof focusIndex === 'number') { focusMenuItem(menu, focusIndex); }
  }

  function closeMenu(menu, returnFocus) {
    if (!menu || !isMenuOpen(menu)) { return; }
    setMenuOpen(menu, false);
    var toggle = menuToggle(menu);
    if (returnFocus && toggle && toggle.isConnected) { toggle.focus(); }
  }

  // 關掉範圍內打開的選單，例如換案件時。
  function closeMenus(root) {
    openMenusIn(root || document).forEach(function (menu) { setMenuOpen(menu, false); });
  }

  // 焦點原本在已經關上的選單裡（例如按下項目後跳出對話框），回到開選單的按鈕。
  function focusTargetOutsideClosedMenu(element) {
    var menu = element && element.closest ? element.closest('.jet-menu') : null;
    var list = menu ? menuList(menu) : null;
    if (!menu || isMenuOpen(menu) || !list || !list.contains(element)) { return element; }
    return menuToggle(menu) || element;
  }

  function onMenuClick(event) {
    var menu = event.currentTarget;
    var target = event.target && event.target.closest ? event.target : null;
    if (!target) { return; }
    var toggle = target.closest('.jet-menu__toggle');
    if (toggle && toggle.closest('.jet-menu') === menu) {
      if (isMenuOpen(menu)) { closeMenu(menu, false); } else { openMenu(menu); }
      return;
    }
    var item = target.closest('[role="menuitem"]');
    if (!item || item.closest('.jet-menu') !== menu) { return; }
    var list = menuList(menu);
    var active = document.activeElement;
    closeMenu(menu, !!active && (active === item || (!!list && list.contains(active))));
  }

  function onMenuKeydown(event) {
    var menu = event.currentTarget;
    var target = event.target && event.target.closest ? event.target : null;
    if (!target || event.altKey || event.ctrlKey || event.metaKey) { return; }
    var toggle = target.closest('.jet-menu__toggle');
    if (toggle && toggle.closest('.jet-menu') === menu) {
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        openMenu(menu, event.key === 'ArrowDown' ? 0 : -1);
      } else if (event.key === 'Escape' && isMenuOpen(menu)) {
        event.preventDefault();
        closeMenu(menu, true);
      }
      return;
    }
    var item = target.closest('[role="menuitem"]');
    if (!item || item.closest('.jet-menu') !== menu) { return; }
    var index = menuItems(menu).indexOf(item);
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      focusMenuItem(menu, index + (event.key === 'ArrowDown' ? 1 : -1));
    } else if (event.key === 'Home' || event.key === 'End') {
      event.preventDefault();
      focusMenuItem(menu, event.key === 'Home' ? 0 : -1);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      closeMenu(menu, true);
    } else if (event.key === 'Tab') {
      closeMenu(menu, false);
    }
  }

  function onMenuFocusOut(event) {
    var menu = event.currentTarget;
    var next = event.relatedTarget;
    if (next && !menu.contains(next)) { closeMenu(menu, false); }
  }

  function bindMenus(root) {
    if (!root || typeof root.querySelectorAll !== 'function') { return; }
    var menus = Array.prototype.slice.call(root.querySelectorAll('.jet-menu'));
    if (root.matches && root.matches('.jet-menu')) { menus.unshift(root); }
    menus.forEach(function (menu) {
      if (menu.jetMenuBound) { return; }
      menu.jetMenuBound = true;
      menu.addEventListener('click', onMenuClick);
      menu.addEventListener('keydown', onMenuKeydown);
      menu.addEventListener('focusout', onMenuFocusOut);
    });
  }

  // 點在選單以外的地方時關閉。點的是另一個選單的按鈕時，由那個選單自己換成打開。
  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('click', function (event) {
      var target = event.target;
      openMenusIn(document).forEach(function (menu) {
        if (!target || !menu.contains(target)) { closeMenu(menu, false); }
      });
    });
  }

  // 選了「不儲存」後重新進入離開案件的流程時，改動仍在，所以這一次不再詢問，避免對話框一直重複出現。
  var pendingDepartureConfirmed = false;

  function departAfterPendingConfirmed(depart) {
    pendingDepartureConfirmed = true;
    try { depart(); } finally { pendingDepartureConfirmed = false; }
  }

  // 只保留最新值的儲存合併器，同一時間只有一次儲存在進行。儲存進行中時只覆寫等待中的最新值，
  // 完成後再補送一次，直到沒有等待中的值為止。回傳的 Promise 涵蓋整個過程，離開案件時可以確實等到最後一筆完成再釋放鎖。
  function createLatestSaveMerger(save, onError) {
    var inFlight = null;
    var hasPending = false;
    var pendingValue = null;

    function flush() {
      if (!hasPending) { return Promise.resolve(); }
      var value = pendingValue;
      hasPending = false;
      return Promise.resolve()
        .then(function () { return save(value); })
        .catch(function (error) {
          if (onError) { onError(error); }
        })
        .then(flush);
    }

    return function merge(value) {
      pendingValue = value;
      hasPending = true;
      if (!inFlight) {
        inFlight = flush().finally(function () {
          inFlight = null;
          // 新的值剛好在最後一次 flush 判斷沒有等待值之後才到時，再開一輪。finally 回傳新的 Promise，先前在等的呼叫端也會等到這一輪結束。
          if (hasPending) { return merge(pendingValue); }
        });
      }
      return inFlight;
    };
  }

  // 記下目前步驟失敗時的唯一寫法。下次開啟案件時會回到上次儲存的步驟。
  function stepSaveFailureText(error) {
    return '未能記住目前步驟：' + trimSentenceEnd(errorText(error)) + '。';
  }

  // 最近一次送出記住目前步驟的時間，取消時的耗時從這裡算起。
  var progressSaveStartedAt = 0;

  // 記下目前步驟沒有成功時，在訊息面板記一則。被另一項作業擋下或被取消都不算失敗：
  // 被擋下時畫面已經切到新的步驟，使用者不必做任何事，沒記住只影響下次開啟案件時停在哪一步，所以不記訊息。
  // 取消時照 Ui.run 的寫法記，其他錯誤才寫成沒能記住目前步驟。
  function reportStepSaveFailure(error) {
    if (error && error.code === 'operation_in_progress') { return; }
    var interruption = interruptionMessage('記住目前步驟', error, monotonicNowMilliseconds() - progressSaveStartedAt, '');
    if (interruption) {
      Store.addMessage(interruption.text, interruption.level);
      return;
    }
    Store.addMessage(stepSaveFailureText(error), 'error');
  }

  var mergeProgressSave = createLatestSaveMerger(function (snapshot) {
    var state = Store.getState();
    if (!global.JetApi.isReady() || !state.project || state.project.projectId !== snapshot.projectId) {
      return Promise.resolve();
    }
    progressSaveStartedAt = monotonicNowMilliseconds();
    return global.JetApi.projectSaveProgress({ currentStep: snapshot.currentStep });
  }, reportStepSaveFailure);

  function persistProgress(index) {
    var state = Store.getState();
    if (!state.project || !global.JetApi.isReady()) { return Promise.resolve(); }
    return mergeProgressSave({ projectId: state.project.projectId, currentStep: index });
  }

  // 頂列的「退出」：先記下目前所在的步驟，再請 host 關閉視窗。還沒儲存的草稿不會跟著存，所以按鈕只寫「退出」，沒有寫成「儲存並結束」。
  // 視窗可能在回應抵達前就關閉，所以不依賴 host.exitApp 的回應。
  function exitApp() {
    if (!global.JetApi.isReady()) {
      Store.addMessage('應用程式尚未連線，請直接關閉視窗。', 'error');
      return;
    }

    var state = Store.getState();
    if (state.busy) {
      showBusyDepartureGuidance('退出');
      return;
    }
    if (!pendingDepartureConfirmed && pendingAccountCategoryCount()) {
      confirmPendingAccountCategories('直接退出會捨棄 {count} 個科目的分類變更', '不儲存，直接退出', { leavingCase: true }).then(function (proceed) {
        if (proceed) { departAfterPendingConfirmed(exitApp); }
      });
      return;
    }
    var save = (state.view === 'workflow' && state.project)
      ? persistProgress(state.currentStepIndex)
      : Promise.resolve();

    Store.clearOperationFailure();
    Store.setBusy(true, '退出');
    save.then(function () {
      return releaseProjectLease();
    }).then(
      function () {
        return global.JetApi.hostExitApp({}).catch(function (error) {
          Store.setBusy(false);
          // releaseLock 已經成功，後端的 session 也已離開案件。host 關閉視窗失敗時，前端不能繼續顯示成還在案件裡，所以回到案件清單。
          goBackToPicker();
          Store.setPickerFeedback('已離開案件，但應用程式無法關閉：' + errorText(error));
        });
      },
      function (error) {
        handleProjectDepartureFailure(error, '退出');
      });
  }

  /* ---- 案件載入與切換 ------------------------------------------------------ */

  // 案件清單共用的最新回應檢查。每次重新整理清單都會讓前一張 ticket 失效。
  // 開啟案件、建立新案或回到案件清單前，另外呼叫 invalidate，避免晚到的成功或失敗結果蓋掉新的畫面狀態。
  var pickerProjectResponseGuard = createLatestResponseGuard();

  function invalidateProjectListRequests() {
    pickerProjectResponseGuard.invalidate();
  }

  function loadProjects() {
    return run('讀取案件清單', function () {
      Store.setPickerFeedback(null);
      var acceptResponse = pickerProjectResponseGuard.issue(function () {
        return Store.getState().view === 'picker';
      });
      return global.JetApi.projectListLocal({})
        .then(function (data) {
          if (!acceptResponse()) { return; }
          Store.setProjects(data.projects || []);
        })
        .catch(function (error) {
          // 過期請求的失敗要在進入 Ui.run 共用的 catch 之前吸收掉，不能寫進新畫面的訊息或 picker feedback。
          if (!acceptResponse()) { return; }
          throw error;
        });
    }, {
      // 案件清單的錯誤框就是這個操作的就地錯誤框。
      inlineError: true,
      onError: function (message, error) {
        if (isCancelledOrInProgress(error)) { return; }
        Store.setPickerFeedback(message);
      }
    });
  }

  // 統一的「回首頁」：清空 workflow 與步驟模組的狀態，再切回案件清單。
  function goBackToPicker() {
    pickerProjectResponseGuard.invalidate();
    resetStepModules();
    Store.resetWorkflow();
    Store.setView('picker');
    loadProjects();
  }

  // 頁首的「回首頁」：比照 exitApp，先儲存目前的步驟位置再切回案件清單。儲存失敗時仍然可以切回。
  function backToPickerFromHeader() {
    var state = Store.getState();
    if (state.busy) {
      showBusyDepartureGuidance('回首頁');
      return;
    }
    if (!pendingDepartureConfirmed && pendingAccountCategoryCount()) {
      confirmPendingAccountCategories('直接回首頁會捨棄 {count} 個科目的分類變更', '不儲存，直接回首頁', { leavingCase: true }).then(function (proceed) {
        if (proceed) { departAfterPendingConfirmed(backToPickerFromHeader); }
      });
      return;
    }

    releaseProjectThenGoBackToPicker(function () {
      if (!(state.view === 'workflow' && state.project && global.JetApi.isReady())) { return Promise.resolve(); }
      return persistProgress(state.currentStepIndex).catch(reportStepSaveFailure);
    });
  }

  // 離開案件回到案件清單的唯一做法：先請後端放掉案件，放掉了才切回案件清單，回傳的 Promise 以 true 結束。
  // 放不掉時留在目前畫面、說明原因，以 false 結束。beforeRelease 是放掉之前要先做完的事，沒有就不傳。
  function releaseProjectThenGoBackToPicker(beforeRelease) {
    Store.clearOperationFailure();
    Store.setBusy(true, '回首頁');
    return (beforeRelease ? beforeRelease() : Promise.resolve()).then(function () {
      return releaseProjectLease();
    }).then(
      function () {
        Store.setBusy(false);
        goBackToPicker();
        return true;
      },
      function (error) {
        handleProjectDepartureFailure(error, '回首頁');
        return false;
      });
  }

  // 從案件清單開啟案件。後端回覆開啟成功時已經進入這個案件，並握著它的案件鎖。畫面卻沒有套用完成時，
  // 比照建立後開啟失敗的做法請後端放掉它，回到案件清單，再在清單上方寫出開啟失敗的原因。
  // 後端自己拒絕開啟時沒有進入案件，直接在清單上方寫原因。
  function openProject(projectId) {
    var entered = false;
    var opened = false;
    var failure = null;
    return run('開啟案件', function () {
      // 真的開始開啟案件時，才作廢還沒讀回來的案件清單，並清掉清單上方的提示。使用者在案件清單還在讀取時按下開啟，這次開啟不會開始，讀回來的清單照常顯示。
      pickerProjectResponseGuard.invalidate();
      Store.setPickerFeedback(null);
      return global.JetApi.projectLoad({ projectId: projectId }).then(function (data) {
        entered = true;
        applyLoadedProject(data);
        opened = true;

        // 還原存在案件資料庫的訊息歷史（log.recent）。讀不到紀錄時，訊息面板從空的開始，
        // 開啟案件前的訊息不留下，案件照常載入。
        return global.JetApi.logRecent({}).then(function (log) {
          Store.seedMessages(log.messages || []);
        }).catch(function () { Store.seedMessages([]); }).then(function () {
          // 案件名稱就是 projectId。
          Store.addMessage('已開啟案件「' + data.project.projectId + '」。', 'info');
          // 訊息歷史還原會整批取代畫面訊息，所以改版提示放在還原之後。
          var upgrade = filterScenarioUpgradeMessage(data.filterScenarioCheck);
          // 報告已過期，需要時要重新產生，所以屬於三級訊息裡的「需要注意」。
          if (upgrade) { Store.addMessage(upgrade, 'warn'); }
          // 設定檔在 JET 以外被改過、已照案件資料庫改回時，同樣屬於「需要注意」。
          var restored = settingsRestoredMessage(data.settingsRestored);
          if (restored) { Store.addMessage(restored, 'warn'); }
        });
      });
    }, {
      inlineError: true,
      onError: function (message, error) {
        if (isCancelledOrInProgress(error)) { return; }
        failure = {
          message: message,
          context: {
            projectId: projectId,
            errorCode: error && error.code,
            correlationId: error && error.correlationId
          }
        };
        // 後端已經進入這個案件時，原因要等放掉案件、回到清單之後才寫，因為回到清單會先清掉清單上方的提示。
        if (!entered) { Store.setPickerFeedback(failure.message, failure.context); }
      }
    }).then(function () {
      if (!entered || opened) { return; }
      return releaseProjectThenGoBackToPicker().then(function (left) {
        if (left && failure) { Store.setPickerFeedback(failure.message, failure.context); }
      });
    });
  }

  // 案件已經建立、但沒有開啟時，寫在案件清單上方的說明。使用者自己取消，或 JET 回覆另一項作業還在進行，都不算失敗，所以不寫原因。
  // 真的失敗才寫原因，沒有原因時也不寫「未知錯誤」。
  function createdButNotOpenedText(projectId, error) {
    var nextStep = '，請從案件清單開啟。';
    if (!error || isCancelledOrInProgress(error)) {
      return '案件「' + projectId + '」已建立但尚未開啟' + nextStep;
    }
    var reason = trimSentenceEnd(errorText(error, ''));
    return '案件「' + projectId + '」已建立，但沒有開啟成功' + (reason ? '：' + reason : '') + nextStep;
  }

  // 建立案件成功後接著開啟它。後端建立案件時已經把它當成目前開啟的案件，並握著它的案件鎖。沒有開啟成功時畫面上卻沒有案件，
  // 所以不留在建立表單，而是照離開案件的做法請後端放掉它、回到案件清單，並在清單上方說明案件已經建立，請使用者從清單開啟。
  // 因為案件已經建立，這則說明用琥珀色提示，不用錯誤框。放不掉案件時和按「回首頁」放不掉一樣，留在目前畫面。
  // 已經有別的作業在進行時這次不會開始，什麼都不做。
  function openCreatedProject(projectId) {
    var started = false;
    var opened = false;
    var failure = null;
    return run('開啟案件', function () {
      started = true;
      return global.JetApi.projectLoad({ projectId: projectId }).then(function (data) {
        applyLoadedProject(data);
        opened = true;
      });
    }, {
      // 原因寫在案件清單上方，所以不在步驟上方另外顯示。
      inlineError: true,
      onError: function (_, error) { failure = error; }
    }).then(function () {
      if (!started || opened) { return; }
      return releaseProjectThenGoBackToPicker().then(function (left) {
        if (!left) { return; }
        var failed = !!failure && !isCancelledOrInProgress(failure);
        Store.setPickerFeedback(createdButNotOpenedText(projectId, failure), failed ? {
          projectId: projectId,
          errorCode: failure.code,
          correlationId: failure.correlationId
        } : null, 'warning');
      });
    });
  }

  // 把 project.load 的 GL mapping options 轉成畫面用的副本。缺欄時採用可以顯示的預設值：未配核准日、沒有過帳狀態政策、
  // 人工 1 與自動 0、沒有攸關資料元素欄位。這只是待確認的草稿，不代表已經提交。
  function glMappingOptionsFrom(glMapping) {
    var source = glMapping || {};
    var manual = source.manualAutoPolicy || {};
    return {
      approvalDateMode: source.approvalDateMode || 'unmapped',
      postingStatusPolicy: source.postingStatusPolicy || null,
      manualAutoPolicy: Object.assign({},
        manual.unlistedValueKind ? { unlistedValueKind: manual.unlistedValueKind } : {},
        manual.blankValueKind ? { blankValueKind: manual.blankValueKind } : {}, {
        manualValues: Array.isArray(manual.manualValues)
          ? manual.manualValues.slice() : MANUAL_AUTO_DEFAULTS.manualValues.slice(),
        automaticValues: Array.isArray(manual.automaticValues)
          ? manual.automaticValues.slice() : MANUAL_AUTO_DEFAULTS.automaticValues.slice()
      }),
      rdeFields: Array.isArray(source.rdeFields)
        ? source.rdeFields.map(function (field) {
            return {
              fieldId: field.fieldId,
              sourceColumn: field.sourceColumn,
              label: field.label,
              valueType: field.valueType
            };
          })
        : [],
      // 確認配對時往下填補空白的欄位，已確認的配對沒有這一項時是空清單。
      fillDownFields: Array.isArray(source.fillDownFields) ? source.fillDownFields.slice() : []
    };
  }

  // 以案件資料庫為準的設定，照畫面用字列出。
  var RESTORED_SETTING_LABELS = {
    periodStart: '查核起始日',
    periodEnd: '查核截止日',
    prepStartDate: '期末財報準備日',
    nonWorkingDays: '每週休息日',
    operatorId: '建案者',
    sampleSeed: '隨機種子序號',
    moneyScale: '金額存放倍率',
    rocDateEnabled: '民國年選項'
  };

  function settingsRestoredMessage(items) {
    if (!Array.isArray(items) || items.length === 0) { return null; }
    var labels = items.map(function (item) { return RESTORED_SETTING_LABELS[item] || item; });
    return '案件設定檔裡的' + labels.join('、') + '和案件資料庫記錄的不同，JET 已照案件資料庫改回。';
  }

  // 開啟案件的回應的 recalculatedCount 是改用新規則的情境數。第一次查看結果或匯出時才重算。
  function filterScenarioUpgradeMessage(check) {
    if (!check || check.status !== 'recalculated') { return null; }
    return check.recalculatedCount + ' 個篩選情境已改用新規則，請重新產生條件篩選報告與底稿';
  }

  // 待修正清單最後的下一步與沒有逐筆清單時的整批說明。
  var FILTER_SCENARIO_NEXT_STEP = '請到「進階條件篩選」修改後儲存，或移除不需要的情境。';
  var FILTER_SCENARIO_RECHECK_NEEDED = '已儲存的篩選情境無法套用目前規則，' +
    '請到「進階條件篩選」按「重新檢查並儲存情境」。';
  var FILTER_RESULT_UNAVAILABLE = '篩選情境已儲存，請重新開啟案件以讀取結果';

  function trimSentenceEnd(text) {
    return String(text || '').replace(/[。；\s]+$/, '');
  }

  // 更改前面已設定的資料，會清除後面步驟的篩選情境。已有篩選情境，或只有未儲存的第五步草稿時，
  // 才用一句話提醒。重新匯入或重新確認 GL、TB 另外會清除已儲存的科目配對，
  // 所以第二步與第三步傳入 clearsAccountMapping，只有科目配對時也提醒。
  function downstreamResetNoticeHtml(state, options) {
    var losesAccountMapping = !!(state && options && options.clearsAccountMapping && state.importState.accountMapping);
    return state && (Store.filterWorkToClear(state.filter) || losesAccountMapping)
      ? '<p class="panel__hint panel__hint--wide" data-bind="downstream-reset-notice">更改已設定好的資料會清除後面步驟的設定</p>'
      : '';
  }

  // 讀不到結果狀態時請使用者重新開啟案件。情境不符合規則時才逐筆列出原因，最後只說一次下一步。
  // 資料不一致而沒有逐筆清單時，請使用者重新檢查。
  function filterScenarioProblemsHtml(state) {
    if (state.filterScenarioNeedsReload) {
      return '<p class="form-notice form-notice--warning">' + FILTER_RESULT_UNAVAILABLE + '</p>';
    }
    var check = state.filterScenarioCheck;
    var problems = check && Array.isArray(check.problems) ? check.problems : [];
    if (problems.length > 0) {
      // 情境需要修改並重新儲存，是使用者接下來要去做的事，用琥珀色。
      return '<div class="form-notice form-notice--warning filter-scenario-problems"><strong>下列情境無法套用目前規則：</strong><ul>' +
        problems.map(function (problem) {
          var messages = (problem.messages || []).map(trimSentenceEnd).filter(Boolean).join('　');
          return '<li>' + esc('情境 ' + problem.position + '「' + problem.name + '」' +
            (messages ? '：' + messages : '')) + '</li>';
        }).join('') + '</ul><p>' + esc(FILTER_SCENARIO_NEXT_STEP) + '</p></div>';
    }
    return '<p class="form-notice form-notice--warning">' + esc(FILTER_SCENARIO_RECHECK_NEEDED) + '</p>';
  }

  function applyLoadedProject(data, options) {
    Store.setProject(data.project);
    Store.setRuleDefaults({
      infSampling: data.infSampling, suspiciousKeywordDefaults: data.suspiciousKeywordDefaults,
      fieldValueOptions: data.fieldValueOptions
    });

    Store.setImportResult('gl', data.importState ? data.importState.gl : null);
    Store.setImportResult('tb', data.importState ? data.importState.tb : null);
    Store.setAccountMappingState(data.importState ? data.importState.accountMapping : null);
    Store.setAuthorizedPreparerState(data.importState ? data.importState.authorizedPreparer : null);
    Store.setCalendarState(data.importState ? data.importState.calendar : null);
    resetStepModules();

    // 科目分類要在配對快照之前套用，結果過期的旗標則在所有結果載入後才套用。
    Store.setCategory(data.accountCategory || null);
    // 只有某一側沒有有效配對時才有值。它不是已生效的配對，只用來預填草稿。
    var previousMapping = data.previousMapping || {};

    if (data.mapping && data.mapping.gl) {
      Store.replaceMappingDraft('gl', data.mapping.gl.mapping || {});
      Store.setMappingMode('gl', data.mapping.gl.amountMode || 'dual');
      Store.replaceGlMappingOptions(glMappingOptionsFrom(data.mapping.gl));
      // 完整快照讓配對步驟判斷草稿是否偏離已提交的版本。
      // 可用欄位由後端依欄位目錄算好，第五步照它停用入口，前端不從配對內容自己推算。
      Store.setMappingCommitted('gl', {
        committedUtc: data.mapping.gl.committedUtc,
        mapping: data.mapping.gl.mapping || {},
        mode: data.mapping.gl.amountMode || 'dual',
        options: glMappingOptionsFrom(data.mapping.gl),
        availableGlFields: data.mapping.gl.availableGlFields || null,
        neverBlankGlFields: data.mapping.gl.neverBlankGlFields || null,
        // 確認配對時往下填補了幾格，跟著配對一起儲存，重開案件後第三步摘要照樣列出。
        fillDownCount: data.mapping.gl.fillDownCount || 0,
        // 由 GL 借方平均算出的尾數 0 的個數。
        zerosThreshold: data.mapping.gl.zerosThreshold || null,
        // 確認配對時的日期提醒跟著配對一起儲存，重開案件後第三步摘要照樣列出。
        dateNotices: Array.isArray(data.mapping.gl.dateNotices) ? data.mapping.gl.dateNotices : [],
        projectedRowCount: data.mapping.gl.projectedRowCount
      });
    } else if (previousMapping.gl && data.importState && data.importState.gl) {
      // 重新匯入後還沒重新確認：帶回上次確認的配對當草稿，使用者檢查後按確認即可，不必逐欄重選。
      Store.setMappingCommitted('gl', null);
      Store.restorePreviousMapping('gl', {
        mapping: previousMapping.gl.mapping || {},
        mode: previousMapping.gl.amountMode || 'dual',
        options: glMappingOptionsFrom(previousMapping.gl)
      }, data.importState.gl.columns || []);
    } else {
      Store.replaceMappingDraft('gl', {});
      Store.replaceGlMappingOptions(null);
      Store.setMappingCommitted('gl', null);
    }

    if (data.mapping && data.mapping.tb) {
      Store.replaceMappingDraft('tb', data.mapping.tb.mapping || {});
      Store.setMappingMode('tb', data.mapping.tb.changeMode || 'debitCredit');
      Store.setMappingCommitted('tb', {
        committedUtc: data.mapping.tb.committedUtc,
        mapping: data.mapping.tb.mapping || {},
        mode: data.mapping.tb.changeMode || 'debitCredit',
        projectedRowCount: data.mapping.tb.projectedRowCount
      });
    } else if (previousMapping.tb && data.importState && data.importState.tb) {
      Store.setMappingCommitted('tb', null);
      Store.restorePreviousMapping('tb', {
        mapping: previousMapping.tb.mapping || {},
        mode: previousMapping.tb.changeMode || 'debitCredit'
      }, data.importState.tb.columns || []);
    } else {
      Store.replaceMappingDraft('tb', {});
      Store.setMappingCommitted('tb', null);
    }

    // 重新開啟案件時還原規則執行結果與已儲存情境，照原樣回放後端的 validationResult、prescreenResult 與 filterScenarios。
    Store.setResult('validate', data.validationResult || null);
    Store.setResult('prescreen', data.prescreenResult || null);
    Store.setSavedScenarios(data.filterScenarios || []);
    Store.setFilterResultRef(data.filterResultRef || null);
    Store.setFilterScenarioCheck(data.filterScenarioCheck || null);
    Store.setReports(data.reports || []);
    Store.setFilterDraft(null); // 重設為空草稿，避免殘留上一個案件的條件
    // 載入不是重新執行。即使快照帶有歷史摘要，最後仍以後端的過期判定為準。
    Store.setStaleState(data.staleState || null);

    Store.setView('workflow');

    // 有 options.stayOnCurrentStep 時只套用後端狀態並停在目前步驟，不跳到上次儲存的位置。
    if (options && options.stayOnCurrentStep) {
      return;
    }

    // 回到上次儲存的位置。0 也是合法的位置，代表建立案件那一步。
    var saved = typeof data.project.currentStep === 'number' ? data.project.currentStep : 1;
    var stepIndex = Math.min(Math.max(saved, 0), Store.STEPS.length - 1);

    // 儲存的位置如果超出進入條件允許的範圍，例如資料已被清除，就退回最近可以進入的步驟。
    while (stepIndex > 0 && !isStepReachable(Store.getState(), stepIndex)) {
      stepIndex--;
    }

    Store.setStepIndex(stepIndex);
  }

  /* ---- 統一的步驟頁尾（每一步都在同一個位置、用同樣的說法引導前進） ------ */

  function stepFooterHtml(state) {
    var steps = Store.STEPS;
    var index = state.currentStepIndex;
    var isLast = index === steps.length - 1;

    var statusHtml = '';
    var nextBtn = '';
    if (!isLast) {
      var nextLabel = steps[index + 1].label;
      var gate = stepGate(state, index + 1);
      // 第五步的未完成原因寫在步驟標題下方，頁尾不重複列出。能否前往下一步照 stepGate 判定，和其他步驟相同。
      // 資料驗證執行過但不能繼續時，缺少的項目是一句完整的原因，照原句寫，不加「需先完成：」。
      statusHtml = gate.ok || steps[index].id === 'filter'
        ? ''
        : '<p class="step-footer__hint">' + esc(stepGateMissingText([gate])) + '</p>';
      nextBtn = '<button type="button" class="btn" data-action="step-next"' + (gate.ok ? '' : ' disabled') +
        '>下一步：' + nextLabel + '</button>';
    }

    var prevBtn = index === 0
      ? ''
      : '<button type="button" class="btn btn--ghost" data-action="step-prev">上一步：' +
        steps[index - 1].label + '</button>';

    return (
      '<footer class="step-footer">' +
        statusHtml +
        '<div class="step-footer__nav">' + prevBtn + nextBtn + '</div>' +
      '</footer>'
    );
  }

  // 使用者正在編輯，畫面上另有儲存、確認或匯入這類主要按鈕時，「下一步」改成次要樣式。這裡只換「下一步」的外觀，不重畫頁尾，所以焦點和前往下一步的條件都不變。
  function setStepEditing(container, editing) {
    var next = container.querySelector('[data-action="step-next"]');
    if (next) { next.className = editing ? 'btn btn--ghost' : 'btn'; }
  }

  function bindStepFooter(container) {
    var prev = container.querySelector('[data-action="step-prev"]');
    if (prev) {
      prev.addEventListener('click', function () {
        gotoStep(Store.getState().currentStepIndex - 1);
      });
    }

    var next = container.querySelector('[data-action="step-next"]');
    if (next) {
      next.addEventListener('click', function () {
        gotoStep(Store.getState().currentStepIndex + 1);
      });
    }

  }

  /* ---- 共用 helper：案件內報告產物 --------------------------------------- */

  function sameScalarArray(left, right) {
    if (!Array.isArray(left) || !Array.isArray(right) || left.length !== right.length) { return false; }
    for (var i = 0; i < left.length; i++) {
      if (left[i] !== right[i]) { return false; }
    }
    return true;
  }

  // 只核對契約裡的 sourceRef，報告是不是目前的版本仍以後端回傳的 stale 為準。
  function reportMatches(report, kind, expectedRefs) {
    if (!report || report.stale || report.kind !== kind) { return false; }
    var source = report.sourceRef || {};
    return Object.keys(expectedRefs || {}).every(function (key) {
      var expected = expectedRefs[key];
      if (Array.isArray(expected)) { return sameScalarArray(source[key], expected); }
      return source[key] === expected;
    });
  }

  function findCurrentReport(state, kind, expectedRefs) {
    return (state.reports || []).filter(function (report) {
      return reportMatches(report, kind, expectedRefs);
    }).sort(function (left, right) {
      return new Date(right.generatedUtc).getTime() - new Date(left.generatedUtc).getTime();
    })[0] || null;
  }

  function currentReports(state, kinds, expectedRefs) {
    return (kinds || []).map(function (kind) {
      return findCurrentReport(state, kind, expectedRefs);
    }).filter(Boolean);
  }

  function reportHistory(state, kind) {
    // 索引由舊到新追加。產生時間相同時，較晚追加的版本仍排在上面。
    return (state.reports || []).map(function (report, index) {
      return { report: report, index: index };
    }).filter(function (item) { return item.report && item.report.kind === kind; })
      .sort(function (left, right) {
        var leftTime = new Date(left.report.generatedUtc).getTime() || 0;
        var rightTime = new Date(right.report.generatedUtc).getTime() || 0;
        return rightTime - leftTime || right.index - left.index;
      }).map(function (item) { return item.report; });
  }

  // 報告清單與流程總覽共用的檔案大小格式：1 MB 是 1,000,000 bytes，固定寫兩位小數。
  function fileSizeMbText(value) {
    var bytes = Number(value);
    return value == null || !isFinite(bytes) || bytes < 0 ? '大小未知'
      : (bytes / 1000000).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + ' MB';
  }

  // options.motion 是這份清單在同一步裡的名稱：app.js 的 JetMotion 用它讓新產生的報告長出來、換掉的收起來。
  function reportListHtml(reports, emptyText, options) {
    var list = reports || [];
    var motion = options && options.motion ? String(options.motion) : '';
    if (list.length === 0) {
      return '<p class="report-list__empty"' + (motion ? ' data-motion-key="' + esc('reports-empty-' + motion) + '"' : '') + '>' +
        esc(emptyText || '尚未產生報告') + '</p>';
    }

    return '<div class="report-list"' + (motion ? ' data-motion-list="' + esc('reports-' + motion) + '"' : '') + '>' + list.map(function (report) {
      var generated = new Date(report.generatedUtc);
      var generatedText = !report.generatedUtc || isNaN(generated.getTime())
        ? '時間未知'
        : generated.toLocaleString('zh-Hant', { hour12: false });
      var bytesText = fileSizeMbText(report.bytes);
      // 檔案狀態只是提醒：使用者在 JET 之外修改或刪除檔案都不會阻擋操作，重新匯出即可。
      var fileStateText = report.fileState === 'modifiedOutside'
        ? '已在 JET 之外修改'
        : (report.fileState === 'missing' ? '檔案不存在，請重新匯出' : '');
      return (
        '<div class="report-item" data-report-id="' + esc(report.reportId) + '"' +
          (motion ? ' data-motion-key="' + esc('report-' + motion + '-' + report.reportId) + '"' : '') + '>' +
          '<span class="report-item__copy">' +
            '<span class="report-item__label">' + esc(reportLabel(report.kind)) + '</span>' +
            '<span class="report-item__name">' + esc(report.fileName || '未命名報告') + '</span>' +
            '<span class="report-item__meta">建立時間：' + esc(generatedText) + '　' + esc(bytesText) +
              (fileStateText ? '，<span class="report-item__state">' + esc(fileStateText) + '</span>' : '') +
                (options && options.history && report.stale
                  ? '，<span class="report-item__validity">先前資料或條件的版本</span>' : '') +
              '</span>' +
              (report.catalogWarning ? '<span class="report-item__meta" role="status">' +
                esc(report.catalogWarning) + '</span>' : '') +
          '</span>' +
          (options && options.reveal
            ? '<button type="button" class="btn btn--ghost btn--tiny" data-open-report="' +
              esc(report.reportId) + '"' + (report.fileState === 'missing' ? ' disabled' : '') +
              '>開啟資料夾</button>' : '') +
        '</div>'
      );
    }).join('') + '</div>';
  }

  function reportLabel(kind) {
    return {
      validationReport: '資料驗證報告',
      infReport: '資料可靠性抽樣清單',
      prescreenReport: '預篩選報告',
      criteriaSelectionReport: '條件篩選報告',
      workingPaper: '工作底稿'
    }[kind] || '報告';
  }

  function bindReports(container) {
    container.querySelectorAll('[data-open-report]').forEach(function (button) {
      button.addEventListener('click', function () {
        var reportId = button.getAttribute('data-open-report');
        run('開啟資料夾', function () {
          return global.JetApi.hostOpenFolder({ reportId: reportId });
        });
      });
    });
  }

  function reportFolderButtonHtml(reports) {
    var report = (reports || []).find(function (item) { return item.fileState !== 'missing'; });
    return report ? '<button type="button" class="btn btn--ghost" data-open-report="' +
      esc(report.reportId) + '">開啟資料夾</button>' : '';
  }

  /* ---- 共用 helper：預覽表格與篩選規則預設值 --------------------------------- */

  // 把預篩選命中的分錄轉成 <table class="preview-table"> 的完整標記，呼叫端自行包 <div class="preview-table__wrap">。
  // 欄位順序：傳票號碼、項次、總帳日期、科目（代碼與名稱）、摘要、金額、借貸別。已配對的欄寫配對後的名稱，
  // 科目把編號與名稱放在同一格，沒有單一的配對後名稱，所以用固定欄名。借貸別的格子寫借或貸，
  // 報告上的名稱是金額欄的名稱，所以表頭和其他結果表與資料預覽一樣用欄位配對的名稱。
  // 表頭可以點選排序，鍵名對齊 query.prescreenPage 回傳的資料列。
  function previewTableHtml(previewRows) {
    var head = sortableHeadCellsHtml('query.prescreenPage', [
      { key: 'voucherNumber', label: glFieldReportName('voucherNumber') }, { key: 'lineItem', label: glFieldReportName('lineItem') },
      { key: 'glDate', label: glFieldReportName('glDate') }, { key: 'accountNumber', label: '科目' },
      { key: 'description', label: glFieldReportName('description') }, { key: 'amount', label: glFieldReportName('amount') },
      { key: 'drCr', label: glFieldLabel('drCr') }]);
    var rows = (previewRows || []).map(function (r) {
      return (
        '<tr>' +
          '<td>' + esc(r.voucherNumber) + '</td>' +
          '<td>' + esc(r.lineItem || '—') + '</td>' +
          '<td>' + esc(r.glDate) + '</td>' +
          '<td>' + esc(r.accountNumber) + ' ' + esc(r.accountName || '') + '</td>' +
          '<td>' + esc(r.description || '') + '</td>' +
          '<td class="preview-table__amount">' + money(r.amount) + '</td>' +
          '<td>' + (r.drCr === 'DEBIT' ? '借' : '貸') + '</td>' +
        '</tr>'
      );
    }).join('');

    return (
      '<table class="preview-table">' +
        '<thead><tr>' + head + '</tr></thead>' +
        '<tbody>' + rows + '</tbody>' +
      '</table>'
    );
  }

  // 建立一條篩選規則的預設值物件。這是純資料，不依賴 Store 或 Ui。
  // 供 filter-step 的「快速加入」與型別切換，以及 validate-step 的預篩選預覽 scenario builder 共用。
  function newFilterCondition(type) {
    if (type === 'group' || type === 'voucher') {
      var compound = { type: type, join: 'AND', conditions: [] };
      if (type === 'voucher') { compound.quantifier = 'any'; }
      return compound;
    }
    if (type === 'entityFrequency') {
      return { type: type, field: 'accountNumber', countUnit: 'entries', countOperator: 'equals', countFrom: '1', countTo: '' };
    }
    if (type === 'fieldValue') { return { type: type, join: 'AND', field: 'glDate', operator: 'in', values: [], includeBlank: false }; }
    if (type === 'drCrOnly') { return { type: type, join: 'AND', drCr: 'debit' }; }
    if (type === 'accountSide') { return { type: type, join: 'AND', categoryMode: 'is', categoryIds: ['builtin.cash'], categorySelection: 'subtree' }; }
    return {
      join: 'AND',
      type: type,
      prescreenKey: 'suspiciousKeywords',
      drCr: 'debit',
      isManual: 'true',
      // pairMode 能用的值依型別而不同：accountPair 是 exact、debitAnchor、creditAnchor，
      // specialAccountCategoryPair 是 drAndCr、drNotCr、notDrCr。切換型別時，filter-step 的 type-change handler
      // 會經過這裡重建條件，所以每種型別都取自己那組模式的預設值，不會留下另一種型別的 pairMode。
      pairMode: type === 'specialAccountCategoryPair' ? 'drAndCr' : 'exact',
      categorySelection: ['accountPair', 'specialAccountCategoryPair'].indexOf(type) >= 0 ? 'subtree' : undefined,
      // 借貸組合的兩側一律用科目分類的分類身分陣列記錄，兩側都可以多選。
      // 條件只帶這兩個陣列，沒有另外的單選分類欄位。
      debitCategoryIds: ['builtin.receivables'],
      creditCategoryIds: ['builtin.revenue'],
      windowDays: ''
    };
  }

  /* ---- 共用：依後端回應建立表格列 ------------------------------------------ */

  // 分頁與等待狀態由 bindPagedTable 處理，這個函式只建立資料列，不計算結果。
  // columns：每欄提供一個把資料列轉成儲存格文字的函式，或用 { cell: fn, className } 另外指定 td 的 class。
  // 欄序與顯示方式由呼叫端決定，內容一律經過 esc 才插入。前端不做業務上的轉換，顯示的內容由後端決定。
  function appendRowsToTbody(tbody, rows, columns) {
    if (!tbody) { return; }
    var html = (rows || []).map(function (row) {
      return '<tr>' + columns.map(function (col) {
        var fn = typeof col === 'function' ? col : col.cell;
        var cls = (col && col.className) ? ' class="' + col.className + '"' : '';
        return '<td' + cls + '>' + esc(fn(row)) + '</td>';
      }).join('') + '</tr>';
    }).join('');
    tbody.insertAdjacentHTML('beforeend', html);
  }

  /* ---- 共用面板片段 ---------------------------------------------------------- */

  function noProjectPanel(title) {
    return (
      '<div class="panel">' +
        '<h2 class="panel__title">' + title + '</h2>' +
        '<p class="panel__hint">尚未開啟案件</p>' +
        '<div class="panel__actions">' +
          '<button type="button" class="btn" data-action="back-picker">回首頁</button>' +
        '</div>' +
      '</div>'
    );
  }

  function bindNoProjectPanel(container) {
    container.querySelector('[data-action="back-picker"]').addEventListener('click', goBackToPicker);
  }

  global.JetUi = {
    // 契約鏡像常數
    GL_FIELDS: GL_FIELDS,
    TB_FIELDS: TB_FIELDS,
    GL_MODES: GL_MODES,
    TB_MODES: TB_MODES,
    FILTER_RULE_TYPES: FILTER_RULE_TYPES,
    FILTER_COMMON_PRESETS: FILTER_COMMON_PRESETS,
    fieldValueOptions: fieldValueOptions,
    FILTER_COMMON_ATOM_LABELS: FILTER_COMMON_ATOM_LABELS,
    FILTER_COMMON_CONDITIONS: FILTER_COMMON_CONDITIONS,
    PRESCREEN_RULES: PRESCREEN_RULES,
    prescreenConditionDescription: prescreenConditionDescription,
    prescreenConditionHint: prescreenConditionHint,
    prescreenConditionLabel: prescreenConditionLabel,
    trailingZeroDigits: trailingZeroDigits,
    PRESCREEN_POSITIONING_COPY: PRESCREEN_POSITIONING_COPY,
    fileSizeMbText: fileSizeMbText,
    prescreenPositioningCopy: prescreenPositioningCopy,
    ACCOUNT_PAIR_MODE_OPTIONS: ACCOUNT_PAIR_MODE_OPTIONS,
    SPECIAL_PAIR_MODE_OPTIONS: SPECIAL_PAIR_MODE_OPTIONS,
    ACCOUNT_SIDE_MODE_OPTIONS: ACCOUNT_SIDE_MODE_OPTIONS,
    ACCOUNT_COMBINATION_OPTIONS: ACCOUNT_COMBINATION_OPTIONS,
    FIELD_SHORTCUT_GROUPS: FIELD_SHORTCUT_GROUPS,
    FILTER_CATEGORY_LIST_SEPARATOR: FILTER_CATEGORY_LIST_SEPARATOR,
    FILTER_MAX_SAVED_SCENARIOS: FILTER_MAX_SAVED_SCENARIOS,
    FILTER_MAX_SCENARIO_NAME_LENGTH: FILTER_MAX_SCENARIO_NAME_LENGTH,
    FILTER_TEXT_FIELDS: FILTER_TEXT_FIELDS,
    FILTER_DATE_FIELDS: FILTER_DATE_FIELDS,
    GL_APPROVAL_DATE_MODES: GL_APPROVAL_DATE_MODES,
    RDE_VALUE_TYPES: RDE_VALUE_TYPES,
    RDE_MAX_LABEL_LENGTH: RDE_MAX_LABEL_LENGTH,
    MANUAL_AUTO_DEFAULTS: MANUAL_AUTO_DEFAULTS,
    VALUE_PROFILE_LIMIT: VALUE_PROFILE_LIMIT,
    VALUE_PROFILE_MAX_VALUES: VALUE_PROFILE_MAX_VALUES,
    SEARCH_TEXT_MAX_LENGTH: SEARCH_TEXT_MAX_LENGTH,
    PRESCREEN_DEFAULTS: PRESCREEN_DEFAULTS,
    RESULT_PREVIEW_PAGE_SIZE: RESULT_PREVIEW_PAGE_SIZE,
    TABLE_PAGE_SIZE: TABLE_PAGE_SIZE,
    pageControlsHtml: pageControlsHtml,
    REPORT_HISTORY_PAGE_SIZE: REPORT_HISTORY_PAGE_SIZE,
    TYPED_SET_MAX_VALUES: TYPED_SET_MAX_VALUES,
    TAIL_DIGITS_MAX: TAIL_DIGITS_MAX,
    ACCOUNT_CATEGORY_ROLES: ACCOUNT_CATEGORY_ROLES,
    ACCOUNT_CATEGORY_BUILT_INS: ACCOUNT_CATEGORY_BUILT_INS,
    CATEGORY_MAX_LABEL_LENGTH: CATEGORY_MAX_LABEL_LENGTH,
    accountCategories: accountCategories,
    accountCategoryLabel: accountCategoryLabel,
    committedRdeFields: committedRdeFields,
    rdeFieldLabel: rdeFieldLabel,
    rdeFieldOptionLabel: rdeFieldOptionLabel,
    dynamicColumnCells: dynamicColumnCells,
    dynamicColumnHeadHtml: dynamicColumnHeadHtml,
    sortableHeadCellsHtml: sortableHeadCellsHtml,
    pageSearchHtml: pageSearchHtml,
    bindPagedTable: bindPagedTable,
    bindWidthDrag: bindWidthDrag,
    bindColumnResize: bindColumnResize,
    applyColumnWidths: applyColumnWidths,
    // DOM 與執行輔助
    $: $,
    setText: setText,
    esc: esc,
    writeClipboardText: writeClipboardText,
    findLive: findLive,
    dateInputHtml: dateInputHtml,
    loadFailureHtml: loadFailureHtml,
    loadInterruptionHtml: loadInterruptionHtml,
    searchBoxHtml: searchBoxHtml,
    bindSearchBox: bindSearchBox,
    queuedSearchHint: queuedSearchHint,
    money: money,
    moneyDifference: moneyDifference,
    formatDateTime: formatDateTime,
    countText: countText,
    formatElapsed: formatElapsed,
    elapsedPhrase: elapsedPhrase,
    progressInMessage: progressInMessage,
    createLatestResponseGuard: createLatestResponseGuard,
    run: run,
    isCancelledOrInProgress: isCancelledOrInProgress,
    readInterruptionText: readInterruptionText,
    errorText: errorText,
    UNEXPECTED_ERROR_MESSAGE: UNEXPECTED_ERROR_MESSAGE,
    downstreamResetNoticeHtml: downstreamResetNoticeHtml,
    runBackground: runBackground,
    isStartingBackgroundRead: isStartingBackgroundRead,
    isRequired: isRequired,
    glFieldLabel: glFieldLabel,
    glFieldReportName: glFieldReportName,
    tbFieldReportName: tbFieldReportName,
    availableGlFields: availableGlFields,
    neverBlankGlField: neverBlankGlField,
    glFieldAvailable: glFieldAvailable,
    ruleRequirementNote: ruleRequirementNote,
    rulePrerequisiteMet: rulePrerequisiteMet,
    rulePrerequisiteReason: rulePrerequisiteReason,
    GL_FIELD_UNMAPPED: GL_FIELD_UNMAPPED,
    GL_FIELD_NEXT_STEP: GL_FIELD_NEXT_STEP,
    glFieldReadback: glFieldReadback,
    missingConditionFieldName: missingConditionFieldName,
    RETIRED_CONDITION_LABEL: RETIRED_CONDITION_LABEL,
    CORRUPT_CONDITION_NOTE: CORRUPT_CONDITION_NOTE,
    // 註冊表
    registerStep: registerStep,
    registerWorkflowReset: registerWorkflowReset,
    renderStep: renderStep,
    // 流程
    stepGate: stepGate,
    completenessEligibility: completenessEligibility,
    isStepReachable: isStepReachable,
    lockedStepTip: lockedStepTip,
    stepGateMissingText: stepGateMissingText,
    // 作業還在進行時關閉視窗，視窗程式呼叫這個函式，提示和「退出」「回首頁」相同。
    showBusyDepartureGuidance: showBusyDepartureGuidance,
    stepPresentation: stepPresentation,
    stepComplete: stepComplete,
    stepCompletionMissing: stepCompletionMissing,
    FILTER_RESULT_UNAVAILABLE: FILTER_RESULT_UNAVAILABLE,
    filterScenarioMissing: filterScenarioMissing,
    unusableFilterScenarioReason: unusableFilterScenarioReason,
    currentFilterResultRef: currentFilterResultRef,
    currentWorkingPaperReport: currentWorkingPaperReport,
    doneStepCount: doneStepCount,
    gotoStep: gotoStep,
    exitApp: exitApp,
    backToPickerFromHeader: backToPickerFromHeader,
    pendingAccountCategoryCount: pendingAccountCategoryCount,
    confirmPendingAccountCategories: confirmPendingAccountCategories,
    confirmUnsaved: confirmUnsaved,
    disclosureAttributes: disclosureAttributes,
    GENERATED_RATIONALE_PREFIXES: GENERATED_RATIONALE_PREFIXES,
    isGeneratedRationale: isGeneratedRationale,
    scenarioRationaleText: scenarioRationaleText,
    tabAttributes: tabAttributes,
    selectTab: selectTab,
    bindTabs: bindTabs,
    bindMenus: bindMenus,
    closeMenus: closeMenus,
    loadProjects: loadProjects,
    invalidateProjectListRequests: invalidateProjectListRequests,
    goBackToPicker: goBackToPicker,
    openProject: openProject,
    openCreatedProject: openCreatedProject,
    applyLoadedProject: applyLoadedProject,
    // 面板片段
    stepFooterHtml: stepFooterHtml,
    bindStepFooter: bindStepFooter,
    setStepEditing: setStepEditing,
    noProjectPanel: noProjectPanel,
    bindNoProjectPanel: bindNoProjectPanel,
    // 共用 helper
    previewTableHtml: previewTableHtml,
    newFilterCondition: newFilterCondition,
    FEATURES: FEATURES,
    categoryTree: categoryTree,
    categorySelectionCategories: categorySelectionCategories,
    categoryHierarchyInUse: categoryHierarchyInUse,
    categorySelectionMatters: categorySelectionMatters,
    categoryPickerHtml: categoryPickerHtml,
    categoryTreeHtml: categoryTreeHtml,
    bindCategoryPicker: bindCategoryPicker,
    reportMatches: reportMatches,
    findCurrentReport: findCurrentReport,
    currentReports: currentReports,
    reportHistory: reportHistory,
    reportListHtml: reportListHtml,
    filterScenarioProblemsHtml: filterScenarioProblemsHtml,
    bindReports: bindReports,
    reportFolderButtonHtml: reportFolderButtonHtml,
    appendRowsToTbody: appendRowsToTbody
  };
})(window);
