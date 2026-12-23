/*
  第三步：欄位配對。
  這一步由使用者逐項手動選取每個 JET 邏輯欄位對應的來源欄位，提交時的標準化在後端執行。

  每個資料集（GL 或 TB）的畫面狀態如下：
    未匯入：顯示警示，提示使用者先匯入資料。
    草稿：顯示編輯表格，以及預覽與確認配對按鈕。
    已提交：顯示配對摘要與來源資料，可展開簡易清單查看每個欄位的配對。
            卡片底部有「資料預覽」與「重新配對」兩個動作。
            GL 的日期提醒裡，處理方式是列入 GL(未納入測試) 的那一則，另有一個打開那份資料的「資料預覽」按鈕。
    草稿偏離：顯示編輯表格、「配對已修改」提示，以及重新確認配對與取消變更按鈕。
    來源變更失效：顯示草稿，以及說明來源資料已變更、請檢查配對後再確認的橫幅。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;

  // 記錄使用者是否按了「重新配對」。按了之後，即使已提交且草稿沒有偏離，也照樣顯示編輯畫面。
  var editing = { gl: false, tb: false };
  var openMappingLists = new WeakSet();
  var MAPPING_COLUMN_LABEL = '配對欄位';
  var REPORT_COLUMN_LABEL = '底稿欄位名稱';

  // PBC-GL 與 PBC-TB 的預覽快取，每個資料集一份，batchId 改變時就不再沿用。
  // 形狀：null | { batchId, loading:true } | { batchId, error:true } | { batchId, columns, rows, totalCount }
  var sourceCache = { gl: null, tb: null };
  var sourceResponseGuards = {
    gl: Ui.createLatestResponseGuard(),
    tb: Ui.createLatestResponseGuard()
  };

  // 來源欄值分布的快取（mapping.valueProfile），只存目前案件這次 GL 匯入的結果，以來源欄為鍵。
  // 形狀：{ loading:true } | { error:true } | { blankCount, distinctCount, values, truncated }
  // 內容是後端用集合式查詢彙總、筆數有上限的結果，前端不逐列掃描來源，也不自己統計。
  var valueProfileCache = Object.create(null);
  var valueProfileProject = null;
  var valueProfileImport = null;
  var mappingCommitErrors = { gl: null, tb: null };
  var pendingCodeInputs = null;
  var codeComparisonScope = null;
  var pendingCreationDate = null;
  // 「由底稿匯入欄位」托盤上次帶入的檔名與欄數，以及上次失敗的原因。
  // 同時記下當時的案件與 GL 匯入，換案件或 GL 重新匯入後就不再顯示。要重新選擇的欄位不記在這裡，每次都從配對草稿的 droppedFields 列出。
  var reportImport = null;
  var reportImportFailure = null;

  Ui.registerWorkflowReset(function () {
    sourceResponseGuards.gl.invalidate();
    sourceResponseGuards.tb.invalidate();
    editing = { gl: false, tb: false };
    sourceCache = { gl: null, tb: null };
    valueProfileCache = Object.create(null);
    valueProfileProject = null;
    valueProfileImport = null;
    mappingCommitErrors = { gl: null, tb: null };
    pendingCodeInputs = null;
    codeComparisonScope = null;
    pendingCreationDate = null;
    reportImport = null;
    reportImportFailure = null;
  });

  function glOptions() {
    return Store.getState().mapping.gl.options;
  }

  // 使用者打了字但還沒按「加入」的代碼還不算生效，不過背景取回值摘要後重繪畫面時，這些文字也不能消失。
  // 它們只在同一個案件、同一次匯入與同一個來源欄內保留。換了來源欄只清掉那一欄的輸入，其他政策的輸入照舊。
  function codeInputDrafts() {
    var state = Store.getState();
    var draft = state.mapping.gl.draft;
    if (!pendingCodeInputs || pendingCodeInputs.project !== state.project ||
        pendingCodeInputs.importInfo !== state.importState.gl) {
      pendingCodeInputs = { project: state.project, importInfo: state.importState.gl };
    }
    if (pendingCodeInputs.manualSource !== draft.isManual) {
      pendingCodeInputs.manualSource = draft.isManual;
      pendingCodeInputs.manualEditor = null;
      pendingCodeInputs.manual = '';
      pendingCodeInputs.automatic = '';
    }
    if (pendingCodeInputs.postingSource !== draft.postingStatus) {
      pendingCodeInputs.postingSource = draft.postingStatus;
      pendingCodeInputs.posting = '';
    }
    return pendingCodeInputs;
  }

  function valueProfiles(kind) {
    var state = Store.getState();
    var importInfo = state.importState[kind];
    // 值摘要只供 GL 使用。換案件或重新匯入時整份丟棄，之後才回來的舊回應也不會寫回快取。
    if (valueProfileProject !== state.project || valueProfileImport !== importInfo) {
      valueProfileCache = Object.create(null);
      valueProfileProject = state.project;
      valueProfileImport = importInfo;
    }
    return valueProfileCache;
  }

  // 判斷這個來源欄在確認配對時會不會被往下填補。填補是針對來源欄做的，所以看有沒有勾選的欄位配到它。
  function columnFilledDown(column) {
    var draft = Store.getState().mapping.gl.draft;
    return fillDownByColumn(draft, glOptions().fillDownFields || []).some(function (key) { return draft[key] === column; });
  }

  // 已讀到的列數和目前的往下填補勾選不一致時，值本身不會變，只有列數會變，所以清單照舊列出並標成重新計數中，
  // 列數與空白提醒等新的回覆再更新。fillDown 是最近一次請求的勾選，countedFillDown 是畫面上列數所依據的勾選。
  function profileRecounting(profile, column) {
    return !!profile && !profile.loading && !profileUnread(profile) && !profile.metadataOnly &&
      (!!profile.recounting || profile.fillDown !== columnFilledDown(column));
  }

  // 來源值沒有讀到有兩種情形。讀取失敗時設 error。讀取被取消或被另一項作業擋下時不算失敗，interruption 放要寫在畫面上的那一句。
  // 兩種情形都沒有值可以列出，畫面也不自己重讀，等使用者按「重新載入」。
  function profileUnread(profile) {
    return !!profile && (!!profile.error || !!profile.interruption);
  }

  function recountNotice(profile, column) {
    return profileRecounting(profile, column)
      ? '<p class="map-options__note" role="status">重新計數中…</p>' : '';
  }

  function comparisonScope() {
    var state = Store.getState(), draft = state.mapping.gl.draft;
    if (!codeComparisonScope || codeComparisonScope.project !== state.project ||
        codeComparisonScope.importInfo !== state.importState.gl || codeComparisonScope.manual !== draft.isManual ||
        codeComparisonScope.posting !== draft.postingStatus || codeComparisonScope.drCr !== draft.drCr ||
        codeComparisonScope.amountMode !== state.mapping.gl.amountMode) {
      codeComparisonScope = { project: state.project, importInfo: state.importState.gl,
        manual: draft.isManual, posting: draft.postingStatus, drCr: draft.drCr, amountMode: state.mapping.gl.amountMode };
    }
    return codeComparisonScope;
  }

  function policyCodes(column) {
    var draft = Store.getState().mapping.gl.draft, options = glOptions(), values = [];
    if (draft.isManual === column) {
      values = values.concat(options.manualAutoPolicy.manualValues, options.manualAutoPolicy.automaticValues);
    }
    if (draft.postingStatus === column && options.postingStatusPolicy) {
      values = values.concat(options.postingStatusPolicy.acceptedValues);
    }
    if (draft.drCr === column && ['side', 'flag'].indexOf(Store.getState().mapping.gl.amountMode) >= 0) {
      [draft.drCrDebitCode, draft.drCrCreditCode].forEach(function (value) {
        if (typeof value === 'string' && value.length) { values.push(value); }
      });
    }
    return values.filter(function (value, index) { return values.indexOf(value) === index; });
  }

  // 兩個代碼是否相同，只依後端回傳的等價組或不透明 key 判斷，JS 端不自己 trim、轉換大小寫或做 Unicode 判定。
  function sameCode(left, right, column) {
    if (left === right) { return true; }
    var profile = valueProfiles('gl')[column];
    return !!profile && (profile.comparisonGroups || []).some(function (group) {
      return group.indexOf(left) >= 0 && group.indexOf(right) >= 0;
    });
  }

  function mergeComparisonGroups(profile, incoming, incomingKeys) {
    var groups = (profile.comparisonGroups || []).slice();
    var additions = (incoming || []).slice();
    if (Array.isArray(incomingKeys)) {
      var keys = profile.comparisonKeys || new Map();
      incomingKeys.forEach(function (item) {
        if (item && typeof item.value === 'string' && (typeof item.key === 'string' || item.key === null)) {
          keys.set(item.value, item.key);
        }
      });
      profile.comparisonKeys = keys;
      var byKey = new Map();
      keys.forEach(function (key, value) {
        if (!byKey.has(key)) { byKey.set(key, []); }
        byKey.get(key).push(value);
      });
      // key 相同的值即使來自不同次請求，也會接成同一組。key 是 null 表示後端已判定這個值的比對 key 為空白，仍算有比對資訊，所以同樣照 key 分組。
      byKey.forEach(function (values) { additions.push(values); });
    }
    additions.forEach(function (group) {
      var merged = group.slice();
      groups = groups.filter(function (existing) {
        if (!existing.some(function (value) { return merged.indexOf(value) >= 0; })) { return true; }
        existing.forEach(function (value) { if (merged.indexOf(value) < 0) { merged.push(value); } });
        return false;
      });
      groups.push(merged);
    });
    profile.comparisonGroups = groups;
  }

  function comparisonMetadataHas(data, value) {
    if (Array.isArray(data.comparisonKeys)) {
      return data.comparisonKeys.some(function (item) {
        return item && item.value === value && (typeof item.key === 'string' || item.key === null);
      });
    }
    return Array.isArray(data.comparisonGroups) && data.comparisonGroups.some(function (group) {
      return Array.isArray(group) && group.indexOf(value) >= 0;
    });
  }

  function missingComparisonCodes(profile, column) {
    var known = [].concat.apply([], profile.comparisonGroups || []);
    return policyCodes(column).filter(function (value) { return known.indexOf(value) < 0; });
  }

  function ensureCodeComparisons(column, retry, allowWithoutSource) {
    if (!column) { return; }
    var cache = valueProfiles('gl'), profile = cache[column];
    if (allowWithoutSource && (!profile || profileUnread(profile))) {
      // 手動加入代碼只需要知道文字是否等價，不必先讀取來源資料，所以這裡建立的快取只有比對資訊，並不代表已經取得來源值概況。
      // 來源值沒有讀到的原因照樣留著，畫面才能繼續在原位置寫出失敗，或寫出被取消、被擋下的那一句。
      profile = { metadataOnly: true, sourceReadError: !!(profile && profile.error),
        sourceReadInterruption: profile && profile.interruption || '', values: [],
        comparisonGroups: profile && profile.comparisonGroups || [], comparisonKeys: profile && profile.comparisonKeys };
      cache[column] = profile;
    }
    if (!profile || (profile.loading && !allowWithoutSource) || profileUnread(profile)) { return; }
    var scope = comparisonScope(), missing = missingComparisonCodes(profile, column);
    if (!missing.length) { return; }
    var key = JSON.stringify(policyCodes(column));
    if (profile.comparing && profile.comparing.scope === scope) { return; }
    // 上一次比對失敗、被取消或被擋下，而且代碼與範圍都沒變時，不自動重送，等使用者按「重新載入」。
    if (!retry && [profile.comparisonError, profile.comparisonInterruption].some(function (stop) {
      return stop && stop.key === key && stop.scope === scope;
    })) { return; }
    var request = { scope: scope };
    profile.comparing = request;
    profile.comparisonError = null;
    profile.comparisonInterruption = null;
    // 畫面最多列出 50 個來源值，政策裡其餘的代碼分批補做比對，每次送出的個數不超過後端上限（VALUE_PROFILE_MAX_VALUES）。
    // 這種比對不會重新讀取來源資料，每次傳送的上限也不會變成能儲存的代碼數上限。
    var anchors = (profile.values || []).map(function (item) { return item.value; });
    var values = anchors.concat(missing.slice(0, Math.max(1, Ui.VALUE_PROFILE_MAX_VALUES - anchors.length)));
    global.JetApi.mappingValueProfile({ dataset: 'gl', sourceColumn: column,
      comparisonOnly: true, comparisonValues: values }).then(function (data) {
      if (comparisonScope() !== scope || valueProfileCache !== cache || cache[column] !== profile || profile.comparing !== request) { return; }
      if (values.some(function (value) { return !comparisonMetadataHas(data, value); })) { throw new Error('缺少來源值對應'); }
      mergeComparisonGroups(profile, data.comparisonGroups, data.comparisonKeys);
      profile.comparing = null;
      Store.touch();
    }).catch(function (error) {
      if (comparisonScope() !== scope || valueProfileCache !== cache || cache[column] !== profile || profile.comparing !== request) { return; }
      profile.comparing = null;
      // comparisonError 只記真的失敗。被取消或被另一項作業擋下時不算失敗，記在 comparisonInterruption，連同要寫在畫面上的那一句。
      var interruption = Ui.readInterruptionText(error);
      if (interruption) { profile.comparisonInterruption = { key: key, scope: scope, text: interruption }; }
      else { profile.comparisonError = { key: key, scope: scope }; }
      Store.touch();
    });
  }

  function ensureDcCodeComparisons() {
    var mapping = Store.getState().mapping.gl, draft = mapping.draft;
    if (['side', 'flag'].indexOf(mapping.amountMode) >= 0 && draft.drCr && draft.drCrDebitCode && draft.drCrCreditCode) {
      ensureCodeComparisons(draft.drCr, false, true);
    }
  }

  function comparisonNotice(profile, column) {
    if (!missingComparisonCodes(profile, column).length) { return ''; }
    var scope = comparisonScope(), interruption = profile.comparisonInterruption;
    if (profile.comparisonError && profile.comparisonError.scope === scope) {
      return Ui.loadFailureHtml('來源值對應讀取失敗', { 'data-retry-comparison': column });
    }
    return interruption && interruption.scope === scope
      ? Ui.loadInterruptionHtml(interruption.text, { 'data-retry-comparison': column })
      : '<p class="map-options__note" role="status">正在確認來源值對應…</p>';
  }

  function acceptSourceValueCheck(profile, requested, data) {
    if (!Array.isArray(data.missingComparisonValues)) { throw new Error('來源值是否存在尚未核對'); }
    var checked = profile.checkedSourceValues || [];
    profile.checkedSourceValues = checked.concat(requested.filter(function (value) { return checked.indexOf(value) < 0; }));
    profile.missingSourceValues = (profile.missingSourceValues || []).filter(function (value) {
      return requested.indexOf(value) < 0;
    }).concat(data.missingComparisonValues.filter(function (value) { return requested.indexOf(value) >= 0; }));
  }

  function uncheckedSourceCodes(profile, column) {
    return policyCodes(column).filter(function (value) { return (profile.checkedSourceValues || []).indexOf(value) < 0; });
  }

  // 代碼有沒有出現在來源裡，必須查詢完整來源才能回答，不能把畫面上前 50 個值當成完整集合。
  // comparisonOnly 的請求只比較文字中繼資料，所以這裡另外送出明確要求查詢來源（checkSourceValues）的請求。
  function ensureSourceCodePresence(column, retry) {
    // 即使暫時取消人工欄的配對，也要記住比對範圍已經改變，切回同一欄時才不會沿用舊請求的等待狀態。
    var scope = comparisonScope();
    var cache = valueProfiles('gl'), profile = cache[column];
    if (!profile || profile.metadataOnly || profile.loading || profileUnread(profile) ||
        (profile.comparing && profile.comparing.scope === scope) || missingComparisonCodes(profile, column).length) { return; }
    var missing = uncheckedSourceCodes(profile, column);
    if (!missing.length || (profile.sourceChecking && profile.sourceChecking.scope === scope)) { return; }
    var key = JSON.stringify(missing);
    // 上一次核對失敗、被取消或被擋下，而且代碼與範圍都沒變時，不自動重送，等使用者按「重新載入」。
    if (!retry && [profile.sourceCheckError, profile.sourceCheckInterruption].some(function (stop) {
      return stop && stop.scope === scope && stop.key === key;
    })) { return; }
    var request = { scope: scope, values: missing.slice(0, Ui.VALUE_PROFILE_MAX_VALUES) };
    profile.sourceChecking = request; profile.sourceCheckError = null; profile.sourceCheckInterruption = null;
    global.JetApi.mappingValueProfile({ dataset: 'gl', sourceColumn: column, limit: Ui.VALUE_PROFILE_LIMIT,
      comparisonValues: request.values, checkSourceValues: true }).then(function (data) {
      if (comparisonScope() !== scope || valueProfileCache !== cache || cache[column] !== profile || profile.sourceChecking !== request) { return; }
      acceptSourceValueCheck(profile, request.values, data);
      mergeComparisonGroups(profile, data.comparisonGroups, data.comparisonKeys);
      profile.sourceChecking = null; Store.touch();
    }).catch(function (error) {
      if (comparisonScope() !== scope || valueProfileCache !== cache || cache[column] !== profile || profile.sourceChecking !== request) { return; }
      profile.sourceChecking = null;
      // sourceCheckError 只記真的失敗。被取消或被另一項作業擋下時不算失敗，記在 sourceCheckInterruption，連同要寫在畫面上的那一句。
      var interruption = Ui.readInterruptionText(error);
      if (interruption) { profile.sourceCheckInterruption = { key: key, scope: scope, text: interruption }; }
      else { profile.sourceCheckError = { key: key, scope: scope }; }
      Store.touch();
    });
  }

  function sourcePresenceNotice(profile, column) {
    if (!profile || profile.metadataOnly || profile.loading || profileUnread(profile)) { return ''; }
    if (!uncheckedSourceCodes(profile, column).length) { return ''; }
    var scope = comparisonScope(), interruption = profile.sourceCheckInterruption;
    if (profile.sourceCheckError && profile.sourceCheckError.scope === scope) {
      return Ui.loadFailureHtml('無法核對來源值', { 'data-retry-source-check': column });
    }
    return interruption && interruption.scope === scope
      ? Ui.loadInterruptionHtml(interruption.text, { 'data-retry-source-check': column })
      : '<p class="map-options__note" role="status">正在核對清單代碼是否出現在來源裡…</p>';
  }

  // JET 預先填好人工 1、自動 0。這兩個預設值都還在原本的位置時，來源沒有它們也不提醒，因為使用者沒有填過這兩個代碼。
  function untouchedDefaultCode(value) {
    var policy = glOptions().manualAutoPolicy, defaults = Ui.MANUAL_AUTO_DEFAULTS;
    return defaults.manualValues.concat(defaults.automaticValues).indexOf(value) >= 0 &&
      defaults.manualValues.every(function (code) { return policy.manualValues.indexOf(code) >= 0; }) &&
      defaults.automaticValues.every(function (code) { return policy.automaticValues.indexOf(code) >= 0; });
  }

  function missingSourceCode(value, column) {
    var profile = valueProfiles('gl')[column];
    return !!profile && (profile.missingSourceValues || []).indexOf(value) >= 0 && !untouchedDefaultCode(value);
  }

  // 需要時才取得來源欄的值分布：只送 mapping.valueProfile，載入完成後呼叫 touch() 重繪。
  // 值、次數、空白數與是否截斷都由後端決定，前端不自己補算 distinct。
  // 來源欄會被往下填補時，請求帶 fillDown，列數是填補後的結果。勾選改變時，已讀到的清單就地重新計數。
  // quiet 供畫面綁定時使用：畫面已經依 profileRecounting 畫成重新計數中，這裡只送請求，不在重繪途中再要求重繪。
  function ensureValueProfile(kind, column, quiet) {
    if (!column) { return; }
    var cache = valueProfiles(kind);
    var fillDown = columnFilledDown(column);
    var previous = cache[column];
    if (previous && !profileUnread(previous) && !previous.metadataOnly && previous.fillDown === fillDown) { return; }
    var requestState = Store.getState();
    var project = requestState.project;
    var importInfo = requestState.importState[kind];
    var comparison = comparisonScope();
    var entry = previous && !profileUnread(previous) && !previous.metadataOnly && !previous.loading
      ? Object.assign({}, previous, { fillDown: fillDown, recounting: true, comparing: null, sourceChecking: null })
      : { loading: true, fillDown: fillDown, comparisonGroups: previous && previous.comparisonGroups || [],
        comparisonKeys: previous && previous.comparisonKeys ? new Map(previous.comparisonKeys) : undefined };
    // 不同欄位的請求可以同時完成，只有同一欄的重試會取代前一次請求。
    function accept() {
      var latest = Store.getState();
      return !!project && latest.project === project && latest.importState[kind] === importInfo
        && valueProfileCache === cache && cache[column] === entry;
    }
    cache[column] = entry;
    if (!quiet) { Store.touch(); }
    var comparisonValues = policyCodes(column).slice(0, Ui.VALUE_PROFILE_MAX_VALUES);
    var checkSourceValues = requestState.mapping.gl.draft.isManual === column;
    var request = {
      dataset: 'gl',
      sourceColumn: column,
      limit: Ui.VALUE_PROFILE_LIMIT,
      comparisonValues: comparisonValues,
      checkSourceValues: checkSourceValues
    };
    if (fillDown) { request.fillDown = true; }
    global.JetApi.mappingValueProfile(request).then(function (data) {
      if (!accept()) { return; }
      cache[column] = {
        blankCount: data.blankCount,
        distinctCount: data.distinctCount,
        values: data.values || [],
        truncated: !!data.truncated,
        fillDown: fillDown,
        countedFillDown: fillDown,
        comparisonGroups: comparisonScope() === comparison ? entry.comparisonGroups : [],
        comparisonKeys: comparisonScope() === comparison ? entry.comparisonKeys : undefined
      };
      if (comparisonScope() === comparison) { mergeComparisonGroups(cache[column], data.comparisonGroups, data.comparisonKeys); }
      if (checkSourceValues && comparisonScope() === comparison) {
        var loaded = cache[column];
        // 回應沒有 missingComparisonValues 時，只把代碼標成尚未核對，已取得的值概況照常保留。
        if (Array.isArray(data.missingComparisonValues)) {
          acceptSourceValueCheck(loaded, comparisonValues, data);
        } else { loaded.sourceCheckError = { key: JSON.stringify(uncheckedSourceCodes(loaded, column)), scope: comparison }; }
      }
      Store.touch();
    }).catch(function (error) {
      if (!accept()) { return; }
      // error 只標真的失敗。被取消或被另一項作業擋下時不算失敗，把要寫在畫面上的那一句放進 interruption。
      var interruption = Ui.readInterruptionText(error);
      cache[column] = interruption
        ? { interruption: interruption, comparisonGroups: entry.comparisonGroups, comparisonKeys: entry.comparisonKeys }
        : { error: true, comparisonGroups: entry.comparisonGroups, comparisonKeys: entry.comparisonKeys };
      Store.touch();
    });
  }

  // 兩種編輯介面使用同一組欄位。字面值欄與三態日期只是呈現方式不同，欄位不會因此被拿掉。
  function fieldsForMode(fields, mode) {
    return fields.filter(function (f) {
      if (f.req === 'always' || f.req === 'optional') { return true; }
      return Array.isArray(f.req) && f.req.indexOf(mode) >= 0;
    });
  }

  function assignableFields(fields, mode) {
    return fieldsForMode(fields, mode).filter(function (field) { return !field.literal; });
  }

  // 同一個來源欄可以有多個用途。草稿和已確認配對都依欄位目錄的順序列出全部用途。
  function fieldsForColumn(assignable, mapping, column) {
    return assignable.filter(function (field) { return mapping[field.key] === column; });
  }

  // 當前模式適用的字面值欄。只有 GL 的 side 與 flag 模式有借方與貸方代碼，TB 沒有字面值欄。
  function literalFieldFor(fields, mode) {
    return fields.filter(function (f) {
      return f.literal && Array.isArray(f.req) && f.req.indexOf(mode) >= 0;
    });
  }

  // 列出當前模式下尚未指派的必填欄位，字面值欄不算在內。
  function missingRequired(fields, mode, mappingState) {
    return fields.filter(function (f) {
      return !f.literal && Ui.isRequired(f, mode) && !mappingState.draft[f.key];
    });
  }

  // 切換模式：先清掉不適用新模式的金額類欄位指派，再設定模式。不清掉的話，標頭下拉選單看不到的舊指派會殘留在 draft。
  // 兩件事一次寫入、只重繪一次，選取與提示的動態才會在按下後的下一個影格就開始。
  function changeMode(kind, fields, mode) {
    var draft = Store.getState().mapping[kind].draft;
    var pruned = {};
    Object.keys(draft).forEach(function (k) {
      var f = fields.filter(function (x) { return x.key === k; })[0];
      if (!f) { return; }
      if (Array.isArray(f.req) && f.req.indexOf(mode) < 0) { return; }
      pruned[k] = draft[k];
    });
    Store.changeMappingMode(kind, pruned, mode);
  }

  // 對照表與右側預覽用同樣的方式分頁讀取，每頁筆數有上限。換頁不會改動配對草稿。
  function ensureSourcePreview(kind, importInfo, page) {
    if (!importInfo) { return; }
    var c = sourceCache[kind];
    if (page == null && c && c.batchId === importInfo.batchId && (c.loading || c.rows || c.error || c.interruption)) { return; }
    page = page == null ? 1 : page;
    var requestState = Store.getState();
    var projectId = requestState.project ? requestState.project.projectId : null;
    var batchId = importInfo.batchId;
    var acceptResponse = sourceResponseGuards[kind].issue(function () {
      var latest = Store.getState();
      var latestImport = latest.importState[kind];
      return !!latest.project && latest.project.projectId === projectId &&
        !!latestImport && latestImport.batchId === batchId;
    });
    var previous = c && c.batchId === batchId && c.rows ? c : null;
    sourceCache[kind] = Object.assign({}, previous || { batchId: batchId, page: page }, { loading: true, error: false, interruption: '' });
    global.JetApi.queryDataPreview({ dataset: kind === 'gl' ? 'pbcGl' : 'pbcTb', limit: Ui.TABLE_PAGE_SIZE, offset: (page - 1) * Ui.TABLE_PAGE_SIZE })
      .then(function (data) {
        if (!acceptResponse()) { return; }
        sourceCache[kind] = {
          batchId: batchId,
          page: page,
          columns: data.columns || [],
          rows: data.rows || [],
          // 後端只在第一頁計算總列數，所以換頁時沿用同一批次已知的總數。
          totalCount: data.totalCount != null ? data.totalCount : (previous ? previous.totalCount : 0)
        };
        Store.touch();
      })
      .catch(function (error) {
        if (!acceptResponse()) { return; }
        // error 只標真的失敗。被取消或被另一項作業擋下時不算失敗，把要寫在畫面上的那一句放進 interruption。
        // 兩種情形都不會自己重讀，等使用者按「重新載入」。
        var interruption = Ui.readInterruptionText(error);
        sourceCache[kind] = Object.assign({}, previous || { batchId: batchId, page: page },
          { loading: false, error: !interruption, interruption: interruption, retryPage: page });
        Store.touch();
      });
  }

  // 讀取被取消或被另一項作業擋下時不用警示，改用一般提示寫出原因，按鈕同樣是「重新載入」。
  function sourcePagerHtml(kind, cache) {
    if (!cache) { return ''; }
    var status = cache.error ? '<span role="alert">預覽載入失敗</span> <button type="button" class="btn btn--ghost btn--tiny" data-source-retry>重新載入</button>'
      : cache.interruption ? Ui.loadInterruptionHtml(cache.interruption, { 'data-source-retry': true }) : '';
    return (cache.rows ? Ui.pageControlsHtml(cache.page || 1, cache.totalCount, {
      previousAttribute: 'data-source-previous', nextAttribute: 'data-source-next', busy: cache.loading
    }) : '') + status;
  }

  // 切換配對介面（簡易清單或對照表格）的按鈕，在 GL 與 TB 的編輯區頂部各畫一組，
  // 使用者在哪個資料集都能就地切換，不必捲回頁面最上方。兩組共用同一份 session 層級的 mappingUiMode，
  // 切換後 bump 整步重繪，兩組的 is-active 會一致，只是入口放在就近的位置。
  // 已提交的摘要卡是唯讀的，沒有可切換的編輯介面，所以這時不畫切換按鈕。
  // 兩種介面只改變畫面呈現、不影響配對草稿，所以做成共用的頁籤（Ui.tabAttributes），不做成選項按鈕。
  function uiModeToggleHtml(kind) {
    var uiMode = Store.getState().mappingUiMode;
    function btn(value, label) {
      var id = 'mapping-ui-' + kind + '-' + value;
      return '<button type="button" class="seg-toggle__btn" data-ui-mode="' + value + '" data-focus-key="' + id + '"' +
        Ui.tabAttributes(uiMode === value, 'map-layout-' + kind, id) + '>' + label + '</button>';
    }
    return '<div class="seg-toggle" role="tablist" aria-label="配對介面">' +
      btn('classic', '簡易清單') + btn('grid', '對照表格') +
      '</div>';
  }

  function mapLayoutPanelAttributes(kind) {
    return ' id="map-layout-' + kind + '" role="tabpanel" aria-labelledby="mapping-ui-' + kind + '-' + Store.getState().mappingUiMode + '"';
  }

  function bindUiModeToggle(container) {
    // 方向鍵由 ui-core.js 的共用頁籤處理，換到那一個等於按下它。
    Ui.bindTabs(container);
    container.querySelectorAll('[data-ui-mode]').forEach(function (b) {
      b.addEventListener('click', function () {
        Store.setMappingUiMode(b.getAttribute('data-ui-mode'));
      });
    });
  }

  function render(container, state) {
    codeInputDrafts();
    comparisonScope();
    if (!state.project) {
      container.innerHTML = Ui.noProjectPanel('欄位配對');
      Ui.bindNoProjectPanel(container);
      return;
    }

    discardStaleMappingCommitErrors(state);
    container.innerHTML =
      '<div class="panel panel--wide panel--mapping" data-motion-key="mapping-panel">' +
        '<h2 class="panel__title">欄位配對</h2>' +
        Ui.downstreamResetNoticeHtml(state, { clearsAccountMapping: true }) +
        restoreFromReportHtml(state) +
        mappingSection('gl', 'GL 欄位配對', Ui.GL_FIELDS, Ui.GL_MODES,
          state.importState.gl, state.mapping.gl, state.mapping.gl.amountMode) +
        mappingSection('tb', 'TB 欄位配對', Ui.TB_FIELDS, Ui.TB_MODES,
          state.importState.tb, state.mapping.tb, state.mapping.tb.changeMode) +
        Ui.stepFooterHtml(state) +
      '</div>';

    bindUiModeToggle(container);
    bindRestoreFromReport(container);
    bindMappingSection(container, 'gl', Ui.GL_FIELDS);
    bindMappingSection(container, 'tb', Ui.TB_FIELDS);
    Ui.bindStepFooter(container);
    Ui.setStepEditing(container, container.querySelector('[data-action="commit-gl"], [data-action="commit-tb"]'));
  }

  // 「由底稿匯入欄位」：從 JET 匯出的工作底稿或其他有配對紀錄的 JET 報告帶入當時的欄位配對，填成草稿，使用者按確認配對才儲存。
  // 舊版的工作底稿由後端讀取欄位對照表推得草稿，回應的形狀相同，所以畫面不必知道配對是從哪裡讀到的。
  // 也可以帶入另一個案件匯出的底稿，例如刪除案件後重建時，帶入原本那個案件的底稿。GL 匯入後才有來源欄可以比對，
  // 所以還沒匯入 GL 時，整個「由底稿匯入欄位」托盤都不畫出來。
  // 按鈕與結果放在配對區上方的托盤：上面是「由底稿匯入欄位」按鈕與一句說明，失敗原因用托盤裡的琥珀色提示呈現，
  // 下面一張白紙寫帶入的檔名與欄數，並逐項列出要重新選擇的欄位。GL 與 TB 卡片頂端不重複列出這些欄位。
  function restoreFromReportHtml(state) {
    if (!state.importState.gl) { return ''; }
    var projectId = state.project ? state.project.projectId : null;
    if (reportImport && (reportImport.projectId !== projectId || reportImport.glImport !== state.importState.gl)) { reportImport = null; }
    if (reportImportFailure && (reportImportFailure.projectId !== projectId || reportImportFailure.glImport !== state.importState.gl)) {
      reportImportFailure = null;
    }
    var failure = reportImportFailure
      ? '<p class="form-notice form-notice--warning" data-bind="mapping-import-failure" data-motion-key="mapping-import-failure" role="status">' +
          Ui.esc(reportImportFailure.message) + '</p>'
      : '';
    var lines = '';
    if (reportImport) {
      lines += '<p class="mapping-import__summary">' + Ui.esc('已由「' + reportImport.fileName + '」帶入 GL ' + Ui.countText(reportImport.glCount) + ' 欄' +
        (reportImport.tbCount === null ? '' : '、TB ' + Ui.countText(reportImport.tbCount) + ' 欄')) + '</p>';
      // 沒有帶入 TB 時寫出原因。如果帶入當時沒有 TB、之後才匯入，原本的原因已經不成立，就不寫。
      var reason = reportImport.tbCount !== null ? ''
        : reportImport.tbImported ? '這份檔案沒有可帶入的 TB 欄位配對'
          : !state.importState.tb ? '尚未匯入 TB，只帶入 GL' : '';
      if (reason) { lines += '<p class="mapping-import__summary">' + Ui.esc(reason) + '</p>'; }
    }
    var reselect = reportImportReselectItems(state);
    if (reselect.length) {
      lines += '<p class="mapping-import__summary">下列欄位請重新選擇：</p>' +
        '<ul class="mapping-import__fields">' + reselect.map(function (text) { return '<li>' + Ui.esc(text) + '</li>'; }).join('') + '</ul>';
    }
    return '<div class="mapping-import" data-bind="mapping-import" data-motion-key="mapping-import">' +
        '<div class="mapping-import__actions">' +
          '<button type="button" class="btn btn--ghost" data-action="restore-mapping-from-report" data-focus-key="restore-mapping-from-report" aria-describedby="mapping-import-hint">由底稿匯入欄位</button>' +
          '<p class="mapping-import__hint" id="mapping-import-hint">若有先前匯出的 JET 工作底稿，可沿用當時的欄位配對</p>' +
        '</div>' +
        failure +
        (lines ? '<div class="mapping-import__result" data-bind="mapping-import-result" data-motion-key="mapping-import-result">' + lines + '</div>' : '') +
      '</div>';
  }

  // 要重新選擇的欄位，是由底稿帶入時後端列在 unmatchedFields、並已記進配對草稿 droppedFields 的項目（fromReport）。
  // 每次都從目前的草稿列出，不另存一份。確認配對或重新匯入後草稿的清單會換掉，這裡也就跟著不再列出。
  // 沒有原本的來源欄可寫時（例如舊版底稿沒記借方代碼），只寫欄位名稱。
  function reportImportReselectItems(state) {
    var items = [];
    ['gl', 'tb'].forEach(function (kind) {
      (state.mapping[kind].droppedFields || []).forEach(function (item) {
        if (!item.fromReport) { return; }
        items.push((kind === 'gl' ? 'GL ' : 'TB ') + droppedFieldLabel(kind, item) + (item.column ? '（原為「' + item.column + '」）' : ''));
      });
    });
    return items;
  }

  // 托盤寫的欄數：GL 算配對的欄位加上攸關資料元素，借方代碼與貸方代碼是輸入的代碼，所以不算在內。TB 只算配對的欄位。
  function importedFieldCount(mapping, excludedKeys) {
    return Object.keys(mapping || {}).filter(function (key) {
      return excludedKeys.indexOf(key) < 0 && !!mapping[key];
    }).length;
  }

  // 把後端列在 unmatchedFields 的欄位轉成托盤「請重新選擇」用的格式。鍵對得上 JET 欄位的項目沿用原本的鍵，其餘項目都當成攸關資料元素。
  function droppedFromReport(unmatched, kind) {
    var fields = kind === 'gl' ? Ui.GL_FIELDS : Ui.TB_FIELDS;
    return (unmatched || []).filter(function (item) { return item.dataset === kind; }).map(function (item) {
      var isField = fields.some(function (field) { return field.key === item.key; });
      return isField
        ? { key: item.key, column: item.sourceColumn, fromReport: true }
        : { rde: true, column: item.sourceColumn, label: item.label, fromReport: true };
    });
  }

  // 檔案裡找不到的來源欄列在托盤上，請使用者重新選擇。沒有匯入 TB 時只帶入 GL，原因也寫在托盤上。
  // 使用者取消選檔時，什麼都不送出，也不記錄。
  function bindRestoreFromReport(container) {
    var btn = container.querySelector('[data-action="restore-mapping-from-report"]');
    if (!btn) { return; }
    btn.addEventListener('click', function () {
      var start = Store.getState();
      var projectId = start.project ? start.project.projectId : null;
      var glImport = start.importState.gl;
      var selectedName = '';
      Ui.run('由底稿匯入欄位', function () {
        // 再按一次時，上次的失敗原因先拿掉。
        if (reportImportFailure) { reportImportFailure = null; Store.touch(); }
        return global.JetApi.hostSelectFile({
          title: '選擇工作底稿或 JET 報告',
          extensions: ['.xlsx']
        }).then(function (file) {
          if (!file.filePath) { return null; }
          selectedName = String(file.filePath).split(/[\\/]/).pop() || file.fileName || '';
          return global.JetApi.mappingRestoreDraft({ filePath: file.filePath }).then(function (data) {
            // 托盤的結果先記下，下面換草稿的那次重繪就畫出來。
            reportImport = {
              projectId: projectId,
              glImport: glImport,
              fileName: selectedName,
              glCount: importedFieldCount(data.gl.mapping, ['drCrDebitCode', 'drCrCreditCode']) + (data.gl.rdeFields || []).length,
              tbCount: data.tb ? importedFieldCount(data.tb.mapping, []) : null,
              tbImported: !!Store.getState().importState.tb
            };
            reportImportFailure = null;
            Store.restoreMappingDrafts(data, {
              gl: droppedFromReport(data.unmatchedFields, 'gl'),
              tb: droppedFromReport(data.unmatchedFields, 'tb')
            });
            return data;
          });
        });
      }, {
        completionMessage: function (data) {
          if (!data) { return ''; }
          return data.tb ? '已由底稿匯入 GL 與 TB 的欄位配對草稿。' : '已由底稿匯入 GL 的欄位配對草稿。';
        },
        // 讀不到檔案或沒有可帶入的配對時，原因只寫在托盤裡的琥珀色提示，步驟上方的提示框不顯示。
        // 另一項作業還在進行或使用者取消，都不是這個檔案的問題，所以照共用的處理方式只記在訊息面板。
        inlineError: true,
        onError: function (_, error) {
          if (Ui.isCancelledOrInProgress(error)) { return; }
          // 失敗原因前面加上這次選的檔名，才能和下方上一次帶入的結果分開。原因本身已經寫了檔名時就不重複加。
          var message = Ui.errorText(error);
          reportImportFailure = {
            projectId: projectId,
            glImport: glImport,
            message: selectedName && message.indexOf(selectedName) < 0 ? '「' + selectedName + '」：' + message : message
          };
          Store.touch();
        }
      });
    });
  }

  // 簡易清單與對照表格共用同一份提交資格檢查，最後的驗證以後端 mapping.commit 為準。
  // GL 另外檢查標準化政策草稿（核准日互斥、過帳狀態政策、人工與自動代碼、攸關資料元素欄位）。
  // 這些檢查只是讓使用者在畫面上先補齊設定，值的正規化、去重與跨欄判定仍然全部在系統端處理。
  function mappingCommitEligibility(fields, mode, mappingState, kind) {
    var required = fields.filter(function (field) { return !field.literal && Ui.isRequired(field, mode); });
    var missing = missingRequired(fields, mode, mappingState);
    var problems = kind === 'gl' ? glOptionProblems(mappingState) : [];
    return {
      required: required,
      missing: missing,
      problems: problems,
      canCommit: missing.length === 0 && problems.length === 0
    };
  }

  // GL 標準化政策在前端先做的檢查，每一條都對應後端 mapping.commit.gl 既有的規則，不另外增加條件。
  // 檢查的項目有：借方與貸方代碼至少填一個且兩者不同、核准日的三種設定互斥、過帳狀態政策至少有一個接受值或接受空白、
  // 人工與自動代碼各至少有一個值（或明確選擇只指定一側），選用的攸關資料元素欄位要有顯示名稱。
  // 人工與自動代碼重複不在這裡檢查，只在確認前提醒，最後由後端判定。
  function glOptionProblems(mappingState) {
    var options = glOptions();
    var draft = mappingState.draft;
    var problems = [];

    if (['side', 'flag'].indexOf(mappingState.amountMode) >= 0 &&
        !String(draft.drCrDebitCode || '').trim() && !String(draft.drCrCreditCode || '').trim()) {
      problems.push('借方代碼或貸方代碼至少填寫一個');
    }
    if (['side', 'flag'].indexOf(mappingState.amountMode) >= 0 && draft.drCrDebitCode && draft.drCrCreditCode &&
        sameCode(draft.drCrDebitCode, draft.drCrCreditCode, draft.drCr)) {
      problems.push('借方與貸方代碼必須不同');
    }

    if (options.approvalDateMode === 'mapped' && !draft.approvalDate) {
      problems.push('傳票核准日請選擇來源欄，或改選「—」（沒有核准日）或「與總帳日期相同」');
    }
    if (options.approvalDateMode === 'sameAsGlDate' && draft.approvalDate) {
      problems.push('核准日選「與總帳日期相同」時，不可同時指派「傳票核准日」來源欄');
    }
    if (options.approvalDateMode === 'unmapped' && draft.approvalDate) {
      problems.push('核准日選「—」（沒有核准日）時，不可同時指派「傳票核准日」來源欄');
    }

    if (draft.postingStatus) {
      var policy = options.postingStatusPolicy;
      var accepted = policy && Array.isArray(policy.acceptedValues) ? policy.acceptedValues : [];
      if (accepted.length === 0 && !(policy && policy.includeBlank)) {
        problems.push('過帳狀態至少選一個代表「已過帳」的值，或勾選「空白也視為已過帳」');
      }
    }

    var manual = options.manualAutoPolicy || { manualValues: [], automaticValues: [] };
    if ((!manual.manualValues.length && manual.unlistedValueKind !== 'manual') ||
        (!manual.automaticValues.length && manual.unlistedValueKind !== 'automatic')) {
      problems.push('人工與自動代碼各需至少一個值，或在「如何區分人工與自動」改選只指定一側');
    }

    if ((options.rdeFields || []).some(function (field) {
      return !field.label || !field.label.trim();
    })) {
      problems.push('請填寫攸關資料元素欄位的顯示名稱');
    }

    return problems;
  }

  /* ---- GL 標準化政策編輯器 ---------------------------------------------------- */

  function glOptionsHtml(importInfo, mappingState) {
    var options = glOptions();
    var draft = mappingState.draft;
    var dcProfile = draft.drCr && valueProfiles('gl')[draft.drCr];
    var dcNotice = ['side', 'flag'].indexOf(mappingState.amountMode) >= 0 && draft.drCrDebitCode && draft.drCrCreditCode && dcProfile
      ? comparisonNotice(dcProfile, draft.drCr) : '';
    // 總帳配對設定標上識別：換金額欄位格式時裡面多出或少掉的設定各自長出來或收起來，其他的設定跟著平順移動（app.js 的 JetMotion）。
    return (
      '<section class="map-options" aria-label="總帳配對設定" data-bind="gl-options" data-motion-key="map-options-gl">' +
        dcNotice +
        postingStatusPolicyHtml(options, draft) +
        manualAutoPolicyHtml(options, draft) +
        fillDownFieldsHtml(options, draft) +
        rdeFieldsHtml(options) +
      '</section>'
    );
  }

  // 傳票核准日只在這一個下拉設定：選來源欄就代表由來源欄提供，
  // 另有「沒有核准日」與「與總帳日期相同」兩個選項。選項的值加上前綴，因為來源欄名可能是任意字串。
  // 送出時仍是 approvalDateMode 與 approvalDate 的組合。
  function approvalChoiceHtml(options, draft, importInfo) {
    var mode = options.approvalDateMode;
    var selected = mode === 'mapped' && draft.approvalDate
      ? 'column:' + draft.approvalDate
      : 'mode:' + (mode === 'sameAsGlDate' ? 'sameAsGlDate' : 'unmapped');
    function option(value, label) {
      return '<option value="' + Ui.esc(value) + '"' + (value === selected ? ' selected' : '') + '>' + Ui.esc(label) + '</option>';
    }
    var modeLabels = {};
    Ui.GL_APPROVAL_DATE_MODES.forEach(function (m) { modeLabels[m.value] = m.label; });
    var columns = importInfo.columns || [];

    var note = mode === 'mapped' && draft.approvalDate && draft.approvalDate === draft.glDate
      ? '這一欄也是總帳日期的來源欄' : '';

    return '<div class="map-approval" data-mapping-field="approvalDate">' +
      '<select class="mapping-table__select" data-approval-choice data-mapping-key="approvalDate"' +
        ' data-focus-key="gl-approval-choice" aria-label="傳票核准日的來源"' + (note ? ' aria-describedby="gl-approval-help"' : '') + '>' +
        option('mode:unmapped', modeLabels.unmapped) +
        option('mode:sameAsGlDate', modeLabels.sameAsGlDate) +
        (columns.length ? '<optgroup label="來源欄">' + columns.map(function (column) {
          return option('column:' + column, column);
        }).join('') + '</optgroup>' : '') +
      '</select>' +
      (note ? '<p class="map-options__note" id="gl-approval-help" data-motion-key="gl-approval-help">' + note + '</p>' : '') +
      '</div>';
  }

  // 按下「讀取來源值」後按鈕會消失，焦點依序交給讀取中的提示、讀取失敗或讀取被取消、被擋下時的重試鈕、讀出的值清單第一個控制項，最後是值清單本身
  // （app.js 的 data-focus-successor）。不這樣做的話，按下後焦點會掉到頁面本身。提示與清單用 tabindex="-1" 才能取得焦點，也不會排進 Tab 順序。
  var POSTING_VALUES_FOCUS = '[data-values-loading=posting]; [data-load-failure] [data-action=load-posting-profile]; ' +
    '[data-load-interruption] [data-action=load-posting-profile]; .value-option-list [data-posting-value]; .value-option-list';
  var MANUAL_VALUES_FOCUS = '[data-values-loading=manual]; [data-load-failure] [data-action=load-manual-profile]; ' +
    '[data-load-interruption] [data-action=load-manual-profile]; .value-assign-list [data-manual-assign]; .value-assign-list';

  function postingStatusPolicyHtml(options, draft) {
    if (!draft.postingStatus) {
      return '<fieldset class="map-options__group">' +
        '<legend class="map-options__legend">過帳狀態</legend>' +
        '<p class="map-options__note">未指派「過帳狀態」來源欄時，查核期間內的分錄都納入測試</p>' +
        '</fieldset>';
    }

    var policy = options.postingStatusPolicy || { acceptedValues: [], includeBlank: false };
    var accepted = policy.acceptedValues || [];
    var profile = valueProfiles('gl')[draft.postingStatus];
    var body;
    // 讀取中的提示、失敗提示與讀到的值清單各有識別：按「讀取來源值」後清單從標題下長出來，提示收起來，
    // 和其他展開的區塊一樣（app.js 的 JetMotion）。
    // 提示用「state:」、清單用「:欄名」，來源欄剛好叫 loading 或 error 時兩者也不會被當成同一個東西。
    if (!profile || profile.metadataOnly) {
      body = '<button type="button" class="btn btn--ghost btn--tiny" data-action="load-posting-profile" data-focus-successor="' + POSTING_VALUES_FOCUS + '">' +
        '讀取來源值</button>';
    } else if (profile.loading) {
      body = '<p class="map-options__note" data-motion-key="posting-values-state:loading" data-values-loading="posting" tabindex="-1"' +
        ' data-focus-successor="' + POSTING_VALUES_FOCUS + '">讀取來源值中…</p>';
    } else if (profile.error) {
      body = Ui.loadFailureHtml('讀取來源值失敗', { 'data-action': 'load-posting-profile', 'data-focus-successor': POSTING_VALUES_FOCUS }, { 'data-motion-key': 'posting-values-state:error' });
    } else if (profile.interruption) {
      // 讀取被取消或被另一項作業擋下時不算失敗，在同一個位置改用一般提示，按鈕、焦點接替與識別都和失敗時相同。
      body = Ui.loadInterruptionHtml(profile.interruption, { 'data-action': 'load-posting-profile', 'data-focus-successor': POSTING_VALUES_FOCUS }, { 'data-motion-key': 'posting-values-state:error' });
    } else {
      var postingComparisonReady = missingComparisonCodes(profile, draft.postingStatus).length === 0;
      var checks = profile.values.map(function (item, index) {
        var checked = accepted.some(function (value) {
          return sameCode(value, item.value, draft.postingStatus);
        });
        return '<label class="value-option">' +
          '<input type="checkbox" data-posting-value="' + Ui.esc(item.value) + '"' +
            ' data-focus-key="posting-value-' + Ui.esc(JSON.stringify([draft.postingStatus, item.value])) + '"' +
            (postingComparisonReady ? '' : ' disabled title="正在確認來源值對應"') +
            (checked ? ' checked' : '') + ' id="posting-value-' + index + '">' +
          '<span class="value-option__text">' + Ui.esc(item.value) + '</span>' +
          '<span class="value-option__count">' + Ui.countText(item.count) + ' 列</span>' +
          '</label>';
      }).join('');
      body = '<div class="map-options__values" data-motion-key="' + Ui.esc('posting-values:' + draft.postingStatus) + '">' +
        '<p class="map-options__note">來源欄「' + Ui.esc(draft.postingStatus) + '」' + (profile.countedFillDown ? '往下填補後' : '') + '共 ' +
          Ui.countText(profile.distinctCount) + ' 種值、空白 ' +
          Ui.countText(profile.blankCount) + ' 列，勾選代表「已過帳」的值' +
          (profile.truncated ? '。來源值太多，系統只列出最常出現的幾種。' : '') +
        '</p>' +
        recountNotice(profile, draft.postingStatus) +
        comparisonNotice(profile, draft.postingStatus) +
        '<div class="value-option-list" tabindex="-1" aria-busy="' + !postingComparisonReady + '" data-preserve-scroll="posting-values-' + Ui.esc(draft.postingStatus) + '">' + checks + '</div>' +
        (profile.truncated
          ? '<div class="map-options__inline">' +
              '<label class="map-options__inline-label" for="posting-value-add">補充其他值</label>' +
              '<input class="form__input form__input--tiny" type="text" id="posting-value-add"' +
                ' data-bind="posting-value-add" data-focus-key="posting-value-add-' + Ui.esc(draft.postingStatus) +
                '" value="' + Ui.esc(codeInputDrafts().posting || '') + '">' +
              '<button type="button" class="btn btn--ghost btn--tiny" data-action="add-posting-value" aria-label="加入已過帳的值" data-focus-key="add-posting-value-' + Ui.esc(draft.postingStatus) + '">' +
                '加入</button>' +
            '</div>'
          : '') +
        '</div>';
    }

    var selected = accepted.length
      ? '<p class="map-options__note map-options__accepted" data-motion-key="accepted-values">目前接受：' +
          accepted.map(function (value) {
            return '<span class="value-chip" data-motion="inline" data-motion-key="' + Ui.esc('accepted-' + value) + '">' + Ui.esc(value) +
              '<button type="button" class="value-chip__remove" data-remove-posting-value="' +
              Ui.esc(value) + '" aria-label="移除 ' + Ui.esc(value) + '">×</button></span>';
          }).join('') + '</p>'
      : '';

    return '<fieldset class="map-options__group">' +
      '<legend class="map-options__legend">過帳狀態</legend>' +
      '<div class="map-options__posting">' +
      '<div class="map-options__choices">' + body + selected + '</div>' +
      '<label class="value-option">' +
        '<input type="checkbox" data-option-bind="includeBlank" data-focus-key="gl-include-blank"' +
          (policy.includeBlank ? ' checked' : '') + '>' +
        '<span class="value-option__text">空白也視為已過帳</span>' +
      '</label></div>' +
      '</fieldset>';
  }

  // 加入與移除代碼時，動態效果用這裡的識別追蹤每一格：值沒變的沿用原本的識別，改了值的那一格沿用同一位置原本的識別。
  // 所以清掉中間一格時，收起來的就是那一格，其他格不會換值。就地改字也不會被當成移除再加入。
  var codeMotion = { manual: [], automatic: [] };
  var codeMotionSerial = 0;

  function codeMotionKeys(values, group) {
    var previous = codeMotion[group] || [];
    var used = previous.map(function () { return false; });
    var keys = values.map(function (value) {
      for (var i = 0; i < previous.length; i += 1) {
        if (!used[i] && previous[i].value === value) { used[i] = true; return previous[i].key; }
      }
      return null;
    }).map(function (key, index) {
      if (key) { return key; }
      if (index < previous.length && !used[index]) { used[index] = true; return previous[index].key; }
      codeMotionSerial += 1;
      return 'code-' + group + '-' + codeMotionSerial;
    });
    codeMotion[group] = values.map(function (value, index) { return { value: value, key: keys[index] }; });
    return keys;
  }

  // 代碼排成一列，所以加入與移除時左右收放（data-motion="inline"）。
  function codeInputsHtml(values, group) {
    var keys = codeMotionKeys(values, group);
    return values.map(function (value, index) {
      var source = Store.getState().mapping.gl.draft.isManual;
      var missing = missingSourceCode(value, source);
      return '<label class="map-options__code-value" data-motion="inline" data-motion-key="' + Ui.esc(keys[index]) + '"><input type="text" class="form__input"' +
        ' data-source-code="' + Ui.esc(value) + '" data-manual-code-edit="' + group + ':' + index +
        '" data-code-group="' + group + '" data-code-index="' + index + '" aria-label="' +
        (group === 'manual' ? '人工' : '自動') + '代碼 ' + (index + 1) +
        '" data-focus-key="manual-code-edit-' + Ui.esc(source) + '-' + group + '-' + index + '" value="' + Ui.esc(value) + '">' +
        (missing ? '<span class="map-options__note">來源裡沒有這個值</span>' : '') + '</label>';
    }).join('');
  }

  function manualAutoPolicyHtml(options, draft) {
    var policy = options.manualAutoPolicy;
    if (!draft.isManual) {
      return '<fieldset class="map-options__group">' +
        '<legend class="map-options__legend">人工/自動分錄代碼</legend>' +
        '<p class="map-options__note">未指派「人工/自動分錄」來源欄時，需要這一欄的測試無法執行</p>' +
        '</fieldset>';
    }

    // 先顯示「如何區分人工與自動」與空白處理方式，再列出代碼和需要時才核對的來源值，代碼只列目前選擇需要的那幾組。
    // 這裡用來顯示的預設值不會寫進政策，所以不影響空白處理與分類結果。
    var mode = policy.unlistedValueKind || 'reject';
    var blank = policy.blankValueKind || 'reject';
    var modeHint = {
      reject: '每個非空白值都要指定人工或自動',
      automatic: '其他非空白值一律算自動',
      manual: '其他非空白值一律算人工'
    }[mode];
    var modeSelector = '<div class="map-options__field"><label>如何區分人工與自動<select class="form__select" data-manual-mode data-focus-key="manual-mode">' +
      [['reject', '分別指定人工、自動'], ['automatic', '只指定人工代碼'],
        ['manual', '只指定自動代碼']].map(function (item) {
        return '<option value="' + item[0] + '"' + (item[0] === mode ? ' selected' : '') + '>' + item[1] + '</option>';
      }).join('') + '</select></label>' +
      '<p class="map-options__note">' + modeHint + '</p></div>';
    var profile = valueProfiles('gl')[draft.isManual];
    var blankSelector = '<div class="map-options__field"><label>來源空白時<select class="form__select" data-manual-blank data-focus-key="manual-blank">' +
      [['reject', '先補齊來源資料'], ['manual', '視為人工'], ['automatic', '視為自動'],
        ['unclassified', '不判定人工或自動']].map(function (item) {
        return '<option value="' + item[0] + '"' + (item[0] === blank ? ' selected' : '') + '>' + item[1] + '</option>';
      }).join('') + '</select></label></div>';
    var sourceReady = !!profile && !profile.metadataOnly && !profile.loading && !profileUnread(profile);
    var showCodes = !sourceReady || codeInputDrafts().manualEditor === 'codes';
    var body;
    // 讀取被取消或被另一項作業擋下時不算失敗，在失敗提示的位置改用一般提示，按鈕、焦點接替與識別都和失敗時相同。
    if (!profile || profile.metadataOnly) {
      body = (profile && profile.sourceReadError
        ? Ui.loadFailureHtml('讀取來源值失敗', { 'data-action': 'load-manual-profile', 'data-focus-successor': MANUAL_VALUES_FOCUS })
        : profile && profile.sourceReadInterruption
          ? Ui.loadInterruptionHtml(profile.sourceReadInterruption, { 'data-action': 'load-manual-profile', 'data-focus-successor': MANUAL_VALUES_FOCUS })
          : '<p class="map-options__note"><button type="button" class="btn btn--ghost btn--tiny" data-action="load-manual-profile" data-focus-successor="' + MANUAL_VALUES_FOCUS + '">讀取來源值</button></p>') +
        (profile ? comparisonNotice(profile, draft.isManual) : '');
    } else if (profile.loading) {
      body = '<p class="map-options__note" data-motion-key="manual-values-state:loading" data-values-loading="manual" tabindex="-1"' +
        ' data-focus-successor="' + MANUAL_VALUES_FOCUS + '">讀取來源值中…</p>';
    } else if (profile.error) {
      body = Ui.loadFailureHtml('讀取來源值失敗', { 'data-action': 'load-manual-profile', 'data-focus-successor': MANUAL_VALUES_FOCUS }, { 'data-motion-key': 'manual-values-state:error' });
    } else if (profile.interruption) {
      body = Ui.loadInterruptionHtml(profile.interruption, { 'data-action': 'load-manual-profile', 'data-focus-successor': MANUAL_VALUES_FOCUS }, { 'data-motion-key': 'manual-values-state:error' });
    } else {
      var comparisonReady = missingComparisonCodes(profile, draft.isManual).length === 0;
      var rows = profile.values.map(function (item, index) {
        var isManual = policy.manualValues.some(function (v) {
          return sameCode(v, item.value, draft.isManual);
        });
        var isAutomatic = policy.automaticValues.some(function (v) {
          return sameCode(v, item.value, draft.isManual);
        });
        var assigned = !comparisonReady ? 'pending' : (isManual && isAutomatic ? 'conflict' : (isManual ? 'manual' : (isAutomatic ? 'automatic' : 'none')));
        function radio(value, label) {
          return '<label class="mode-option mode-option--tiny">' +
            '<input type="radio" name="manual-code-' + index + '" value="' + value + '"' +
              (comparisonReady ? '' : ' disabled title="正在確認來源值對應"') +
              (assigned === value ? ' checked' : '') +
              ' data-manual-assign="' + Ui.esc(item.value) + '"' +
              ' data-focus-key="manual-value-' + Ui.esc(JSON.stringify([draft.isManual, item.value, value])) + '">' +
            '<span>' + label + '</span></label>';
        }
        return '<li class="value-assign">' +
          '<span class="value-assign__value">' + Ui.esc(item.value) + '</span>' +
          '<span class="value-assign__count">' + Ui.countText(item.count) + ' 列</span>' +
          // 每個來源值各有一組選項，這一組用來源值命名，螢幕報讀軟體才不會只唸出重複的「人工」。
          '<span class="value-assign__modes" role="' + (mode === 'reject' ? 'radiogroup' : 'group') +
            '" aria-label="來源值「' + Ui.esc(item.value) + '」">' + (assigned === 'conflict' ? '<span class="map-options__note">人工與自動重複</span>' : '') + (mode === 'reject'
            ? radio('manual', '人工') + radio('automatic', '自動') + radio('none', '不歸類')
            : '<label class="mode-option mode-option--tiny"><input type="checkbox" data-manual-include="' + Ui.esc(item.value) + '"' +
              (comparisonReady ? '' : ' disabled title="正在確認來源值對應"') +
              (comparisonReady && (mode === 'automatic' ? isManual : isAutomatic) ? ' checked' : '') +
              ' data-focus-key="manual-include-' + Ui.esc(JSON.stringify([draft.isManual, item.value])) + '"><span>' + (mode === 'automatic' ? '列為人工' : '列為自動') + '</span></label>') + '</span>' +
          '</li>';
      }).join('');
      // 來源值清單整塊有識別：讀到值或從輸入代碼切回來時整塊長出來，切去輸入代碼時整塊收起來。
      body = '<div class="map-options__values" data-motion-key="' + Ui.esc('manual-values:' + draft.isManual) + '">' +
        '<p class="map-options__note">來源欄「' + Ui.esc(draft.isManual) + '」' + (profile.countedFillDown ? '往下填補後' : '') + '共 ' +
          Ui.countText(profile.distinctCount) + ' 種值、空白 ' +
          Ui.countText(profile.blankCount) + ' 列' +
          (profile.truncated ? '。來源值太多，系統只列出最常出現的幾種。' : '') +
        '</p>' +
        recountNotice(profile, draft.isManual) +
        comparisonNotice(profile, draft.isManual) +
        sourcePresenceNotice(profile, draft.isManual) +
        '<ul class="value-assign-list" tabindex="-1" aria-busy="' + !comparisonReady + '" data-preserve-scroll="manual-values-' + Ui.esc(draft.isManual) + '">' + rows + '</ul>' +
        '</div>';
    }

    // 代碼整塊與人工、自動兩組各有識別。按「改從來源值選取」或「改用輸入代碼」會換掉整塊，改「如何區分人工與自動」會多出或少掉一組，
    // 這時整塊或那一組會平順地長出來或收起來。
    var codes =
      '<div class="map-options__codes" data-motion-key="manual-codes">' +
        (mode === 'manual' ? '' : '<div class="map-options__code-group" data-motion-key="code-group-manual">' +
          '<span class="map-options__code-label">人工代碼</span>' +
          codeInputsHtml(policy.manualValues, 'manual') +
          '<label class="visually-hidden" for="manual-code-add">新增人工代碼</label>' +
          '<input class="form__input form__input--tiny" type="text" id="manual-code-add"' +
            ' data-bind="manual-code-add" data-focus-key="manual-code-add-' + Ui.esc(draft.isManual) +
            '" value="' + Ui.esc(codeInputDrafts().manual || '') + '" placeholder="新增代碼">' +
          '<button type="button" class="btn btn--ghost btn--tiny" data-action="add-code"' +
            ' data-code-group="manual" aria-label="加入人工代碼" data-focus-key="add-manual-code-' + Ui.esc(draft.isManual) + '">加入</button>' +
        '</div>') +
        (mode === 'automatic' ? '' : '<div class="map-options__code-group" data-motion-key="code-group-automatic">' +
          '<span class="map-options__code-label">自動代碼</span>' +
          codeInputsHtml(policy.automaticValues, 'automatic') +
          '<label class="visually-hidden" for="automatic-code-add">新增自動代碼</label>' +
          '<input class="form__input form__input--tiny" type="text" id="automatic-code-add"' +
            ' data-bind="automatic-code-add" data-focus-key="automatic-code-add-' + Ui.esc(draft.isManual) +
            '" value="' + Ui.esc(codeInputDrafts().automatic || '') + '" placeholder="新增代碼">' +
          '<button type="button" class="btn btn--ghost btn--tiny" data-action="add-code"' +
            ' data-code-group="automatic" aria-label="加入自動代碼" data-focus-key="add-automatic-code-' + Ui.esc(draft.isManual) + '">加入</button>' +
        '</div>') +
      '</div>';
    var switcher = sourceReady ? '<div class="map-options__entry-tools"><button type="button" class="btn btn--ghost btn--tiny" data-action="manual-entry-' +
      (showCodes ? 'values' : 'codes') + '" data-focus-key="manual-entry-switch">' +
      (showCodes ? '改從來源值選取' : '改用輸入代碼') + '</button></div>' : '';
    var sourceStatus = sourceReady && showCodes
      ? comparisonNotice(profile, draft.isManual) + sourcePresenceNotice(profile, draft.isManual) : body;
    return '<fieldset class="map-options__group">' +
      '<legend class="map-options__legend">人工/自動分錄代碼</legend>' +
      '<div class="map-options__settings">' + modeSelector + blankSelector + '</div>' +
      switcher + (showCodes ? codes : '') +
      '<div class="map-options__source">' + sourceStatus + '</div>' +
      '</fieldset>';
  }

  // 只有尚未用於核心配對的來源欄可供選擇。批次設為文字時保留已選欄位的名稱與資料類型。
  // 型別解析、空白判定與失敗時的整批 rollback 都在系統端處理，畫面不自己猜型別。
  function toggleAllRdeFields(selectAll) {
    var state = Store.getState();
    var current = state.mapping.gl.options.rdeFields || [];
    var columns = Store.availableGlRdeColumns();
    var byColumn = Object.create(null);
    current.forEach(function (field) { byColumn[field.sourceColumn] = field; });
    mappingCommitErrors.gl = null;
    Store.patchGlMappingOptions({
      rdeFields: selectAll
        ? columns.map(function (column) {
            return byColumn[column] || { sourceColumn: column, label: column, valueType: 'text' };
          })
        : []
    });
  }

  function selectCreationDateRde(column) {
    pendingCreationDate = null;
    if (Store.availableGlRdeColumns().indexOf(column) < 0) { Store.touch(); return; }
    var fields = glOptions().rdeFields || [];
    var occupied = fields.find(function (field) { return field.sourceColumn === column; });
    if (occupied && (occupied.label !== '傳票建立日' || occupied.valueType !== 'date')) {
      pendingCreationDate = { project: Store.getState().project, batch: Store.getState().importState.gl,
        column: column, fields: JSON.stringify(fields), label: occupied.label, valueType: occupied.valueType };
      Store.touch();
      return;
    }
    if (occupied) { Store.touch(); return; }
    var existing = fields.find(function (field) { return field.label === '傳票建立日'; });
    var replacement = Object.assign({}, existing || {}, { sourceColumn: column, label: '傳票建立日', valueType: 'date' });
    var next = fields.map(function (field) { return field === existing ? replacement : field; });
    if (!existing) { next.push(replacement); }
    mappingCommitErrors.gl = null;
    Store.patchGlMappingOptions({ rdeFields: next });
  }

  function currentCreationDateRequest() {
    if (pendingCreationDate && (pendingCreationDate.project !== Store.getState().project ||
        pendingCreationDate.batch !== Store.getState().importState.gl ||
        pendingCreationDate.fields !== JSON.stringify(glOptions().rdeFields || []) ||
        Store.availableGlRdeColumns().indexOf(pendingCreationDate.column) < 0)) { pendingCreationDate = null; }
    return pendingCreationDate;
  }

  function creationDateConfirmationHtml(request) {
    var other = (glOptions().rdeFields || []).some(function (field) {
      return field.sourceColumn !== request.column && field.label === '傳票建立日';
    });
    return '<div role="status" class="map-options__note" data-motion-key="created-date-confirm">這個來源欄目前是「' + Ui.esc(request.label) + '」欄位，' +
      '改成傳票建立日後會以日期讀取' +
      (other ? '，另一個「傳票建立日」仍會保留' : '') +
      '<div class="map-options__inline">' +
        '<button type="button" class="btn btn--ghost" data-action="confirm-created-date">把它改成傳票建立日</button>' +
        '<button type="button" class="btn btn--ghost" data-action="cancel-created-date">取消</button>' +
      '</div></div>';
  }

  // 往下填補是對來源欄做的：配到同一個來源欄的欄位一起勾、一起取消。
  // 回傳依欄位目錄順序排好的清單，和後端正規化的結果一致，草稿與已確認的版本才比得出「沒有改」。
  function fillDownByColumn(draft, keys) {
    var columns = Object.create(null);
    keys.forEach(function (key) { if (draft[key]) { columns[draft[key]] = true; } });
    return Ui.GL_FIELDS.filter(function (field) {
      return !field.literal && draft[field.key] && columns[draft[field.key]];
    }).map(function (field) { return field.key; });
  }

  // 往下填補空白在第三步確認配對時執行。這一區列出草稿裡有來源欄的欄位，借方與貸方代碼是字面值，所以不列。
  // 確認配對時，後端把勾選欄位的空白補成同一來源內上一列的值，PBC-GL 保持原樣。
  // 還沒指派任何來源欄時不顯示這一區。
  function fillDownFieldsHtml(options, draft) {
    var chosen = fillDownByColumn(draft, options.fillDownFields || []);
    var candidates = Ui.GL_FIELDS.filter(function (field) { return !field.literal && draft[field.key]; });
    if (!candidates.length) { return ''; }

    var rows = candidates.map(function (field) {
      var checked = chosen.indexOf(field.key) >= 0;
      var hint = '';
      if (field.key === 'lineItem') { hint = '勾選後，1 下方的空白也會填成 1，不會依序編號'; }
      if (field.key === 'voucherNumber' && checked && !draft.lineItem) { hint = '先填補傳票號碼，再自動編列項次'; }
      var hintId = 'fill-down-hint-' + field.key;
      // 每一列有識別：換來源欄或換金額欄位格式後多出或少掉的欄位各自長出來或收起來（app.js 的 JetMotion）。
      return '<li class="fill-down-field' + (checked ? ' is-selected' : '') + '" data-motion-key="' + Ui.esc('fill-down-' + field.key) + '">' +
        '<label class="fill-down-field__option" title="來源欄「' + Ui.esc(draft[field.key]) + '」">' +
          '<span class="value-option">' +
          '<input type="checkbox" data-fill-down-field="' + Ui.esc(field.key) + '" data-focus-key="fill-down-' + Ui.esc(field.key) + '"' +
            (hint ? ' aria-describedby="' + hintId + '"' : '') +
            (checked ? ' checked' : '') + '>' +
          '<span class="value-option__text">' + Ui.esc(field.label) + '</span></span>' +
          (hint ? '<span class="fill-down-field__hint" id="' + hintId + '" aria-hidden="true">' + hint + '</span>' : '') +
        '</label>' +
        '</li>';
    }).join('');

    return '<fieldset class="map-options__group" data-motion-key="map-options-fill-down">' +
      '<legend class="map-options__legend">往下填補空白</legend>' +
      '<p class="map-options__note map-options__note--wide">確認配對時，勾選欄位的空白格會沿用同欄上方最近的值。原始檔的內容與格式不變</p>' +
      (draft.voucherNumber ? '<p class="map-options__note map-options__note--wide">例如，若每張傳票只在第一列填寫號碼，請勾選「傳票號碼」</p>' : '') +
      '<ul class="fill-down-list" data-preserve-scroll="fill-down-fields">' + rows + '</ul>' +
      '</fieldset>';
  }

  function rdeColumnFocusKey(column) { return 'rde-column-' + column; }

  function rdeFieldsHtml(options) {
    var selected = options.rdeFields || [];
    var columns = Store.availableGlRdeColumns();
    var selectedByColumn = Object.create(null);
    selected.forEach(function (field) { selectedByColumn[field.sourceColumn] = field; });
    var allSelected = columns.length > 0 && columns.every(function (column) {
      return !!selectedByColumn[column];
    });

    var request = currentCreationDateRequest();
    var rows = columns.map(function (column, index) {
      var hit = selectedByColumn[column];
      var pending = request && request.column === column;
      var setting = pending ? 'createdDate' : (hit ? hit.valueType : '');
      var name = Ui.esc(column);
      var label = hit
        ? '<label class="visually-hidden" for="rde-label-' + index + '">' + name + ' 的顯示名稱</label>' +
          '<input class="form__input" type="text" id="rde-label-' + index + '" data-motion="fade" data-motion-key="rde-label-' + name + '"' +
            ' data-rde-label="' + name + '" data-focus-key="rde-label-' + name + '"' +
            ' value="' + Ui.esc(hit.label) + '" maxlength="' + Ui.RDE_MAX_LABEL_LENGTH + '">'
        : '';
      return '<li class="rde-field" data-motion-key="rde-field-' + name + '">' +
        '<span class="value-option__text">' + name + '</span>' +
        '<span class="rde-field__controls">' +
          '<label class="visually-hidden" for="rde-type-' + index + '">' + name + ' 的資料類型</label>' +
          '<select id="rde-type-' + index + '" data-rde-column="' + name + '" data-focus-key="' + Ui.esc(rdeColumnFocusKey(column)) + '">' +
            '<option value="">不使用</option>' +
            Ui.RDE_VALUE_TYPES.map(function (t) {
              return '<option value="' + t.value + '"' + (setting === t.value ? ' selected' : '') + '>' + t.label + '</option>';
            }).join('') +
            '<optgroup label="設為日期並填入顯示名稱">' +
              '<option value="createdDate"' + (pending ? ' selected' : '') + '>傳票建立日</option>' +
            '</optgroup>' +
          '</select>' + label +
        '</span>' +
        (pending ? creationDateConfirmationHtml(request) : '') +
      '</li>';
    }).join('');

    var bulk = columns.length > 1
      ? '<span class="map-options__inline">' +
          '<button type="button" class="btn btn--ghost btn--tiny" data-action="select-all-rde" data-focus-key="rde-select-all"' +
            (allSelected ? ' disabled' : '') + '>未使用欄位設為文字</button>' +
          '<button type="button" class="btn btn--ghost btn--tiny" data-action="clear-all-rde" data-focus-key="rde-clear-all"' +
            (selected.length === 0 ? ' disabled' : '') + '>本清單全部不使用</button>' +
        '</span>' : '';
    return '<fieldset class="map-options__group">' +
      '<legend class="map-options__legend">攸關資料元素欄位</legend>' +
      (rows
        ? '<div class="rde-toolbar"><span class="map-options__note">選擇要用於篩選及匯出的欄位</span>' + bulk + '</div>' +
          '<ul class="rde-field-list" data-preserve-scroll="rde-fields">' +
            '<li class="rde-field rde-field--heading" aria-hidden="true">來源欄位' +
              '<span class="rde-field__controls"><span>欄位設定</span><span>顯示名稱</span></span></li>' +
            rows + '</ul>'
        : '<p class="map-options__note">沒有可額外保留的來源欄</p>') +
      '</fieldset>';
  }

  /* ---- 狀態判定 -------------------------------------------------------------- */

  // 草稿（只看非空值）與已提交快照逐鍵相等、模式也一致時，才算沒有偏離。
  function comparableOptions(options, mapping) {
    if (!options || !Array.isArray(options.fillDownFields)) { return options; }
    return Object.assign({}, options, { fillDownFields: fillDownByColumn(mapping || {}, options.fillDownFields) });
  }

  function draftMatchesCommitted(mappingState, mode) {
    var committed = mappingState.committed;
    if (!committed || !committed.mapping) { return false; }
    if (committed.mode && committed.mode !== mode) { return false; }
    // 往下填補的勾選依來源欄成組後再比：存下的清單可能只有其中一個欄位，畫面與送出的卻是整組。
    if (committed.options && JSON.stringify(comparableOptions(mappingState.options, mappingState.draft)) !==
        JSON.stringify(comparableOptions(committed.options, committed.mapping))) { return false; }

    var draftKeys = Object.keys(mappingState.draft).filter(function (k) { return mappingState.draft[k]; });
    var committedKeys = Object.keys(committed.mapping).filter(function (k) { return committed.mapping[k]; });
    if (draftKeys.length !== committedKeys.length) { return false; }

    return draftKeys.every(function (k) { return mappingState.draft[k] === committed.mapping[k]; });
  }

  function selectedMode(modes, mode) {
    return modes.filter(function (m) { return m.value === (mode === 'flag' ? 'side' : mode); })[0];
  }

  // 金額方式的單選群組。選取的方式要相減或依正負號判斷時，下方說明金額怎麼算，
  // 螢幕報讀軟體也會從群組讀到這句說明。直接取用一欄的方式沒有說明。
  function modeGroupHtml(kind, modes, mode) {
    var radios = modes.map(function (m) {
      return '<label class="mode-option">' +
        '<input type="radio" name="mode-' + kind + '" value="' + m.value + '"' +
          ((mode === 'flag' ? 'side' : mode) === m.value ? ' checked' : '') + ' data-focus-key="mode-' + kind + '-' + m.value + '">' +
        '<span>' + m.label + '</span></label>';
    }).join('');
    var hit = selectedMode(modes, mode);
    var noteId = 'mapping-' + kind + '-mode-note';
    return '<div class="mode-group" role="radiogroup" aria-label="金額欄位格式"' +
        (hit && hit.note ? ' aria-describedby="' + noteId + '"' : '') + '>' + radios + '</div>' +
      (hit && hit.note ? '<p class="mode-group__note" id="' + noteId + '">' + Ui.esc(hit.note) + '</p>' : '');
  }

  /* ---- 畫面繪製 --------------------------------------------------------------- */

  function mappingSection(kind, title, fields, modes, importInfo, mappingState, mode) {
    if (!importInfo) {
      return (
        '<section class="mapping-section">' +
          '<h3 class="mapping-section__title">' + title + '</h3>' +
          '<p class="mapping-section__warn">尚未匯入 ' + (kind === 'gl' ? 'GL' : 'TB') + '</p>' +
        '</section>'
      );
    }

    var committed = mappingState.committed;
    var matches = draftMatchesCommitted(mappingState, mode);

    // 已提交、草稿未偏離且未按下「重新配對」時，顯示收合摘要卡。
    if (committed && matches && !editing[kind]) {
      return summarySection(kind, title, fields, modes, importInfo, mappingState, mode);
    }

    return Store.getState().mappingUiMode === 'grid'
      ? gridEditSection(kind, title, fields, modes, importInfo, mappingState, mode, committed, matches)
      : classicEditSection(kind, title, fields, modes, importInfo, mappingState, mode, committed, matches);
  }

  function summarySection(kind, title, fields, modes, importInfo, mappingState, mode) {
    var committed = mappingState.committed;
    var listId = 'mapping-list-' + kind;
    var listOpen = openMappingLists.has(committed);

    var selected = selectedMode(modes, mode);
    var facts = [selected ? selected.label : mode];
    if (committed.projectedRowCount != null) {
      facts.push('共 ' + Ui.countText(committed.projectedRowCount) + ' 筆');
    }
    // 確認配對時往下填補的格數會跟著配對一起儲存，所以重開案件也列得出來。沒有填補時不列。
    if (committed.fillDownCount) {
      facts.push('往下填補 ' + Ui.countText(committed.fillDownCount) + ' 格空白');
    }
    if (kind === 'gl' && committed.mapping && !committed.mapping.lineItem) {
      facts.push('傳票文件項次：自動編號');
    }

    return (
      '<section class="mapping-section" data-bind="mapping-' + kind + '" data-motion-key="mapping-' + kind + '-summary">' +
        '<h3 class="mapping-section__title">' + title + '</h3>' +
        '<div class="mapping-summary">' +
          '<p class="mapping-summary__status">已確認配對' +
            '<span class="mapping-summary__facts">' + facts.map(Ui.esc).join('，') + '</span>' +
            '<button type="button" class="jet-view jet-view--expand" data-mapping-list' +
              Ui.disclosureAttributes(listOpen, listId) + '>簡易清單</button></p>' +
          '<div class="mapping-summary__list mapping-table-wrap" id="' + listId + '"' + (listOpen ? '' : ' hidden') + '>' +
            confirmedListHtml(fields, committed.mapping, mode, selected) + '</div>' +
          sourceGridHtml(kind, fields, importInfo, committed.mapping, mode, committed) +
          literalNoteHtml(fields, committed) +
          committedOptionsHtml(kind, committed) +
          dateNoticesHtml(kind, committed) +
          '<div class="panel__actions panel__actions--start">' +
            // 打開右側資料預覽的檢視一律寫「資料預覽」，字後面接面板圖示。
            '<button type="button" class="jet-view jet-view--preview" data-action="preview-target-' + kind +
              '" aria-label="資料預覽：' + (kind === 'gl' ? 'GL' : 'TB') + '">資料預覽</button>' +
            '<button type="button" class="btn btn--ghost" data-action="remap-' + kind + '">重新配對</button>' +
          '</div>' +
        '</div>' +
      '</section>'
    );
  }

  // 確認配對後的日期提醒，列出來源日期中讀不成日期的值、年份不尋常的日期，以及早於 1900-03-01、在底稿會寫成文字的日期。
  // 配對照常完成，這一塊只說明是哪個欄位的哪些值、問題出在值的哪一段，以及 JET 怎麼處理。
  var DATE_PROBLEM_TEXT = {
    number: '只有數字，看不出年月日',
    noSuchDate: '日曆上沒有這一天',
    ambiguousOrder: '分不出年月日的順序',
    yearTooLong: '年份超過四位數',
    yearTooShort: '年份不到四位數',
    looseYearOutOfRange: '這種寫法只收 1900 到 2100 年',
    notDate: '不是日期'
  };
  var DATE_UNUSUAL_YEAR_TEXT = '年份不在 1900 到 2100 年之間';
  // 早於 1900-03-01 的日期在底稿會寫成文字儲存格。年份早於 1900 的日期已經列在「年份不尋常」，所以不算在這一種。
  var DATE_TEXT_IN_WORKING_PAPER_TEXT = '早於 1900-03-01';
  var DATE_KIND_TEXT = { unrecognized: '無法辨識', unusualYear: '年份不尋常', textInWorkingPaper: '底稿寫成文字' };
  var DATE_HANDLING_TEXT = {
    excluded: '這些分錄列入 GL(未納入測試)',
    notUsed: '這幾格當成沒有日期',
    kept: '照來源資料保留'
  };

  function dateNoticeTotal(notices) {
    return (notices || []).reduce(function (sum, notice) { return sum + (notice.count || 0); }, 0);
  }

  // 確認配對後訊息面板的那一則摘要。有無法辨識的日期時照舊版的說法，逐欄寫出對應的來源欄位與筆數，
  // 年份不尋常與底稿寫成文字的日期只寫合計筆數。沒有無法辨識的日期時，全部只寫合計筆數。
  function dateNoticeMessage(label, notices) {
    var unrecognized = notices.filter(function (notice) { return notice.kind === 'unrecognized'; });
    if (!unrecognized.length) {
      return label + ' 配對提醒：來源有 ' + Ui.countText(dateNoticeTotal(notices)) + ' 筆日期需要留意。';
    }
    var parts = unrecognized.map(function (notice) {
      return '【' + notice.label + '】對應的來源欄位「' + notice.sourceColumn + '」有 ' +
        Ui.countText(notice.count || 0) + ' 筆無法辨識的日期';
    });
    var others = notices.filter(function (notice) { return notice.kind !== 'unrecognized'; });
    if (others.length) { parts.push('另有 ' + Ui.countText(dateNoticeTotal(others)) + ' 筆日期需要留意'); }
    return label + ' 配對提醒：' + parts.join('，') + '。';
  }

  // 值照原文顯示，只把後端指出的那一段包進 mark，位置不合理時就標整個值。
  function dateSpecimenHtml(value) {
    var text = String(value.value == null ? '' : value.value);
    var start = Math.max(0, Math.min(text.length, value.markStart || 0));
    var end = Math.max(start, Math.min(text.length, start + (value.markLength || 0)));
    if (end === start) { start = 0; end = text.length; }
    return '<span class="date-specimen">' + Ui.esc(text.slice(0, start)) +
      '<mark>' + Ui.esc(text.slice(start, end)) + '</mark>' + Ui.esc(text.slice(end)) + '</span>';
  }

  // 列號只列出一部分，這個值出現的筆數比列出的列多時，句尾加「等」。有多個來源檔時，每個列號前面寫檔名。
  function dateRowsText(value) {
    var rows = Array.isArray(value.rows) ? value.rows : [];
    if (!rows.length) { return ''; }
    var named = rows.some(function (row) { return row.source; });
    var text = named
      ? rows.map(function (row) { return (row.source ? row.source + ' ' : '') + '第 ' + row.row + ' 列'; }).join('、')
      : '第 ' + rows.map(function (row) { return row.row; }).join('、') + ' 列';
    return text + (value.count > rows.length ? '等' : '');
  }

  function dateNoticesHtml(kind, committed) {
    var notices = kind === 'gl' && committed && Array.isArray(committed.dateNotices) ? committed.dateNotices : [];
    if (!notices.length) { return ''; }
    return '<div class="date-notice" data-bind="mapping-date-notices" data-motion-key="mapping-date-notices" role="status">' +
      '<p class="date-notice__title">日期提醒<span class="date-notice__lead">來源有 ' +
        Ui.countText(dateNoticeTotal(notices)) + ' 筆日期需要留意</span></p>' +
      '<ul class="date-notice__fields">' + notices.map(function (notice) {
        var values = Array.isArray(notice.values) ? notice.values : [];
        return '<li class="date-notice__field">' +
          '<p class="date-notice__head">' +
            '<strong>' + Ui.esc(notice.label) + '</strong>' +
            '<span class="date-notice__source">來源欄「' + Ui.esc(notice.sourceColumn) + '」</span>' +
            '<span class="date-notice__count">' + Ui.countText(notice.count) + ' 筆' +
              Ui.esc(DATE_KIND_TEXT[notice.kind] || notice.kind) + '</span>' +
            '<span class="date-notice__handling">' + Ui.esc(DATE_HANDLING_TEXT[notice.handling] || notice.handling) + '</span>' +
            (notice.handling === 'excluded'
              ? '<button type="button" class="jet-view jet-view--preview" data-action="preview-date-excluded"' +
                  ' aria-label="資料預覽：GL(未納入測試)">資料預覽</button>'
              : '') +
          '</p>' +
          '<ul class="date-notice__values">' + values.map(function (value) {
            var why = notice.kind === 'unusualYear' ? DATE_UNUSUAL_YEAR_TEXT
              : notice.kind === 'textInWorkingPaper' ? DATE_TEXT_IN_WORKING_PAPER_TEXT
              : (DATE_PROBLEM_TEXT[value.problem] || DATE_PROBLEM_TEXT.notDate);
            var rows = dateRowsText(value);
            return '<li class="date-notice__value">' + dateSpecimenHtml(value) +
              '<span class="date-notice__why">' + Ui.esc(why) + '</span>' +
              (value.count > 1 ? '<span class="date-notice__times">' + Ui.countText(value.count) + ' 筆</span>' : '') +
              (rows ? '<span class="date-notice__rows">' + Ui.esc(rows) + '</span>' : '') +
              '</li>';
          }).join('') + '</ul>' +
          (notice.omittedValueRowCount > 0
            ? '<p class="date-notice__more">另有 ' + Ui.countText(notice.omittedValueRowCount) + ' 筆其他的值未列出</p>'
            : '') +
          '</li>';
      }).join('') + '</ul></div>';
  }

  // 已提交 GL 配對的標準化政策摘要，唯讀。內容直接照後端回傳的 canonical options 列出，畫面不自己重新推導。
  function committedOptionsHtml(kind, committed) {
    if (kind !== 'gl' || !committed || !committed.options) { return ''; }
    var options = committed.options;
    var approval = Ui.GL_APPROVAL_DATE_MODES.filter(function (m) {
      return m.value === options.approvalDateMode;
    })[0];
    var facts = [options.approvalDateMode === 'mapped' && committed.mapping && committed.mapping.approvalDate
      ? '核准日：來源欄「' + committed.mapping.approvalDate + '」'
      : '核准日：' + (approval ? approval.label : options.approvalDateMode)];

    if (options.postingStatusPolicy) {
      var accepted = options.postingStatusPolicy.acceptedValues || [];
      facts.push('過帳狀態接受 ' +
        (accepted.length ? accepted.join('、') : '（無）') +
        (options.postingStatusPolicy.includeBlank ? '，含空白' : ''));
    } else {
      facts.push('未設定過帳狀態篩選');
    }

    if (committed.mapping && committed.mapping.isManual) {
      var manual = options.manualAutoPolicy || { manualValues: [], automaticValues: [] };
      facts.push(manual.unlistedValueKind === 'automatic' ? '人工 ' + manual.manualValues.join('、') + '，其餘非空白值為自動' :
        manual.unlistedValueKind === 'manual' ? '自動 ' + manual.automaticValues.join('、') + '，其餘非空白值為人工' :
        '人工 ' + manual.manualValues.join('、') + '／自動 ' + manual.automaticValues.join('、'));
      facts.push('空白：' + ({ manual: '視為人工', automatic: '視為自動', unclassified: '不判定人工或自動', reject: '先補齊來源資料' }[manual.blankValueKind || 'reject']));
    }

    var rde = options.rdeFields || [];
    facts.push(rde.length
      ? '攸關資料元素欄位 ' + rde.length + ' 個：' + rde.map(function (f) { return f.label; }).join('、')
      : '未保留額外的攸關資料元素欄位');

    var fill = options.fillDownFields || [];
    facts.push(fill.length
      ? '往下填補空白：' + fill.map(Ui.glFieldLabel).join('、')
      : '未往下填補空白');

    return '<ul class="mapping-summary__options" data-bind="gl-committed-options">' +
      facts.map(function (fact) { return '<li>' + Ui.esc(fact) + '</li>'; }).join('') + '</ul>';
  }

  // 表格內是匯入時的原始值。編輯和確認後都用來源欄名，避免把借方、貸方兩欄都標成同一個報告金額。
  function sourceGridHtml(kind, fields, importInfo, mapping, mode, committed) {
    var columns = (importInfo && importInfo.columns) || [];
    var span = Math.max(columns.length, 1);
    var assignable = assignableFields(fields, mode);
    var assignments = columns.map(function (col) { return fieldsForColumn(assignable, mapping, col); });
    var amountColumns = assignments.map(function (assigned) {
      return committed && assigned.some(function (field) { return field.amount; });
    });

    var rdeByColumn = Object.create(null);
    var rde = committed && committed.options && committed.options.rdeFields || [];
    rde.forEach(function (field) { rdeByColumn[field.sourceColumn] = field; });
    var headRow = columns.map(function (col, index) {
      var hint = committed ? gridReportHintAttributes(fields, assignments[index], false, rdeByColumn[col]) : '';
      return '<th scope="col" class="map-grid__colname"' + hint + '>' + Ui.esc(col) + '</th>';
    }).join('');
    var controls = committed ? '' : '<tr class="map-grid__assign">' + columns.map(function (col, index) {
      return gridAssignmentHtml(kind, col, fields, assignable, assignments[index]);
    }).join('') + '</tr>';

    var cache = sourceCache[kind];
    var bodyHtml;
    if (!cache || (importInfo && cache.batchId !== importInfo.batchId) || (cache.loading && !cache.rows)) {
      bodyHtml = '<tr><td class="map-grid__loading" colspan="' + span + '">載入預覽中…</td></tr>';
    } else if (cache.error && !cache.rows) {
      bodyHtml = '<tr><td class="map-grid__loading" colspan="' + span + '">預覽載入失敗</td></tr>';
    } else if (cache.interruption && !cache.rows) {
      bodyHtml = '<tr><td class="map-grid__loading" colspan="' + span + '">' + Ui.esc(cache.interruption) + '</td></tr>';
    } else if (!cache.rows.length) {
      bodyHtml = '<tr><td class="map-grid__loading" colspan="' + span + '">沒有資料列</td></tr>';
    } else {
      bodyHtml = cache.rows.map(function (row) {
        return '<tr>' + columns.map(function (col, i) {
          var cell = row[i];
          return '<td class="map-grid__data' + (amountColumns[i] ? ' num' : '') + (cell == null ? ' is-null' : '') + '">' +
            (cell == null ? '∅' : Ui.esc(cell)) + '</td>';
        }).join('') + '</tr>';
      }).join('');
    }

    var columnKind = JSON.stringify(['mapping', kind, !!committed, columns]);
    return '<div class="map-grid-wrap" data-preserve-scroll="map-grid-' + kind + '">' +
      '<table class="map-grid" data-column-kind="' + Ui.esc(columnKind) + '">' +
      '<thead><tr class="map-grid__head">' + headRow + '</tr>' + controls + '</thead>' +
      '<tbody>' + bodyHtml + '</tbody></table></div>' + sourcePagerHtml(kind, cache);
  }

  // 編輯中與確認後的簡易清單都由這裡畫，只看實際列出的欄位。相鄰幾列的底稿欄位相同時合成一組，讓跨列儲存格和分隔線涵蓋同樣的列。
  function mappingTableHtml(fields, renderRow, selected) {
    var body = '';
    for (var start = 0; start < fields.length;) {
      var field = fields[start];
      var end = start + 1;
      while (end < fields.length && fields[end].report === field.report) { end++; }
      var span = end - start;
      body += span > 1 ? '<tbody class="mapping-table__group">' : '<tbody>';
      body += renderRow(field, reportCellHtml(field, span, selected));
      for (var i = start + 1; i < end; i++) { body += renderRow(fields[i], ''); }
      body += '</tbody>';
      start = end;
    }
    return '<table class="mapping-table"><thead><tr><th scope="col">' + MAPPING_COLUMN_LABEL + '</th><th scope="col">來源欄位</th>' +
      '<th scope="col">' + REPORT_COLUMN_LABEL + '</th></tr></thead>' + body + '</table>';
  }

  // 只列出已指定來源的欄位。借貸代碼和系統產生的值不當成來源欄。
  function confirmedListHtml(fields, mapping, mode, selected) {
    var mapped = assignableFields(fields, mode).filter(function (field) { return mapping[field.key]; });
    return mappingTableHtml(mapped, function (field, reportCell) {
      return '<tr><td>' + Ui.esc(field.label) + '</td><td>' + Ui.esc(mapping[field.key]) + '</td>' + reportCell + '</tr>';
    }, selected);
  }

  function reportCellHtml(field, span, selected) {
    var note = field.amount && selected && selected.note;
    return '<td class="mapping-table__report"' + (span > 1 ? ' rowspan="' + span + '"' : '') +
      (note ? ' title="' + Ui.esc(note) + '" aria-description="' + Ui.esc(note) + '"' : '') +
      '>' + (span > 1 ? '<span class="mapping-table__join" aria-hidden="true"></span>' : '') +
      Ui.esc(field.report) + '</td>';
  }

  // 欄位提示列出報告上的名稱。同一種金額格式裡有兩個以上的位置對到同一個報告欄時，
  // 來源欄在報告上不改名，而是合起來算出一欄，所以寫成這一欄用來算出報告上的哪一欄。
  // GL 的金額欄同時屬於單欄金額與借貸別的格式，所以不論選哪一種格式，GL 金額那一組都寫用來算出，
  // 這和報告保留來源欄、另外產生傳票金額欄的做法一致。TB 直接配對年度變動金額時，報告上就是這一欄改了名字。
  // 以後修改金額格式的定義時，要一起核對這個判斷。
  function gridReportHintAttributes(fields, assigned, editable, rde) {
    var hints = [];
    if (!editable && assigned.length) {
      hints.push(MAPPING_COLUMN_LABEL + '：' + assigned.map(function (field) { return field.label; }).join('、'));
    }
    if (rde) { hints.push('攸關資料元素欄位：' + rde.label); }
    assigned.forEach(function (field) {
      if (!field.report) { return; }
      var shared = Array.isArray(field.req) && fields.some(function (candidate) {
        return candidate !== field && candidate.report === field.report && Array.isArray(candidate.req) &&
          candidate.req.some(function (mode) { return field.req.indexOf(mode) >= 0; });
      });
      var text = (shared ? '用來算出：' : REPORT_COLUMN_LABEL + '：') + field.report;
      if (hints.indexOf(text) < 0) { hints.push(text); }
    });
    if (editable && assigned.length > 1) { hints.push('共用此來源欄，可在「簡易清單」調整'); }
    if (!hints.length) { return ''; }
    var hint = Ui.esc(hints.join('\n'));
    return ' title="' + hint + '" aria-description="' + hint + '"';
  }

  function gridAssignmentHtml(kind, col, fields, assignable, assigned) {
    var attributes = gridReportHintAttributes(fields, assigned, true);
    if (assigned.length > 1) {
      var labels = assigned.map(function (field) { return Ui.esc(field.label); }).join('、');
      return '<td class="map-grid__cell is-assigned"' + attributes + '><span class="map-grid__shared">' + labels + '</span></td>';
    }
    var opts = '<option value="">（不對應）</option>' + assignable.map(function (field) {
      return '<option value="' + field.key + '"' + (field === assigned[0] ? ' selected' : '') + '>' +
        Ui.esc(field.label) + '</option>';
    }).join('');
    return '<td class="map-grid__cell' + (assigned.length ? ' is-assigned' : '') + '">' +
      '<select class="map-grid__select" data-map-col="' + Ui.esc(col) +
        '" aria-label="來源欄「' + Ui.esc(col) + '」對應的' + MAPPING_COLUMN_LABEL + '"' + attributes +
        ' data-focus-key="map-grid-' + kind + '-' + Ui.esc(col) + '">' + opts + '</select></td>';
  }

  // 借方與貸方代碼不是來源欄，所以在表格下方另外寫出各自的值。
  function literalNoteHtml(fields, committed) {
    var notes = fields.filter(function (f) {
      return f.literal && committed.mapping && committed.mapping[f.key];
    }).map(function (f) {
      return Ui.esc(f.label) + ' = ' + Ui.esc(committed.mapping[f.key]);
    });
    return notes.length
      ? '<p class="mapping-summary__literal">' + notes.join('，') + '</p>'
      : '';
  }

  function twoDimMappingTable(kind, fields, importInfo, mappingState, mode) {
    return sourceGridHtml(kind, fields, importInfo, mappingState.draft, mode, null) +
      (kind === 'gl' && !mappingState.draft.approvalDate
        ? '<label class="map-date-purpose"><input type="checkbox" data-approval-same-date data-focus-key="gl-approval-same-date"' +
          (glOptions().approvalDateMode === 'sameAsGlDate' ? ' checked' : '') + '>核准日與總帳日期相同</label>' : '');
  }

  // 表格上方一行寫還差幾個必填欄位。全部選好時寫「必填欄位皆已配對」，但下方設定還有問題時寫「欄位已指派，請確認下方設定」。
  // 簡易清單的必填欄位在自己那一列標「必填」。對照表格沒有一列一個 JET 欄位，所以這一行後面接上每個必填欄位的
  // 名稱標籤：還沒選的是琥珀色，選好的是灰色加勾，標籤不能點。這一行與每個標籤都有識別：
  // 換金額欄位格式時多出來的欄位長出來、不再需要的收起來，標題原地交叉淡化（app.js 的 JetMotion）。
  function requiredSummaryHtml(eligibility, mappingState, kind, withTags) {
    var title = eligibility.missing.length > 0
      ? '還有 ' + eligibility.missing.length + ' 個必填欄位沒選'
      : (eligibility.canCommit ? '必填欄位皆已配對' : '欄位已指派，請確認下方設定');
    var tags = withTags
      ? '<ul class="map-required__list">' + eligibility.required.map(function (f) {
          var done = !!mappingState.draft[f.key];
          return '<li class="map-required__tag' + (done ? '' : ' is-missing') + '" data-motion-key="' + Ui.esc('map-required-' + kind + '-' + f.key) + '">' +
            (done ? '<span aria-hidden="true">✓</span>' : '') + Ui.esc(f.label) +
            '<span class="visually-hidden">' + (done ? '，已配對' : '，還沒選') + '</span></li>';
        }).join('') + '</ul>'
      : '';
    return '<div class="map-required' + (eligibility.canCommit ? ' is-complete' : '') + '" data-motion-key="map-required-' + kind + '">' +
      '<p class="map-required__title">' + title + '</p>' + tags + '</div>';
  }

  // 標準化政策還沒補齊時的就近提示，最後的驗證以後端為準。
  function optionProblemsHtml(eligibility, kind) {
    if (!eligibility.problems || !eligibility.problems.length) { return ''; }
    return '<p class="form-notice" data-bind="mapping-option-problems" data-motion-key="mapping-option-problems-' + kind + '">尚需補齊：' +
      eligibility.problems.map(Ui.esc).join('、') + '</p>';
  }

  // 已知的問題先在畫面上提醒。這些提醒不會變成前端新的禁止條件，最後仍由確認配對時的後端判定。
  function mappingPreflightHtml(kind) {
    if (kind !== 'gl') { return ''; }
    var column = Store.getState().mapping.gl.draft.isManual;
    if (!column) { return ''; }
    var policy = glOptions().manualAutoPolicy, warnings = [], conflicts = [];
    policy.manualValues.forEach(function (value) {
      if (policy.automaticValues.some(function (other) { return sameCode(value, other, column); }) &&
          !conflicts.some(function (other) { return sameCode(value, other, column); })) { conflicts.push(value); }
    });
    if (conflicts.length) { warnings.push('人工與自動代碼重複：「' + conflicts.join('、') + '」，請只留在其中一側'); }
    var profile = valueProfiles('gl')[column];
    // 只指定一側的代碼時，沒列出的值都歸到另一側。代碼還沒和來源核對時，先在確認前說清楚後果，但不阻擋確認。
    // 確認後如果後端發現這些代碼一筆都沒有，會再提醒一次。
    var listsManual = policy.unlistedValueKind === 'automatic';
    var listed = listsManual ? policy.manualValues : (policy.unlistedValueKind === 'manual' ? policy.automaticValues : []);
    if (listed.length && (!profile || profile.metadataOnly || profileUnread(profile))) {
      // 黃色提示不過度解釋。「讀取來源值」按鈕就在旁邊，所以不另外提醒先按它確認。
      warnings.push((listsManual ? '人工' : '自動') + '分錄代碼「' + listed.join('、') + '」尚未與來源核對，來源沒有' +
        (listed.length > 1 ? '這些' : '此') + '代碼時，有值的列都視為' + (listsManual ? '自動' : '人工') +
        '分錄');
    }
    if (profile && !profile.metadataOnly && !profile.loading && !profileUnread(profile)) {
      var missing = policyCodes(column).filter(function (value) { return missingSourceCode(value, column); });
      if (missing.length) { warnings.push('「' + missing.join('、') + '」：來源裡沒有這個值'); }
      if (profile.blankCount > 0 && (policy.blankValueKind || 'reject') === 'reject' && !profileRecounting(profile, column)) {
        warnings.push('來源空白有 ' + Ui.countText(profile.blankCount) + ' 列，請在「來源空白時」選擇處理方式');
      }
      if ((policy.unlistedValueKind || 'reject') === 'reject' && !missingComparisonCodes(profile, column).length) {
        var unclassified = (profile.values || []).filter(function (item) {
          return !policy.manualValues.concat(policy.automaticValues).some(function (value) { return sameCode(value, item.value, column); });
        }).map(function (item) { return item.value; });
        if (unclassified.length) { warnings.push('「' + unclassified.join('、') + '」未歸類為人工或自動，請歸類或改成只指定一側的代碼'); }
      }
    }
    // 這些提醒不會阻擋確認，所以用代表「需要注意」的琥珀色。檢查真的沒通過時，另有紅色的「配對未完成」提示。
    return warnings.length ? '<div class="form-notice form-notice--warning" data-bind="mapping-preflight-gl" data-motion-key="mapping-preflight-gl" role="status"><strong>確認前請留意：</strong><ul>' +
      warnings.map(function (warning) { return '<li>' + Ui.esc(warning) + '</li>'; }).join('') + '</ul></div>' : '';
  }

  // 提交錯誤只屬於當次的案件與匯入來源，換案件或重新匯入後就作廢。這個清理只在 render 開頭做一次，
  // 產生畫面的函式本身才能只讀取狀態、不寫入。
  function discardStaleMappingCommitErrors(state) {
    ['gl', 'tb'].forEach(function (kind) {
      var error = mappingCommitErrors[kind];
      if (error && (error.project !== state.project || error.importInfo !== state.importState[kind])) {
        mappingCommitErrors[kind] = null;
      }
    });
  }

  function mappingCommitErrorHtml(kind) {
    var error = mappingCommitErrors[kind];
    if (!error) { return ''; }
    var head = '<strong>' + (kind === 'gl' ? 'GL' : 'TB') + ' 配對未完成：</strong>' +
      (error.modified ? '<p role="status">設定已修改，以下是上次確認時的問題</p>' : '');
    var groups = Array.isArray(error.details) ? error.details.filter(function (detail) {
      return detail && detail.message;
    }) : [];
    if (!groups.length) {
      return '<div class="form-notice mapping-section__error" data-bind="mapping-commit-error-' + kind +
        '" data-motion-key="mapping-error-' + kind + '" role="alert">' + head + Ui.esc(error.message) + '</div>';
    }
    // 後端的 message 是開頭一句加上各組文字，所以拿掉各組文字就是開頭那句（例如「13 列無法轉換…」）。
    var lead = groups.reduce(function (text, detail) {
      return text.replace(detail.message, '');
    }, error.message || '').trim();
    var mappingState = Store.getState().mapping[kind];
    return '<div class="form-notice mapping-section__error" data-bind="mapping-commit-error-' + kind +
      '" data-motion-key="mapping-error-' + kind + '" role="alert">' + head + Ui.esc(lead) +
      '<ul class="mapping-error-groups">' + groups.map(function (detail) {
        var target = mappingErrorTarget(kind, mappingState, detail.sourceColumn, detail.reasonCode);
        return '<li class="mapping-error-groups__item"><span>' + Ui.esc(detail.message) + '</span>' +
          (target
            ? '<button type="button" class="btn btn--ghost btn--tiny" ' + target.attribute + '="' +
                Ui.esc(target.value) + '" aria-label="前往「' + Ui.esc(detail.sourceColumn) + '」的設定">前往設定</button>'
            : '') +
          '</li>';
      }).join('') + '</ul></div>';
  }

  // 無法轉換的來源欄在畫面上要到哪裡修改：「人工/自動分錄」的來源欄看「如何區分人工與自動」，其中來源空白造成的問題看「來源空白時」。
  // 攸關資料元素看型別，其他核心欄位看該欄位的來源欄選單。找不到對應位置時不放按鈕。
  function mappingErrorTarget(kind, mappingState, sourceColumn, reasonCode) {
    if (!sourceColumn) { return null; }
    var draft = mappingState.draft || {};
    if (kind === 'gl' && draft.isManual === sourceColumn) {
      return { attribute: 'data-focus-mapping-option', value: reasonCode === 'manual_blank' ? 'manual-blank' : 'manual-mode' };
    }
    var rde = kind === 'gl' && mappingState.options && (mappingState.options.rdeFields || []).some(function (field) {
      return field.sourceColumn === sourceColumn;
    });
    if (rde) {
      return { attribute: 'data-focus-mapping-option', value: rdeColumnFocusKey(sourceColumn) };
    }
    var key = Object.keys(draft).find(function (candidate) {
      return candidate !== 'drCrDebitCode' && candidate !== 'drCrCreditCode' && draft[candidate] === sourceColumn;
    });
    return key ? { attribute: 'data-focus-mapping-field', value: key } : null;
  }

  function markMappingCommitErrorModified(kind, section) {
    var error = mappingCommitErrors[kind];
    if (!error) { return; }
    var notice = Ui.findLive(section, '[data-bind="mapping-commit-error-' + kind + '"]');
    // 找出畫面上這份提示當初是用哪段 HTML 放上去的。由這裡換上的節點，HTML 記在節點本身。整步重繪產生的節點沒有這個記號，
    // 就用改動前的狀態重算一次，得到的就是重繪當時放上去的內容。
    var shown = notice ? notice.__jetCommitErrorHtml : undefined;
    if (notice && typeof shown !== 'string') { shown = mappingCommitErrorHtml(kind); }
    error.modified = true;
    if (!notice) { return; }
    var html = mappingCommitErrorHtml(kind);
    // 內容沒變就不換。select 與勾選框改值時會先後觸發 input 與 change，打字也是每個字觸發一次。
    // 如果每次都換掉節點，會切斷正在長高的動態，提示會突然跳到完整高度。
    if (html === shown) {
      notice.__jetCommitErrorHtml = html;
      return;
    }
    function update() {
      notice.outerHTML = html;
      var fresh = Ui.findLive(section, '[data-bind="mapping-commit-error-' + kind + '"]');
      if (fresh) { fresh.__jetCommitErrorHtml = html; }
    }
    // 內容變了（第一次修改多出「設定已修改」一行，或「前往設定」按鈕跟著草稿改變）時走 JetMotion，
    // 讓提示框從原本的高度長到新的高度，下面的內容也跟著平順移動。
    // section 本身有 data-motion-key（mapping-<kind>-edit），提示是 mapping-error-<kind>。
    if (global.JetMotion && typeof global.JetMotion.morph === 'function') {
      global.JetMotion.morph(section, update);
    } else {
      update();
    }
  }

  // 編輯畫面頂端的狀態提示。整步重建與輸入時的就地更新共用這一份，所以兩邊的文字會一致。
  // 同一次開啟案件時保留目前草稿，重開案件才帶回上次確認的配對。缺少的來源欄逐一列出，讓使用者補選。
  // 由底稿匯入欄位時找不到的來源欄也記在 droppedFields（fromReport），但只列在配對區上方的托盤，這裡不重複列出。
  function mappingBannerHtml(kind, mappingState, committed, matches) {
    var dropped = (mappingState.droppedFields || []).filter(function (item) { return !item.fromReport; });
    var droppedText = dropped.length
      ? '找不到這些來源欄，請重新選擇：' +
        dropped.map(function (item) {
          return droppedFieldLabel(kind, item) + '（原為「' + item.column + '」）';
        }).join('、')
      : '';
    var text = mappingState.invalidatedByImport
      ? (droppedText || '來源資料已變更，請檢查配對後按「確認配對」')
      : (committed && !matches ? '配對已修改，請按「重新確認配對」儲存' : droppedText);
    // 提示會因為修改配對而出現或消失，所以標上識別：出現時從原處長出來，消失時收回去，下面的內容跟著平順移動。
    if (text) {
      return '<p class="mapping-section__warn" data-bind="mapping-banner-' + kind + '" data-motion-key="mapping-banner-' + kind + '">' +
        Ui.esc(text) + '</p>';
    }
    return '';
  }

  function droppedFieldLabel(kind, item) {
    if (item.rde) { return '攸關資料元素「' + (item.label || item.column) + '」'; }
    var field = (kind === 'gl' ? Ui.GL_FIELDS : Ui.TB_FIELDS).find(function (candidate) {
      return candidate.key === item.key;
    });
    return field ? field.label : item.key;
  }

  function gridEditSection(kind, title, fields, modes, importInfo, mappingState, mode, committed, matches) {
    var banner = mappingBannerHtml(kind, mappingState, committed, matches);

    var literalHtml = literalFieldFor(fields, mode).map(function (litField) {
      var litVal = mappingState.draft[litField.key] || '';
      var litId = 'mapping-' + kind + '-' + litField.key + '-literal';
      var example = litField.key === 'drCrCreditCode' ? 'C 或 2' : 'D 或 1';
      return '<div class="map-literal">' +
        '<label class="map-literal__label" for="' + litId + '">' + Ui.esc(litField.label) + ' <em class="mapping-table__req-tag">借貸代碼至少填一個</em></label>' +
        '<input class="form__input map-literal__input" type="text" id="' + litId + '" data-mapping-key="' + litField.key +
          '" aria-label="' + Ui.esc(litField.label) + '"' +
          ' data-focus-key="mapping-' + kind + '-' + litField.key + '" value="' +
          Ui.esc(litVal) + '" placeholder="如 ' + example + '"></div>';
    }).join('');

    var eligibility = mappingCommitEligibility(fields, mode, mappingState, kind);

    var actions =
      '<button type="button" class="jet-view jet-view--preview panel__action--start" data-action="preview-source-' + kind +
        '" aria-label="資料預覽：' + (kind === 'gl' ? 'PBC-GL' : 'PBC-TB') + '">資料預覽</button>' +
      (committed
        ? '<button type="button" class="btn btn--ghost" data-action="restore-' + kind + '">取消變更</button>'
        : '') +
      '<button type="button" class="btn" data-action="commit-' + kind + '"' +
        (eligibility.canCommit ? '' : ' disabled') + '>' +
        (committed ? '重新確認配對' : '確認配對') + '</button>';

    // 對照表那一塊（map-layout）標上識別：換金額欄位格式或換表格樣式時，表格原地交叉淡化、高度平順改變，
    // 下面的設定也跟著平順移動（app.js 的 JetMotion）。
    return '<section class="mapping-section" data-bind="mapping-' + kind + '" data-motion-key="mapping-' + kind + '-edit">' +
        '<div class="mapping-section__toolbar"><h3 class="mapping-section__title">' + title + '</h3>' +
          uiModeToggleHtml(kind) + '</div>' +
        banner +
        modeGroupHtml(kind, modes, mode) +
        requiredSummaryHtml(eligibility, mappingState, kind, true) +
        '<div class="map-layout map-layout--grid" data-motion-key="map-layout-' + kind + '"' + mapLayoutPanelAttributes(kind) + '>' +
          '<div class="map-layout__main">' +
            twoDimMappingTable(kind, fields, importInfo, mappingState, mode) +
            (kind === 'gl' ? lineItemNote(mappingState.draft.lineItem, true) : '') +
            literalHtml +
          '</div>' +
        '</div>' +
        (kind === 'gl' ? glOptionsHtml(importInfo, mappingState) : '') +
        optionProblemsHtml(eligibility, kind) +
        mappingPreflightHtml(kind) +
        mappingCommitErrorHtml(kind) +
        '<div class="panel__actions">' + actions + '</div>' +
      '</section>';
  }

  function lineItemNote(source, grid) {
    var note = '同一傳票號碼的分錄依匯入順序從 1 開始編號';
    if (source) {
      note = grid
        ? Ui.esc(source) + ' <button type="button" class="btn btn--ghost btn--tiny" data-action="auto-line-item">改用自動編號</button>'
        : '若要依傳票號碼從 1 重新編號，請選「自動編號」';
    }
    return '<span class="mapping-item-note">' + (grid ? '傳票文件項次　' + (source ? '' : '自動編號。') : '') + note + '</span>';
  }

  function classicEditSection(kind, title, fields, modes, importInfo, mappingState, mode, committed, matches) {
    var banner = mappingBannerHtml(kind, mappingState, committed, matches);

    var eligibility = mappingCommitEligibility(fields, mode, mappingState, kind);
    var shownFields = fieldsForMode(fields, mode);
    var table = mappingTableHtml(shownFields, function (field, reportCell) {
      var required = !field.literal && Ui.isRequired(field, mode);
      var current = mappingState.draft[field.key] || '';

      var control;
      if (kind === 'gl' && field.key === 'approvalDate') {
        control = approvalChoiceHtml(glOptions(), mappingState.draft, importInfo);
      } else if (field.literal) {
        control = '<input class="form__input mapping-table__input" type="text" data-mapping-key="' + field.key +
          '" aria-label="' + Ui.esc(field.label) + '"' +
          ' data-focus-key="mapping-' + kind + '-' + field.key + '" value="' +
          Ui.esc(current) + '" placeholder="如 ' + (field.key === 'drCrCreditCode' ? 'C 或 2' : 'D 或 1') + '">';
      } else {
        var sourceOptions = importInfo.columns.map(function (col) {
          return '<option value="' + Ui.esc(col) + '"' + (col === current ? ' selected' : '') + '>' +
            Ui.esc(col) + '</option>';
        }).join('');
        var options = kind === 'gl' && field.key === 'lineItem'
          ? '<optgroup label="系統產生"><option value="">自動編號</option></optgroup>' +
            '<optgroup label="來源欄位">' + sourceOptions + '</optgroup>'
          : '<option value="">—</option>' + sourceOptions;
        // 名稱取自欄位目錄的標籤，螢幕報讀軟體才知道這是哪個 JET 欄位的來源欄。
        control = '<select class="mapping-table__select" data-mapping-key="' + field.key +
          '" aria-label="' + Ui.esc(field.label) + '的來源欄"' +
          ' data-focus-key="mapping-' + kind + '-' + field.key + '">' +
          options + '</select>';
        if (kind === 'gl' && field.key === 'lineItem') { control += lineItemNote(current, false); }
      }

      // 必填欄位在自己那一列標「必填」，還沒選時標籤是琥珀色。借方代碼與貸方代碼只要填一個，
      // 所以兩列都標同一個共同要求，兩側都不單獨標成必填。
      return '<tr class="mapping-table__row' + (required ? ' is-required' : '') + (required && !current ? ' is-missing' : '') + '">' +
          '<td class="mapping-table__label">' + field.label +
            (field.literal ? ' <em class="mapping-table__req-tag">借貸代碼至少填一個</em>' : required ? ' <em class="mapping-table__req-tag">必填</em>' : '') + '</td>' +
          '<td>' + control + '</td>' +
          reportCell +
        '</tr>';
    });

    var actions =
      '<button type="button" class="jet-view jet-view--preview panel__action--start" data-action="preview-source-' + kind +
        '" aria-label="資料預覽：' + (kind === 'gl' ? 'PBC-GL' : 'PBC-TB') + '">資料預覽</button>' +
      (committed
        ? '<button type="button" class="btn btn--ghost" data-action="restore-' + kind + '">取消變更</button>'
        : '') +
      '<button type="button" class="btn" data-action="commit-' + kind + '"' +
        (eligibility.canCommit ? '' : ' disabled') + '>' +
        (committed ? '重新確認配對' : '確認配對') + '</button>';

    // 對照表那一塊（map-layout）標上識別：換金額欄位格式或換表格樣式時，表格原地交叉淡化、高度平順改變，
    // 下面的設定也跟著平順移動（app.js 的 JetMotion）。
    return '<section class="mapping-section" data-bind="mapping-' + kind + '" data-motion-key="mapping-' + kind + '-edit">' +
        '<div class="mapping-section__toolbar"><h3 class="mapping-section__title">' + title + '</h3>' +
          uiModeToggleHtml(kind) + '</div>' +
        banner +
        modeGroupHtml(kind, modes, mode) +
        requiredSummaryHtml(eligibility, mappingState, kind, false) +
        '<div class="map-layout" data-motion-key="map-layout-' + kind + '"' + mapLayoutPanelAttributes(kind) + '>' +
          '<div class="map-layout__main mapping-table-wrap" data-preserve-scroll="mapping-table-' + kind + '">' +
            table + '</div>' +
        '</div>' +
        (kind === 'gl' ? glOptionsHtml(importInfo, mappingState) : '') +
        optionProblemsHtml(eligibility, kind) +
        mappingPreflightHtml(kind) +
        mappingCommitErrorHtml(kind) +
        '<div class="panel__actions">' + actions + '</div>' +
      '</section>';
  }

  // mapping.commit.gl 另外帶的欄位。只有配對了過帳狀態時才帶 postingStatusPolicy，因為後端規定未配對時不得提供。
  // rdeFields 只送使用者選用的欄位。新欄位不帶 fieldId。
  function glCommitPayload(mapping, mode) {
    var options = glOptions();
    var payload = {
      mapping: mapping,
      amountMode: mode,
      approvalDateMode: options.approvalDateMode,
      manualAutoPolicy: Object.assign({}, options.manualAutoPolicy, {
        manualValues: options.manualAutoPolicy.manualValues.slice(),
        automaticValues: options.manualAutoPolicy.automaticValues.slice()
      }),
      rdeFields: (options.rdeFields || []).map(function (field) {
        var wire = {
          sourceColumn: field.sourceColumn,
          label: String(field.label == null ? '' : field.label).trim(),
          valueType: field.valueType
        };
        if (field.fieldId) { wire.fieldId = field.fieldId; }
        return wire;
      })
    };
    // 往下填補的欄位只送有來源欄的非字面值欄位，配到同一個來源欄的一起送。沒有勾選任何欄位時就不帶這個鍵。
    var fillDown = fillDownByColumn(mapping, options.fillDownFields || []);
    if (fillDown.length) { payload.fillDownFields = fillDown; }
    if (mapping.postingStatus) {
      var policy = options.postingStatusPolicy || { acceptedValues: [], includeBlank: false };
      payload.postingStatusPolicy = {
        acceptedValues: (policy.acceptedValues || []).slice(),
        includeBlank: !!policy.includeBlank
      };
    }
    return payload;
  }

  // 照 commit response 的 canonical options 複製一份，包含後端產生的 stable field ID。
  function canonicalGlOptions(data) {
    return {
      approvalDateMode: data.approvalDateMode,
      postingStatusPolicy: data.postingStatusPolicy || null,
      manualAutoPolicy: data.manualAutoPolicy,
      rdeFields: (data.rdeFields || []).map(function (field) {
        return {
          fieldId: field.fieldId,
          sourceColumn: field.sourceColumn,
          label: field.label,
          valueType: field.valueType
        };
      }),
      fillDownFields: (data.fillDownFields || []).slice()
    };
  }

  /* ---- 事件 ------------------------------------------------------------------ */

  /* ---- GL 標準化政策的事件 ----------------------------------------------------- */

  // 草稿保留使用者輸入的原始文字。哪些值等價只採用後端已回傳的結果，還不知道的值等確認配對時再由後端整理成固定格式。
  function toggleCodeValue(values, value, include, column) {
    var raw = String(value == null ? '' : value);
    if (!raw.length) { return values.slice(); }
    var next = values.filter(function (item) {
      return !sameCode(item, raw, column);
    });
    if (include) { next.push(raw); }
    return next;
  }

  function setPostingStatusPolicy(patch) {
    var current = glOptions().postingStatusPolicy || { acceptedValues: [], includeBlank: false };
    Store.patchGlMappingOptions({
      postingStatusPolicy: {
        acceptedValues: patch.acceptedValues || current.acceptedValues,
        includeBlank: typeof patch.includeBlank === 'boolean' ? patch.includeBlank : current.includeBlank
      }
    });
  }

  function bindGlOptions(section) {
    var manualSource = Store.getState().mapping.gl.draft.isManual;
    var postingSource = Store.getState().mapping.gl.draft.postingStatus;
    ensureCodeComparisons(manualSource);
    ensureCodeComparisons(postingSource);
    ensureDcCodeComparisons();
    ensureSourceCodePresence(manualSource);
    // 改了往下填補的勾選或欄位配對後，已讀到的來源值依新的勾選就地重新計數。畫面已畫成重新計數中，這裡只送請求。
    [manualSource, postingSource].forEach(function (column) {
      if (column && profileRecounting(valueProfiles('gl')[column], column)) { ensureValueProfile('gl', column, true); }
    });
    section.querySelectorAll('[data-retry-source-check]').forEach(function (button) {
      button.addEventListener('click', function () { ensureSourceCodePresence(button.getAttribute('data-retry-source-check'), true); });
    });
    section.querySelectorAll('[data-retry-comparison]').forEach(function (button) {
      button.addEventListener('click', function () { ensureCodeComparisons(button.getAttribute('data-retry-comparison'), true); });
    });
    [['manual-code-add', 'manual'], ['automatic-code-add', 'automatic'], ['posting-value-add', 'posting']].forEach(function (item) {
      var input = section.querySelector('[data-bind="' + item[0] + '"]');
      if (input) {
        input.addEventListener('input', function () {
          var drafts = codeInputDrafts(); drafts[item[1]] = input.value;
          if (item[1] !== 'posting') { drafts.manualEditor = 'codes'; }
        });
      }
    });
    var sameDate = section.querySelector('[data-approval-same-date]');
    if (sameDate) { sameDate.addEventListener('change', function () {
      Store.patchGlMappingOptions({ approvalDateMode: sameDate.checked ? 'sameAsGlDate' : 'unmapped' });
    }); }
    var approvalChoice = section.querySelector('[data-approval-choice]');
    if (approvalChoice) {
      approvalChoice.addEventListener('change', function () {
        var value = approvalChoice.value;
        if (value.indexOf('column:') === 0) {
          // 選了來源欄：草稿寫入 approvalDate，syncApprovalSource 同步改成「由來源欄提供」。
          Store.setMappingDraft('gl', 'approvalDate', value.slice('column:'.length));
        } else {
          // 模式與來源欄在同一次 store 更新內改變，避免重繪到互相矛盾的中間狀態。模式不是 mapped 時，store 會清掉 approvalDate。
          Store.patchGlMappingOptions({ approvalDateMode: value.slice('mode:'.length) });
        }
      });
    }

    section.querySelectorAll('[data-action="load-posting-profile"]').forEach(function (button) {
      button.addEventListener('click', function () {
        ensureValueProfile('gl', Store.getState().mapping.gl.draft.postingStatus);
      });
    });

    ['codes', 'values'].forEach(function (mode) {
      var button = section.querySelector('[data-action="manual-entry-' + mode + '"]');
      if (button) { button.addEventListener('click', function () {
        codeInputDrafts().manualEditor = mode;
        Store.touch();
      }); }
    });

    section.querySelectorAll('[data-action="load-manual-profile"]').forEach(function (button) {
      button.addEventListener('click', function () {
        var drafts = codeInputDrafts();
        drafts.manualEditor = drafts.manual || drafts.automatic ? 'codes' : null;
        ensureValueProfile('gl', Store.getState().mapping.gl.draft.isManual);
      });
    });

    section.querySelectorAll('[data-posting-value]').forEach(function (checkbox) {
      checkbox.addEventListener('change', function () {
        var profile = valueProfiles('gl')[postingSource];
        if (!profile || missingComparisonCodes(profile, postingSource).length) { return; }
        var policy = glOptions().postingStatusPolicy || { acceptedValues: [], includeBlank: false };
        setPostingStatusPolicy({
          acceptedValues: toggleCodeValue(
            policy.acceptedValues || [], checkbox.getAttribute('data-posting-value'), checkbox.checked, postingSource)
        });
      });
    });

    section.querySelectorAll('[data-remove-posting-value]').forEach(function (button) {
      button.addEventListener('click', function () {
        var policy = glOptions().postingStatusPolicy || { acceptedValues: [], includeBlank: false };
        setPostingStatusPolicy({
          acceptedValues: toggleCodeValue(
            policy.acceptedValues || [], button.getAttribute('data-remove-posting-value'), false, postingSource)
        });
      });
    });

    var addPostingValue = section.querySelector('[data-action="add-posting-value"]');
    if (addPostingValue) {
      addPostingValue.addEventListener('click', function () {
        var input = section.querySelector('[data-bind="posting-value-add"]');
        if (!input || !input.value.length) { return; }
        var policy = glOptions().postingStatusPolicy || { acceptedValues: [], includeBlank: false };
        codeInputDrafts().posting = '';
        setPostingStatusPolicy({
          acceptedValues: toggleCodeValue(policy.acceptedValues || [], input.value, true, postingSource)
        });
      });
    }

    var includeBlank = section.querySelector('[data-option-bind="includeBlank"]');
    if (includeBlank) {
      includeBlank.addEventListener('change', function () {
        setPostingStatusPolicy({ includeBlank: includeBlank.checked });
      });
    }

    var manualMode = section.querySelector('[data-manual-mode]');
    if (manualMode) { manualMode.addEventListener('change', function () {
      var policy = glOptions().manualAutoPolicy;
      Store.patchGlMappingOptions({ manualAutoPolicy: Object.assign({}, policy, {
        unlistedValueKind: manualMode.value,
        manualValues: manualMode.value === 'manual' ? [] : policy.manualValues.slice(),
        automaticValues: manualMode.value === 'automatic' ? [] : policy.automaticValues.slice()
      }) });
    }); }
    var manualBlank = section.querySelector('[data-manual-blank]');
    if (manualBlank) { manualBlank.addEventListener('change', function () {
      Store.patchGlMappingOptions({ manualAutoPolicy: Object.assign({}, glOptions().manualAutoPolicy, {
        blankValueKind: manualBlank.value
      }) });
    }); }
    section.querySelectorAll('[data-manual-include]').forEach(function (checkbox) {
      checkbox.addEventListener('change', function () {
        var profile = valueProfiles('gl')[manualSource];
        if (!profile || missingComparisonCodes(profile, manualSource).length) { return; }
        var policy = glOptions().manualAutoPolicy;
        var key = policy.unlistedValueKind === 'automatic' ? 'manualValues' : 'automaticValues';
        var patch = {}; patch[key] = toggleCodeValue(policy[key], checkbox.getAttribute('data-manual-include'), checkbox.checked, manualSource);
        Store.patchGlMappingOptions({ manualAutoPolicy: Object.assign({}, policy, patch) });
      });
    });
    section.querySelectorAll('[data-manual-assign]').forEach(function (radio) {
      radio.addEventListener('change', function () {
        if (!radio.checked) { return; }
        var profile = valueProfiles('gl')[manualSource];
        if (!profile || missingComparisonCodes(profile, manualSource).length) { return; }
        var value = radio.getAttribute('data-manual-assign');
        var policy = glOptions().manualAutoPolicy;
        Store.patchGlMappingOptions({
          manualAutoPolicy: Object.assign({}, policy, {
            manualValues: toggleCodeValue(policy.manualValues, value, radio.value === 'manual', manualSource),
            automaticValues: toggleCodeValue(policy.automaticValues, value, radio.value === 'automatic', manualSource)
          })
        });
      });
    });

    var codeEdits = {};
    section.querySelectorAll('[data-manual-code-edit]').forEach(function (input) {
      var group = input.getAttribute('data-code-group');
      if (!codeEdits[group]) { codeEdits[group] = glOptions().manualAutoPolicy[group === 'manual' ? 'manualValues' : 'automaticValues'].slice(); }
      var index = Number(input.getAttribute('data-code-index'));
      input.addEventListener('input', function () {
        codeEdits[group][index] = input.value;
        var patch = {}; patch[group === 'manual' ? 'manualValues' : 'automaticValues'] = codeEdits[group].filter(function (value) { return value.length > 0; });
        keepEditing('gl');
        Store.patchGlMappingOptionsQuiet({ manualAutoPolicy: Object.assign({}, glOptions().manualAutoPolicy, patch) });
        refreshMappingDerived(section, 'gl', Ui.GL_FIELDS);
      });
      input.addEventListener('change', function () { ensureCodeComparisons(manualSource, false, true); });
    });

    section.querySelectorAll('[data-action="add-code"]').forEach(function (button) {
      button.addEventListener('click', function () {
        var group = button.getAttribute('data-code-group');
        var input = section.querySelector('[data-bind="' + group + '-code-add"]');
        if (!input || !input.value.length) { return; }
        var policy = glOptions().manualAutoPolicy;
        codeInputDrafts()[group] = '';
        Store.patchGlMappingOptions({
          manualAutoPolicy: Object.assign({}, policy, {
            manualValues: group === 'manual'
              ? toggleCodeValue(policy.manualValues, input.value, true, manualSource) : policy.manualValues.slice(),
            automaticValues: group === 'automatic'
              ? toggleCodeValue(policy.automaticValues, input.value, true, manualSource) : policy.automaticValues.slice()
          })
        });
        ensureCodeComparisons(manualSource, false, true);
        Store.touch();
      });
    });

    section.querySelectorAll('[data-rde-column]').forEach(function (select) {
      select.addEventListener('change', function () {
        var column = select.getAttribute('data-rde-column');
        var setting = select.value;
        if (setting === 'createdDate') { selectCreationDateRde(column); return; }
        pendingCreationDate = null;
        var fields = (glOptions().rdeFields || []).slice();
        var index = fields.findIndex(function (field) { return field.sourceColumn === column; });
        if (!setting) {
          if (index >= 0) { fields.splice(index, 1); }
        } else if (index >= 0) {
          fields[index] = Object.assign({}, fields[index], { valueType: setting });
        } else {
          // 新欄的識別碼由後端產生。改資料類型時保留原欄位的名稱、順序與識別碼。
          fields.push({ sourceColumn: column, label: column, valueType: setting });
        }
        Store.patchGlMappingOptions({ rdeFields: fields });
      });
    });

    section.querySelectorAll('[data-fill-down-field]').forEach(function (checkbox) {
      checkbox.addEventListener('change', function () {
        var key = checkbox.getAttribute('data-fill-down-field');
        var draft = Store.getState().mapping.gl.draft;
        // 配到同一個來源欄的欄位一起勾選或一起取消。
        var chosen = fillDownByColumn(draft, glOptions().fillDownFields || []).filter(function (k) {
          return draft[k] !== draft[key];
        });
        if (checkbox.checked) { chosen.push(key); }
        Store.patchGlMappingOptions({ fillDownFields: fillDownByColumn(draft, chosen) });
      });
    });

    var creationRequest = currentCreationDateRequest();
    var confirmCreation = section.querySelector('[data-action="confirm-created-date"]');
    if (confirmCreation) { confirmCreation.addEventListener('click', function () {
      if (!creationRequest || currentCreationDateRequest() !== creationRequest) { return; }
      pendingCreationDate = null;
      mappingCommitErrors.gl = null;
      Store.patchGlMappingOptions({ rdeFields: (glOptions().rdeFields || []).map(function (field) {
        return field.sourceColumn === creationRequest.column
          ? Object.assign({}, field, { label: '傳票建立日', valueType: 'date' }) : field;
      }) });
    }); }
    var cancelCreation = section.querySelector('[data-action="cancel-created-date"]');
    if (cancelCreation) { cancelCreation.addEventListener('click', function () {
      if (pendingCreationDate === creationRequest) { pendingCreationDate = null; Store.touch(); }
    }); }

    var selectAllRde = section.querySelector('[data-action="select-all-rde"]');
    if (selectAllRde) {
      selectAllRde.addEventListener('click', function () {
        var project = Store.getState().project, importInfo = Store.getState().importState.gl;
        toggleAllRdeFields(true);
        if (global.JetFocus) { global.JetFocus.defer(function () {
          if (Store.getState().project !== project || Store.getState().importState.gl !== importInfo) { return null; }
          return document.querySelector('[data-bind="mapping-gl"] [data-rde-column]');
        }); }
      });
    }

    var clearAllRde = section.querySelector('[data-action="clear-all-rde"]');
    if (clearAllRde) {
      clearAllRde.addEventListener('click', function () {
        toggleAllRdeFields(false);
        if (global.JetFocus) { global.JetFocus.defer(function () {
          return document.querySelector('[data-action="select-all-rde"]');
        }); }
      });
    }

    section.querySelectorAll('[data-rde-label]').forEach(function (input) {
      input.addEventListener('input', function () {
        var column = input.getAttribute('data-rde-label');
        keepEditing('gl');
        Store.patchGlMappingOptionsQuiet({
          rdeFields: (glOptions().rdeFields || []).map(function (field) {
            return field.sourceColumn === column
              ? Object.assign({}, field, { label: input.value })
              : field;
          })
        });
        // 改名後原先的確認提示已失效。還原選單時保留正在輸入的文字與焦點。
        if (creationRequest && pendingCreationDate === creationRequest && !currentCreationDateRequest()) {
          var row = confirmCreation.closest('.rde-field');
          row.querySelector('[data-rde-column]').value = creationRequest.valueType;
          row.querySelector('[data-motion-key="created-date-confirm"]').remove();
        }
        // 名稱是否空白會影響「確認配對」能不能按，以及待補提示的內容，所以就地更新，失焦時也不重建整步。
        // 如果在 blur 後延遲重建，滑鼠直接點確認鈕時，按鈕會在按下與放開之間被換掉。
        refreshMappingDerived(section, 'gl', Ui.GL_FIELDS);
      });
    });
  }

  // 使用者正在文字輸入框修改已確認的配對時，維持編輯畫面。之後的背景重建不會收回成摘要卡，
  // 也就不會把正在輸入的欄位換掉。完成確認或取消變更時才收回成摘要卡。
  function keepEditing(kind) {
    if (Store.getState().mapping[kind].committed) { editing[kind] = true; }
  }

  // 文字輸入的就地更新：只換掉由草稿推導的必填欄位那一行、狀態提示與待補提示，並調整「確認配對」
  // 是否可按。確認鈕與輸入框本身都保留原節點，滑鼠點擊與輸入焦點不受影響。
  function refreshMappingDerived(section, kind, fields) {
    if (kind === 'gl') { ensureDcCodeComparisons(); }
    var mappingState = Store.getState().mapping[kind];
    var mode = kind === 'gl' ? mappingState.amountMode : mappingState.changeMode;
    var eligibility = mappingCommitEligibility(fields, mode, mappingState, kind);
    var committed = mappingState.committed;
    var matches = draftMatchesCommitted(mappingState, mode);

    var commit = section.querySelector('[data-action="commit-' + kind + '"]');
    if (commit) { commit.disabled = !eligibility.canCommit; }

    // 提示就地出現或消失時也走 JetMotion：出現的長出來、消失的收回去，和整段重繪時一樣。
    function update() {
      var summary = Ui.findLive(section, '.map-required');
      if (summary) { summary.outerHTML = requiredSummaryHtml(eligibility, mappingState, kind, Store.getState().mappingUiMode === 'grid'); }

      replaceDerivedNotice(section, '[data-bind="mapping-banner-' + kind + '"]',
        mappingBannerHtml(kind, mappingState, committed, matches), function (html) {
          var toolbar = Ui.findLive(section, '.mapping-section__toolbar');
          if (toolbar) { toolbar.insertAdjacentHTML('afterend', html); }
        });
      replaceDerivedNotice(section, '[data-bind="mapping-option-problems"]', optionProblemsHtml(eligibility, kind),
        function (html) {
          var anchor = Ui.findLive(section, '[data-bind="mapping-commit-error-' + kind + '"]') ||
            Ui.findLive(section, '.panel__actions');
          if (anchor) { anchor.insertAdjacentHTML('beforebegin', html); }
        });
    }
    if (global.JetMotion && global.JetMotion.morph) { global.JetMotion.morph(section, update); } else { update(); }
  }

  function replaceDerivedNotice(section, selector, html, insert) {
    var existing = Ui.findLive(section, selector);
    if (existing) {
      if (html) { existing.outerHTML = html; } else { existing.remove(); }
    } else if (html) {
      insert(html);
    }
  }

  // 收回摘要卡時焦點交回「重新配對」。已換到別的步驟時畫面上找不到它，焦點就不動。
  function focusMapping(selector) {
    if (global.JetFocus && global.JetFocus.deferFirst) { global.JetFocus.deferFirst([selector]); }
  }

  function bindMappingSection(container, kind, fields) {
    var section = container.querySelector('[data-bind="mapping-' + kind + '"]');
    if (!section) { return; }
    Ui.bindColumnResize(section.querySelector('table.map-grid'));

    // 設定修改後，各組錯誤與「前往設定」按鈕都保留，只另外標明需要重新確認，避免使用者把上一次的錯誤當成目前設定的結果。
    section.addEventListener('change', function () {
      markMappingCommitErrorModified(kind, section);
    }, true);
    section.addEventListener('input', function () {
      markMappingCommitErrorModified(kind, section);
    }, true);
    section.addEventListener('click', function (event) {
      if (event.target.closest('[data-action="add-code"], ' +
          '[data-action="select-all-rde"], [data-action="clear-all-rde"]')) {
        markMappingCommitErrorModified(kind, section);
      }
    }, true);

    if (kind === 'gl' && section.querySelector('[data-bind="gl-options"]')) {
      bindGlOptions(section);
    }

    // 配對失敗訊息的「前往設定」會跟著草稿就地換新，所以用委派綁在 section 上：data-focus-mapping-field 對到欄位的來源欄選單，
    // data-focus-mapping-option 對到「如何區分人工與自動」、「來源空白時」或攸關資料元素型別（以 data-focus-key 找）。
    section.addEventListener('click', function (event) {
      var button = event.target && event.target.closest
        ? (event.target.closest('[data-focus-mapping-field]') || event.target.closest('[data-focus-mapping-option]'))
        : null;
      if (!button || !section.contains(button)) { return; }
      var key = button.getAttribute('data-focus-mapping-field');
      var focusKey = button.getAttribute('data-focus-mapping-option');
      var project = Store.getState().project;
      var stepIndex = Store.getState().currentStepIndex;
      if (Store.getState().mappingUiMode !== 'classic') { Store.setMappingUiMode('classic'); }
      global.setTimeout(function () {
        var state = Store.getState();
        if (state.project !== project || state.currentStepIndex !== stepIndex || state.view !== 'workflow') { return; }
        // 切換編輯畫面會替換整個步驟 body，所以要從目前頁面重新取節點，不能對已經卸下的舊容器定位。
        var content = Ui.$('content');
        var current = content && content.querySelector('.stepflow-item--current [data-bind="mapping-' + kind + '"]');
        if (!current) { return; }
        var attribute = key ? 'data-mapping-key' : 'data-focus-key';
        var wanted = key || focusKey;
        var target = Array.prototype.find.call(current.querySelectorAll('[' + attribute + ']'), function (control) {
          return control.getAttribute(attribute) === wanted;
        });
        if (target) { target.focus(); target.scrollIntoView({ block: 'center', inline: 'nearest' }); }
      }, 0);
    });

    var listButton = section.querySelector('[data-mapping-list]');
    if (listButton) {
      var committedMapping = Store.getState().mapping[kind].committed;
      var list = section.querySelector('.mapping-summary__list');
      listButton.addEventListener('click', function () {
        list.hidden = !list.hidden;
        listButton.setAttribute('aria-expanded', String(!list.hidden));
        if (list.hidden) { openMappingLists.delete(committedMapping); } else { openMappingLists.add(committedMapping); }
      });
    }

    // 摘要卡和編輯畫面會互換，按下的按鈕也跟著消失，所以展開時把焦點交給編輯畫面的第一個控制項。
    var remapBtn = section.querySelector('[data-action="remap-' + kind + '"]');
    if (remapBtn) {
      remapBtn.addEventListener('click', function () {
        editing[kind] = true;
        Store.touch();
        focusMapping('[data-bind="mapping-' + kind + '"] :is(input, select, textarea, button)');
      });
    }

    var previewTargetBtn = section.querySelector('[data-action="preview-target-' + kind + '"]');
    if (previewTargetBtn && Ui.openDataPreview) {
      previewTargetBtn.addEventListener('click', function () {
        Ui.openDataPreview(kind === 'gl' ? 'gl' : 'tb');
      });
    }

    // 日期提醒裡列入 GL(未納入測試) 的那一則，可以直接打開那份資料。
    section.querySelectorAll('[data-action="preview-date-excluded"]').forEach(function (button) {
      button.addEventListener('click', function () {
        if (Ui.openDataPreview) { Ui.openDataPreview('glExcluded'); }
      });
    });

    // 來源欄下方的選單把來源欄指派給 JET 欄位，字面值欄不算欄位指派。
    // bump 整步重繪後的捲動與焦點，由 renderContent 依 data-preserve-scroll 與焦點識別屬性統一還原。
    var literalKeys = fields.filter(function (f) { return f.literal; }).map(function (f) { return f.key; });
    var autoItem = section.querySelector('[data-action="auto-line-item"]');
    if (autoItem) {
      autoItem.addEventListener('click', function () {
        markMappingCommitErrorModified(kind, section);
        Store.setMappingDraft(kind, 'lineItem', '');
      });
    }
    section.querySelectorAll('[data-map-col]').forEach(function (sel) {
      sel.addEventListener('change', function () {
        Store.assignColumnToField(kind, sel.getAttribute('data-map-col'), sel.value, literalKeys);
      });
    });

    // 切換模式時，先清掉不適用的欄位指派，再設定模式。
    section.querySelectorAll('input[name="mode-' + kind + '"]').forEach(function (radio) {
      radio.addEventListener('change', function () {
        changeMode(kind, fields, radio.value);
      });
    });

    // 簡易清單（classic）的欄位下拉選單把選擇寫入 draft。setMappingDraft 照通知慣例 bump 整步重繪，必填標示、
    // 「確認配對」能不能按、偏離橫幅與 GL 政策區都會一起更新，焦點與捲動則由 renderContent 統一還原。
    section.querySelectorAll('select[data-mapping-key]').forEach(function (control) {
      // 傳票核准日的下拉選單值帶有前綴，不能直接寫進草稿，所以由 bindGlOptions 另外處理。
      if (control.hasAttribute('data-approval-choice')) { return; }
      control.addEventListener('change', function () {
        Store.setMappingDraft(kind, control.getAttribute('data-mapping-key'), control.value.trim());
      });
    });

    // 借方與貸方代碼的字面值輸入框，對照表格與簡易清單共用：每次輸入就寫入草稿，並就地更新受影響的提示與按鈕，
    // 失焦時不重建整步。滑鼠按下「確認配對」會先讓輸入框失焦，如果這時重建，按鈕會在按下與放開之間
    // 被換掉，瀏覽器不產生 click，第一次點擊就沒有送出。
    section.querySelectorAll('input[data-mapping-key]').forEach(function (control) {
      control.addEventListener('input', function () {
        keepEditing(kind);
        Store.setMappingLiteralQuiet(kind, control.getAttribute('data-mapping-key'), control.value.trim());
        refreshMappingDerived(section, kind, fields);
      });
      control.addEventListener('change', function () {
        // 只把畫面上的值整理成草稿實際保存的樣子，不換掉節點，所以焦點與按鈕都不受影響。
        var trimmed = control.value.trim();
        if (control.value !== trimmed) { control.value = trimmed; }
      });
    });

    // 取消變更：草稿與模式回到快照，收回摘要卡。
    var restoreBtn = section.querySelector('[data-action="restore-' + kind + '"]');
    if (restoreBtn) {
      restoreBtn.addEventListener('click', function () {
        mappingCommitErrors[kind] = null;
        if (kind === 'gl') { pendingCodeInputs = null; codeComparisonScope = null; }
        var committed = Store.getState().mapping[kind].committed;
        if (!committed || !committed.mapping) { return; }
        editing[kind] = false;
        Store.restoreCommittedMapping(kind);
        focusMapping('[data-action="remap-' + kind + '"]');
      });
    }

    // 草稿狀態或已提交摘要卡畫出二維表時，才載入 PBC-GL 或 PBC-TB 的預覽。
    // 捲動位置由 renderContent 依 data-preserve-scroll 統一還原，這裡不另外暫存。
    var gridWrap = section.querySelector('.map-grid-wrap');
    if (gridWrap) {
      ensureSourcePreview(kind, Store.getState().importState[kind]);
      [['[data-source-previous]', -1], ['[data-source-next]', 1], ['[data-source-retry]', 0]].forEach(function (item) {
        var button = section.querySelector(item[0]);
        if (button) { button.addEventListener('click', function () {
          var cache = sourceCache[kind];
          if (!cache || cache.loading) { return; }
          ensureSourcePreview(kind, Store.getState().importState[kind], item[1] === 0 ? cache.retryPage : Math.max(1, (cache.page || 1) + item[1]));
          Store.touch();
        }); }
      });
    }

    // 配對畫面的「資料預覽」：打開右側資料預覽看 PBC-GL 或 PBC-TB，簡易清單與對照表格都有。
    var previewSourceBtn = section.querySelector('[data-action="preview-source-' + kind + '"]');
    if (previewSourceBtn && Ui.openDataPreview) {
      previewSourceBtn.addEventListener('click', function () {
        Ui.openDataPreview(kind === 'gl' ? 'pbcGl' : 'pbcTb');
      });
    }

    var commitBtn = section.querySelector('[data-action="commit-' + kind + '"]');

    if (commitBtn) {
      commitBtn.addEventListener('click', function () {
        // 確認配對會清除第四步已儲存和未儲存的科目分類。還有沒儲存的分類時先詢問使用者，沒有時直接確認。
        if (!Ui.pendingAccountCategoryCount()) { commitMapping(); return; }
        Ui.confirmPendingAccountCategories('確認配對會清除全部科目分類，包含 {count} 個科目尚未儲存的變更', '繼續確認', { saveable: false })
          .then(function (proceed) { if (proceed) { commitMapping(); } });
      });
    }

    function commitMapping() {
      var earlierCommitError = mappingCommitErrors[kind];
      var current = Store.getState().mapping[kind];
      var project = Store.getState().project;
      var importInfo = Store.getState().importState[kind];
      var mapping = {};
      Object.keys(current.draft).forEach(function (key) {
        if (current.draft[key]) { mapping[key] = current.draft[key]; }
      });

      var label = kind === 'gl' ? 'GL' : 'TB';
      var mode = kind === 'gl' ? current.amountMode : current.changeMode;
      function isCurrentSource() {
        var latest = Store.getState();
        return latest.project === project && latest.importState[kind] === importInfo;
      }

      Ui.run('確認 ' + label + ' 欄位配對', function () {
        // 真的開始確認時才拿掉上一次確認留下的問題，所以另一項作業還在進行時，上一次的問題照樣留著。
        mappingCommitErrors[kind] = null;
        var promise = kind === 'gl'
          ? global.JetApi.mappingCommitGl(glCommitPayload(mapping, mode))
          : global.JetApi.mappingCommitTb({ mapping: mapping, changeMode: mode });

        return promise.then(function (data) {
          if (!isCurrentSource()) { return; }
          mappingCommitErrors[kind] = null;
          editing[kind] = false;
          if (kind === 'gl') { pendingCodeInputs = null; }
          if (kind === 'gl') {
            // 後端回傳完整的 canonical options 與 stable ID，草稿一律換成 response 的內容，
            // 下一次 recommit 才會沿用同一組欄位 ID，畫面不自己產生新的 ID。
            Store.replaceGlMappingOptions(canonicalGlOptions(data));
          }
          var committed = {
            projectedRowCount: data.projectedRowCount,
            committedUtc: new Date().toISOString(),
            mapping: mapping,
            mode: mode,
            options: kind === 'gl' ? canonicalGlOptions(data) : null
          };
          if (kind === 'gl') {
            // 原樣存下後端算好的可用欄位，第五步依它停用入口。
            committed.availableGlFields = data.availableGlFields || null;
            // 原樣存下 GL 中每一筆都有值的欄位，第五步依它收起「空白」的選項。
            committed.neverBlankGlFields = data.neverBlankGlFields || null;
            // 這次投影往下填補了幾格，摘要列出來。
            committed.fillDownCount = data.fillDownCount || 0;
            // 這次投影由 GL 借方平均算出的尾數 0 的個數，第四步卡片與第五步預設跟著更新。
            committed.zerosThreshold = data.zerosThreshold || null;
            // 這次投影遇到的日期提醒。後端把它和配對一起存下，重開案件時從開啟案件的回應帶回同一份。
            committed.dateNotices = Array.isArray(data.dateNotices) ? data.dateNotices : [];
          }
          Store.setMappingCommitted(kind, committed);
          if (kind === 'gl' && Object.prototype.hasOwnProperty.call(data, 'authorizedPreparerState')) {
            Store.refreshAuthorizedPreparerState(data.authorizedPreparerState);
          }
          Store.applyMutationEffects(data);
          // 後端回傳不阻擋配對的提醒（例如必填欄整欄空白、疑似配錯欄），每一則都以警示色記進訊息面板，使用者馬上看得到。
          (data.warnings || []).forEach(function (w) {
            Store.addMessage(label + ' 配對提醒：' + w, 'warn');
          });
          // 日期提醒的明細在配對區，訊息面板只留一則摘要。
          if (kind === 'gl' && committed.dateNotices.length) {
            Store.addMessage(dateNoticeMessage(label, committed.dateNotices), 'warn');
          }
          focusMapping('[data-action="remap-' + kind + '"]');
          return data;
        }).catch(function (error) {
          if (!isCurrentSource()) { return; }
          throw error;
        });
      }, {
        // Ui.run 會在完成句後面接上耗時（共用的秒與分秒寫法），再記成一則訊息。
        completionMessage: function (data) {
          if (!data) { return ''; }
          // GL 有往下填補空白時，完成句一起寫出填了幾格。
          var filled = kind === 'gl' && data.fillDownCount
            ? '，往下填補 ' + Ui.countText(data.fillDownCount) + ' 格空白' : '';
          return label + ' 已確認配對，共 ' + Ui.countText(data.projectedRowCount) + ' 筆' + filled + '。';
        },
        // 失敗原因只寫在配對區的錯誤框，步驟上方不另外顯示。
        inlineError: true,
        onError: function (_, error) {
          // 使用者取消或另一項作業還在進行，都不是這次確認本身的問題，所以不顯示「配對未完成」，上一次確認留下的問題照原樣放回來。
          if (Ui.isCancelledOrInProgress(error)) {
            mappingCommitErrors[kind] = earlierCommitError;
            Store.touch();
            return;
          }
          mappingCommitErrors[kind] = {
            project: project,
            importInfo: importInfo,
            // 後端沒有附原因時的句子。
            message: Ui.errorText(error, '請再試一次'),
            details: error && Array.isArray(error.details) ? error.details : null
          };
          Store.touch();
        }
      });
    }
  }

  Ui.registerStep('mapping', render);
})(window);
