/*
  第五步：進階條件篩選的已存情境、高風險條件彙總與條件篩選報告。
  負責已存清單的儲存、重新檢查與移除流程，展開後的命中預覽，以及高風險條件彙總與條件篩選報告的匯出。命中與排序都交給後端分頁處理。
  第五步分成五個檔案，說明見 filter-step.js 開頭；各檔把自己的函式掛在 JetUi.FilterStep，其他檔案透過它呼叫。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;
  // 第五步五個檔案共用的函式與檢視狀態，各檔在結尾把自己的函式掛上去。
  var FilterStep = Ui.FilterStep = Ui.FilterStep || {};
  // 其他檔案定義的函式，呼叫時才到 FilterStep 取用，所以和載入順序無關。
  function forward(name) { return function () { return FilterStep[name].apply(null, arguments); }; }
  var showOnly = forward('showOnly');
  var selectedPopulationScope = forward('selectedPopulationScope');
  var committedPopulationScope = forward('committedPopulationScope');
  var scenarioResponseGuard = forward('scenarioResponseGuard');
  var dataGeneration = forward('dataGeneration');
  var sameGeneration = forward('sameGeneration');
  var announceClearedComposition = forward('announceClearedComposition');
  var fillSmoothly = forward('fillSmoothly');
  var toWireScenario = forward('toWireScenario');
  var toWireDraft = forward('toWireDraft');
  var setActiveGroup = forward('setActiveGroup');
  var readBackHtml = forward('readBackHtml');
  var render = forward('render');
  var restoreScenarioRemovalFocus = forward('restoreScenarioRemovalFocus');
  // 其他檔案定義的常數只讀不改。這裡在載入時就取值，所以定義它的檔案要先載入。
  var highRiskSummaryResponseGuard = FilterStep.highRiskSummaryResponseGuard;
  var COMMON_CARD_KEY = FilterStep.COMMON_CARD_KEY;

  // 比較內容時不看 JSON 物件的屬性順序，所以先把屬性排序。清單或規則的陣列順序仍有意義，維持原樣。
  function scenarioContentKey(scenario) {
    return JSON.stringify(scenario, function (_, value) {
      if (!value || typeof value !== 'object' || Array.isArray(value)) { return value; }
      var ordered = Object.create(null);
      Object.keys(value).sort().forEach(function (key) { ordered[key] = value[key]; });
      return ordered;
    });
  }

  function savedFeedbackText(draft) {
    if (FilterStep.viewState.lastSavedName && draftIsBlank(draft)) {
      return '已儲存「' + Ui.esc(FilterStep.viewState.lastSavedName) + '」。可在「已儲存情境」查看或修改。';
    }
    if (!FilterStep.viewState.savedDraftKey || typeof draft.__editingIndex !== 'number') { return ''; }
    return scenarioContentKey(toWireDraft(draft)) === FilterStep.viewState.savedDraftKey
      ? '已儲存「' + Ui.esc(draft.name) + '」。' : '條件或說明已變更，尚未儲存。';
  }

  // 草稿內容的比較鍵。它和儲存時送出的內容用同一個轉換（toWireDraft），只包含條件、名稱與動機，畫面狀態不算在內。
  function draftContentKey(draft) {
    return scenarioContentKey(toWireDraft(draft));
  }

  // 還沒存成情境的草稿，沒有條件、也沒有手寫的名稱或動機時，換掉不會少任何東西。
  function draftIsBlank(draft) {
    function written(text, dirty) { return !!dirty && !!String(text || '').trim(); }
    return (draft.groups || []).every(function (group) { return !(group.conditions || []).length; }) &&
      !written(draft.name, draft.__nameDirty) && !written(draft.rationale, draft.__rationaleDirty);
  }

  function editedSavedScenario(state) {
    var draft = state.filter.draft;
    if (typeof draft.__editingIndex !== 'number' || draft.__editingSavedRef !== state.filter.savedScenarios) { return null; }
    return state.filter.savedScenarios[draft.__editingIndex] || null;
  }

  // 判斷有沒有還沒存的修改。剛儲存過的情境和儲存的內容比較，和「已儲存」提示用同一個比較方式。
  // 其他草稿則和換成它之後第一次畫好時的內容比較。
  function hasUnsavedScenarioChanges() {
    var state = Store.getState(), draft = state.filter.draft;
    var edited = editedSavedScenario(state);
    if (!edited && draftIsBlank(draft)) { return false; }
    var key = draftContentKey(draft);
    if (edited && FilterStep.viewState.savedDraftKey) { return key !== FilterStep.viewState.savedDraftKey; }
    return FilterStep.viewState.cleanDraftKey !== null && key !== FilterStep.viewState.cleanDraftKey;
  }

  function replacementWording(kind, name) {
    if (kind === 'template') { return { effect: '套用範例「' + name + '」會換掉', verb: '套用' }; }
    var verb = kind === 'copy' ? '複製' : '編輯';
    return { effect: verb + '「' + name + '」會換掉', verb: verb };
  }

  FilterStep.saveDraftForReplacement = null; // bind 時接上目前畫面的儲存動作，回傳 Promise。

  // 目前的情境有修改還沒儲存時，編輯或複製已存情境與套用範例前都會先詢問，
  // 用的是第四步科目分類也在用的共用對話框（Ui.confirmUnsaved）。沒有修改時直接換掉。
  // 取消編輯本身就是明確放棄修改，所以不經過這裡。
  // 不儲存時修改會被換掉，所以第二顆按鈕寫「不儲存，直接…」，和科目分類在退出時的寫法相同。
  // 儲存情境不會清掉其他結果，所以預設焦點停在儲存，比照科目分類沒有東西會被清除時的做法。
  function guardDraftReplacement(kind, name, proceed) {
    if (!hasUnsavedScenarioChanges()) { proceed(); return; }
    var edited = editedSavedScenario(Store.getState());
    var wording = replacementWording(kind, name);
    Ui.confirmUnsaved({
      id: 'filter-pending',
      title: '篩選情境尚未儲存',
      body: edited
        ? '情境「' + edited.name + '」的修改尚未儲存。' + wording.effect + '這些修改。'
        : '目前的條件尚未儲存為情境。' + wording.effect + '這些條件。',
      continueLabel: '不儲存，直接' + wording.verb,
      saveLabel: '儲存並' + wording.verb,
      // 儲存失敗或被擋下時留在原情境。原因寫在儲存按鈕上方，使用者在「已儲存情境」分頁時，同一句也會寫在這個分頁最上面。
      // 對得到條件列的後端錯誤則改在步驟上方顯示。
      save: function () {
        return Promise.resolve(FilterStep.saveDraftForReplacement ? FilterStep.saveDraftForReplacement() : null)
          .then(function () { return !hasUnsavedScenarioChanges(); });
      },
      proceed: proceed
    });
  }

  // 儲存只改變目前編輯器的狀態，畫面不會切換到其他工作。
  // 預覽會保留，之後再儲存時寫回同一個位置，避免重複新增。
  function draftMetadataKey(draft) {
    return JSON.stringify([draft.name, draft.rationale, !!draft.__nameDirty, !!draft.__rationaleDirty]);
  }

  // 錯誤細節帶有 scenarioPosition 時，只有屬於這次儲存那個情境的錯誤才標在目前草稿上。沒有帶位置的錯誤一律標在目前草稿上。
  function belongsToTarget(detail, targetPosition) {
    return typeof targetPosition !== 'number' || typeof detail.scenarioPosition !== 'number' ||
      detail.scenarioPosition === targetPosition;
  }

  // 儲存按鈕上方的失敗說明。錯誤屬於別的情境時寫出是哪一個情境。
  function saveFailureText(error, targetPosition) {
    var details = error && Array.isArray(error.details) ? error.details : [];
    var other = details.filter(function (detail) { return detail && !belongsToTarget(detail, targetPosition); })[0];
    var reason = Ui.errorText(error, '請稍後再試。');
    return other
      ? '儲存失敗：情境 ' + other.scenarioPosition + '「' + (other.scenarioName || '') + '」：' + reason
      : '儲存失敗：' + reason;
  }

  // 產生「重新檢查並儲存情境」的結果句。還有情境需要修改時不算失敗。
  function scenarioRecheckSentence(data) {
    var check = data && data.filterScenarioCheck;
    var remaining = check && Array.isArray(check.problems) ? check.problems.length : 0;
    if (!remaining) { return '已依目前規則重新檢查 ' + data.savedCount + ' 個情境，全部已更新。'; }
    return '已依目前規則重新檢查情境：' + (data.savedCount - remaining) + ' 個已更新，' + remaining +
      ' 個仍需修改，請見上方清單。';
  }

  function filterCommitSnapshot(state) {
    return { project: state.project, generation: dataGeneration(state), savedRef: state.filter.savedScenarios,
      draft: state.filter.draft, revision: Store.getFilterDraftRev(),
      metadataKey: draftMetadataKey(state.filter.draft) };
  }

  function acceptsFilterCommit(snapshot) {
    var latest = Store.getState();
    return !!latest.project && latest.project === snapshot.project &&
      latest.filter.savedScenarios === snapshot.savedRef && sameGeneration(dataGeneration(latest), snapshot.generation);
  }

  // 清單換版時，編輯中情境的位置要跟著調整。只有移除的正是編輯中的情境時，才清空草稿。
  function completeScenarioListChange(snapshot, data, removedIndex) {
    if (!acceptsFilterCommit(snapshot)) { return false; }
    var draft = Store.getState().filter.draft;
    var linked = draft.__editingSavedRef === snapshot.savedRef && typeof draft.__editingIndex === 'number';
    var clear = linked && draft.__editingIndex === removedIndex;
    var patch = linked && !clear ? { __editingSavedRef: data.scenarios,
      __editingIndex: draft.__editingIndex - (draft.__editingIndex > removedIndex ? 1 : 0) } : null;
    if (clear) {
      FilterStep.viewState.lastSavedName = null; FilterStep.viewState.savedDraftKey = null; FilterStep.clearDraftDisclosures(); FilterStep.selectedRule = null;
    }
    FilterStep.viewState.pendingRemovalIndex = null;
    Store.applyFilterCommit(data, patch, clear);
    return true;
  }

  function completeScenarioSave(snapshot, data, index, authored) {
    if (!acceptsFilterCommit(snapshot)) { return false; }
    var latest = Store.getState();
    var sameDraft = latest.filter.draft === snapshot.draft;
    var unchanged = sameDraft && Store.getFilterDraftRev() === snapshot.revision &&
      draftMetadataKey(latest.filter.draft) === snapshot.metadataKey;
    var patch = null;
    if (sameDraft) {
      var saved = data.scenarios[index] || authored;
      // 請求期間使用者繼續編輯時，保留新的修改並接上這次儲存的版本。原草稿沒有變動時才清空。
      patch = { __editingIndex: index, __editingSavedRef: data.scenarios, __templateName: false, __templateRationale: false };
      if (unchanged) {
        FilterStep.viewState.lastSavedName = saved.name;
        FilterStep.clearDraftDisclosures();
        FilterStep.selectedRule = null;
      }
      // 比對基準的條件用送出時的內容。後端存檔時只保留每種條件用得到的欄位，所以回應裡的條件
      // 比草稿精簡，直接拿來比較會一直判定為尚未儲存。名稱與動機仍用回應的值，因為有卡片的情境名稱留白時，後端會補上預設名稱。
      FilterStep.viewState.savedDraftKey = scenarioContentKey(toWireScenario(
        Object.assign({}, authored, { name: saved.name, rationale: saved.rationale })));
    }
    // 請求執行期間，使用者可能已經開啟另一個已儲存的情境。
    if (!sameDraft && latest.filter.draft.__editingSavedRef === snapshot.savedRef) {
      patch = { __editingSavedRef: data.scenarios };
    }
    Store.applyFilterCommit(data, patch, unchanged);
    if (unchanged && FilterStep.viewState.workspacePane === 'filter' && global.JetFocus) {
      global.JetFocus.defer(function () { return document.querySelector('.filter-workspace [data-builder-title]'); });
    }
    return true;
  }

  function scenarioPillsHtml(groups) {
    return readBackHtml({ groups: groups || [], __preserveJoins: true });
  }

  function savedScenariosHtml(state) {
    var saved = state.filter.savedScenarios;
    var items = saved.length === 0
      ? '<p class="empty-state" data-motion-key="saved-empty">尚未儲存情境。請到「篩選與檢視」設定條件並儲存。</p>'
      : saved.map(function (s, i) {
          // 展開狀態取自 viewState，草稿編輯觸發的 bump 重繪不能把已展開的詳情收回。
          // 內容由 restoreViewState 用快取回填，有快取時不重新讀取。
          var open = !!FilterStep.viewState.openScenarios[i];
          var confirmingRemoval = FilterStep.viewState.pendingRemovalIndex === i;
          // 整列標題就是開關，再點一次就收起。展開的內容放在下凹的底槽裡，和下一個情境分開。
          // 同功能的元件只留一套，所以情境的整列標題和「傳票XXX的分錄」標題用同一種開關。
          return (
            '<article class="saved-scenario' + (open ? ' saved-scenario--open' : '') + '" data-motion-key="' + Ui.esc('saved-' + s.name) + '">' +
              '<div class="saved-scenario__head">' +
                '<button type="button" class="saved-scenario__toggle" data-action="toggle-scenario" data-index="' + i + '"' +
                  Ui.disclosureAttributes(open, 'scenario-body-' + i) + '>' +
                  '<span class="saved-scenario__name">' + (i + 1) + '. ' + Ui.esc(s.name) + '</span>' +
                '</button>' +
                // 「操作」是共用選單（ui-core.js 的 bindMenus），和資料預覽的「其他資料」同一套。
                '<span class="jet-menu">' +
                  '<button type="button" class="btn btn--ghost btn--tiny jet-menu__toggle" aria-haspopup="menu" aria-expanded="false" ' +
                    'aria-controls="saved-actions-' + i + '" aria-label="操作：' + Ui.esc(s.name) + '">操作</button>' +
                  '<div class="jet-menu__items" id="saved-actions-' + i + '" role="menu" aria-label="操作：' + Ui.esc(s.name) + '" hidden>' +
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="edit-scenario" data-index="' + i + '">編輯</button>' +
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="copy-scenario" data-index="' + i + '">複製</button>' +
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="remove-scenario" data-index="' + i +
                      '"' + (confirmingRemoval ? ' hidden' : '') + '>移除</button>' +
                  '</div>' +
                '</span>' +
              '</div>' +
              (confirmingRemoval
                ? '<div class="saved-scenario__confirm" data-motion-key="' + Ui.esc('confirm-' + s.name) + '" role="group" aria-label="確認移除篩選情境">' +
                    '<p class="form-notice form-notice--warning">移除這個情境；若正在編輯它，目前的條件也會清空。</p>' +
                    '<div class="saved-scenario__confirm-actions">' +
                      '<button type="button" class="btn btn--ghost" data-action="cancel-remove-scenario" ' +
                        'data-index="' + i + '">取消</button>' +
                      '<button type="button" class="btn btn--danger" data-action="confirm-remove-scenario" ' +
                        'data-index="' + i + '">確認移除</button>' +
                    '</div>' +
                  '</div>'
                : '') +
              '<div class="saved-scenario__body" id="scenario-body-' + i + '" data-bind="scenario-body-' + i + '" data-collapsible' + (open ? '' : ' hidden') + '>' +
                // 自動產生、只是把條件再唸一次的動機不列出，因為下面已經列出條件。判斷方式見 Ui.scenarioRationaleText。
                (Ui.scenarioRationaleText(s) ? '<p class="saved-scenario__rationale">' + Ui.esc(Ui.scenarioRationaleText(s)) + '</p>' : '') +
                '<div class="scenario-pills">' + scenarioPillsHtml(s.groups) + '</div>' +
                '<div class="saved-scenario__preview" data-bind="scenario-preview-' + i + '" data-motion-key="' + Ui.esc('saved-preview-' + s.name) + '"></div>' +
              '</div>' +
            '</article>'
          );
        }).join('');

    return (
      '<section class="rule-card" data-motion-list="saved">' +
        '<h3 class="rule-card__title" data-bind="saved-scenarios-title" tabindex="-1">已儲存篩選情境' +
          '<span class="check-item__count">' + saved.length + ' / 10</span></h3>' +
        // 有情境無法套用目前規則時，原因、下一步與「重新檢查並儲存情境」只在上方「GL：查核期間內的分錄」那裡說明一次。
        // 這裡和下面的彙總、報告只寫目前狀態，避免同一畫面重複說明。
        // 已儲存版本的篩選範圍同樣只在上方說一次，標題下不另外寫。
        items +
      '</section>'
    );
  }

  function criteriaReportHtml(state) {
    var resultRef = state.filterResultRef;
    var committedScope = committedPopulationScope(state);
    var validationResultId = state.results.validate && state.results.validate.resultRef
      ? state.results.validate.resultRef.resultId : null;
    var report = committedScope && resultRef && validationResultId
      ? Ui.findCurrentReport(state, 'criteriaSelectionReport', {
          validationResultId: validationResultId,
          scenarioRevision: resultRef.revision
        })
      : null;
    var canExport = !!committedScope && !!validationResultId &&
      state.filter.savedScenarios.length > 0;
    // 只要曾經產生過報告或上游資料已變更，按鈕就叫「重新產生」，和第六步提示裡指的按鈕名稱一致。
    var regenerate = !!report || (state.staleState && state.staleState.filter) ||
      Ui.reportHistory(state, 'criteriaSelectionReport').length > 0;
    return (
      '<section class="report-output">' +
        '<div class="report-output__head">' +
          '<div>' +
            // 報告是否為目前版本由按鈕名稱與下方清單表示，標題下不另外寫說明。
            '<h3 class="report-output__title">條件篩選報告</h3>' +
          '</div>' +
          '<button type="button" class="btn btn--ghost" data-action="export-criteria-report"' +
            (canExport ? '' : ' disabled') + '>' +
            (regenerate ? '重新產生條件篩選報告' : '產生條件篩選報告') +
          '</button>' +
        '</div>' +
        Ui.reportListHtml(report ? [report] : [],
          canExport ? '尚未產生目前版本的報告。' :
            (state.filter.savedScenarios.length > 0 && !committedPopulationScope(state)
              ? '已儲存的篩選情境尚未套用目前規則，暫時無法產生報告。'
              : '請先完成目前版本的資料驗證並儲存至少一個篩選情境。'), { reveal: true, motion: 'criteria' }) +
      '</section>'
    );
  }

  /* ---- 高風險條件彙總：符合條件摘要與傳票符合的條件 ----
     這裡不做業務判斷，只把後端回傳的 matchedPositions 對應成 C 欄的 ✓ 或空白，再組成表格。
     查詢、樞紐、計算與 SQL 都在後端的三個 action（highRiskSummaryScenarios、VoucherPage、RowPage）。 */

  // 產生彙總的摺疊外殼，展開時才由 bind() 的 toggle 延遲載入內容。還沒有已存情境時不顯示展開按鈕，直接呈現空狀態說明。
  function highRiskSummaryHtml(state) {
    var saved = state.filter.savedScenarios;
    if (saved.length === 0) {
      return (
        '<section class="rule-card">' +
          '<h3 class="rule-card__title">高風險條件彙總</h3>' +
          '<p class="empty-state">尚未儲存任何篩選情境；先在上方儲存情境，每個情境在彙總裡佔一欄。</p>' +
        '</section>'
      );
    }

    if (!committedPopulationScope(state)) {
      return (
        '<section class="rule-card">' +
          '<h3 class="rule-card__title">高風險條件彙總</h3>' +
          '<p class="empty-state">已儲存的篩選情境尚未套用目前規則，彙總暫不顯示。</p>' +
        '</section>'
      );
    }

    // 展開狀態取自 viewState，bump 重繪後仍會保留。內容由 restoreViewState 用摘要快取回填。
    var open = FilterStep.viewState.highRiskSummaryOpen;
    return (
      '<section class="rule-card">' +
        '<div class="rule-card__head">' +
          '<h3 class="rule-card__title">高風險條件彙總</h3>' +
          // 就地展開的檢視是淡底小標籤，箭頭在字前面。
          '<button type="button" class="jet-view jet-view--expand" data-action="toggle-high-risk-summary"' +
            Ui.disclosureAttributes(open, 'filter-high-risk-summary-body') + '>查看彙總</button>' +
        '</div>' +
        '<div class="saved-scenario__body" id="filter-high-risk-summary-body" data-bind="high-risk-summary-body" data-motion-key="high-risk-summary-body" data-collapsible' + (open ? '' : ' hidden') + '>' +
          '<div class="filter-high-risk-summary-tabs" role="tablist" aria-label="彙總檢視">' +
            highRiskSummaryViewButton('scenarios', '符合條件摘要') + highRiskSummaryViewButton('vouchers', '傳票符合的條件') + '</div>' +
          '<div data-bind="high-risk-summary-scenarios" id="high-risk-summary-panel-scenarios" role="tabpanel" aria-labelledby="high-risk-summary-tab-scenarios" data-motion-pane></div>' +
          '<div data-bind="high-risk-summary-vouchers" id="high-risk-summary-panel-vouchers" role="tabpanel" aria-labelledby="high-risk-summary-tab-vouchers" data-motion-pane></div>' +
        '</div>' +
      '</section>'
    );
  }

  // 由情境摘要組成「C 欄定義」，依 position 升冪排列，每欄包含 { position, label:'C{p}', name }。
  // C 欄的欄序與標頭一律以這裡為準，也就是依 highRiskSummaryScenarios 回傳的 position 升冪排列。
  function buildTagColumns(scenarios) {
    return (scenarios || [])
      .slice()
      .sort(function (a, b) { return a.position - b.position; })
      .map(function (s) {
        return { position: s.position, label: 'C' + s.position, name: s.name };
      });
  }

  // 情境摘要表（step3 交叉參考）列出每個 C 欄的表頭代號、情境名稱、傳票命中數與分錄筆數。分錄筆數用後端的 summaryRowCount，
  // 計算方式和條件篩選報告的摘要相同。只用「未預期借貸組合」一個條件時，這個數字是整張傳票的分錄數。
  function scenarioSummaryTableHtml(columns) {
    var rows = columns.map(function (c) {
      var s = c.summary;
      return (
        '<tr>' +
          '<td>' + Ui.esc(c.label) + '</td>' +
          '<td>' + Ui.esc(s.name) + '</td>' +
          '<td class="preview-table__amount">' + Ui.countText(s.voucherHitCount) + '</td>' +
          '<td class="preview-table__amount">' + Ui.countText(s.summaryRowCount) + '</td>' +
        '</tr>'
      );
    }).join('');

    return (
      '<h4 class="rule-card__title">符合條件摘要</h4>' +
      '<div class="preview-table__wrap">' +
        '<table class="preview-table">' +
          '<thead><tr><th>表頭代號</th><th>高風險條件（情境名稱）</th><th>符合條件的傳票數量</th><th>符合條件的分錄筆數</th></tr></thead>' +
          '<tbody>' + rows + '</tbody>' +
        '</table>' +
      '</div>'
    );
  }

  // 動態 C 欄的標頭只顯示 C{p}，完整情境名稱放在 title 與螢幕報讀軟體讀得到的隱藏文字裡，
  // 名稱對照則在「符合條件摘要」。這樣即使有十個條件，「傳票符合的條件」也不必橫向捲動。
  function tagColumnHeadHtml(columns) {
    return columns.map(function (c) {
      return '<th class="preview-table__tag" title="' + Ui.esc(c.name) + '">' + Ui.esc(c.label) +
        '<span class="visually-hidden filter-high-risk-summary-name">' + Ui.esc(c.name) + '</span></th>';
    }).join('');
  }

  // 把 matchedPositions 陣列轉換成每個 C 欄的取值函式（供 appendRowsToTbody 使用）。
  // 這裡只做對應，matchedPositions 包含該欄的 position 時顯示「✓」，否則留空，查詢與計算都在後端完成。
  function tagCellColumns(columns) {
    return columns.map(function (c) {
      return { cell: function (row) {
        var hit = (row.matchedPositions || []).indexOf(c.position) >= 0;
        return hit ? '✓' : '';
      }, className: 'preview-table__tag' };
    });
  }

  // 已存情境展開後的傳票清單。s 帶著符合的傳票數、分錄筆數與 query.filterVoucherPage 的第一頁。
  // 後端一律回傳傳票清單。
  // stillCurrent 是讀回這份結果時用的回應檢查。案件、底層資料、已存清單與版本都沒變，也沒有重新讀取過，這份結果才算還在使用。
  // 清單之後的換頁與展開分錄都沿用它，從快取畫回來時不必再提供。
  function renderScenarioHitPreview(previewEl, s, stillCurrent) {
    previewEl.innerHTML = Ui.FilterVouchers.summary(s);
    previewEl.setAttribute('data-loaded', '1');
    Ui.FilterVouchers.mount(previewEl.querySelector('.filter-voucher-host'), s, stillCurrent);
  }

  // 確保展開中的已存情境詳情有命中預覽。優先用 viewState 的快取，bump 重繪後不重新讀取。已存定義只在
  // commit 時改變，所以草稿編輯期間保留快取是安全的。沒有快取時才讀取，並寫入快取。
  // 有可用的已儲存版本時，直接讀儲存情境時存好的結果，傳票頁的第一頁會另外帶回符合的傳票數與分錄筆數，所以不必再即時預覽。
  // 還沒有可用的已儲存版本時（例如有情境還不能套用目前規則），用 filter.preview 依目前範圍即時計算。
  // data-loaded 旗標讓同一份 DOM 只載入一次，重複展開或收合時不重新讀取。
  function ensureScenarioPreview(container, index) {
    var previewEl = Ui.findLive(container, '[data-bind="scenario-preview-' + index + '"]');
    if (!previewEl || previewEl.getAttribute('data-loaded') === '1') { return; }

    var currentState = Store.getState();
    var committedScope = committedPopulationScope(currentState);
    var populationScope = committedScope || selectedPopulationScope(currentState);
    var hasSavedVersion = !!committedScope;

    var scenarioPosition = index + 1;
    // 沒有可用的已儲存版本（committed revision）時，有筆數上限的預覽依目前草稿的範圍即時計算，不使用快取，以免拿到其他範圍算出的結果。
    var cached = hasSavedVersion ? FilterStep.viewState.scenarioPreviews[index] : null;
    if (cached) {
      renderScenarioHitPreview(previewEl, cached);
      return;
    }

    var savedRef = currentState.filter.savedScenarios;
    var resultRef = currentState.filterResultRef;
    var projectId = currentState.project ? currentState.project.projectId : null;
    var projectRef = currentState.project, generation = dataGeneration(currentState);
    var scenario = savedRef[index];
    if (!scenario) { return; }
    var acceptResponse = scenarioResponseGuard(index).issue(function () {
      var latest = Store.getState();
      return !!latest.project && latest.project.projectId === projectId &&
        latest.project === projectRef && sameGeneration(dataGeneration(latest), generation) &&
        latest.filter.savedScenarios === savedRef &&
        latest.filterResultRef === resultRef &&
        (hasSavedVersion || selectedPopulationScope(latest) === populationScope);
    });

    previewEl.textContent = '載入中…';
    Ui.runBackground('預覽已儲存情境', function () {
      // savedScenarios 在儲存時已經用 toWireScenario 去掉多餘的欄位，這裡再轉換一次，確保送出的格式一致。
      var request = hasSavedVersion ? { scenarioPosition: scenarioPosition, scenarioRevision: resultRef.revision, populationScope: populationScope }
        : { scenario: toWireScenario(scenario), populationScope: populationScope };
      function firstPage() {
        return global.JetApi.queryFilterVoucherPage(Object.assign({}, request, { pageSize: Ui.TABLE_PAGE_SIZE }));
      }
      var load = hasSavedVersion
        ? firstPage().then(function (page) {
            return { scenario: { voucherCount: page.voucherCount, summaryRowCount: page.summaryRowCount,
              countsWholeVoucherRows: !!page.countsWholeVoucherRows, voucherPage: page, voucherRequest: request } };
          })
        : global.JetApi.filterPreview({ populationScope: populationScope, scenario: toWireScenario(scenario) }).then(function (data) {
            if (!acceptResponse()) { return null; }
            return firstPage().then(function (page) {
              data.scenario.voucherPage = page; data.scenario.voucherRequest = request; return data;
            });
          });
      return load.then(function (data) {
        // 等待回應期間，如果已存清單被替換（例如儲存、移除情境或開啟案件時還原），index 對應的情境已經改變，這筆結果作廢，
        // 也不寫入剛被 syncViewState 重置的快取，以免舊定義的預覽掛到新清單的同一個位置上。
        if (!acceptResponse()) { return; }
        if (hasSavedVersion) { FilterStep.viewState.scenarioPreviews[index] = data.scenario; }
        fillSmoothly(previewEl, function () { renderScenarioHitPreview(previewEl, data.scenario, acceptResponse); });
      }).catch(function (error) {
        // 舊案件或舊版本的請求失敗時，不能把錯誤混進目前案件的訊息。目前的請求失敗時，留下可重試的提示，並把錯誤交給共用訊息區。
        if (!acceptResponse()) { return; }
        // 會讓已存情境失效的上游修改都會清掉情境，這裡只剩暫時性的讀取失敗，提供重試即可。
        fillSmoothly(previewEl, function () {
          previewEl.innerHTML = '<p role="status">載入失敗：' + Ui.esc(Ui.errorText(error, '請稍後重試。')) + '</p>' +
            '<p>可按「重新載入」重試。</p>' +
            '<button type="button" class="btn btn--ghost" data-scenario-retry>重新載入</button>';
        });
        previewEl.querySelector('[data-scenario-retry]').addEventListener('click', function () {
          ensureScenarioPreview(container, index);
        });
        throw error;
      });
    });
  }

  // 彙總展開時讀取情境摘要，再依選中的頁籤呈現摘要或傳票符合的條件。
  // 以 high-risk-summary-body 的 data-loaded 旗標當快取，重複展開時不重新讀取。這裡只送出 action、組表格與對應 ✓。
  function highRiskSummaryViewButton(key, label) {
    return '<button type="button" data-high-risk-summary-view="' + key + '"' +
      Ui.tabAttributes(FilterStep.viewState.highRiskSummaryView === key, 'high-risk-summary-panel-' + key, 'high-risk-summary-tab-' + key) + '>' + label + '</button>';
  }

  function showHighRiskSummaryView(body) {
    var boxes = ['scenarios', 'vouchers'].map(function (key) { return body.querySelector('[data-bind="high-risk-summary-' + key + '"]'); });
    // 換檢視時，新舊表格在原地交叉淡入淡出，高度平順改變。還沒畫過的表格會在顯示之後、量高度之前先畫好。
    showOnly(boxes, function (box) { return box.getAttribute('data-bind') === 'high-risk-summary-' + FilterStep.viewState.highRiskSummaryView; }, function () {
      var key = FilterStep.viewState.highRiskSummaryView;
      var box = body.querySelector('[data-bind="high-risk-summary-' + key + '"]');
      if (!box || !body._highRiskSummaryColumns || box.dataset.rendered) { return; }
      if (key === 'scenarios') { box.innerHTML = scenarioSummaryTableHtml(body._highRiskSummaryColumns); }
      else if (key === 'vouchers') { renderHighRiskSummaryVouchers(box, body._highRiskSummaryColumns); }
      box.dataset.rendered = '1';
    });
    Ui.selectTab(body.querySelector('[data-high-risk-summary-view="' + FilterStep.viewState.highRiskSummaryView + '"]'));
  }

  function bindHighRiskSummary(container) {
    container.querySelectorAll('[data-high-risk-summary-view]').forEach(function (button) {
      button.addEventListener('click', function () {
        FilterStep.viewState.highRiskSummaryView = button.dataset.highRiskSummaryView;
        showHighRiskSummaryView(container.querySelector('[data-bind="high-risk-summary-body"]'));
      });
    });
    var toggle = container.querySelector('[data-action="toggle-high-risk-summary"]');
    if (!toggle) { return; }

    toggle.addEventListener('click', function () {
      var body = container.querySelector('[data-bind="high-risk-summary-body"]');
      if (!body) { return; }

      body.hidden = !body.hidden;
      toggle.setAttribute('aria-expanded', String(!body.hidden));
      FilterStep.viewState.highRiskSummaryOpen = !body.hidden; // bump 重繪後仍保留展開狀態
      if (body.hidden) { return; }

      ensureHighRiskSummaryContent(container);
    });
  }

  // 產生彙總內容畫面，展開時的延遲載入與 bump 重繪後的快取還原都用這個函式。scenarios 是 queryHighRiskSummaryScenarios
  // 回傳的摘要陣列。「傳票符合的條件」重新建立時從第一頁開始。
  function renderHighRiskSummaryContent(body, scenarios) {
    var scenariosBox = body.querySelector('[data-bind="high-risk-summary-scenarios"]');
    var vouchersBox = body.querySelector('[data-bind="high-risk-summary-vouchers"]');

    var columns = buildTagColumns(scenarios || []);
    // 把摘要掛回欄定義，讓摘要表顯示名稱與命中數。
    columns.forEach(function (c) {
      c.summary = (scenarios || []).filter(function (s) { return s.position === c.position; })[0];
    });

    if (columns.length === 0) {
      scenariosBox.innerHTML =
        '<p class="empty-state">尚無可用情境，請先在上方儲存篩選情境。</p>';
      return;
    }

    body._highRiskSummaryColumns = columns;
    showHighRiskSummaryView(body);
    body.setAttribute('data-loaded', '1');
  }

  // 確保展開中的彙總有內容。優先用 viewState 的摘要快取，因為草稿編輯不影響已存情境的命中，重繪後保留快取是安全的，
  // savedScenarios 被替換時則由 syncViewState 重置。沒有快取時才送出 queryHighRiskSummaryScenarios，並把結果寫入快取。
  function ensureHighRiskSummaryContent(container) {
    var body = Ui.findLive(container, '[data-bind="high-risk-summary-body"]');
    if (!body || body.getAttribute('data-loaded') === '1') { return; }
    if (!committedPopulationScope(Store.getState())) {
      body.innerHTML = '<p class="empty-state">已儲存的篩選情境尚未套用目前規則，彙總暫不顯示。</p>';
      body.setAttribute('data-loaded', '1');
      return;
    }

    if (FilterStep.viewState.highRiskSummaryData) {
      renderHighRiskSummaryContent(body, FilterStep.viewState.highRiskSummaryData);
      return;
    }

    var scenariosBox = body.querySelector('[data-bind="high-risk-summary-scenarios"]');
    scenariosBox.textContent = '載入中…';

    var requestState = Store.getState();
    var savedRef = requestState.filter.savedScenarios;
    var resultRef = requestState.filterResultRef;
    var projectId = requestState.project ? requestState.project.projectId : null;
    var projectRef = requestState.project, generation = dataGeneration(requestState);
    var acceptResponse = highRiskSummaryResponseGuard.issue(function () {
      var latest = Store.getState();
      return !!latest.project && latest.project.projectId === projectId &&
        latest.project === projectRef && sameGeneration(dataGeneration(latest), generation) &&
        latest.filter.savedScenarios === savedRef && latest.filterResultRef === resultRef;
    });
    Ui.runBackground('載入高風險條件彙總', function () {
      return global.JetApi.queryHighRiskSummaryScenarios({}).then(function (data) {
        if (!acceptResponse()) { return; }
        FilterStep.viewState.highRiskSummaryData = data.scenarios || [];
        fillSmoothly(body, function () { renderHighRiskSummaryContent(body, FilterStep.viewState.highRiskSummaryData); });
      }).catch(function (error) {
        // 舊案件或舊版本的請求失敗時，結果直接作廢，畫面上也不提示。目前的請求失敗時維持未載入狀態，就地說明並附上「重新載入」，收合後再展開也會重新讀取。
        if (!acceptResponse()) { return; }
        scenariosBox.innerHTML = Ui.loadFailureHtml('高風險條件彙總載入失敗。', { 'data-high-risk-summary-retry': true });
        var retry = scenariosBox.querySelector('[data-high-risk-summary-retry]');
        if (retry) { retry.addEventListener('click', function () { ensureHighRiskSummaryContent(container); }); }
        throw error;
      });
    });
  }

  // 傳票符合的條件包含固定傳票欄位與動態 C 欄，每頁最多 200 筆。
  // 彙總直接由共用分頁載入，欄位及命中判定都來自後端。
  function renderHighRiskSummaryVouchers(box, columns) {
    box.innerHTML =
      '<h4 class="rule-card__title">傳票符合的條件</h4>' +
      Ui.pageSearchHtml('依傳票號碼查看') +
      '<div class="preview-table__wrap">' +
        '<table class="preview-table">' +
          '<thead><tr>' + Ui.sortableHeadCellsHtml('query.highRiskSummaryVoucherPage', [
            { key: 'voucherNumber', label: '傳票號碼' }, { key: 'glDate', label: '總帳日期' },
            { key: 'createdBy', label: '傳票建立人員' }, { key: 'voucherTotal', label: '傳票總額' }]) +
            tagColumnHeadHtml(columns) + '</tr></thead>' +
          '<tbody></tbody>' +
        '</table>' +
      '</div>';

    var tbody = box.querySelector('.preview-table tbody');
    var fixedCols = [
      function (r) { return r.voucherNumber; },
      function (r) { return r.glDate; },
      function (r) { return r.createdBy || ''; },
      { cell: function (r) { return Ui.money(r.voucherTotal); },
        className: 'preview-table__amount' }
    ];
    var allCols = fixedCols.concat(tagCellColumns(columns));

    Ui.bindPagedTable(box, {
      autoLoad: true,
      sourceKind: 'filter',
      fetchPage: function (cursor, sort, search) {
        return global.JetApi.queryHighRiskSummaryVoucherPage({ cursor: cursor, pageSize: 200, sort: sort || null, search: search || null });
      },
      appendRows: function (rows) { Ui.appendRowsToTbody(tbody, rows, allCols); },
      clearRows: function () { tbody.innerHTML = ''; },
      table: box.querySelector('.preview-table'),
      search: box.querySelector('[data-page-search]')
    });
  }

  // 已存情境：編輯、複製、取消編輯、重新檢查、條件篩選報告、展開、移除與高風險條件彙總。
  function bindSavedScenarios(container) {
    function editScenario(index, copy) {
      var state = Store.getState(), saved = state.filter.savedScenarios[index];
      if (!saved) { return; }
      var draft = JSON.parse(JSON.stringify(saved));
      draft.__preserveJoins = true;
      var origins = draft.editorOrigins;
      if (origins) {
        draft.__restoredOrigins = true;
        // 編輯來源逐條記卡片代號，重開時把卡片標記放回條件上。後端只接受第 2 版的編輯來源，所以這裡不分版本。
        draft.groups.forEach(function (group, gi) {
          var origin = origins.groups[gi];
          group.conditions.forEach(function (rule, ri) { if (origin.cards[ri]) { rule[COMMON_CARD_KEY] = origin.cards[ri]; } });
        });
      }
      setActiveGroup(draft, draft.groups[0] || null);
      draft.__nameDirty = !(origins && origins.nameIsAutomatic === true);
      draft.__rationaleDirty = !(origins && origins.rationaleIsAutomatic === true);
      if (!copy) { draft.__editingIndex = index; draft.__editingSavedRef = state.filter.savedScenarios; }
      else {
        draft.__nameDirty = true;
        var copyBaseName = draft.name || '篩選情境', copyNumber = 1;
        do { draft.name = copyBaseName + '（副本' + (copyNumber === 1 ? '' : ' ' + copyNumber) + '）'; copyNumber++; }
        while ((Store.getState().filter.savedScenarios || []).some(function (item) { return item.name === draft.name; }));
      }
      // 改去編輯或複製情境時，收起先前按「移除」打開的確認區。
      FilterStep.viewState.workspacePane = 'filter'; FilterStep.viewState.lastSavedName = null; FilterStep.viewState.savedDraftKey = null;
      FilterStep.viewState.pendingRemovalIndex = null;
      FilterStep.selectedRule = null;
      Store.setFilterDraft(draft);
      if (global.JetFocus) { global.JetFocus.defer(function () { return document.querySelector('.filter-workspace [data-builder-title]'); }); }
    }
    container.querySelectorAll('[data-action="edit-scenario"], [data-action="copy-scenario"]').forEach(function (button) {
      button.addEventListener('click', function () {
        var index = Number(button.dataset.index), copy = button.dataset.action === 'copy-scenario';
        var target = Store.getState().filter.savedScenarios[index];
        if (!target) { return; }
        guardDraftReplacement(copy ? 'copy' : 'edit', target.name, function () { editScenario(index, copy); });
      });
    });
    var cancelEdit = container.querySelector('[data-action="cancel-edit-scenario"]');
    if (cancelEdit) { cancelEdit.addEventListener('click', function () {
      FilterStep.viewState.lastSavedName = null; FilterStep.clearDraftDisclosures(); FilterStep.viewState.savedDraftKey = null;
      FilterStep.selectedRule = null;
      announceClearedComposition();
      Store.setFilterDraft({ name: '', rationale: '', groups: [] });
    }); }
    var resaveButton = container.querySelector('[data-action="resave-scenarios"]');
    if (resaveButton) {
      resaveButton.addEventListener('click', function () {
        Ui.run('重新檢查並儲存情境', function () {
          var state = Store.getState();
          if (state.filter.savedScenarios.length === 0) { return Promise.resolve(); }
          var snapshot = filterCommitSnapshot(state);
          // 這裡不送情境清單，由後端從資料庫讀出全部情境，能套用目前規則的就更新。不能套用的情境列在回應的待修正清單裡，整批作業不會因此失敗。
          return global.JetApi.filterScenarioRecheck({
            populationScope: selectedPopulationScope(state)
          }).then(function (data) {
            if (!completeScenarioListChange(snapshot, data)) { return; }
            // 完成句由 Ui.run 接上耗時後記成一則訊息，成功時只留這一則。
            return scenarioRecheckSentence(data);
          });
        }, { completionMessage: function (sentence) { return sentence || ''; } });
      });
    }

    var criteriaBtn = container.querySelector('[data-action="export-criteria-report"]');
    if (criteriaBtn) {
      criteriaBtn.addEventListener('click', function () {
        var state = Store.getState();
        var resultRef = state.filterResultRef;
        var validationResultId = state.results.validate && state.results.validate.resultRef
          ? state.results.validate.resultRef.resultId : null;
        if (!committedPopulationScope(state) || !resultRef || !resultRef.revision ||
            !validationResultId) { return; }
        Ui.run('產生條件篩選報告', function () {
          return global.JetApi.exportCriteriaSelectionReport({
            validationResultId: validationResultId,
            revision: resultRef.revision
          })
            .then(function (data) {
              Store.applyReportExport(data);
              return data;
            });
        }, { completionMessage: function (data) { return data ? '已在案件資料夾產生條件篩選報告。' : ''; } });
      });
    }

    container.querySelectorAll('[data-action="toggle-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        var body = container.querySelector('[data-bind="scenario-body-' + index + '"]');
        if (!body) { return; }

        body.hidden = !body.hidden;
        btn.setAttribute('aria-expanded', String(!body.hidden));
        var article = btn.closest('.saved-scenario');
        if (article) { article.classList.toggle('saved-scenario--open', !body.hidden); }
        FilterStep.viewState.openScenarios[index] = !body.hidden; // bump 重繪後仍保留展開狀態
        if (body.hidden) { return; }

        // 第一次展開時才讀這個情境的命中預覽。有可用的已儲存版本時讀傳票頁的第一頁，沒有時用 filter.preview 即時計算。
        // 快取與還原都由 ensureScenarioPreview 處理。
        ensureScenarioPreview(container, index);
      });
    });

    // 確認區直接在這一步裡重繪，交給 JetMotion 讓確認區有長出來與收起來的動態。
    function redrawStep() {
      if (global.JetMotion) { global.JetMotion.morph(container, function () { render(container, Store.getState()); }); }
      else { render(container, Store.getState()); }
    }

    container.querySelectorAll('[data-action="remove-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        FilterStep.viewState.pendingRemovalIndex = index;
        redrawStep();
        if (global.JetFocus) {
          global.JetFocus.defer(function () {
            return container.querySelector(
              '[data-action="cancel-remove-scenario"][data-index="' + index + '"]');
          });
        }
      });
    });

    container.querySelectorAll('[data-action="cancel-remove-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        FilterStep.viewState.pendingRemovalIndex = null;
        redrawStep();
        restoreScenarioRemovalFocus(container, index);
      });
    });

    container.querySelectorAll('[data-action="confirm-remove-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        var removalSucceeded = false;
        Ui.run('移除篩選情境', function () {
          var removeState = Store.getState();
          var target = removeState.filter.savedScenarios[index];
          if (!target) { return Promise.resolve(); }
          var snapshot = filterCommitSnapshot(removeState);
          // 只送出要移除的那一個情境，其他情境由後端照資料庫原樣保留，也不會重新檢查。
          return global.JetApi.filterScenarioRemove({
            populationScope: selectedPopulationScope(removeState),
            position: index + 1,
            expectedName: target.name
          }).then(function (data) {
            if (!completeScenarioListChange(snapshot, data, index)) { return; }
            Store.addMessage('已移除情境（剩餘 ' + data.savedCount + ' / 10）。', 'info');
            removalSucceeded = true;
          });
        }, {
          onError: function () {
            // 等待回應期間這一步可能已經重畫，按下時的那一塊未必還在畫面上，所以到目前顯示的那一塊裡找確認鈕。
            if (global.JetFocus) {
              global.JetFocus.defer(function () {
                var shown = FilterStep.shownContainer || container;
                return shown.querySelector(
                  '[data-action="confirm-remove-scenario"][data-index="' + index + '"]');
              });
            }
          }
        }).then(function () {
          if (removalSucceeded) { restoreScenarioRemovalFocus(container, index); }
        });
      });
    });

    bindHighRiskSummary(container);
  }

  // 掛到共用的 FilterStep，供其他檔案與測試取用。
  FilterStep.scenarioContentKey = scenarioContentKey;
  FilterStep.savedFeedbackText = savedFeedbackText;
  FilterStep.draftContentKey = draftContentKey;
  FilterStep.draftIsBlank = draftIsBlank;
  FilterStep.editedSavedScenario = editedSavedScenario;
  FilterStep.hasUnsavedScenarioChanges = hasUnsavedScenarioChanges;
  FilterStep.replacementWording = replacementWording;
  FilterStep.guardDraftReplacement = guardDraftReplacement;
  FilterStep.draftMetadataKey = draftMetadataKey;
  FilterStep.belongsToTarget = belongsToTarget;
  FilterStep.saveFailureText = saveFailureText;
  FilterStep.scenarioRecheckSentence = scenarioRecheckSentence;
  FilterStep.filterCommitSnapshot = filterCommitSnapshot;
  FilterStep.acceptsFilterCommit = acceptsFilterCommit;
  FilterStep.completeScenarioListChange = completeScenarioListChange;
  FilterStep.completeScenarioSave = completeScenarioSave;
  FilterStep.scenarioPillsHtml = scenarioPillsHtml;
  FilterStep.savedScenariosHtml = savedScenariosHtml;
  FilterStep.criteriaReportHtml = criteriaReportHtml;
  FilterStep.highRiskSummaryHtml = highRiskSummaryHtml;
  FilterStep.buildTagColumns = buildTagColumns;
  FilterStep.scenarioSummaryTableHtml = scenarioSummaryTableHtml;
  FilterStep.tagColumnHeadHtml = tagColumnHeadHtml;
  FilterStep.tagCellColumns = tagCellColumns;
  FilterStep.renderScenarioHitPreview = renderScenarioHitPreview;
  FilterStep.ensureScenarioPreview = ensureScenarioPreview;
  FilterStep.highRiskSummaryViewButton = highRiskSummaryViewButton;
  FilterStep.showHighRiskSummaryView = showHighRiskSummaryView;
  FilterStep.bindHighRiskSummary = bindHighRiskSummary;
  FilterStep.renderHighRiskSummaryContent = renderHighRiskSummaryContent;
  FilterStep.ensureHighRiskSummaryContent = ensureHighRiskSummaryContent;
  FilterStep.renderHighRiskSummaryVouchers = renderHighRiskSummaryVouchers;
  FilterStep.bindSavedScenarios = bindSavedScenarios;
})(window);
