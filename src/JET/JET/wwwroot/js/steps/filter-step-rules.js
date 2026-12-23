/*
  第五步：進階條件篩選的條件列與摘要文字。
  這個檔案畫出條件組與它們的連接方式、每一條條件列的控制項與摘要標籤，以及整個情境的讀回文字。
  它只負責把資料組成畫面，規則的計算不在這裡。
  第五步分成五個檔案，說明見 filter-step.js 開頭。各檔把自己的函式掛在 JetUi.FilterStep，其他檔案透過它呼叫。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;
  // 第五步五個檔案共用這份函式與檢視狀態，各檔在結尾把自己的函式掛上去。
  var FilterStep = Ui.FilterStep = Ui.FilterStep || {};
  // 其他檔案定義的函式：呼叫時才去 FilterStep 取，所以和載入順序無關。
  function forward(name) { return function () { return FilterStep[name].apply(null, arguments); }; }
  var categoryPickerView = forward('categoryPickerView');
  var motionKey = forward('motionKey');
  var groupMotionKey = forward('groupMotionKey');
  var keepMotionKey = forward('keepMotionKey');
  var requirementNote = forward('requirementNote');
  var ownRequirementNote = forward('ownRequirementNote');
  var isPatternMenuCommonType = forward('isPatternMenuCommonType');
  var availableCommonTypes = forward('availableCommonTypes');
  var availablePrescreenKeys = forward('availablePrescreenKeys');
  var groupCombinator = forward('groupCombinator');
  var scenarioJoin = forward('scenarioJoin');
  var activeEditableGroup = forward('activeEditableGroup');
  var setActiveGroup = forward('setActiveGroup');
  var refreshAutomaticMetadata = forward('refreshAutomaticMetadata');
  var refreshConditionKeys = forward('refreshConditionKeys');
  var disclosureAttributes = forward('disclosureAttributes');
  var savedFeedbackText = forward('savedFeedbackText');
  var softRefreshGate = forward('softRefreshGate');
  var softRefreshReadback = forward('softRefreshReadback');
  var softExpirePreviewPane = forward('softExpirePreviewPane');
  // 其他檔案定義的常數：只讀，定義它的檔案先載入。
  var EMPTY_FIRST_GROUP = FilterStep.EMPTY_FIRST_GROUP;
  var UNMAPPED_OPTION_SUFFIX = FilterStep.UNMAPPED_OPTION_SUFFIX;
  var RETIRED_TYPE_NOTE = FilterStep.RETIRED_TYPE_NOTE;
  var COMMON_CARD_KEY = FilterStep.COMMON_CARD_KEY;

  // 「選取中」換到別條時收回去再拿掉。
  function dropRuleBadge(badge) {
    if (global.JetMotion && typeof global.JetMotion.fold === 'function') { global.JetMotion.fold(badge, function () { badge.remove(); }); } else { badge.remove(); }
  }

  // 條件列依 RULE_FAMILIES 分成欄位、科目、條件組合與樣態四個家族。家族分類只用在畫面上，
  // 送給後端的是各條件自己的 wire 型別。認不得的型別不屬於任何家族，條件列只寫標題與移除鍵，使用者仍能刪掉它。
  var RULE_FAMILIES = {
    field: { label: '欄位', types: ['fieldValue', 'drCrOnly', 'manualAuto'] },
    account: { label: '科目', types: ['accountSide', 'specialAccountCategoryPair', 'accountPair'] },
    compound: { label: '條件組合', types: ['group', 'voucher'] },
    pattern: { label: '樣態', types: ['prescreen', 'entityFrequency',
      'revenueDebitNearQuarterEnd', 'revenueWithoutNormalCounterpart', 'manualRevenueEntry', 'preparerEqualsApprover'] }
  };

  var PATTERN_PARAM_TYPES = [
    { value: 'entityFrequency', label: '科目與人員統計' }
  ];

  // 樣態下拉的「自訂條件」選項。已儲存的情境若有選單認不得的類型，選單寫停用的說明。
  function patternTypeOptions() {
    return PATTERN_PARAM_TYPES;
  }

  function ruleFamily(rule) {
    return Object.keys(RULE_FAMILIES).filter(function (key) { return RULE_FAMILIES[key].types.indexOf(rule.type) >= 0; })[0] || null;
  }

  /* ============================================================================
     建立篩選情境：統一的條件建構器，所有分組直接在同一個畫面上編輯。
     一個情境包含一個或多個條件組（set），每組是一塊托盤，條件寫在托盤上的白紙。AND 與 OR 一律放在
     被連接項目之間的分隔線上：組內兩條條件之間、兩組之間與兩條子條件之間都是一條橫線，切換鍵與條件標題、
     「第 N 組」對齊同一條左緣。
     一組只用一種連接方式，組內第一條分隔線是這一組的切換鍵，後面的分隔線只寫同一個字。要混用就再開新組，
     組內也可以用「子條件組」再組合一層。
     為了讓第一次使用的人看得懂，條件組沒有條件時會寫出提示。條件會讀回成一句用「且」「或」連接的篩選條件。
     名稱與動機依條件自動帶入，使用者留白時由後端補上同一段文字。
     情境的 AST 只有條件組與條件兩層，子條件組與整張傳票條件是放在條件這一層、底下再帶子條件的複合條件。
     projectWireScenario 送出前會略過沒有條件的條件組，所以畫面上留著還沒放條件的空組時，預覽或儲存不會因為空組被後端退回。
     條件本身還沒填完時，scenarioGate 會在預覽或儲存前攔下請求，列出缺的項目。
     ============================================================================ */

  // 已儲存情境裡，子條件組只有一條不限借貸、也沒有勾選空白列入結果的「總帳日期 在非營業日」條件時，讀回寫成「非營業日」。
  // 非營業日卡片則直接加入那一條條件，不包成子條件組。
  // 週末過帳與假日過帳兩條預篩選用「或」連接成的子條件組，讀回寫成「（週末過帳 或 假日過帳）」。
  // 兩種子條件組裡的條件都照原樣保留。
  function isNonBusinessDayBracket(rule) {
    var children = rule && rule.type === 'group' ? rule.conditions || [] : [];
    return children.length === 1 && children[0].type === 'fieldValue' && children[0].field === 'glDate' &&
      !children[0].fieldId && children[0].operator === 'isNonBusinessDay' && !children[0].includeBlank && !children[0].drCr;
  }

  function isLegacyWeekendHolidayBracket(rule) {
    var children = rule && rule.type === 'group' ? rule.conditions || [] : [];
    if (children.length !== 2 || effectiveConditionJoin(children[1]) !== 'OR') { return false; }
    var keys = children.map(function (child) { return child.type === 'prescreen' ? child.prescreenKey : null; }).sort();
    return keys[0] === 'holidayPosting' && keys[1] === 'weekendPosting';
  }

  // 一塊托盤（一個條件組）：組標頭是「第 N 組」與組的操作，下面的白紙是條件清單，兩條條件之間是寫著 AND 或 OR 的分隔線。
  // 只有一組時也顯示標頭，讓閱讀順序一致。多組時標頭另外有「已選取」與「移除」，
  // 「已選取」只決定從條件總覽加入的條件放進哪一組。
  // 組內與組間的連接都是 AND、OR 兩格的分段切換。中文說法太長，使用者也看得懂 AND 與 OR，所以只寫 AND 與 OR。
  // 切換前面不寫「組內條件」或「組與組之間」，連接的對象由版面看得出來。螢幕報讀軟體仍會讀出 label 寫的名稱。
  // 每組各有一組單選鈕，name 用組號區分。app.js 的滑動選取標示會移到選中的那一格。
  function joinToggleHtml(attributes, name, value, label) {
    return '<span class="join-toggle" role="radiogroup" aria-label="' + label + '">' + ['AND', 'OR'].map(function (option) {
      return '<label class="join-toggle__option"><input type="radio" name="' + name + '" value="' + option + '" ' + attributes +
        (value === option ? ' checked' : '') + '><span>' + option + '</span></label>';
    }).join('') + '</span>';
  }

  // 兩條條件之間的分隔線。第一條分隔線是這一組 AND、OR 的分段切換，後面的分隔線只寫同一個字，
  // 因為一組只用一種連接方式，要混用時就開子條件組。分隔線跟著下面那一條條件一起出現和收起。
  // 已儲存情境裡同一組混用連接時，每條分隔線照那條條件的 join 寫。
  function ruleJoinHtml(rule, gi, setNumber, ri, comb) {
    var key = 'join-' + motionKey(rule, 'rule');
    if (ri === 1) {
      return '<div class="rule-join rule-join--switch" data-motion-key="' + key + '">' +
        joinToggleHtml('data-set-combinator data-gi="' + gi + '"', 'set-combinator-' + gi, comb, '第 ' + setNumber + ' 組條件之間的關係') + '</div>';
    }
    return '<div class="rule-join" data-motion-key="' + key + '" aria-hidden="true"><span class="rule-join__word">' + effectiveConditionJoin(rule) + '</span></div>';
  }

  function setWellHtml(group, gi, setNumber, multi, isActive) {
    var comb = group && group.conditions.length ? groupCombinator(group) : 'AND';
    // 組標頭的按鈕只寫名稱，前面放灰色加號，整張傳票條件寫成「整張傳票」。
    var head = '<div class="filter-group-heading"><strong>第 ' + setNumber + ' 組' +
      '<span class="filter-group-selected" data-collapsible-inline' + (isActive && multi ? '' : ' hidden') + '>已選取</span></strong>' +
      '<div class="filter-group-actions">' +
      '<button type="button" class="btn btn--ghost btn--tiny btn--add" data-add-compound="group" data-gi="' + gi + '" aria-label="在第 ' + setNumber + ' 組加入子條件組">子條件組</button>' +
      '<button type="button" class="btn btn--ghost btn--tiny btn--add" data-add-compound="voucher" data-gi="' + gi + '" aria-label="在第 ' + setNumber + ' 組加入整張傳票條件">整張傳票</button>' +
      '<button type="button" class="btn btn--ghost btn--tiny" data-action="clear-set" data-gi="' + gi + '" aria-label="清除第 ' + setNumber + ' 組的條件"' +
        (group && group.conditions.length ? '' : ' disabled') + '>清除</button>' +
      (multi ? '<button type="button" class="btn btn--ghost btn--tiny" data-action="remove-set" data-gi="' + gi + '" aria-label="移除第 ' + setNumber + ' 組">移除</button>' : '') +
      '</div></div>';
    var rows = group ? group.conditions.map(function (rule, ri) {
      return (ri ? ruleJoinHtml(rule, gi, setNumber, ri, comb) : '') + ruleRowHtml(rule, group, gi, ri);
    }).join('') : '';
    var wellKey = groupMotionKey(group);
    return '<div class="scenario-flat scenario-set' + (isActive ? ' scenario-set--active' : '') + '" data-motion-key="' + wellKey + '" data-group-index="' + gi + '" tabindex="0" role="group" aria-current="' + isActive + '" aria-label="第 ' + setNumber + ' 組條件">' +
      head + '<div class="scenario-flat__list" data-motion-list="rules">' +
      (rows || '<p class="filter-group-empty" data-motion-key="empty-' + wellKey + '">從條件總覽加入條件</p>') + '</div></div>';
  }

  // 條件組之間的連接器是一條橫線，AND、OR 的分段切換接在線上，和「第 N 組」對齊同一條左緣。
  // data-set-join 會把所有可編輯群組的 join 設成同一個值，所以整個情境只有一個組間運算子。name 依 gi 區分，
  // 避免有 3 組以上時多個連接器共用 name，被當成同一組單選鈕。各連接器顯示同一個值就好。
  function interSetConnectorHtml(joinValue, gi, motion) {
    return (
      '<div class="set-rail" data-motion-key="rail-' + motion + '">' +
        joinToggleHtml('data-set-join data-set-join-index="' + gi + '"', 'set-join-' + gi, joinValue, '組與組之間的關係') +
      '</div>'
    );
  }

  // 畫出所有「條件組」：每個群組是一塊托盤，組與組之間插入 AND、OR 的連接器。組號就是草稿中的順序（第 gi + 1 組），
  // 「尚需補齊」的位置說明也用同一個組號。
  function setsHtml(draft) {
    var editable = draft.groups.map(function (g, gi) { return { group: g, gi: gi }; });

    // 新草稿還沒有條件組時，先畫一塊空的第 1 組，使用者一開始就看得到加入子條件組與整張傳票的按鈕。
    // 使用者加入條件或按「條件組」時，才真的在草稿裡建立這一組。
    if (editable.length === 0) {
      return setWellHtml(null, draft.groups.length, 1, false, true);
    }

    var multi = editable.length >= 2;
    var active = activeEditableGroup(draft);
    var interJoin = scenarioJoin(draft); // 讀回文字、新增的條件組與送出前的整理也都用 scenarioJoin 取得組間的連接方式，畫面才會和送出的內容一致
    var wells = editable.map(function (e, idx) {
      var isFirst = idx === 0;
      var connector = isFirst ? '' : interSetConnectorHtml(draft.__preserveJoins ? effectiveConditionJoin(e.group) : interJoin, e.gi, groupMotionKey(e.group));
      return connector + setWellHtml(e.group, e.gi, idx + 1, multi, e.group === active);
    }).join('');
    return wells;
  }

  // 組出行內布林式：把一組條件文字用「且」或「或」連起來，運算子用 opClass 上色。
  // 條件文字逐一經過 Ui.esc，運算子是固定的字，不必跳脫。
  function exprJoin(labels, op, opClass) {
    var opHtml = ' <span class="expr-op ' + opClass + '">' + (op === 'OR' ? '或' : '且') + '</span> ';
    return labels.map(function (l) { return Ui.esc(l); }).join(opHtml);
  }

  // 讀出一條條件或一個條件組的 join，和後端解析時一樣忽略大小寫與前後空白。不是 OR 的值在這裡都當成 AND。
  // 同一組的條件由左到右依序合併，第一條條件的左邊沒有條件可以連接，所以它的 join 不算。
  // 第二條以後的 join 同時有 AND 與 OR 時，讀回文字才逐條寫出連接。連接方式一致時改用 groupCombinator，
  // groupCombinator 也用這個函式讀每條 join，所以兩種情況處理大小寫與前後空白的方式相同。
  function effectiveConditionJoin(rule) {
    var raw = rule && typeof rule.join === 'string' ? rule.join.trim().toUpperCase() : '';
    return raw === 'OR' ? 'OR' : 'AND';
  }

  function hasMixedEffectiveConditionJoins(group) {
    var joins = group.conditions.slice(1).map(effectiveConditionJoin);
    return joins.indexOf('AND') >= 0 && joins.indexOf('OR') >= 0;
  }

  function groupReadBackExpressionHtml(group, compact) {
    var labels = group ? group.conditions.map(function (r) { return ruleSummaryLabel(r, 0, compact); }) : [];
    if (!hasMixedEffectiveConditionJoins(group)) {
      return exprJoin(labels, groupCombinator(group) === 'OR' ? 'OR' : 'AND', 'expr-op--group');
    }

    var expression = Ui.esc(labels[0]);
    for (var i = 1; i < labels.length; i += 1) {
      var op = effectiveConditionJoin(group.conditions[i]);
      var opHtml = ' <span class="expr-op expr-op--group">' + (op === 'OR' ? '或' : '且') + '</span> ';
      expression = '（' + expression + opHtml + Ui.esc(labels[i]) + '）';
    }
    return expression;
  }

  // 整句讀回：句首「篩選條件：」後面接行內布林式，條件之間寫「且」或「或」。組與組之間的運算子用墨色粗體
  // （expr-op--scenario），組內用灰色（expr-op--group）。這句話也可以直接當作底稿的條件邏輯。
  // 條件文字用 ruleSummaryLabel 產生，index 傳 0 時不加前綴。
  function readBackHtml(draft, compact) {
    var exprHtml = readBackExpressionHtml(draft, compact);
    if (!exprHtml) { return ''; }

    return (
      '<p class="scenario-readback">' +
        '<span class="scenario-readback__lead">篩選條件：</span>' +
        '<span class="scenario-readback__expr">' + exprHtml + '</span>' +
      '</p>'
    );
  }

  // 只組出讀回句裡的條件式。建議動機直接取它的純文字，不必從畫面元素讀。
  function readBackExpressionHtml(draft, compact) {
    var editable = draft.groups;

    // 只看有條件的組。剛按「條件組」還沒填的空組不放進讀回，避免出現懸空的運算子（例如 … 或 且 …）。
    var ne = editable.filter(function (g) { return g.conditions.length > 0; });

    var exprHtml = '';
    if (ne.length === 1) {
      exprHtml = groupReadBackExpressionHtml(ne[0], compact);
    } else if (ne.length >= 2) {
      // 重開的已儲存情境帶有 __preserveJoins 時，讀回保留各組原本的連接方式，兩組之間的連接取後面那一組的 join。
      // 中間的空組被略過時改取下一個有條件的組的 join，和 projectWireScenario 略過空組後送出的結果相同。
      // 其他草稿的組間連接一律用 scenarioJoin。
      var sop = draft.__preserveJoins ? effectiveConditionJoin(ne[1]) : scenarioJoin(draft);
      var parts = ne.map(function (g) {
        var inner = groupReadBackExpressionHtml(g, compact);
        return g.conditions.length > 1 && !hasMixedEffectiveConditionJoins(g) ? '（' + inner + '）' : inner;
      });
      if (draft.__preserveJoins && hasMixedEffectiveConditionJoins({ conditions: ne })) {
        exprHtml = parts[0];
        for (var pi = 1; pi < parts.length; pi++) {
          exprHtml = '（' + exprHtml + ' <span class="expr-op expr-op--scenario">' + (effectiveConditionJoin(ne[pi]) === 'OR' ? '或' : '且') + '</span> ' + parts[pi] + '）';
        }
      } else {
        exprHtml = parts.join(' <span class="expr-op expr-op--scenario">' + (sop === 'OR' ? '或' : '且') + '</span> ');
      }
    }
    return exprHtml;
  }

  // 把 Ui.esc 組出的讀回 HTML 轉回純文字：拿掉標籤，還原跳脫字元。
  function readBackPlainText(html) {
    var text = String(html || '');
    var previous;
    // 拿掉一個標籤之後，前後的文字可能又接成標籤，所以重複到內容不再變化。
    do {
      previous = text;
      text = text.replace(/<[^>]*>/g, '');
    } while (text !== previous);
    return text
      .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/&amp;/g, '&')
      .trim();
  }

  // 草稿裡的條件數。total 包含子條件組與整張傳票條件，conditions 只算真正的篩選條件。
  function draftConditionCounts(draft) {
    var counts = { total: 0, conditions: 0 };
    function countRule(rule) {
      counts.total++;
      if (RULE_FAMILIES.compound.types.includes(rule.type)) {
        (rule.conditions || []).forEach(countRule);
      } else {
        counts.conditions++;
      }
    }
    draft.groups.forEach(function (group) { group.conditions.forEach(countRule); });
    return counts;
  }

  function scenarioBuilderHtml(draft) {
    // 「完整篩選條件」要寫出組合層次，所以計數時連子條件組與整張傳票條件也算。儲存按鈕只看真正的篩選條件，草稿裡只有空的子條件組或整張傳票條件時，按鈕不用主要樣式。
    var counts = draftConditionCounts(draft);
    var totalRules = counts.total;
    var hasCondition = counts.conditions > 0;
    var editing = typeof draft.__editingIndex === 'number';
    return '<section class="rule-card scenario-builder" data-builder-title tabindex="-1" aria-label="條件組合">' +
      (editing ? '<div class="filter-builder-heading" data-motion-key="editing-heading"><h3 class="rule-card__title" data-bind="editing-scenario-name">編輯情境：' + Ui.esc(draft.name) + '</h3></div>' : '') +
      // 編輯情境時「編輯情境：名稱」是工作面標題，「條件組合」降一層。
      '<div class="filter-builder-heading filter-builder-heading--composition"><div>' +
        (editing ? '<h4 class="filter-entry-title">條件組合</h4>' : '<h3 class="filter-entry-title">條件組合</h3>') + '</div>' +
        '<div class="filter-group-tools" role="group" aria-label="條件組合操作"><button type="button" class="btn btn--ghost btn--add" data-action="add-set" aria-label="新增條件組">條件組</button></div></div>' +
      setsHtml(draft) +
      (totalRules > 1 ? '<section class="filter-readback" data-motion-key="readback" aria-label="完整篩選條件">' + readBackHtml(draft) + '</section>' : '') +
      '<section class="filter-save-panel" data-save-panel data-motion-key="save-panel" aria-label="情境名稱與篩選動機">' +
        '<label class="form__row"><span class="form__label">情境名稱</span>' +
          '<input class="form__input" type="text" data-bind="scenario-name" maxlength="' + Ui.FILTER_MAX_SCENARIO_NAME_LENGTH + '" placeholder="例：摘要異常且金額偏高" value="' + Ui.esc(draft.name) + '"></label>' +
        '<label class="form__row"><span class="form__label">篩選動機說明</span>' +
          '<textarea class="form__input" rows="2" data-bind="scenario-rationale">' + Ui.esc(draft.rationale) + '</textarea></label>' +
      '</section>' +
      '<p class="form-notice" data-bind="scenario-notice" data-collapsible role="alert" hidden></p>' +
      '<p class="filter-save-feedback" data-motion-key="save-feedback" data-bind="save-feedback" data-collapsible role="status"' + (savedFeedbackText(draft) ? '' : ' hidden') + '>' + savedFeedbackText(draft) + '</p>' +
      '<div class="panel__actions filter-primary-actions" data-motion-key="primary-actions">' +
        '<button type="button" class="btn btn--ghost panel__action--start" data-action="preview-scenario">查看符合的傳票</button>' +
        // 取消緊鄰主要按鈕左邊，和全站按鈕列相同。儲存這一組包在一起，寬度不夠時整組換行。
        '<div class="filter-save-actions">' +
        (editing ? '<button type="button" class="btn btn--ghost" data-action="save-scenario-copy">另存為新情境</button>' +
          '<button type="button" class="btn btn--ghost" data-action="cancel-edit-scenario">取消編輯</button>' : '') +
        '<button type="button" class="btn' + (hasCondition ? '' : ' btn--ghost') + '" data-action="save-scenario">' + (editing ? '儲存變更' : '儲存情境') + '</button>' +
      '</div></div></section>';
  }

  // 每條條件寫成一句話，依序是家族小標、對象、比較方式、值與移除按鈕。列上不放型別下拉選單，要換家族時移除再重新加入。
  // 條件列不寫 AND、OR：兩條條件之間的分隔線寫出這一組的連接方式（ruleJoinHtml）。
  function ruleRowHtml(rule, group, gi, ri, insideVoucher) {
    if (rule.type === 'group' || rule.type === 'voucher') { return compoundRuleHtml(rule, gi, ri, insideVoucher, group); }
    var family = ruleFamily(rule);
    // 從預篩選或常用篩選條件加入的樣態條件，列標題寫來源，樣態下拉選單寫是哪一條，常用篩選條件在選單裡寫卡片名稱。自訂條件的列標題直接寫條件名稱。
    var patternHeading = family === 'pattern'
      ? ({ prescreen: '預篩選條件', common: '常用篩選條件' }[patternSource(rule)] ||
          ((patternTypeOptions().find(function (item) { return item.value === rule.type; }) ||
            Ui.FILTER_RULE_TYPES.find(function (item) { return item.value === rule.type; }) || {}).label || '分錄特徵'))
      : '';

    return (
      '<div class="rule-row' + (family ? ' rule-row--' + family : '') + (FilterStep.selectedRule === rule ? ' rule-row--selected' : '') + '" data-motion-key="' + motionKey(rule, 'rule') + '" data-gi="' + gi + '" data-ri="' + ri + '">' +
        '<div class="filter-rule-heading">' +
          (FilterStep.selectedRule === rule ? '<span class="filter-rule-selected" data-motion="inline">選取中</span>' : '') +
          (rule.type === 'drCrOnly' ? '<strong>借貸別</strong>' : rule.type === 'manualAuto' ? '<strong>人工/自動分錄</strong>' : '') +
          (rule.type === 'accountPair' || rule.type === 'specialAccountCategoryPair' ? '<strong>借貸科目組合</strong>' : '') +
          (rule.type === 'accountSide' ? '<strong>科目分類</strong>' : '') +
          (rule.type === 'fieldValue' ? '<strong>' + Ui.esc(Ui.FilterValues.fieldTitle(rule, Store.getState())) + '</strong>' : '') +
          (patternHeading ? '<strong>' + Ui.esc(patternHeading) + '</strong>' : '') +
          (family ? '' : '<strong>既有篩選條件</strong>') +
          '<button type="button" class="rule-row__remove" data-action="remove-rule" aria-label="移除這條條件" title="移除這條條件">移除</button></div>' +
        '<div class="rule-row__controls">' +
          ruleSubjectHtml(rule, family) + ((rule.type === 'accountPair' || rule.type === 'specialAccountCategoryPair') ? categorySelectionHtml(rule) : '') + ruleControlsHtml(rule, gi, ri, String(ri).indexOf('.') >= 0) + ((rule.type === 'accountPair' || rule.type === 'specialAccountCategoryPair') ? '' : commonDescriptionHtml(rule)) +
        '</div>' +
      '</div>'
    );
  }

  // 卡片的說明在條件加入後寫在條件列上一次，卡片本身不重複寫。同型別的條件不論從哪裡加入，都會顯示這段說明。
  function commonDescriptionHtml(rule) {
    var item = Ui.FILTER_COMMON_CONDITIONS.find(function (card) {
      return card.key === rule[COMMON_CARD_KEY] || (card.kind === 'type' && card.ref === rule.type);
    });
    return item && item.description ? '<p class="rule-explanation">' + Ui.esc(item.description) + '</p>' : '';
  }

  function compoundRuleHtml(rule, gi, path, insideVoucher, outerGroup) {
    function select(key, options, current) {
      return '<select data-compound-key="' + key + '" aria-label="' + (key === 'side' ? '判斷範圍' : '符合方式') + '">' + options.map(function (o) {
        return '<option value="' + o[0] + '"' + (current === o[0] ? ' selected' : '') + '>' + o[1] + '</option>';
      }).join('') + '</select>';
    }
    var config = rule.type === 'voucher' ? select('quantifier', [['any','至少一筆符合'],['all','全部符合'],['none','不存在符合']], rule.quantifier) +
      '<p class="rule-field__hint">以下條件由同一筆分錄判斷，再檢查整張傳票。</p>' :
      '<p class="rule-field__hint">以下條件由同一筆分錄判斷。</p>';
    var children = (rule.conditions || []).map(function (child, i) {
      // 子條件各自選連接方式，所以子條件之間的每一條分隔線都是 AND、OR 分段切換。
      var join = i ? '<div class="rule-join rule-join--switch rule-join--child" data-motion-key="join-' + motionKey(child, 'rule') + '">' +
          joinToggleHtml('data-child-join="' + i + '"', 'child-join-' + gi + '-' + String(path).replace(/\./g, '-') + '-' + i, child.join === 'OR' ? 'OR' : 'AND', '子條件連接方式') + '</div>' : '';
      return join + ruleRowHtml(child, { matchScope: 'row' }, gi, path + '.' + i, insideVoucher || rule.type === 'voucher');
    }).join('');
    // GL 沒有配對的欄位，以及前置條件不足的條件，照樣列在選單裡但不能選，選項後面寫出原因。
    var choices = Ui.FilterValues.groupedFields(Store.getState()).map(function (group) {
      return '<optgroup label="' + Ui.esc(group.label) + '">' + group.fields.map(function (f) {
        return '<option value="field:' + Ui.esc(f.id) + '"' + (f.mapped ? '' : ' disabled') + '>' + Ui.esc(f.optionLabel + (f.mapped ? '' : UNMAPPED_OPTION_SUFFIX)) + '</option>';
      }).join('') + '</optgroup>';
    }).join('');
    function typeChoice(type, label) {
      var note = requirementNote([{ type: type }]);
      return '<option value="type:' + type + '"' + (note ? ' disabled' : '') + '>' + Ui.esc(label + (note ? '（' + note + '）' : '')) + '</option>';
    }
    choices += typeChoice('accountSide', '科目分類') + typeChoice('drCrOnly', '借貸別') + typeChoice('manualAuto', '人工/自動分錄') +
      '<option value="type:group">子條件組</option>';
    if (rule.type === 'group' && !insideVoucher) { choices += '<option value="type:voucher">整張傳票條件</option>'; }
    return '<div class="rule-row rule-row--compound' + (FilterStep.selectedRule === rule ? ' rule-row--selected' : '') + '" data-motion-key="' + motionKey(rule, 'rule') + '" data-gi="' + gi + '" data-ri="' + path + '"><div class="filter-rule-heading">' +
      (FilterStep.selectedRule === rule ? '<span class="filter-rule-selected" data-motion="inline">選取中</span>' : '') + '<strong>' +
      (rule.type === 'voucher' ? '整張傳票條件' : '子條件組') + '</strong><button type="button" class="rule-row__remove" data-compound-remove aria-label="移除這條條件" title="移除這條條件">移除</button></div>' + config + children +
      '<label>加入子條件<select data-child-kind>' + choices + '</select></label><button type="button" class="btn btn--ghost btn--tiny" data-child-add aria-label="加入子條件">加入</button></div>';
  }

  // 條件本身缺少前置條件時，在卡片上寫出和後端相同的那句原因。每一種條件的原因都寫在這個位置，樣態選單只寫條件名稱。
  function requirementHintHtml(rule) {
    var note = ownRequirementNote(rule);
    return note ? '<p class="rule-field__hint">' + Ui.esc(note) + '</p>' : '';
  }

  // 樣態條件從哪裡加入：預篩選、常用篩選條件，其餘是自訂條件。常用篩選條件裡只有四張卡帶入樣態條件，
  // 它們各用一個專用的型別，所以看型別就知道來源。
  function patternSource(rule) {
    if (rule.type === 'prescreen') { return 'prescreen'; }
    return isPatternMenuCommonType(rule.type) ? 'common' : 'custom';
  }

  // 找出常用篩選條件專用型別對應的那張卡，讓條件列的樣態寫卡片名稱。
  function commonTypeCard(type) {
    return Ui.FILTER_COMMON_CONDITIONS.find(function (card) { return card.kind === 'type' && card.ref === type; }) || null;
  }

  // 條件列的「對象」下拉。目前只有樣態家族有這個下拉，用來選是哪一種樣態，其他家族回傳空字串。
  function ruleSubjectHtml(rule, family) {
    var state = Store.getState();
    if (family === 'field' && rule.type !== 'fieldValue') {
      return '';
    }
    if (family === 'account') { return ''; }
    if (family === 'pattern') {
      var selected = rule.type === 'prescreen' ? 'prescreen:' + rule.prescreenKey : rule.type;
      function option(value, label) { return '<option value="' + value + '"' + (value === selected ? ' selected' : '') + '>' + Ui.esc(label) + '</option>'; }
      // 下拉選單只列同一個來源的條件：從預篩選加入的只列預篩選條件，從常用篩選條件加入的只列常用篩選條件。
      // 自訂條件只有一種時不放下拉選單，列標題已經寫了它的名稱。
      var source = patternSource(rule);
      var options = source === 'prescreen'
        ? availablePrescreenKeys().map(function (o) { return { value: 'prescreen:' + o.value, label: Ui.prescreenConditionLabel(o.value) }; })
        : source === 'common'
          ? availableCommonTypes().map(function (t) { return { value: t.value, label: (commonTypeCard(t.value) || t).label }; })
          : patternTypeOptions().map(function (t) { return { value: t.value, label: t.label }; });
      var known = options.some(function (item) { return item.value === selected; });
      if (source === 'custom' && known && options.length < 2) { return ''; }
      // 目前這條條件不能用時，選單照樣寫它的名稱，原因寫在卡片上（requirementHintHtml）。類型已停用時選單寫停用的說明。
      var current = rule.type === 'prescreen'
        ? Ui.PRESCREEN_RULES.find(function (o) { return o.value === rule.prescreenKey; })
        : commonTypeCard(rule.type);
      var currentLabel = current && rule.type === 'prescreen' ? Ui.prescreenConditionLabel(rule.prescreenKey) : current ? current.label : null;
      var placeholder = !known ? '<option value="' + Ui.esc(selected) + '" selected disabled>' +
        Ui.esc(currentLabel || RETIRED_TYPE_NOTE) + '</option>' : '';
      // 左邊的列標題已經寫了來源，所以下拉選單不再重複標題。
      return '<select data-pattern-subject aria-label="樣態">' + placeholder +
        options.map(function (item) { return option(item.value, item.label); }).join('') +
      '</select>';
    }
    return '';
  }

  function bindGroupSelection(container, chooseTargetGroup) {
    container.querySelectorAll('[data-group-index]').forEach(function (well) {
      function choose(event) {
        if (!well.isConnected || event.target.closest('.rule-row') || event.target.closest('[data-group-index]') !== well) { return; }
        chooseTargetGroup(Number(well.dataset.groupIndex), true);
      }
      well.addEventListener('click', choose);
      well.addEventListener('focusin', choose);
      well.addEventListener('keydown', function (event) {
        if (event.target === well && (event.key === 'Enter' || event.key === ' ')) { event.preventDefault(); choose(event); }
      });
    });
  }

  // 移除一條條件後，焦點交給接替的條件的「移除」，先找下一條，再找上一條。這一層沒有條件了，就
  // 交給所在子條件組的「加入子條件」，再沒有就交給所在的那一組，焦點才不會落到整個頁面。
  // 要在移除之前呼叫，才找得到前後的條件。
  function focusAfterRuleRemoval(siblings, index, gi, row) {
    if (!global.JetFocus || !global.JetFocus.deferFirst) { return; }
    var selectors = [siblings[index + 1], siblings[index - 1]].filter(Boolean).map(function (rule) {
      return '.filter-workspace .rule-row[data-motion-key="' + motionKey(rule, 'rule') + '"] > .filter-rule-heading > .rule-row__remove';
    });
    var parentRow = row.parentElement && row.parentElement.closest('.rule-row');
    if (parentRow) {
      selectors.push('.filter-workspace .rule-row[data-motion-key="' + parentRow.getAttribute('data-motion-key') + '"] > label > [data-child-kind]');
    }
    selectors.push('.filter-workspace .scenario-set[data-motion-key="' + groupMotionKey(Store.getState().filter.draft.groups[gi]) + '"]');
    global.JetFocus.deferFirst(selectors);
  }

  function bindCompoundRule(row, siblings, index, gi) {
    var rule = siblings[index];
    function own(selector) { return Array.from(row.querySelectorAll(selector)).filter(function (el) { return el.closest('.rule-row') === row; }); }
    // 括號內的設定、子條件的增減或移除整個括號之後，確認卡片身分並更新自動名稱。
    function changed() {
      var draft = Store.getState().filter.draft;
      refreshAutomaticMetadata(draft);
      Store.setFilterDraft(draft);
    }
    own('[data-compound-key]').forEach(function (select) { select.addEventListener('change', function () { rule[select.getAttribute('data-compound-key')] = select.value; changed(); }); });
    own('[data-child-join]').forEach(function (radio) { radio.addEventListener('change', function () { if (!radio.checked) { return; } rule.conditions[Number(radio.getAttribute('data-child-join'))].join = radio.value; changed(); }); });
    own('[data-compound-remove]')[0].addEventListener('click', function () {
      focusAfterRuleRemoval(siblings, index, gi, row);
      siblings.splice(index, 1);
      changed();
    });
    own('[data-child-add]')[0].addEventListener('click', function () {
      var value = own('[data-child-kind]')[0].value;
      var fresh;
      if (value.indexOf('type:') === 0) {
        if (requirementNote([{ type: value.slice(5) }])) { return; }
        fresh = Ui.newFilterCondition(value.slice(5));
      } else {
        var f = Ui.FilterValues.fields(Store.getState()).find(function (field) { return field.id === value.slice(6); });
        if (!f || !f.mapped) { return; }
        fresh = Ui.FilterValues.create(f.type, f);
      }
      fresh.join = 'AND'; rule.conditions.push(fresh); changed();
    });
  }

  function legacyRulePolicyHtml(rule) {
    var note = '';
    if (rule.type === 'accountPair' || rule.type === 'specialAccountCategoryPair') {
      note = '範本分類留白的科目視為 Others，未在配對檔的科目不屬於任何分類。';
    }
    return note ? '<p class="filter-rule-notes rule-field__hint">' + Ui.esc(note) + '</p>' : '';
  }

  // 規則上某一側目前選取的分類身分。只認分類身分陣列，沒有陣列時視為尚未選取。
  function ruleCategoryIds(rule, idsKey) {
    return Array.isArray(rule[idsKey]) ? rule[idsKey] : [];
  }

  function categoryIdsLabel(state, ids) {
    return (ids || []).map(function (id) {
      return Ui.accountCategoryLabel(state, id);
    }).join(Ui.FILTER_CATEGORY_LIST_SEPARATOR);
  }

  // 「選取依據」屬於科目分類的上下層級，Ui.FEATURES.categoryHierarchy 是 true 時才畫出來。
  // 新條件用「包含下層分類」，分類都是平的一層時，它和「僅分類本身」選到的分類相同。
  function categorySelectionHtml(rule) {
    if (!Ui.FEATURES.categoryHierarchy) { return ''; }
    return '<label>選取依據<select data-rule-bind="categorySelection">' + [['role','相同分類用途'],['node','僅分類本身'],['subtree','包含下層分類']].map(function (item) {
      return '<option value="' + item[0] + '"' + ((rule.categorySelection || 'role') === item[0] ? ' selected' : '') + '>' + item[1] + '</option>';
    }).join('') + '</select></label>';
  }

  function categorySelectionModeLabel(rule) {
    return { node: '僅分類本身', subtree: '包含下層分類' }[rule.categorySelection] || '相同分類用途';
  }

  function actualCategoryLabels(rule, key) {
    return Ui.categorySelectionCategories(Store.getState(), ruleCategoryIds(rule, key), rule.categorySelection)
      .map(function (category) { return category.label; }).join(Ui.FILTER_CATEGORY_LIST_SEPARATOR) || '無';
  }

  // 借貸組合讀回會寫出的分類：借方錨定只看借方，貸方錨定只看貸方，其餘兩側都看。
  function pairSelectionIds(rule) {
    var ids = [];
    if (rule.type !== 'accountPair' || rule.pairMode !== 'creditAnchor') { ids = ids.concat(ruleCategoryIds(rule, 'debitCategoryIds')); }
    if (rule.type !== 'accountPair' || rule.pairMode !== 'debitAnchor') { ids = ids.concat(ruleCategoryIds(rule, 'creditCategoryIds')); }
    return ids;
  }

  // 判斷讀回要不要寫出選取依據與實際納入的分類。選的分類都沒有下層時不寫，判斷規則在 Ui.categorySelectionMatters。
  function categorySelectionShown(rule) {
    var ids = rule.type === 'accountSide' ? ruleCategoryIds(rule, 'categoryIds') : pairSelectionIds(rule);
    return Ui.categorySelectionMatters(Store.getState(), ids, rule.categorySelection);
  }

  function pairActualCategories(rule) {
    if (!Store.getState().accountCategory || !categorySelectionShown(rule)) { return ''; }
    var text = '';
    if (rule.type !== 'accountPair' || rule.pairMode !== 'creditAnchor') {
      text += '；借方實際納入分類：' + actualCategoryLabels(rule, 'debitCategoryIds');
    }
    if (rule.type !== 'accountPair' || rule.pairMode !== 'debitAnchor') {
      text += '；貸方實際納入分類：' + actualCategoryLabels(rule, 'creditCategoryIds');
    }
    return text;
  }

  function ruleControlsHtml(rule, gi, ri, sameRowChild) {
    return requirementHintHtml(rule) + ruleTypeControlsHtml(rule, gi, ri, sameRowChild);
  }

  function ruleTypeControlsHtml(rule, gi, ri, sameRowChild) {
    // 分類多選：每一側送出科目分類的分類身分陣列，在同一個 fieldset 裡用 checkbox 呈現。
    // 判定只看選了哪些類型，所以重複與順序都不影響結果，選兩個同類型和只選其中一個效果相同。
    function categoryMultiSelect(idsKey, legend) {
      var state = Store.getState();
      var selected = ruleCategoryIds(rule, idsKey);
      var view = categoryPickerView(rule, idsKey);
      view.focusKey = 'cat-' + gi + '-' + ri + '-' + idsKey;
      return Ui.categoryPickerHtml(state, selected, idsKey, legend, view);
    }

    switch (rule.type) {
      case 'fieldValue':
        return Ui.FilterValues.render(rule, Store.getState(), 'value-' + gi + '-' + ri);
      case 'accountSide':
        return categorySelectionHtml(rule) + '<select data-rule-bind="categoryMode" aria-label="科目條件">' +
          Ui.ACCOUNT_SIDE_MODE_OPTIONS.map(function (item) {
            return '<option value="' + item.value + '"' + (rule.categoryMode === item.value ? ' selected' : '') + '>' + item.label + '</option>';
          }).join('') + '</select>' +
          categoryMultiSelect('categoryIds', '指定分類') +
          '<p class="rule-field__hint">範本分類留白的科目視為 Others，未在配對檔的科目不屬於任何分類。</p>';
      case 'prescreen': {
        var hint = Ui.prescreenConditionHint(rule.prescreenKey);
        var explanationHtml = hint.text ? '<p class="rule-field__hint"' + (hint.calculation ? ' title="' + Ui.esc(hint.calculation) + '"' : '') + '>' +
          Ui.esc(hint.text) + '</p>' : '';
        // 缺期末財報準備日等前置條件時，原因由 requirementHintHtml 寫在卡片上，有準備日時這裡寫出比較的日期。
        if (rule.prescreenKey === 'prepPeriodApproval' && (Store.getState().project || {}).prepStartDate) {
          explanationHtml += '<p class="rule-field__hint">' + Ui.esc('期末財報準備日：' + (Store.getState().project || {}).prepStartDate) + '</p>';
        }
        return explanationHtml;
      }

      case 'drCrOnly':
        return '<select data-rule-bind="drCr">' +
          '<option value="debit"' + (rule.drCr !== 'credit' ? ' selected' : '') + '>僅借方</option>' +
          '<option value="credit"' + (rule.drCr === 'credit' ? ' selected' : '') + '>僅貸方</option>' +
        '</select>';

      case 'manualAuto':
        return '<select data-rule-bind="isManual">' +
          '<option value="true"' + (rule.isManual !== false && rule.isManual !== 'false' ? ' selected' : '') + '>人工分錄</option>' +
          '<option value="false"' + (rule.isManual === false || rule.isManual === 'false' ? ' selected' : '') + '>自動分錄</option>' +
        '</select>';

      case 'accountPair':
      case 'specialAccountCategoryPair': {
        // 借貸科目組合是一張卡，提供五種用白話寫的查找方式，分屬兩個 wire 型別（見 ACCOUNT_COMBINATION_OPTIONS）。
        // 選到另一個型別的查找方式時，由 bind 重建規則並保留兩側分類。錨定模式只顯示用到的那一側。
        var current = Ui.ACCOUNT_COMBINATION_OPTIONS.filter(function (o) { return o.type === rule.type && o.mode === rule.pairMode; })[0];
        var modeLabels = { drAndCr: '指定借方與貸方', drNotCr: '指定借方，排除貸方分類', notDrCr: '指定貸方，排除借方分類',
          debitAnchor: '指定借方，查看對方科目', creditAnchor: '指定貸方，查看對方科目', exact: '指定借方與貸方（舊格式）' };
        var pairSelect = '<div class="filter-account-pair"><label class="filter-pair-mode">查找方式<select data-pair-selection>' + Ui.ACCOUNT_COMBINATION_OPTIONS.filter(function (o) {
            return !o.legacy || (current && current.legacy);
          }).map(function (o) {
            var selected = current && o.type === current.type && o.mode === current.mode;
            return '<option value="' + o.type + '|' + o.mode + '"' + (selected ? ' selected' : '') + '>' + Ui.esc(modeLabels[o.mode] || o.label) + '</option>';
          }).join('') + '</select></label>';
        var showDebit = rule.type !== 'accountPair' || rule.pairMode !== 'creditAnchor';
        var showCredit = rule.type !== 'accountPair' || rule.pairMode !== 'debitAnchor';
        return pairSelect +
          (showDebit ? categoryMultiSelect('debitCategoryIds', rule.pairMode === 'notDrCr' ? '整張傳票不得有這些借方分類' : '借方分類') : '') +
          (showCredit ? categoryMultiSelect('creditCategoryIds', rule.pairMode === 'drNotCr' ? '整張傳票不得有這些貸方分類' : '貸方分類') : '') +
          '<details class="filter-rule-help" data-rule-help' + disclosureAttributes('rule-help-' + motionKey(rule, 'rule')) + '><summary>查找說明</summary><p class="filter-pair-result">' + (rule.pairMode === 'drNotCr' ? '整張傳票沒有這些貸方分類時，結果列出符合的借方分錄及同傳票全部貸方分錄。' : rule.pairMode === 'notDrCr' ? '整張傳票沒有這些借方分類時，結果列出符合的貸方分錄及同傳票全部借方分錄。' :
            rule.pairMode === 'debitAnchor' ? '結果列出符合的借方分錄及同傳票全部貸方分錄。' : rule.pairMode === 'creditAnchor' ? '結果列出符合的貸方分錄及同傳票全部借方分錄。' : '結果列出同傳票符合分類的借方與貸方分錄。') + '</p>' + commonDescriptionHtml(rule) + legacyRulePolicyHtml(rule) + '</details></div>';
      }

      case 'entityFrequency': {
        function countSelect(key, label, items) {
          return '<label>' + label + '<select data-rule-bind="' + key + '">' + items.map(function (item) {
            return '<option value="' + item[0] + '"' + (rule[key] === item[0] ? ' selected' : '') + '>' + Ui.esc(item[1]) + '</option>';
          }).join('') + '</select></label>';
        }
        return countSelect('field', '統計對象', ['accountNumber', 'createdBy', 'approvedBy'].map(function (key) { return [key, Ui.glFieldLabel(key)]; })) +
          countSelect('countUnit', '計算單位', [['entries', '分錄筆數'], ['vouchers', '傳票張數（同號只算一張）']]) +
          countSelect('countOperator', '比較方式', [['equals', '等於'], ['lessThan', '小於'], ['greaterThan', '大於'], ['between', '介於'],
            ['lessThanOrEqual', '小於或等於'], ['greaterThanOrEqual', '大於或等於']]) +
          '<input type="number" data-rule-bind="countFrom" min="0" step="1" aria-label="統計次數或區間下限" value="' + Ui.esc(rule.countFrom) + '">' +
          (rule.countOperator === 'between' ? '<span>至</span><input type="number" data-rule-bind="countTo" min="0" step="1" aria-label="統計區間上限" value="' + Ui.esc(rule.countTo) + '"><span>含兩個端點</span>' : '') +
          '<p class="rule-explanation">在 GL 中依匯入後的科目或人員分組，空白欄位不列入。' +
          (rule.countUnit === 'vouchers'
            ? '傳票號碼空白的分錄不算張數，只有這種分錄時算 0 張。'
            : '') + '</p>';
      }

      case 'revenueDebitNearQuarterEnd':
        return '<span class="rule-row__field-label" title="總帳日期落在曆年季底或查核期末前指定天數內的收入借方分錄">季底或查核期末前</span>' +
          '<input type="number" data-rule-bind="windowDays" min="1" max="92" step="1" placeholder="天數" value="' +
            Ui.esc(rule.windowDays) + '">' +
          '<span class="rule-row__sep">天內借記收入</span>';

      case 'revenueWithoutNormalCounterpart':
        return '<span class="rule-row__field-label" title="貸方為收入，但同一張傳票沒有應收或預收的借方分錄">貸方為收入但借方非一般對方科目</span>';

      case 'manualRevenueEntry':
        return '<span class="rule-row__field-label" title="科目為收入且為人工分錄">收入的人工分錄</span>';

      case 'preparerEqualsApprover':
        return '<span class="rule-row__field-label" title="同一張傳票的建立人員與核准人員相同">編製人員與核准人員相同</span>';

      default:
        return '';
    }
  }

  function isExplicitVoucherCondition(rule) {
    return rule.type === 'voucher' || rule.type === 'group' && (rule.conditions || []).length > 0 && rule.conditions.every(isExplicitVoucherCondition);
  }

  function containsExplicitVoucherCondition(rule) {
    return rule.type === 'voucher' || (rule.conditions || []).some(containsExplicitVoucherCondition);
  }

  // 這裡算出的日期區間只用在讀回，實際命中仍由後端 QuarterEndWindows 計算。
  function quarterEndSummary(rule) {
    var text = '季底或查核期末前 ' + (rule.windowDays || '…') + ' 天借記收入';
    var project = Store.getState().project || {}, days = Number(rule.windowDays);
    if (!project.periodStart || !project.periodEnd || days < 1 || days > 92) { return text; }
    var start = new Date(project.periodStart + 'T00:00:00Z'), end = new Date(project.periodEnd + 'T00:00:00Z');
    if (!Number.isFinite(start.getTime()) || !Number.isFinite(end.getTime()) || start > end) { return text; }
    var windows = [], day = 86400000;
    for (var year = start.getUTCFullYear(); year <= end.getUTCFullYear(); year++) {
      [3, 6, 9, 12].forEach(function (month) {
        var q = Date.UTC(year, month, 0), from = q - (days - 1) * day;
        if (q >= start.getTime() && from <= end.getTime()) { windows.push([from, q]); }
      });
    }
    windows.push([end.getTime() - (days - 1) * day, end.getTime()]);
    windows.sort(function (a, b) { return a[0] - b[0]; });
    var merged = [];
    windows.forEach(function (w) {
      var last = merged[merged.length - 1];
      if (last && w[0] <= last[1] + day) { last[1] = Math.max(last[1], w[1]); } else { merged.push(w); }
    });
    return text + '；日期區間：' + merged.map(function (w) { return new Date(w[0]).toISOString().slice(0, 10) + '～' + new Date(w[1]).toISOString().slice(0, 10); }).join('、');
  }

  function ruleSummaryLabel(rule, index, compact) {
    var prefix = index === 0 ? '' : (effectiveConditionJoin(rule) === 'OR' ? '或 ' : '且 ');
    if ((rule.type === 'accountPair' || rule.type === 'specialAccountCategoryPair') && categorySelectionShown(rule)) {
      prefix += categorySelectionModeLabel(rule) + '：';
    }
    switch (rule.type) {
      case 'group':
      case 'voucher': {
        if (isNonBusinessDayBracket(rule)) { return prefix + Ui.FILTER_COMMON_ATOM_LABELS.nonBusinessDay; }
        if (isLegacyWeekendHolidayBracket(rule)) { return prefix + '（週末過帳 或 假日過帳）'; }
        var expr = '';
        (rule.conditions || []).forEach(function (child) {
          var atom = ruleSummaryLabel(child, 0, compact);
          expr = expr ? '（' + expr + (effectiveConditionJoin(child) === 'OR' ? ' 或 ' : ' 且 ') + atom + '）' : atom;
        });
        var head = rule.type === 'voucher' ? '整張傳票' +
          ({ any: '至少一筆符合', all: '全部符合（至少有一筆）', none: '不存在符合' }[rule.quantifier] || '') + '：' : '';
        if (rule.type === 'voucher') { return prefix + head + (rule.conditions.length === 1 ? expr : '同一分錄（' + expr + '）'); }
        var scope = rule.conditions.length > 0 && rule.conditions.every(isExplicitVoucherCondition) ? '同張傳票'
          : rule.conditions.some(containsExplicitVoucherCondition) ? '條件組合' : '同一分錄';
        return prefix + scope + '（' + expr + '）';
      }
      case 'fieldValue':
        return prefix + Ui.FilterValues.summary(rule, Store.getState(), compact);
      case 'accountSide': {
        var categories = categoryIdsLabel(Store.getState(), rule.categoryIds);
        var text = '尚未選擇分類條件';
        if (rule.categoryMode === 'is') { text = '科目屬於「' + categories + '」'; }
        if (rule.categoryMode === 'isNot') { text = '科目不屬於「' + categories + '」'; }
        if (!categorySelectionShown(rule)) { return prefix + text; }
        return prefix + text + '（' + categorySelectionModeLabel(rule) + '）' +
          (Store.getState().accountCategory ? '；實際納入分類：' + actualCategoryLabels(rule, 'categoryIds') : '');
      }
      case 'prescreen': {
        var hit = Ui.PRESCREEN_RULES.filter(function (o) { return o.value === rule.prescreenKey; })[0];
        var preparationDate = (Store.getState().project || {}).prepStartDate;
        // 「分錄金額中有連續 0 的尾數」知道個數時寫成「金額尾數連續 N 個 0」，和後端 FilterConditionRenderer 同一寫法。
        return prefix + '預篩選：' + (hit ? Ui.prescreenConditionLabel(rule.prescreenKey) : Ui.RETIRED_CONDITION_LABEL) +
          (rule.prescreenKey === 'prepPeriodApproval' && preparationDate ? '（' + preparationDate + ' 起，含當日）' : '');
      }
      case 'drCrOnly':
        return prefix + (rule.drCr === 'credit' ? '僅貸方' : '僅借方');
      case 'manualAuto':
        return prefix + (rule.isManual === false || rule.isManual === 'false' ? '自動分錄' : '人工分錄');
      case 'accountPair': {
        var pairMode = Ui.ACCOUNT_PAIR_MODE_OPTIONS.filter(function (o) { return o.value === rule.pairMode; })[0];
        var pairState = Store.getState();
        var pairDebit = categoryIdsLabel(pairState, ruleCategoryIds(rule, 'debitCategoryIds'));
        var pairCredit = categoryIdsLabel(pairState, ruleCategoryIds(rule, 'creditCategoryIds'));
        var pairDetail = rule.pairMode === 'debitAnchor'
          ? '借方 ' + pairDebit
          : (rule.pairMode === 'creditAnchor'
            ? '貸方 ' + pairCredit
            : '借方 ' + pairDebit + '，貸方 ' + pairCredit);
        return prefix + '借貸科目組合：' + (pairMode ? pairMode.label : Ui.RETIRED_CONDITION_LABEL) + '（' + pairDetail + '）' + pairActualCategories(rule);
      }
      case 'specialAccountCategoryPair': {
        var specialMode = Ui.SPECIAL_PAIR_MODE_OPTIONS.filter(function (o) { return o.value === rule.pairMode; })[0];
        var specialState = Store.getState();
        return prefix + '借貸科目組合：' + (specialMode ? specialMode.label : Ui.RETIRED_CONDITION_LABEL) + '（借方 ' +
          categoryIdsLabel(specialState, ruleCategoryIds(rule, 'debitCategoryIds')) +
          '，貸方 ' +
          categoryIdsLabel(specialState, ruleCategoryIds(rule, 'creditCategoryIds')) + '）' + pairActualCategories(rule);
      }
      case 'entityFrequency':
        return prefix + 'GL 中「' + Ui.glFieldLabel(rule.field) + '」' +
          (rule.countUnit === 'vouchers' ? '傳票張數（同號只算一張）' : '分錄筆數') + ' ' +
          ({ equals: '等於', lessThan: '小於', greaterThan: '大於', between: '介於', lessThanOrEqual: '小於或等於', greaterThanOrEqual: '大於或等於' }[rule.countOperator] || '') +
          ' ' + rule.countFrom + (rule.countOperator === 'between' ? '～' + rule.countTo + '（含端點）' : '');
      case 'revenueDebitNearQuarterEnd':
        return prefix + quarterEndSummary(rule);
      case 'revenueWithoutNormalCounterpart':
        return prefix + '貸方為收入但借方非一般對方科目';
      case 'manualRevenueEntry':
        return prefix + '收入之人工分錄';
      case 'preparerEqualsApprover':
        return prefix + '編製人員與核准人員相同';
      default:
        return prefix + Ui.RETIRED_CONDITION_LABEL;
    }
  }

  // 有多組時，條件總覽標題的同一列寫「加入到第 1、2、3 組」。組號用和 AND、OR 同一種分段切換，按一下就換成加入那一組，
  // 右側選取的組也跟著換，點右側的組時這裡也會跟著換。要加入哪一組只記在這一個選擇上。
  // 「加入到第」與「組」只是畫面上的字，螢幕報讀軟體讀的是單選鈕群組的「加入到」與每一格的「第 N 組」。
  function conditionTargetHtml(draft) {
    var groups = draft.groups.map(function (group, index) { return { group: group, index: index }; });
    if (groups.length < 2) { return ''; }
    var active = activeEditableGroup(draft);
    return '<div class="filter-target" data-motion-key="target" data-motion="inline">' +
      '<span class="filter-target__lead" aria-hidden="true">加入到第</span>' +
      '<span class="join-toggle filter-target__groups" role="radiogroup" aria-label="加入到">' + groups.map(function (item, position) {
        return '<label class="join-toggle__option"><input type="radio" name="filter-condition-target" value="' + item.index + '" data-condition-target' +
          ' aria-label="第 ' + (position + 1) + ' 組"' + (item.group === active ? ' checked' : '') + '><span>' + (position + 1) + '</span></label>';
      }).join('') + '</span>' +
      '<span class="filter-target__tail" aria-hidden="true">組</span></div>';
  }

  // 這些規則鍵會改變同一列要顯示哪些控制項，改動後必須重繪，否則畫面會停在舊的輸入框組合。
  var STRUCTURAL_RULE_KEYS = ['pairMode', 'categoryMode', 'countUnit', 'countOperator'];

  // 綁定條件組與條件列的事件，包括加入目標、組的增刪與連接方式，以及每一列的控制項。
  function bindConditionRows(container) {
    var targetOptions = container.querySelectorAll('[data-condition-target]');
    targetOptions.forEach(function (radio) {
      radio.addEventListener('change', function () { if (radio.checked) { chooseTargetGroup(Number(radio.value), true); } });
    });
    bindGroupSelection(container, chooseTargetGroup);
    // 只同步加入目標與它在畫面上的呈現，不重建正在輸入的條件，也不移動焦點或捲軸。
    function chooseTargetGroup(gi, clearSelection) {
      var draft = Store.getState().filter.draft;
      setActiveGroup(draft, draft.groups[gi]);
      if (clearSelection) {
        FilterStep.selectedRule = null;
        container.querySelectorAll('.rule-row--selected').forEach(function (row) { row.classList.remove('rule-row--selected'); });
        container.querySelectorAll('.filter-rule-selected:not([data-motion-folding])').forEach(dropRuleBadge);
      }
      // 「加入到第 N 組」換到另一格。下面換掉組框的 class 時，滑動的選取標示會跟著重新定位。
      targetOptions.forEach(function (radio) { radio.checked = Number(radio.value) === gi; });
      container.querySelectorAll('[data-group-index]').forEach(function (well) {
        var active = Number(well.dataset.groupIndex) === gi;
        well.classList.toggle('scenario-set--active', active);
        well.setAttribute('aria-current', String(active));
        well.querySelector('.filter-group-selected').hidden = !active;
      });
      // 條件總覽三個分頁的「加入」與「已加入」跟著換成這一組的狀態，只換掉狀態變了的列。
      refreshConditionKeys(container, draft);
    }
    // 「條件組」按鈕新增一個可編輯群組（一個 set）。新組的 join 沿用目前的組間運算子，因為畫面上只有一個組間運算子。
    // 如果寫死 'OR'，使用者已改成 AND 時，切換會顯示 AND，新組卻帶著 OR 送出。
    // 從一組加到第二組時還沒有組間運算子，scenarioJoin 用預設的 OR，和切換第一次出現時顯示的一致。
    var addSetBtn = container.querySelector('[data-action="add-set"]');
    if (addSetBtn) {
      addSetBtn.addEventListener('click', function () {
        var draft = Store.getState().filter.draft;
        // 把編輯器上已顯示的空白第一組實際建立到草稿裡。
        if (draft.groups.length === 0) {
          var first = { join: 'AND', matchScope: 'row', conditions: [] };
          keepMotionKey(EMPTY_FIRST_GROUP, first);
          draft.groups.unshift(first);
        }
        var fresh = { join: scenarioJoin(draft), matchScope: 'row', conditions: [] };
        draft.groups.push(fresh);
        setActiveGroup(draft, fresh); // 新組就是新的加入位置，所以設為作用中
        FilterStep.selectedRule = null;
        Store.setFilterDraft(draft);
        // 新組已經是條件總覽「加入到」的那一組，直接在右側呈現它，焦點也不會跳回頁首。
        if (global.JetFocus) { global.JetFocus.defer(function () {
          var workbench = document.querySelector('.filter-workbench');
          if (workbench && global.getComputedStyle(workbench).gridTemplateColumns.split(' ').length === 1) {
            var chosen = Array.prototype.filter.call(document.querySelectorAll('.filter-workspace [data-condition-target]'), function (radio) { return radio.checked; })[0];
            return chosen || document.querySelector('.filter-workspace [data-condition-source]');
          }
          return document.querySelector('.filter-workspace [data-group-index="' + draft.groups.indexOf(fresh) + '"]');
        }); }
      });
    }

    // 清除只影響這一組的草稿，組間關係、其他組與使用者手寫的情境資訊都保留。
    container.querySelectorAll('[data-action="clear-set"]').forEach(function (button) {
      button.addEventListener('click', function () {
        var draft = Store.getState().filter.draft;
        var gi = Number(button.getAttribute('data-gi'));
        var group = draft.groups[gi];
        if (!group || !group.conditions.length) { return; }
        var fresh = { join: group.join, matchScope: 'row', conditions: [] };
        keepMotionKey(group, fresh);
        draft.groups[gi] = fresh;
        setActiveGroup(draft, fresh);
        FilterStep.selectedRule = null;
        refreshAutomaticMetadata(draft);
        Store.setFilterDraft(draft);
        // 清除後這一組的「清除」不能按，焦點交給這一組。
        if (global.JetFocus && global.JetFocus.deferFirst) {
          global.JetFocus.deferFirst(['.filter-workspace .scenario-set[data-motion-key="' + groupMotionKey(fresh) + '"]']);
        }
      });
    });

    // 「移除」從草稿拿掉這個可編輯群組（一個 set）。只剩一組時，組標頭不顯示「已選取」與「移除」。
    // 移除作用中的組時重新指定作用中的組（退回最後一組），確保一定有一個有效的加入位置。
    container.querySelectorAll('[data-action="remove-set"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var draft = Store.getState().filter.draft;
        var gi = Number(btn.getAttribute('data-gi'));
        // 焦點交給下一組，沒有就上一組，都沒有時交給「新增條件組」。
        var successors = [draft.groups[gi + 1], draft.groups[gi - 1]].filter(Boolean).map(function (group) {
          return '.filter-workspace .scenario-set[data-motion-key="' + groupMotionKey(group) + '"]';
        }).concat(['.filter-workspace [data-action="add-set"]']);
        draft.groups.splice(gi, 1);
        setActiveGroup(draft, activeEditableGroup(draft));
        refreshAutomaticMetadata(draft);
        Store.setFilterDraft(draft);
        if (global.JetFocus && global.JetFocus.deferFirst) { global.JetFocus.deferFirst(successors); }
      });
    });

    container.querySelectorAll('[data-set-combinator], [data-set-join]').forEach(function (control) {
      var kind = control.hasAttribute('data-set-join') ? 'join' : 'combinator';
      var groupIndex = control.hasAttribute('data-set-join') ? control.dataset.setJoinIndex : control.dataset.gi;
      control.setAttribute('data-focus-key', 'filter-group-' + groupIndex + '-' + kind + '-' + control.value);
    });

    // 組內的 AND、OR 分段切換，每組一個，把 data-gi 指定的那一組裡每條 rule 的 join 設成選中的值。
    // 子條件組和其他條件一樣跟著這一組的設定，已儲存情境裡的非營業日括號與「週末或假日」括號也一樣。
    // 括號內子條件之間的連接由子條件自己的 join 決定，這裡不會改到。
    container.querySelectorAll('[data-set-combinator]').forEach(function (radio) {
      radio.addEventListener('change', function () {
        if (!radio.checked) { return; }
        var value = radio.value;
        var draft = Store.getState().filter.draft;
        var group = draft.groups[Number(radio.getAttribute('data-gi'))];
        if (!group) { return; }
        group.conditions.forEach(function (r) { r.join = value; });
        Store.setFilterDraft(draft);
      });
    });

    // 條件組之間的連接器（AND、OR 分段切換）：整個情境只有一個組間運算子，所以把所有群組的 join 設成同一個值。
    // 重新開啟的已儲存情境（__preserveJoins）例外，只改這個連接器對應的那一組。
    container.querySelectorAll('[data-set-join]').forEach(function (radio) {
      radio.addEventListener('change', function () {
        if (!radio.checked) { return; }
        var value = radio.value;
        var draft = Store.getState().filter.draft;
        if (draft.__preserveJoins) { draft.groups[Number(radio.dataset.setJoinIndex)].join = value; }
        else { draft.groups.forEach(function (g) { g.join = value; }); }
        Store.setFilterDraft(draft);
      });
    });

    container.querySelectorAll('.rule-row').forEach(function (row) {
      var gi = Number(row.getAttribute('data-gi'));
      var path = row.getAttribute('data-ri').split('.').map(Number);
      var ri = path.pop();
      var currentRules = Store.getState().filter.draft.groups[gi].conditions;
      path.forEach(function (index) { currentRules = currentRules[index].conditions; });
      function patchCurrent(patch) {
        Object.assign(currentRules[ri], patch);
        Store.patchFilterCondition(gi, path.length ? path[0] : ri, {});
      }
      var currentRule = currentRules[ri];
      function selectCurrentRule(event) {
        if (!row.isConnected || event.target.closest('.rule-row') !== row || FilterStep.selectedRule === currentRule) { return; }
        var draft = Store.getState().filter.draft;
        if (activeEditableGroup(draft) !== draft.groups[gi]) { chooseTargetGroup(gi, false); }
        FilterStep.selectedRule = currentRule;
        container.querySelectorAll('.rule-row--selected').forEach(function (item) { item.classList.remove('rule-row--selected'); });
        container.querySelectorAll('.filter-rule-selected:not([data-motion-folding])').forEach(dropRuleBadge);
        row.classList.add('rule-row--selected');
        var badge = document.createElement('span');
        badge.className = 'filter-rule-selected'; badge.textContent = '選取中';
        badge.setAttribute('data-motion', 'inline');
        row.querySelector('.filter-rule-heading').prepend(badge);
        // 「選取中」從左邊打開、換到別條時收回去（出現與消失都要有動態）。
        if (global.JetMotion && typeof global.JetMotion.enter === 'function') { global.JetMotion.enter(badge); }
      }
      row.addEventListener('click', selectCurrentRule);
      row.addEventListener('focusin', selectCurrentRule);
      if (currentRule.type === 'group' || currentRule.type === 'voucher') {
        bindCompoundRule(row, currentRules, ri, gi);
        return;
      }
      // 設定 app.js 用的明確焦點鍵，讓篩選方式或訊號選單重繪後，焦點仍留在原來的控制項。
      ['data-pattern-subject', 'data-account-subject', 'data-value-kind', 'data-value-polarity', 'data-rule-bind', 'data-value-key'].forEach(function (attribute) {
        row.querySelectorAll('[' + attribute + ']').forEach(function (control) {
          if (!control.hasAttribute('data-focus-key')) {
            control.setAttribute('data-focus-key', 'filter-' + gi + '-' + row.getAttribute('data-ri') + '-' + attribute + '-' + control.getAttribute(attribute));
          }
        });
      });

      // 換掉這一列的規則，家族內換對象時使用。新規則沿用舊規則的 join，但不帶舊規則的卡片身分。換掉之後重算自動命名。
      function replaceRule(build) {
        var draft = Store.getState().filter.draft;
        var old = currentRules[ri];
        var fresh = build(old);
        fresh.join = old.join;
        if (['accountSide','accountPair','specialAccountCategoryPair'].indexOf(old.type) >= 0 &&
            ['accountSide','accountPair','specialAccountCategoryPair'].indexOf(fresh.type) >= 0) {
          fresh.categorySelection = old.categorySelection || 'role';
        }
        keepMotionKey(old, fresh);
        currentRules[ri] = fresh;
        if (FilterStep.selectedRule === old) { FilterStep.selectedRule = fresh; }
        refreshAutomaticMetadata(draft);
        Store.setFilterDraft(draft);
      }
      Ui.FilterValues.bind(row.querySelector('.value-editor'), currentRule, Store.getState(), function (structural) {
        if (structural) {
          // 比較方式改變可能讓卡片帶入的條件變成別的條件，例如把「非營業日之分錄」帶入的條件改成週末。
          var structuralDraft = Store.getState().filter.draft;
          refreshAutomaticMetadata(structuralDraft);
          Store.setFilterDraft(structuralDraft);
        }
        else { patchCurrent({}); softRefreshReadback(container); softExpirePreviewPane(container); softRefreshGate(container); }
      });

      // 樣態下拉只列同一個來源的條件。在預篩選條件之間切換時只換規則鍵，換成其他型別時重建那一列。
      // 從常用篩選條件的卡片加入的條件換成另一張卡的型別時，改記成那一張卡，卡片的已選狀態與預設動機跟著換。
      var patternSubject = row.querySelector('[data-pattern-subject]');
      if (patternSubject) {
        patternSubject.addEventListener('change', function () {
          var value = patternSubject.value;
          var old = currentRules[ri];
          if (value.indexOf('prescreen:') === 0) {
            var key = value.slice('prescreen:'.length);
            if (old.type === 'prescreen') {
              patchCurrent({ prescreenKey: key });
              refreshAutomaticMetadata(Store.getState().filter.draft);
              Store.touch();
              return;
            }
            replaceRule(function () { var fresh = Ui.newFilterCondition('prescreen'); fresh.prescreenKey = key; return fresh; });
            return;
          }
          if (value === old.type) { return; }
          replaceRule(function () {
            var fresh = Ui.newFilterCondition(value);
            var card = commonTypeCard(value);
            if (old[COMMON_CARD_KEY] && card) { fresh[COMMON_CARD_KEY] = card.key; }
            return fresh;
          });
        });
      }
      row.querySelector('[data-action="remove-rule"]').addEventListener('click', function () {
        var draft = Store.getState().filter.draft;
        focusAfterRuleRemoval(currentRules, ri, gi, row);
        currentRules.splice(ri, 1);
        // 使用者手改過的名稱與動機有旗標保留，自動產生的文字則依剩下的條件重算。
        refreshAutomaticMetadata(draft);
        Store.setFilterDraft(draft);
      });

      // 分類多選：把同一側所有已勾選的分類身分組成一個陣列，重複的只留一個，順序不影響判定。
      // 判定只看這個陣列，所以這裡不另外寫入單選的分類欄位。
      row.querySelectorAll('[data-category-picker]').forEach(function (picker) {
        Ui.bindCategoryPicker(picker, Store.getState(), categoryPickerView(currentRules[ri], picker.getAttribute('data-category-picker')));
      });
      row.querySelectorAll('[data-category-bind]').forEach(function (checkbox) {
        checkbox.addEventListener('change', function () {
          var key = checkbox.getAttribute('data-category-bind');
          var selected = [];
          row.querySelectorAll('[data-category-bind="' + key + '"]').forEach(function (item) {
            if (item.checked && selected.indexOf(item.value) < 0) { selected.push(item.value); }
          });
          var patch = {};
          patch[key] = selected;
          patchCurrent(patch);
          softRefreshReadback(container);
          softExpirePreviewPane(container);
          softRefreshGate(container);
        });
      });

      // 借貸科目組合的查找方式分屬兩個 wire 型別。換到另一個型別時重建規則，保留兩側分類與 join。同一個型別內只 patch pairMode。
      var pairSelection = row.querySelector('[data-pair-selection]');
      if (pairSelection) {
        pairSelection.addEventListener('change', function () {
          var parts = pairSelection.value.split('|'), draft = Store.getState().filter.draft;
          var old = currentRules[ri];
          if (parts[0] !== old.type) {
            var fresh = Ui.newFilterCondition(parts[0]);
            fresh.join = old.join; fresh.pairMode = parts[1]; fresh.categorySelection = old.categorySelection;
            fresh.debitCategoryIds = (old.debitCategoryIds || []).slice(); fresh.creditCategoryIds = (old.creditCategoryIds || []).slice();
            if (old[COMMON_CARD_KEY]) { fresh[COMMON_CARD_KEY] = old[COMMON_CARD_KEY]; }
            keepMotionKey(old, fresh);
            currentRules[ri] = fresh;
            if (FilterStep.selectedRule === old) { FilterStep.selectedRule = fresh; }
            refreshAutomaticMetadata(draft);
            Store.setFilterDraft(draft);
          } else {
            patchCurrent({ pairMode: parts[1] });
            refreshAutomaticMetadata(Store.getState().filter.draft);
            Store.touch();
          }
        });
      }
      row.querySelectorAll('[data-rule-bind]').forEach(function (control) {
        var key = control.getAttribute('data-rule-bind');
        // 值的編輯聽 input 事件，輸入時馬上更新。patchFilterCondition 只改資料、不重建面板，焦點才不會跑掉。
        // 接著由 softRefreshReadback 馬上更新「篩選條件：」後面的條件式，用 change 的話要等下次重繪才會更新。
        // 另外把預覽面板換成已失效的空狀態，免得讀回已經是新值，預覽卻還停在舊的命中數。
        control.addEventListener('input', function () {
          var patch = {};
          patch[key] = control.value;
          patchCurrent(patch);
          // 結構性的選擇（配對模式、科目條件、計算單位與比較方式）會改變這一列該顯示哪些輸入框，
          // 所以要重繪面板。一般的值編輯仍然只 patch，才能保住輸入焦點。
          if (STRUCTURAL_RULE_KEYS.indexOf(key) >= 0) {
            Store.touch();
            return;
          }
          softRefreshReadback(container);
          softExpirePreviewPane(container);
          softRefreshGate(container);
        });
      });
    });

  }

  // 掛到共用的 FilterStep，供其他檔案與測試取用。
  FilterStep.dropRuleBadge = dropRuleBadge;
  FilterStep.RULE_FAMILIES = RULE_FAMILIES;
  FilterStep.PATTERN_PARAM_TYPES = PATTERN_PARAM_TYPES;
  FilterStep.patternTypeOptions = patternTypeOptions;
  FilterStep.ruleFamily = ruleFamily;
  FilterStep.isNonBusinessDayBracket = isNonBusinessDayBracket;
  FilterStep.isLegacyWeekendHolidayBracket = isLegacyWeekendHolidayBracket;
  FilterStep.joinToggleHtml = joinToggleHtml;
  FilterStep.ruleJoinHtml = ruleJoinHtml;
  FilterStep.setWellHtml = setWellHtml;
  FilterStep.interSetConnectorHtml = interSetConnectorHtml;
  FilterStep.setsHtml = setsHtml;
  FilterStep.exprJoin = exprJoin;
  FilterStep.effectiveConditionJoin = effectiveConditionJoin;
  FilterStep.hasMixedEffectiveConditionJoins = hasMixedEffectiveConditionJoins;
  FilterStep.groupReadBackExpressionHtml = groupReadBackExpressionHtml;
  FilterStep.readBackHtml = readBackHtml;
  FilterStep.readBackExpressionHtml = readBackExpressionHtml;
  FilterStep.readBackPlainText = readBackPlainText;
  FilterStep.draftConditionCounts = draftConditionCounts;
  FilterStep.scenarioBuilderHtml = scenarioBuilderHtml;
  FilterStep.ruleRowHtml = ruleRowHtml;
  FilterStep.commonDescriptionHtml = commonDescriptionHtml;
  FilterStep.compoundRuleHtml = compoundRuleHtml;
  FilterStep.requirementHintHtml = requirementHintHtml;
  FilterStep.patternSource = patternSource;
  FilterStep.commonTypeCard = commonTypeCard;
  FilterStep.ruleSubjectHtml = ruleSubjectHtml;
  FilterStep.bindGroupSelection = bindGroupSelection;
  FilterStep.focusAfterRuleRemoval = focusAfterRuleRemoval;
  FilterStep.bindCompoundRule = bindCompoundRule;
  FilterStep.legacyRulePolicyHtml = legacyRulePolicyHtml;
  FilterStep.ruleCategoryIds = ruleCategoryIds;
  FilterStep.categoryIdsLabel = categoryIdsLabel;
  FilterStep.categorySelectionHtml = categorySelectionHtml;
  FilterStep.pairSelectionIds = pairSelectionIds;
  FilterStep.categorySelectionShown = categorySelectionShown;
  FilterStep.categorySelectionModeLabel = categorySelectionModeLabel;
  FilterStep.actualCategoryLabels = actualCategoryLabels;
  FilterStep.pairActualCategories = pairActualCategories;
  FilterStep.ruleControlsHtml = ruleControlsHtml;
  FilterStep.ruleTypeControlsHtml = ruleTypeControlsHtml;
  FilterStep.isExplicitVoucherCondition = isExplicitVoucherCondition;
  FilterStep.containsExplicitVoucherCondition = containsExplicitVoucherCondition;
  FilterStep.quarterEndSummary = quarterEndSummary;
  FilterStep.ruleSummaryLabel = ruleSummaryLabel;
  FilterStep.conditionTargetHtml = conditionTargetHtml;
  FilterStep.STRUCTURAL_RULE_KEYS = STRUCTURAL_RULE_KEYS;
  FilterStep.bindConditionRows = bindConditionRows;
})(window);
