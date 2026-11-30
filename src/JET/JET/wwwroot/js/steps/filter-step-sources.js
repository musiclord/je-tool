/*
  第五步：進階條件篩選的條件來源。
  這個檔案負責常用篩選條件的卡片、「預篩選」分頁、欄位條件分頁的欄位與常用查法，以及右側的情境範例，
  把條件加進作用中的條件組，並自動產生情境名稱與動機。
  規則目錄與條件能不能用，都讀後端給的表，前端不另外算一套。
  第五步分成五個檔案，說明見 filter-step.js 開頭；各檔把自己的函式掛在 JetUi.FilterStep，其他檔案透過它呼叫。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;
  // 第五步五個檔案共用的函式與檢視狀態；各檔在結尾把自己的函式掛上去。
  var FilterStep = Ui.FilterStep = Ui.FilterStep || {};
  // 其他檔案定義的函式：呼叫時才去 FilterStep 取，所以和載入順序無關。
  function forward(name) { return function () { return FilterStep[name].apply(null, arguments); }; }
  var keepMotionKey = forward('keepMotionKey');
  var revealAddedRule = forward('revealAddedRule');
  var requirementNote = forward('requirementNote');
  var ownRequirementNote = forward('ownRequirementNote');
  var announceRemoval = forward('announceRemoval');
  var fillSmoothly = forward('fillSmoothly');
  var groupCombinator = forward('groupCombinator');
  var readBackExpressionHtml = forward('readBackExpressionHtml');
  var readBackPlainText = forward('readBackPlainText');
  var guardDraftReplacement = forward('guardDraftReplacement');
  var ruleSummaryLabel = forward('ruleSummaryLabel');
  var draftRuleProblems = forward('draftRuleProblems');
  var ruleValueControl = forward('ruleValueControl');
  // 其他檔案定義的常數：只讀，定義它的檔案先載入。
  var EMPTY_FIRST_GROUP = FilterStep.EMPTY_FIRST_GROUP;

  // 樣態選單裡常用篩選條件專用的型別；前置條件不足的不列出，已選的條件不能用時原因寫在卡片上（見 ruleSubjectHtml）。
  function isPatternMenuCommonType(type) {
    return Ui.FILTER_RULE_TYPES.some(function (t) { return t.value === type && t.group === 'common'; });
  }

  function availableCommonTypes() {
    return Ui.FILTER_RULE_TYPES.filter(function (t) { return isPatternMenuCommonType(t.value) && !requirementNote([{ type: t.value }]); });
  }

  // 下拉選單裡停用的欄位寫在選項後面的說明，和欄位按鈕下方那句同一個意思。
  var UNMAPPED_OPTION_SUFFIX = '（' + Ui.GL_FIELD_UNMAPPED + Ui.GL_FIELD_NEXT_STEP + '）';

  function availablePrescreenKeys() {
    return Ui.PRESCREEN_RULES.filter(function (o) {
      return !prescreenRequirementNote(o.value);
    });
  }

  var RETIRED_TYPE_NOTE = '此條件的類型已停用，請刪除此條件';

  // 回傳預篩選條件還缺什麼前置條件；鍵已停用時回傳和後端相同的那一句。
  function prescreenRequirementNote(key) {
    var known = Ui.PRESCREEN_RULES.some(function (item) { return item.value === key; });
    return known ? requirementNote([{ type: 'prescreen', prescreenKey: key }]) : RETIRED_TYPE_NOTE;
  }

  /* ============================================================================
     常用篩選條件的卡片和草稿條件之間的對應，集中在下面幾個函式處理，其他程式只呼叫它們。
     一張卡對應一份「rule 規格」陣列（commonRuleSpecs）。加入卡片時，把這些規格做成真正的 rule，
     在每條 rule 上打一個固定的身分標記（__commonCard，值是卡片代號）再放進草稿；判斷卡片是否已選時，
     看草稿裡有沒有帶這張卡標記的 rule；移除卡片時，把所有帶這張卡標記的 rule 挑掉。
     這裡用標記判斷，不用 type 加上 field、mode 或 prescreenKey 組成的結構簽章去猜「這條 rule 是不是這張卡帶進來的」。
     用簽章猜的話，卡片的簽章會和使用者自訂的同型別條件重疊，例如手動加入的同型別關鍵字條件會讓特定摘要卡被當成已選；
     移除時只刪第一條同簽章的 rule，也可能刪到使用者自己加的條件。自訂條件不帶標記，就不會被當成卡片帶入的條件。
     __commonCard 只給畫面使用，鍵名以雙底線開頭，表示它是內部用途、不屬於送往後端的格式，絕不可以送進後端。
     所有送出的地方一律經過 toWireScenario() 深拷貝並遞迴剝除；有卡片標記或已存 source:'common' 時，
     另外在根層送 source:'common'，groups 裡每條 rule 都不含只給畫面用的鍵。
     ============================================================================ */

  // rule 的身分標記鍵，標示這條 rule 是哪張卡帶進來的，值是卡片代號（FILTER_COMMON_CONDITIONS 的 key）。
  // 它只給畫面使用，絕不送到後端，由 toWireScenario 剝除；定義成常數，讓打標記、偵測與剝除三處共用同一個鍵名。
  var COMMON_CARD_KEY = '__commonCard';

  // 案件檔記錄「條件來自常用篩選條件」的來源代碼（wire scenario.source），和後端 FilterScenarioSources.Common 的值相同。
  var COMMON_SOURCE = 'common';

  // 判斷草稿目前是否還有卡片的身分標記。來源代碼與自動動機只看這個即時狀態，
  // 所以最後一張卡的條件被移除或改成別的型別後，根層不會留下過期的 source。
  function hasCommonMarker(scenario) {
    return (scenario.groups || []).some(function (group) {
      return (group.conditions || []).some(function (rule) { return !!rule[COMMON_CARD_KEY]; });
    });
  }

  // 送往後端的 source 只在這裡推導。草稿看有沒有卡片標記；project.load 讀回的已存情境摘要已經沒有標記，所以沿用存下的 source。
  // 來源代碼不是 common 的情境，一律當成使用者自訂的情境（見 filter-step-saved 的 editScenario）。
  function scenarioSource(scenario) {
    return hasCommonMarker(scenario) || (scenario.source === COMMON_SOURCE && !scenario.__restoredOrigins) ? COMMON_SOURCE : null;
  }

  // 一張卡會建立的「rule 規格」陣列。規格是純資料，type 必填，其他鍵用來覆寫預設值：
  //   kind:'spec' 直接用卡片自己的 overrides 當成單一規格。
  //   kind:'type' 建立單一規格 { type: ref }，之後用 newFilterCondition(ref) 做成 rule。
  //   kind:'preset' 沿用 FILTER_COMMON_PRESETS 裡那一項的 overrides 當成單一規格。
  function commonRuleSpecs(item) {
    if (item.kind === 'spec') { return [item.overrides]; }
    if (item.kind === 'preset') {
      var preset = Ui.FILTER_COMMON_PRESETS.filter(function (p) { return p.key === item.ref; })[0];
      return preset ? [preset.overrides] : [];
    }
    return item.ref ? [{ type: item.ref }] : [];
  }

  // 把一條規格做成真正的 rule，並打上這張卡的身分標記：以 newFilterCondition(type) 為底，套上規格的覆寫鍵
  // （例如 field、mode、prescreenKey、join、conditions），最後把 __commonCard 設成卡片代號。這個標記只給畫面用，送出前會剝除。
  // 規格先整份深拷貝，因為特定摘要的關鍵字清單這類陣列，多次加入時不可以共用同一份。
  function materializeRule(spec, cardKey) {
    var copy = JSON.parse(JSON.stringify(spec));
    var rule = Ui.newFilterCondition(copy.type);
    Object.keys(copy).forEach(function (k) { rule[k] = copy[k]; });
    rule[COMMON_CARD_KEY] = cardKey;
    return rule;
  }

  // 判斷卡片是否已選：看草稿裡有沒有帶這張卡標記的 rule。這裡只比對身分標記，不用結構簽章去猜，
  // 使用者自訂的同型別條件沒有標記，所以一定不會被誤判為已選。規格是空的代表卡片已停用，也不算已選。
  function isCommonSelected(draft, item) {
    if (commonRuleSpecs(item).length === 0) { return false; }
    return draft.groups.some(function (g) {
      return g.conditions.some(function (r) { return r[COMMON_CARD_KEY] === item.key; });
    });
  }

  // 以組為單位判斷卡片是否「已選」：只看作用中的組有沒有這張卡。這樣同一張卡的條件可以分別放在不同組，
  // 在作用中的組切換卡片時也只動那一組，不會誤刪其他組裡同一張卡的條件。
  function isCommonSelectedActive(draft, item) {
    if (commonRuleSpecs(item).length === 0) { return false; }
    var active = activeEditableGroup(draft);
    return !!active && active.conditions.some(function (r) { return r[COMMON_CARD_KEY] === item.key; });
  }

  // 判斷卡片是否用在作用中以外的條件組；用在別組時，名稱下一行寫「也在其他組」。
  function isCommonUsedElsewhere(draft, item) {
    var active = activeEditableGroup(draft);
    return draft.groups.some(function (g) {
      return g !== active && g.conditions.some(function (r) { return r[COMMON_CARD_KEY] === item.key; });
    });
  }

  // 卡片在畫面上的狀態，給 commonCardsHtml 使用：
  //   'selected'  表示在作用中的組，鍵往下凹、寫「已加入」。
  //   'elsewhere' 表示只在其他組，名稱下一行寫「也在其他組」。
  //   'none'      表示還沒加入。
  function commonCardState(draft, item) {
    if (isCommonSelectedActive(draft, item)) { return 'selected'; }
    if (isCommonUsedElsewhere(draft, item)) { return 'elsewhere'; }
    return 'none';
  }

  // 加入卡片：把這張卡的規格做成帶標記的 rule 放進草稿，直接修改傳入的 draft。
  // 每張卡都加到作用中的群組（activeEditableGroup）；沒有條件組時新建一組，組內連接預設 AND，並設為作用中。
  // 新規則的 join 取這個群組現有的連接方式，讓組內保持一致。
  function addCommonToDraft(draft, item) {
    var specs = commonRuleSpecs(item);
    if (specs.length === 0) { return; }

    var target = activeEditableGroup(draft);
    if (!target) {
      target = { join: 'AND', matchScope: 'row', conditions: [] };
      if (draft.groups.length === 0) { keepMotionKey(EMPTY_FIRST_GROUP, target); }
      draft.groups.push(target);
      setActiveGroup(draft, target);
    }
    var combinator = target.conditions.length ? groupCombinator(target) : 'AND';
    specs.forEach(function (spec) {
      var r = materializeRule(spec, item.key);
      r.join = combinator;
      target.conditions.push(r);
    });
  }

  // 取消卡片：只從作用中的組移除這張卡的 rule，其他組裡同一張卡的條件不動。作用中的組變空也不丟掉，
  // 因為使用者正在編輯它；空組要到 toWireScenario 送出時才略過。這裡只刪帶這張卡標記的 rule，
  // 使用者手動加入的同型別條件沒有標記，一定不會被刪到。
  function removeCommonFromActiveGroup(draft, item) {
    var active = activeEditableGroup(draft);
    if (!active) { return; }
    announceRemoval(active.conditions.filter(function (r) { return r[COMMON_CARD_KEY] === item.key; }));
    active.conditions = active.conditions.filter(function (r) { return r[COMMON_CARD_KEY] !== item.key; });
  }

  // 作用中（active）群組用只給畫面用的標記 __active，表示上方面板新增的條件要放進哪一組。任何時候最多只有一個
  // 群組帶 __active；toWireScenario 會把 group 重建成 {join, matchScope, conditions}，所以這個鍵不會送出去。
  // 取得作用中的條件組：優先找帶有 __active 的組，沒有就退回最後一組，都沒有時回傳 null。
  function activeEditableGroup(draft) {
    var groups = draft.groups || [];
    var active = null;
    groups.forEach(function (g) { if (g.__active) { active = g; } });
    if (active) { return active; }
    return groups.length ? groups[groups.length - 1] : null;
  }

  // 設定作用中的組：先清掉所有 __active，再標記目標；傳 null 時只清掉標記。
  function setActiveGroup(draft, group) {
    (draft.groups || []).forEach(function (g) { if (g.__active) { delete g.__active; } });
    if (group) { group.__active = true; }
  }

  // 條件上的身分標記對應的卡片；不是卡片帶入的條件回傳 undefined。
  function cardOfRule(rule) {
    var key = rule && rule[COMMON_CARD_KEY];
    return key ? Ui.FILTER_COMMON_CONDITIONS.filter(function (item) { return item.key === key; })[0] : undefined;
  }

  // 有卡片時的動機只列評估說明：依卡片順序每張一行，沒有評估說明的卡片寫卡片名稱。
  // 另有自訂條件時，每條自訂條件多一行「自訂：」加上畫面讀回的條件說明。
  function commonScenarioRationale(draft) {
    var lines = Ui.FILTER_COMMON_CONDITIONS
      .filter(function (item) { return isCommonSelected(draft, item); })
      .map(function (item) { return item.defaultRationale || item.label; });
    draft.groups.forEach(function (g) {
      g.conditions.forEach(function (r) { if (!r[COMMON_CARD_KEY]) { lines.push('自訂：' + ruleSummaryLabel(r, 0)); } });
    });
    return lines.join('\n');
  }

  // 判斷卡片帶入的條件是否還是那張卡：比對卡片規格裡決定條件種類的鍵，也就是型別、預篩選鍵、欄位與比較方式；
  // 規格是子條件組時，再逐條比對子條件的種類。天數、清單、尾數這些使用者要填的值不列入比對。
  // 固定資產與費用的兩種借貸組合型別都算同一張卡。
  var COMMON_PAIR_TYPES = ['specialAccountCategoryPair', 'accountPair'];

  function sameCommonRuleKind(rule, spec) {
    if (!rule) { return false; }
    var types = COMMON_PAIR_TYPES.indexOf(spec.type) >= 0 ? COMMON_PAIR_TYPES : [spec.type];
    if (types.indexOf(rule.type) < 0) { return false; }
    if (spec.prescreenKey && rule.prescreenKey !== spec.prescreenKey) { return false; }
    if (spec.field && rule.field !== spec.field) { return false; }
    if (spec.operator && rule.operator !== spec.operator) { return false; }
    if (Array.isArray(spec.conditions)) {
      var children = rule.conditions || [];
      return children.length === spec.conditions.length &&
        spec.conditions.every(function (child, i) { return sameCommonRuleKind(children[i], child); });
    }
    return true;
  }

  // 卡片認得的條件種類：卡片的規格，加上 FILTER_COMMON_PRESETS 的 legacyOverrides 列出的寫法；
  // 已儲存情境用這些寫法時也認得是這張卡，重新按卡片時加入的是卡片的規格。
  function commonRuleKinds(card) {
    var specs = commonRuleSpecs(card).slice(0, 1);
    if (!specs.length || card.kind !== 'preset') { return specs; }
    var preset = Ui.FILTER_COMMON_PRESETS.filter(function (p) { return p.key === card.ref; })[0];
    return specs.concat(preset && preset.legacyOverrides || []);
  }

  // 條件在列內改成別的條件後，就不再算原本的卡片：卡片取消勾選，名稱、動機與命名來源跟著改。
  function reconcileCommonIdentity(draft) {
    var stripped = false;
    (draft.groups || []).forEach(function (group) {
      group.conditions.forEach(function (rule) {
        if (!rule[COMMON_CARD_KEY]) { return; }
        var card = cardOfRule(rule);
        var kinds = card ? commonRuleKinds(card) : [];
        if (!kinds.some(function (spec) { return sameCommonRuleKind(rule, spec); })) { delete rule[COMMON_CARD_KEY]; stripped = true; }
      });
    });
    return stripped;
  }

  // 自動名稱遇到已儲存的同名情境時附上數字，避免儲存時被名稱不可重複擋下。編輯中的情境不和自己比。
  function uniqueAutomaticName(draft, name) {
    if (!name) { return name; }
    var editing = draft.__editingSavedRef === Store.getState().filter.savedScenarios ? draft.__editingIndex : null;
    var existing = Store.getState().filter.savedScenarios.filter(function (_, i) { return i !== editing; })
      .map(function (scenario) { return String(scenario.name || '').trim().toUpperCase(); });
    var candidate = name;
    for (var suffix = 2; existing.indexOf(candidate.trim().toUpperCase()) >= 0; suffix++) {
      candidate = Array.from(name).slice(0, 60).join('') + ' ' + suffix;
    }
    return candidate;
  }

  // 範例帶入的名稱與動機在條件增減後改回自動；只填值或改值時保留，手改過的欄位不受影響。
  function releaseTemplateMetadata(draft) {
    if (draft.__templateName) { draft.__templateName = false; draft.__nameDirty = false; }
    if (draft.__templateRationale) { draft.__templateRationale = false; draft.__rationaleDirty = false; }
  }

  // 草稿條件改變後，都在這裡重新整理命名：先確認卡片帶入的條件仍是原卡，再依目前條件重算自動名稱與動機。
  // structural 表示加入、移除或換掉條件。這個函式直接修改傳入的 draft。
  // 名稱與動機都可以手改。使用者把欄位改成非空值後，草稿根層會記下 __nameDirty 或 __rationaleDirty
  // （雙底線開頭、只給畫面用的鍵；toWireScenario 只挑 name、rationale 與 groups，所以不會送出去），
  // 之後自動命名就不再覆寫那一欄。欄位清空時重設旗標，改回由自動命名接手。
  function refreshAutomaticMetadata(draft, structural) {
    var stripped = reconcileCommonIdentity(draft);
    if (structural || stripped) { releaseTemplateMetadata(draft); }
    var suggested = automaticMetadata(draft);
    suggested.name = uniqueAutomaticName(draft, suggested.name);
    if (!draft.__nameDirty) { draft.name = suggested.name; }
    if (!draft.__rationaleDirty) { draft.rationale = suggested.rationale; }
    draft.__suggestedMetadata = suggested;
  }

  /* ============================================================================
     「常用篩選條件」分頁：十個可複選的常用條件。情境範例在右側條件組合上方，套用後替換整份條件。
     條件總覽的三個分頁用同一種列：名稱在左、右邊一把鍵。常用篩選條件與預篩選的條件還不在作用中的組時寫「加入」，
     已在這一組時鍵往下凹、寫「已加入」，再按一下就從這一組移出。欄位條件分頁的鍵永遠是「加入」，
     因為欄位底下是多層的選單，如果再出現「已加入」、「再加入一條」與「移出」，反而讓人困惑。
     內容只由 FILTER_COMMON_CONDITIONS 這一份資料決定。是否已加入由身分標記判斷，也就是 isCommonSelectedActive
     檢查作用中的組有沒有帶這張卡 __commonCard 標記的 rule；結構簽章不參與判斷。
     依規則需求表判斷前置條件不足的條件（包括用到 GL 沒有配對欄位的條件），鍵會停用，原因寫在名稱下一行，並收在「尚不可用」裡。
     ============================================================================ */
  function commonCardsHtml(draft) {
    var available = [], unavailable = [];
    Ui.FILTER_COMMON_CONDITIONS.forEach(function (item) {
      // 停用的卡片（item.disabled）寫卡片自己的說明；其他卡片依要加入的條件查規則需求表。
      var requirement = item.disabled ? '' : requirementNote(commonRuleSpecs(item));
      var disabled = item.disabled || !!requirement;
      var note = item.disabled ? item.note : requirement;
      var state = disabled ? 'none' : commonCardState(draft, item);
      var noteId = 'filter-common-note-' + item.key;
      // 列上只寫名稱、停用原因與「也在其他組」。固定資產與費用組合、收入對方科目這兩個條件的說明，
      // 在加入後的條件列寫一次（commonDescriptionHtml），列上不再重複，免得同一個畫面出現兩次。
      // 「也在其他組」寫在名稱下一行，但不放進名稱那一格，因為加入時浮起來的標籤讀的是名稱那一格的字。
      var row = '<li class="filter-check">' +
        '<span class="filter-check__label">' + Ui.esc(item.label) + '</span>' +
        conditionKeyHtml(state === 'selected', ' data-common-card="' + item.key + '"' + (disabled ? ' disabled aria-describedby="' + noteId + '"' : ''), item.label) +
        (state === 'elsewhere' ? '<span class="filter-check__elsewhere">也在其他組</span>' : '') +
        (note ? '<p class="filter-check__note" id="' + noteId + '">' + Ui.esc(note) + '</p>' : '') +
      '</li>';
      (disabled ? unavailable : available).push(row);
    });
    return '<div class="filter-source-block" data-common-cards>' +
        '<ul class="filter-check-group__items filter-common-list">' + available.join('') + '</ul>' +
        (unavailable.length ? '<details class="filter-unavailable"' + disclosureAttributes('unavailable-common') +
          '><summary>尚不可用（' + unavailable.length + '）</summary><ul class="filter-check-group__items filter-common-list">' + unavailable.join('') + '</ul></details>' : '') +
      '</div>';
  }

  // 條件總覽三個分頁共用的鍵：還不在作用中的組時寫「加入」，已在這一組時往下凹、寫「已加入」。
  // 欄位條件分頁的「加入」會直接加入或打開選單，不能切換狀態，所以自己畫按鈕；但它同樣掛 condition-key，讓三個分頁的鍵一樣大。
  // 報讀名稱寫按下會做的事：「加入「名稱」」或「移出「名稱」」。attrs 是識別與停用屬性。
  function conditionKeyHtml(added, attrs, name) {
    return '<button type="button" class="btn btn--ghost btn--tiny condition-key' + (added ? ' condition-key--added' : ' btn--add') + '"' + attrs +
      ' aria-pressed="' + (added ? 'true' : 'false') + '" aria-label="' + Ui.esc((added ? '移出「' : '加入「') + name + '」') + '">' +
      (added ? '已加入' : '加入') + '</button>';
  }

  // 作用中的組裡直接放著的條件；常用篩選條件帶入的不算，免得預篩選分頁把它們當成自己加入的。
  function activeOwnConditions(draft) {
    var active = draft ? activeEditableGroup(draft) : null;
    return active ? active.conditions.filter(function (rule) { return !rule[COMMON_CARD_KEY]; }) : [];
  }

  function prescreenAdded(draft, key) {
    return activeOwnConditions(draft).some(function (rule) { return rule.type === 'prescreen' && rule.prescreenKey === key; });
  }

  // 預篩選的「已加入」再按一下時，從作用中的組拿掉符合的條件（常用篩選條件帶入的不動），和常用篩選條件移出一樣先晃一下再收起。
  function removeFromActiveGroup(matches) {
    var draft = Store.getState().filter.draft;
    var active = activeEditableGroup(draft);
    if (!active) { return; }
    var removing = active.conditions.filter(function (rule) { return !rule[COMMON_CARD_KEY] && matches(rule); });
    if (!removing.length) { return; }
    announceRemoval(removing);
    active.conditions = active.conditions.filter(function (rule) { return removing.indexOf(rule) < 0; });
    refreshAutomaticMetadata(draft, true);
    Store.setFilterDraft(draft);
  }

  // 換作用中的組時，常用篩選條件與預篩選的「加入」與「已加入」要跟著換；欄位條件分頁的鍵沒有狀態之分，所以不用換。
  // 這裡只換掉狀態變了的列並重新綁定，不重繪整個步驟，右側正在輸入的條件、焦點與捲軸都不受影響。
  // 只有列的數量和現在對不上時（例如配對剛改過）才整步重繪。
  function refreshConditionKeys(container, draft) {
    var template = document.createElement('template');
    template.innerHTML = commonCardsHtml(draft) + prescreenPickerHtml(draft);
    var current = container.querySelectorAll('[data-condition-pane] .filter-check-group__items > li');
    var updated = template.content.querySelectorAll('.filter-check-group__items > li');
    if (current.length !== updated.length) { Store.touch(); return; }
    Array.prototype.forEach.call(current, function (row, index) {
      var next = updated[index];
      if (row.innerHTML === next.innerHTML) { return; }
      row.innerHTML = next.innerHTML;
      bindConditionKeys(row);
      Ui.bindMenus(row);
    });
  }

  // 常用篩選條件分頁只放十個常用條件；情境範例在右側條件組合上方的「從情境範例開始」。
  function commonPickerHtml(draft) {
    return '<section class="condition-picker condition-picker--common">' + commonCardsHtml(draft) + '</section>';
  }

  // 欄位條件分頁：依欄位列出，常用查法收在「加入」鍵打開的選單裡。分頁在程式裡的識別是 field。
  function fieldPickerHtml() {
    return '<section class="condition-picker condition-picker--field">' + fieldListHtml() + '</section>';
  }

  // 使用者常直接套用預篩選條件，所以預篩選條件是條件總覽的一個分頁，條列每一條規則，按「加入」就帶入那一條；
  // 每列是名稱加一把鍵的清單列，已在作用中的組時寫「已加入」，再按一下移出。
  function prescreenPickerHtml(draft) {
    var current = draft || Store.getState().filter.draft;
    var items = Ui.PRESCREEN_RULES.map(function (option) {
      var note = prescreenRequirementNote(option.value);
      var noteId = 'filter-prescreen-note-' + option.value;
      // 名稱由 prescreenConditionLabel 產生，尾數規則知道個數時寫「金額尾數連續 N 個 0」。
      var label = Ui.prescreenConditionLabel(option.value);
      return '<li class="filter-check"><span class="filter-check__label">' + Ui.esc(label) + '</span>' +
        conditionKeyHtml(prescreenAdded(current, option.value), ' data-action="add-rule" data-add-prescreen="' + option.value + '"' +
          (note ? ' disabled aria-describedby="' + noteId + '"' : ''), label) +
        (note ? '<p class="filter-check__note" id="' + noteId + '">' + Ui.esc(note) + '</p>' : '') + '</li>';
    }).join('');
    return '<section class="condition-picker condition-picker--prescreen">' +
      '<ul class="filter-check-group__items filter-prescreen-list">' + items + '</ul></section>';
  }

  function addPrescreenCondition(key) {
    if (prescreenRequirementNote(key)) { return; }
    addConditions([conditionFromSpec({ type: 'prescreen', prescreenKey: key })]);
  }

  // 欄位條件分頁依資料型別分成日期、數字、文字與類別四組，四組寫在同一張白紙上，用小標分開。
  // 列和預篩選分頁的清單同一種寫法：一列一個欄位，名稱在左、「加入」在右，加入一條比較方式待選的條件。
  // 有常用查法的欄位，「加入」打開玻璃選單：第一項同樣加入比較方式待選的條件，後面列出常用查法。
  // 核心欄位全部列出；GL 沒有配對的照樣列出但不能按，分頁最後寫出是哪些欄位，並提示回第三步欄位配對補上。
  // 攸關資料元素欄位依型別接在核心欄位後面。
  var FIELD_GROUPS = [
    { type: 'date', label: '日期', core: ['glDate', 'approvalDate'] },
    { type: 'amount', label: '數字', core: ['amount'] },
    { type: 'text', label: '文字', core: ['description', 'accountNumber', 'accountName', 'createdBy', 'approvedBy', 'voucherNumber', 'sourceModule', 'lineItem'] },
    { type: 'choice', label: '類別', core: ['drCr', 'manualAuto', 'accountCategory'] }
  ];

  // 類別這一組的三個入口不是 GL 欄位，各自帶入一條既有型別的條件：借貸別預設借方，「人工/自動分錄」預設人工，
  // 科目分類只加入一條條件，分類先留空讓使用者選。能不能按，依各自條件的前置條件決定。
  // 「人工/自動分錄」和第三步的欄位同名；借貸別與「人工/自動分錄」底下不放常用查法。
  var CHOICE_FIELDS = [
    { id: 'drCr', label: '借貸別', spec: { type: 'drCrOnly', drCr: 'debit' } },
    { id: 'manualAuto', label: '人工/自動分錄', spec: { type: 'manualAuto', isManual: 'true' } },
    { id: 'accountCategory', label: '科目分類', spec: { type: 'accountSide', categoryMode: 'is', categoryIds: [], categorySelection: 'subtree' } }
  ];

  function choiceFields() {
    return CHOICE_FIELDS.map(function (item) {
      return { id: item.id, label: item.label, type: 'choice', spec: item.spec, mapped: !requirementNote([item.spec]) };
    });
  }

  function fieldShortcuts(fieldId) {
    var group = Ui.FIELD_SHORTCUT_GROUPS.find(function (item) { return item.field === fieldId; });
    return group ? group.checks : [];
  }

  // 情境範例選欄位時的欄位按鈕：按鈕文字只寫欄位名稱，和其他欄位同名時才加來源欄名；完整說明放在 title 與 aria-label。
  // attributes 是按鈕的識別屬性（屬性名稱寫到等號前），值是欄位識別；noteId 有值時按鈕停用，並連到說明原因的那一段。
  function fieldButtonHtml(field, fields, attributes, purpose, noteId) {
    var duplicate = fields.filter(function (item) { return item.label === field.label; }).length > 1;
    var text = field.label + (duplicate && field.sourceColumn ? '（' + field.sourceColumn + '）' : '');
    var full = field.extra ? Ui.rdeFieldOptionLabel(field) : field.label;
    return '<button type="button" class="filter-chip' + (field.extra ? ' filter-chip--extra' : '') + '" ' + attributes + '="' + Ui.esc(field.id) + '"' +
      ' title="' + Ui.esc(full) + '" aria-label="' + Ui.esc(purpose + full) + '"' + (noteId ? ' disabled aria-describedby="' + noteId + '"' : '') + '>' +
      Ui.esc(text) + '</button>';
  }

  var FIELD_NOTE_ID = 'filter-field-note';

  // 有常用查法的欄位，「加入」鍵打開選單：選單用共用的 .jet-menu 與 Ui.bindMenus，
  // 和其他選單一樣從鍵的下方長出來。第一項加入這個欄位的一般條件，寫欄位名稱，和沒有選單的「加入」帶入同一條；
  // 下面是常用查法，每一項寫短名稱，按下只加入那一條，完整名稱放在滑鼠提示與報讀名稱。
  // 欄位本身不能用時，鍵與每一項都停用，原因寫在分頁最後那一段，不在每一項下面重複；
  // 欄位能用但查法另有前置條件時，原因寫在選單裡那一項的下一行。
  function fieldShortcutsHtml(field, name, full, fieldUnavailable) {
    var menuId = 'filter-field-menu-' + field.id;
    var label = '加入' + field.label + '的條件';
    var fieldDisabled = fieldUnavailable ? ' disabled aria-describedby="' + FIELD_NOTE_ID + '"' : '';
    var items = fieldShortcuts(field.id).map(function (check) {
      var note = fieldUnavailable ? '' : requirementNote(check.conditions);
      var noteId = 'filter-check-note-' + check.key;
      var disabled = fieldUnavailable ? fieldDisabled : (note ? ' disabled aria-describedby="' + noteId + '"' : '');
      return '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="add-rule" data-add-shortcut="' + check.key + '"' +
        ' title="' + Ui.esc(check.name) + '" aria-label="' + Ui.esc('加入「' + check.name + '」') + '"' + disabled + '>' + Ui.esc(check.label) + '</button>' +
        (note ? '<p class="filter-check__note" id="' + noteId + '">' + Ui.esc(note) + '</p>' : '');
    }).join('');
    return '<span class="jet-menu">' +
      '<button type="button" class="btn btn--ghost btn--tiny btn--add jet-menu__toggle condition-key" aria-haspopup="menu" aria-expanded="false" aria-controls="' + menuId + '"' +
        ' aria-label="' + Ui.esc(label) + '"' + fieldDisabled + '>加入</button>' +
      '<div class="jet-menu__items filter-field__shortcuts" id="' + menuId + '" role="menu" aria-label="' + Ui.esc(label) + '" hidden>' +
        '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="add-rule" data-add-field="' + Ui.esc(field.id) + '"' +
          ' title="' + Ui.esc(full) + '" aria-label="' + Ui.esc('加入條件：' + full) + '"' + fieldDisabled + '>' + Ui.esc(name) + '</button>' +
        items +
      '</div>' +
    '</span>';
  }

  // 一列一個欄位。名稱和其他欄位同名時加上來源欄名；攸關資料元素的完整名稱放在滑鼠提示。
  // 名稱只是文字；右邊一把「加入」，有常用查法的欄位改成打開選單的「加入」。欄位已在作用中的組時照樣寫「加入」，
  // 再按一下就再加入一條。
  function fieldRowHtml(field, fields, unmapped) {
    var duplicate = fields.filter(function (item) { return item.label === field.label; }).length > 1;
    var name = field.label + (duplicate && field.sourceColumn ? '（' + field.sourceColumn + '）' : '');
    var full = field.extra ? Ui.rdeFieldOptionLabel(field) : field.label;
    if (!field.mapped) { unmapped.push(field.spec || { type: 'fieldValue', field: field.id }); }
    var add = fieldShortcuts(field.id).length ? fieldShortcutsHtml(field, name, full, !field.mapped) :
      '<button type="button" class="btn btn--ghost btn--tiny btn--add condition-key" data-action="add-rule" data-add-field="' + Ui.esc(field.id) + '"' +
        ' aria-label="' + Ui.esc('加入條件：' + full) + '"' + (field.mapped ? '' : ' disabled aria-describedby="' + FIELD_NOTE_ID + '"') + '>加入</button>';
    return '<li class="filter-field' + (field.mapped ? '' : ' filter-field--unavailable') + '">' +
      '<div class="filter-field__head"><span class="filter-field__name" title="' + Ui.esc(full) + '">' + Ui.esc(name) + '</span>' + add + '</div></li>';
  }

  function fieldListHtml() {
    var fields = Ui.FilterValues.fields(Store.getState()).concat(choiceFields());
    var unmapped = [];
    var groups = FIELD_GROUPS.map(function (group) {
      var core = group.core.map(function (id) { return fields.find(function (field) { return !field.extra && field.id === id; }); }).filter(Boolean);
      var extra = fields.filter(function (field) { return field.extra && field.type === group.type; });
      var titleId = 'filter-field-group-' + group.type;
      return '<section class="filter-field-group" aria-labelledby="' + titleId + '"><h4 class="filter-field-group__title" id="' + titleId + '">' + group.label + '</h4>' +
        '<ul class="filter-field-list">' + core.concat(extra).map(function (field) { return fieldRowHtml(field, fields, unmapped); }).join('') + '</ul></section>';
    }).join('');
    var note = unmapped.length ? '<p class="filter-check__note filter-field-note" id="' + FIELD_NOTE_ID + '">' + Ui.esc(requirementNote(unmapped)) + '</p>' : '';
    return '<div class="filter-field-groups">' + groups + '</div>' + note;
  }

  // 產生欄位的「加入」帶入的條件。比較方式還是在右側的條件卡片上選；人員與科目編號預設用完整值清單比對，
  // 類別那一組照各自的規格帶入。
  function fieldConditionRule(fieldId) {
    var choice = CHOICE_FIELDS.find(function (item) { return item.id === fieldId; });
    if (choice) { return conditionFromSpec(choice.spec); }
    var field = Ui.FilterValues.fields(Store.getState()).find(function (item) { return item.id === fieldId; });
    if (!field) { return null; }
    var rule = Ui.FilterValues.create(field.type);
    if (['createdBy', 'approvedBy', 'accountNumber'].indexOf(field.id) >= 0) { rule.operator = 'in'; }
    delete rule.field; delete rule.fieldId;
    rule[field.extra ? 'fieldId' : 'field'] = field.id;
    // 攸關資料元素的金額欄和核心金額一樣預設比較絕對值，create 已經帶上。
    return rule;
  }

  function findFieldShortcut(key) {
    var found = null;
    Ui.FIELD_SHORTCUT_GROUPS.forEach(function (group) {
      group.checks.forEach(function (check) { if (check.key === key) { found = check; } });
    });
    return found;
  }

  // 第一個前置條件都滿足的預篩選規則。
  function firstUsablePrescreenKey() {
    var usable = availablePrescreenKeys();
    return usable.length ? usable[0].value : 'suspiciousKeywords';
  }

  // 由查核截止日往前算 days 天（含截止日）的起訖日期；沒有查核截止日時留空。
  function periodEndRange(days) {
    var project = Store.getState().project;
    if (!project || !project.periodEnd) { return { from: '', to: '' }; }
    var parts = project.periodEnd.split('-').map(Number);
    var end = new Date(Date.UTC(parts[0], parts[1] - 1, parts[2]));
    var start = new Date(Date.UTC(parts[0], parts[1] - 1, parts[2] - (days - 1)));
    return { from: start.toISOString().slice(0, 10), to: end.toISOString().slice(0, 10) };
  }

  // 把一條規格做成可編輯的條件：欄位條件以該欄位型別的預設值為底，其他型別以 newFilterCondition 為底，再套上規格的值。
  function conditionFromSpec(spec) {
    var copy = JSON.parse(JSON.stringify(spec));
    var field = copy.type === 'fieldValue' ? Ui.FilterValues.field(copy, Store.getState()) : null;
    var rule = copy.type === 'fieldValue' ? Ui.FilterValues.create(field ? field.type : 'text') : Ui.newFilterCondition(copy.type);
    Object.keys(copy).forEach(function (key) { rule[key] = copy[key]; });
    if (Array.isArray(copy.conditions)) { rule.conditions = copy.conditions.map(conditionFromSpec); }
    if (rule.type === 'prescreen' && !copy.prescreenKey) { rule.prescreenKey = firstUsablePrescreenKey(); }
    // 尾數連續多個 0 的規格不寫個數，加入時帶由 GL 算出的個數。
    if (rule.type === 'fieldValue' && Ui.FilterValues.isZeroRun(rule.operator) && !rule.value) { rule.value = Ui.FilterValues.zeroRunDefault(); }
    if (rule.__periodEndDays) {
      var range = periodEndRange(rule.__periodEndDays);
      rule.from = range.from; rule.to = range.to;
      delete rule.__periodEndDays;
    }
    return rule;
  }

  // 新條件加入目前作用中的組，沒有條件組就先建立；連接沿用組內現有的 AND 或 OR，空的組用 AND。
  function addRulesToActiveGroup(draft, rules) {
    var target = activeEditableGroup(draft);
    if (!target) {
      target = { join: 'AND', matchScope: 'row', conditions: [] };
      if (draft.groups.length === 0) { keepMotionKey(EMPTY_FIRST_GROUP, target); }
      draft.groups.push(target);
    }
    setActiveGroup(draft, target);
    var join = target.conditions.length ? groupCombinator(target) : 'AND';
    rules.forEach(function (rule) { rule.join = join; target.conditions.push(rule); });
    return target;
  }

  function addConditions(rules, focusValue) {
    if (!rules || !rules.length) { return; }
    var draft = Store.getState().filter.draft;
    addRulesToActiveGroup(draft, rules);
    revealAddedRule(rules[rules.length - 1], focusValue);
    refreshAutomaticMetadata(draft, true);
    Store.setFilterDraft(draft);
  }

  function addFieldCondition(fieldId) {
    var rule = fieldConditionRule(fieldId);
    if (rule && !ownRequirementNote(rule)) { addConditions([rule]); }
  }

  function addFieldShortcut(key) {
    var check = findFieldShortcut(key);
    if (!check || requirementNote(check.conditions)) { return; }
    addConditions(check.conditions.map(conditionFromSpec), !!check.focusValue);
  }

  function disclosureAttributes(key) {
    return ' data-filter-disclosure="' + key + '"' + (FilterStep.viewState.disclosures[key] ? ' open' : '');
  }

  // 開合記在同一份 viewState.disclosures，但有兩種壽命：條件列裡的「查找說明」跟著草稿，儲存、取消編輯或移除編輯中的情境時收起；
  // 條件總覽與「從情境範例開始」托盤跟著這次開案，換草稿不收，換案件時整份 viewState 重建才收。
  var CASE_DISCLOSURES = ['templates', 'unavailable-common'];
  function clearDraftDisclosures() {
    var kept = {};
    CASE_DISCLOSURES.forEach(function (key) {
      if (FilterStep.viewState.disclosures[key]) { kept[key] = true; }
    });
    FilterStep.viewState.disclosures = kept;
  }

  // 建議的名稱與動機只描述已選條件，不自行加上條件以外的判斷；沒有條件時兩欄留空。名稱列出前兩項條件，超過兩項加上總數，
  // 卡片帶入的條件用卡片名稱，和自訂條件同一種寫法。
  // 有卡片時動機用 commonScenarioRationale；只有自訂條件時把條件念一次。
  function automaticMetadata(draft) {
    var rules = draft.groups.reduce(function (all, group) { return all.concat(group.conditions); }, []);
    if (!rules.length) { return { name: '', rationale: '' }; }
    function shortLabel(rule) {
      var card = cardOfRule(rule);
      if (card) { return card.label; }
      var text = ruleSummaryLabel(rule, 0, true);
      if (Array.from(text).length <= 28) { return text; }
      if (rule.type === 'fieldValue') {
        var label = (Ui.FilterValues.field(rule, Store.getState()) || {}).label || '欄位條件';
        return Array.from(label).length <= 28 ? label : Array.from(label).slice(0, 24).join('') + '…';
      }
      return Array.from(text).slice(0, 24).join('') + '…';
    }
    var topics = rules.map(shortLabel);
    var name = topics.slice(0, 2).join('、') + (rules.length > 2 ? '等' + rules.length + '項條件' : '');
    if (Array.from(name).length > 64) { name = topics[0] + '等' + rules.length + '項條件'; }
    if (hasCommonMarker(draft)) { return { name: name, rationale: commonScenarioRationale(draft) }; }
    var expression = readBackPlainText(readBackExpressionHtml(draft, true));
    var rationale = expression ? Ui.GENERATED_RATIONALE_PREFIXES[0] + expression + '。' : '';
    if (Array.from(rationale).length > 180) {
      var description = topics.join('；');
      if (Array.from(description).length > 130) { description = topics.slice(0, 2).join('；') + '等' + rules.length + '項條件'; }
      rationale = Ui.GENERATED_RATIONALE_PREFIXES[1] + description + '。';
    }
    return { name: name, rationale: rationale };
  }

  // 值編輯與重繪後把自動名稱與動機同步到草稿和畫面；手寫或範例帶入的文字由 refreshAutomaticMetadata 保留。
  function syncSuggestedMetadata(container) {
    var draft = Store.getState().filter.draft;
    // 一般情況下，改條件時就已經確認過卡片身分並重算名稱與動機，這裡只是保險。卡片身分改變時排一次重繪，讓卡片勾選和條件一致；
    // 重繪排到之後才執行，不在綁定事件的途中同步重繪。
    if (reconcileCommonIdentity(draft)) {
      refreshAutomaticMetadata(draft, true);
      global.setTimeout(function () { Store.touch(); }, 0);
      return;
    }
    var oldName = draft.name, oldRationale = draft.rationale;
    refreshAutomaticMetadata(draft, false);
    if (oldName !== draft.name || oldRationale !== draft.rationale) {
      Store.patchFilterDraftMeta({ name: draft.name, rationale: draft.rationale, __suggestedMetadata: draft.__suggestedMetadata });
      var nameInput = container.querySelector('[data-bind="scenario-name"]');
      var rationaleInput = container.querySelector('[data-bind="scenario-rationale"]');
      if (nameInput) { nameInput.value = draft.name || ''; }
      if (rationaleInput) { rationaleInput.value = draft.rationale || ''; }
      var heading = container.querySelector('[data-bind="editing-scenario-name"]');
      if (heading) { heading.textContent = '編輯情境：' + (draft.name || ''); }
    }
  }

  // 情境範例：清單只列名稱，動機放在 title。前置條件不足時停用並寫一句原因。
  function textRdeFields() {
    return Ui.FilterValues.fields(Store.getState()).filter(function (field) { return field.extra && field.type === 'text'; });
  }

  function templateRequirementNote(template) {
    var note = requirementNote(template.groups.reduce(function (rules, group) { return rules.concat(group.conditions); }, []));
    if (!note && template.pickField === 'text' && textRdeFields().length === 0) { note = '需要先在欄位配對加入部門等文字欄位'; }
    return note;
  }

  function exampleListHtml() {
    var fields = Ui.FilterValues.fields(Store.getState());
    var items = Ui.FILTER_SCENARIO_TEMPLATES.map(function (template) {
      var note = templateRequirementNote(template);
      var noteId = 'filter-example-note-' + template.key;
      var picking = !note && FilterStep.viewState.examplePick === template.key;
      var pick = picking
        ? '<div class="filter-example__pick" role="group" data-example-pick="' + template.key + '" data-motion-key="example-pick-' + template.key + '" aria-label="' + Ui.esc('選擇「' + template.label + '」要用的欄位') + '">' +
            '<span>選擇欄位：</span>' + textRdeFields().map(function (field) {
              return fieldButtonHtml(field, fields, 'data-example-field', '使用欄位：');
            }).join('') +
            '<button type="button" class="btn btn--ghost btn--tiny" data-action="cancel-example-pick">取消</button></div>'
        : '';
      return '<li class="filter-example" data-motion-key="example-' + template.key + '">' +
        '<button type="button" class="filter-example__apply" data-template-key="' + template.key + '" title="' + Ui.esc(template.rationale) + '"' +
          (note ? ' disabled aria-describedby="' + noteId + '"' : ' data-action="apply-template"') + (picking ? ' aria-expanded="true"' : '') + '>' +
          Ui.esc(template.label) + '</button>' +
        (note ? '<p class="filter-example__note" id="' + noteId + '">' + Ui.esc(note) + '</p>' : '') + pick + '</li>';
    }).join('');
    return '<p class="filter-example-list__hint">套用後會替換目前的條件。</p><ul class="filter-example-list__items">' + items + '</ul>';
  }

  // 範例要用文字型攸關資料元素欄位時：只有一個就直接帶入，兩個以上先就地列出欄位讓使用者選。
  // 停用或還沒選欄位時不改動草稿。
  function chooseTemplate(container, key) {
    var template = Ui.FILTER_SCENARIO_TEMPLATES.filter(function (item) { return item.key === key; })[0];
    if (!template || templateRequirementNote(template)) { return; }
    if (template.pickField === 'text') {
      var choices = textRdeFields();
      if (choices.length > 1) {
        FilterStep.viewState.examplePick = key;
        redrawExampleList(container);
        if (global.JetFocus) { global.JetFocus.defer(function () { return container.querySelector('[data-example-pick] [data-example-field]'); }); }
        return;
      }
      requestTemplate(key, choices[0].id);
      return;
    }
    requestTemplate(key);
  }

  // 範例會換掉整份草稿；要選欄位的範例在選好欄位、真的要換掉時才詢問。
  function requestTemplate(key, fieldId) {
    var template = Ui.FILTER_SCENARIO_TEMPLATES.filter(function (item) { return item.key === key; })[0];
    if (!template) { return; }
    guardDraftReplacement('template', template.label, function () { applyTemplate(key, fieldId); });
  }

  function cancelExamplePick(container) {
    var key = FilterStep.viewState.examplePick;
    FilterStep.viewState.examplePick = null;
    redrawExampleList(container);
    if (global.JetFocus) { global.JetFocus.defer(function () { return container.querySelector('[data-template-key="' + key + '"]'); }); }
  }

  // 選欄位的那一列從範例下面長出來、取消時收回去。
  function redrawExampleList(container) {
    var list = Ui.findLive(container, '[data-example-list]');
    if (!list) { return; }
    fillSmoothly(list, function () { list.innerHTML = exampleListHtml(); });
    bindExampleItems(container);
  }

  function bindExampleItems(container) {
    container.querySelectorAll('[data-action="apply-template"]').forEach(function (button) {
      button.addEventListener('click', function () { chooseTemplate(container, button.getAttribute('data-template-key')); });
    });
    container.querySelectorAll('[data-example-field]').forEach(function (button) {
      button.addEventListener('click', function () { requestTemplate(FilterStep.viewState.examplePick, button.getAttribute('data-example-field')); });
    });
    var cancel = container.querySelector('[data-action="cancel-example-pick"]');
    if (cancel) { cancel.addEventListener('click', function () { cancelExamplePick(container); }); }
  }

  // 情境範例列在右側條件組合上方的「從情境範例開始」；Esc 只取消正在選的欄位，草稿不動。
  function bindExampleList(container) {
    var list = container.querySelector('[data-example-list]');
    if (!list) { return; }
    list.addEventListener('keydown', function (event) {
      if (event.key === 'Escape' && FilterStep.viewState.examplePick) { cancelExamplePick(container); }
    });
    bindExampleItems(container);
  }

  // 把範例做成草稿：規則先深拷貝，名稱與動機先當成固定文字，條件增減後才改回自動。
  // 指定了 commonCard 的範例先用 addCommonToDraft 帶入那張卡，範例第一組的條件接在同一組的卡片條件後面，其餘組另外開新組。
  // 例如「非營業日且排除指定日期」是第 1 組第 1 條非營業日、第 2 條排除日期。
  // 期末 N 天的起訖日由查核截止日往前算。fieldId 空白的條件，換成使用者選的文字型攸關資料元素欄位。
  // 套用後如果還有條件要填值，焦點移到第一個要填的欄位，但不替使用者填任何值。
  function applyTemplate(key, fieldId) {
    var template = Ui.FILTER_SCENARIO_TEMPLATES.filter(function (item) { return item.key === key; })[0];
    if (!template) { return; }
    var draft = { name: template.label, rationale: template.rationale, groups: [], __nameDirty: true, __rationaleDirty: true,
      __templateName: true, __templateRationale: true };
    draft.name = uniqueAutomaticName(draft, draft.name);
    if (template.commonCard) {
      var card = Ui.FILTER_COMMON_CONDITIONS.filter(function (item) { return item.key === template.commonCard; })[0];
      if (card) { addCommonToDraft(draft, card); }
    }
    function prepare(rule) {
      if (rule.__periodEndDays) {
        var range = periodEndRange(rule.__periodEndDays);
        rule.from = range.from; rule.to = range.to;
      }
      delete rule.__periodEndDays;
      if (rule.type === 'fieldValue' && rule.fieldId === '' && fieldId) { rule.fieldId = fieldId; delete rule.field; }
      if (Array.isArray(rule.conditions)) { rule.conditions.forEach(prepare); }
      return rule;
    }
    var cardGroup = template.commonCard ? activeEditableGroup(draft) : null;
    template.groups.forEach(function (group, index) {
      var copy = { join: group.join || 'AND', matchScope: group.matchScope || 'row', conditions: group.conditions.map(function (rule) {
        return prepare(JSON.parse(JSON.stringify(rule)));
      }) };
      // 併進卡片那一組只在語意不變時做：範例這一組原本以「且」接在卡片那一組之後，組內只有一條或全部以「且」連接。
      // 組內有「或」時併進去會把「卡片條件 且 (a 或 b)」變成「(卡片條件 且 a) 或 b」，所以照原樣另開一組。
      var sameMeaning = (copy.join || 'AND') === 'AND' && (copy.conditions.length === 1 || groupCombinator(copy) === 'AND');
      if (index === 0 && cardGroup && sameMeaning) {
        copy.conditions.forEach(function (rule, ri) {
          if (ri === 0) { rule.join = cardGroup.conditions.length ? groupCombinator(cardGroup) : 'AND'; }
          cardGroup.conditions.push(rule);
        });
        setActiveGroup(draft, cardGroup);
        return;
      }
      draft.groups.push(copy);
      setActiveGroup(draft, copy);
    });
    FilterStep.viewState.lastSavedName = null;
    FilterStep.viewState.examplePick = null;
    // 套用的結果畫面上馬上看得到，所以不另外寫訊息。
    Store.setFilterDraft(draft);
    var pending = draftRuleProblems(draft)[0];
    if (global.JetFocus) { global.JetFocus.defer(function () {
      return (pending && ruleValueControl(pending.gi, pending.path)) ||
        document.querySelector('.filter-workspace [data-builder-title]');
    }); }
  }

  function sourceButton(key, label) {
    return '<button type="button" data-condition-source="' + key + '"' +
      Ui.tabAttributes(FilterStep.viewState.conditionSource === key, 'condition-pane-' + key, 'condition-tab-' + key) + '>' + Ui.esc(label) + '</button>';
  }

  function conditionPaneAttributes(key) {
    return ' data-condition-pane="' + key + '" id="condition-pane-' + key + '" role="tabpanel" aria-labelledby="condition-tab-' + key + '"' +
      ' data-motion-pane' + (FilterStep.viewState.conditionSource === key ? '' : ' hidden');
  }

  // 條件總覽三個分頁的鍵。整步畫好時對整個容器綁一次；換作用中的組時 refreshConditionKeys 換掉的列再對那一列綁一次。
  function bindConditionKeys(root) {
    // 欄位條件：欄位的「加入」，以及「加入」選單裡的一般條件與常用查法，都加入目前作用中的組。
    root.querySelectorAll('[data-add-field]').forEach(function (button) {
      button.addEventListener('click', function () { addFieldCondition(button.getAttribute('data-add-field')); });
    });
    root.querySelectorAll('[data-add-shortcut]').forEach(function (button) {
      button.addEventListener('click', function () { addFieldShortcut(button.getAttribute('data-add-shortcut')); });
    });
    // 預篩選：「加入」帶入那一條，「已加入」再按一下從作用中的組移出。
    root.querySelectorAll('[data-add-prescreen]').forEach(function (button) {
      button.addEventListener('click', function () {
        var key = button.getAttribute('data-add-prescreen');
        if (button.getAttribute('aria-pressed') === 'true') {
          removeFromActiveGroup(function (rule) { return rule.type === 'prescreen' && rule.prescreenKey === key; });
          return;
        }
        addPrescreenCondition(key);
      });
    });
    // 常用篩選條件可以複選：已加入的再按一下就從作用中的組移除，還沒加入的就加入，全部累積在同一個情境裡。
    // 停用的條件（前置資料不足，例如科目配對還沒匯入）不綁事件。加入、移除與已選判斷都集中在上方那幾個函式。
    // 加入或移除的結果畫面上馬上看得到，所以不另外寫訊息。
    root.querySelectorAll('[data-common-card]').forEach(function (btn) {
      if (btn.disabled) { return; }
      btn.addEventListener('click', function () {
        var item = Ui.FILTER_COMMON_CONDITIONS.filter(function (k) {
          return k.key === btn.getAttribute('data-common-card');
        })[0];
        if (!item) { return; }
        var draft = Store.getState().filter.draft;
        if (isCommonSelectedActive(draft, item)) {
          // 取消時只從作用中的組移除，其他組裡同一張卡的條件不動。
          removeCommonFromActiveGroup(draft, item);
          refreshAutomaticMetadata(draft, true);
          Store.setFilterDraft(draft);
        } else {
          addCommonToDraft(draft, item); // 每個條件都加入作用中的組
          var targetGroup = activeEditableGroup(draft);
          var addedRule = targetGroup && targetGroup.conditions.find(function (rule) { return rule[COMMON_CARD_KEY] === item.key; });
          if (addedRule) { revealAddedRule(addedRule); }
          refreshAutomaticMetadata(draft, true);
          Store.setFilterDraft(draft);
        }
      });
    });
  }

  // 條件來源：條件總覽三個分頁的鍵、子條件組的加入按鈕與情境範例。
  function bindConditionSources(container) {
    bindConditionKeys(container);
    // 在這一組加入子條件組或整張傳票條件；新草稿畫面上的空白第 1 組在這時才建立。
    container.querySelectorAll('[data-add-compound]').forEach(function (button) {
      button.addEventListener('click', function () {
        var draft = Store.getState().filter.draft;
        var group = draft.groups[Number(button.getAttribute('data-gi'))];
        if (!group) {
          group = { join: 'AND', matchScope: 'row', conditions: [] };
          if (draft.groups.length === 0) { keepMotionKey(EMPTY_FIRST_GROUP, group); }
          draft.groups.push(group);
        }
        setActiveGroup(draft, group);
        addConditions([Ui.newFilterCondition(button.getAttribute('data-add-compound'))]);
      });
    });
    bindExampleList(container);
  }

  // 掛到共用的 FilterStep，供其他檔案與測試取用。
  FilterStep.isPatternMenuCommonType = isPatternMenuCommonType;
  FilterStep.availableCommonTypes = availableCommonTypes;
  FilterStep.UNMAPPED_OPTION_SUFFIX = UNMAPPED_OPTION_SUFFIX;
  FilterStep.availablePrescreenKeys = availablePrescreenKeys;
  FilterStep.RETIRED_TYPE_NOTE = RETIRED_TYPE_NOTE;
  FilterStep.prescreenRequirementNote = prescreenRequirementNote;
  FilterStep.COMMON_CARD_KEY = COMMON_CARD_KEY;
  FilterStep.COMMON_SOURCE = COMMON_SOURCE;
  FilterStep.hasCommonMarker = hasCommonMarker;
  FilterStep.scenarioSource = scenarioSource;
  FilterStep.commonRuleSpecs = commonRuleSpecs;
  FilterStep.materializeRule = materializeRule;
  FilterStep.isCommonSelected = isCommonSelected;
  FilterStep.isCommonSelectedActive = isCommonSelectedActive;
  FilterStep.isCommonUsedElsewhere = isCommonUsedElsewhere;
  FilterStep.commonCardState = commonCardState;
  FilterStep.addCommonToDraft = addCommonToDraft;
  FilterStep.removeCommonFromActiveGroup = removeCommonFromActiveGroup;
  FilterStep.activeEditableGroup = activeEditableGroup;
  FilterStep.setActiveGroup = setActiveGroup;
  FilterStep.cardOfRule = cardOfRule;
  FilterStep.commonScenarioRationale = commonScenarioRationale;
  FilterStep.COMMON_PAIR_TYPES = COMMON_PAIR_TYPES;
  FilterStep.sameCommonRuleKind = sameCommonRuleKind;
  FilterStep.reconcileCommonIdentity = reconcileCommonIdentity;
  FilterStep.commonRuleKinds = commonRuleKinds;
  FilterStep.uniqueAutomaticName = uniqueAutomaticName;
  FilterStep.releaseTemplateMetadata = releaseTemplateMetadata;
  FilterStep.refreshAutomaticMetadata = refreshAutomaticMetadata;
  FilterStep.commonCardsHtml = commonCardsHtml;
  FilterStep.conditionKeyHtml = conditionKeyHtml;
  FilterStep.activeOwnConditions = activeOwnConditions;
  FilterStep.prescreenAdded = prescreenAdded;
  FilterStep.removeFromActiveGroup = removeFromActiveGroup;
  FilterStep.refreshConditionKeys = refreshConditionKeys;
  FilterStep.commonPickerHtml = commonPickerHtml;
  FilterStep.fieldPickerHtml = fieldPickerHtml;
  FilterStep.prescreenPickerHtml = prescreenPickerHtml;
  FilterStep.addPrescreenCondition = addPrescreenCondition;
  FilterStep.FIELD_GROUPS = FIELD_GROUPS;
  FilterStep.fieldButtonHtml = fieldButtonHtml;
  FilterStep.FIELD_NOTE_ID = FIELD_NOTE_ID;
  FilterStep.fieldListHtml = fieldListHtml;
  FilterStep.fieldRowHtml = fieldRowHtml;
  FilterStep.choiceFields = choiceFields;
  FilterStep.fieldShortcuts = fieldShortcuts;
  FilterStep.fieldShortcutsHtml = fieldShortcutsHtml;
  FilterStep.CHOICE_FIELDS = CHOICE_FIELDS;
  FilterStep.exampleListHtml = exampleListHtml;
  FilterStep.fieldConditionRule = fieldConditionRule;
  FilterStep.findFieldShortcut = findFieldShortcut;
  FilterStep.firstUsablePrescreenKey = firstUsablePrescreenKey;
  FilterStep.periodEndRange = periodEndRange;
  FilterStep.conditionFromSpec = conditionFromSpec;
  FilterStep.addRulesToActiveGroup = addRulesToActiveGroup;
  FilterStep.addConditions = addConditions;
  FilterStep.addFieldCondition = addFieldCondition;
  FilterStep.addFieldShortcut = addFieldShortcut;
  FilterStep.disclosureAttributes = disclosureAttributes;
  FilterStep.clearDraftDisclosures = clearDraftDisclosures;
  FilterStep.automaticMetadata = automaticMetadata;
  FilterStep.syncSuggestedMetadata = syncSuggestedMetadata;
  FilterStep.textRdeFields = textRdeFields;
  FilterStep.templateRequirementNote = templateRequirementNote;
  FilterStep.exampleListHtml = exampleListHtml;
  FilterStep.chooseTemplate = chooseTemplate;
  FilterStep.requestTemplate = requestTemplate;
  FilterStep.cancelExamplePick = cancelExamplePick;
  FilterStep.redrawExampleList = redrawExampleList;
  FilterStep.bindExampleItems = bindExampleItems;
  FilterStep.bindExampleList = bindExampleList;
  FilterStep.applyTemplate = applyTemplate;
  FilterStep.sourceButton = sourceButton;
  FilterStep.conditionPaneAttributes = conditionPaneAttributes;
  FilterStep.bindConditionKeys = bindConditionKeys;
  FilterStep.bindConditionSources = bindConditionSources;
})(window);
