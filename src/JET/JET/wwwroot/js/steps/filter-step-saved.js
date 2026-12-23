/*
  第五步：進階條件篩選的已儲存情境、高風險條件彙總與條件篩選報告。
  負責已儲存的情境清單的儲存、重新檢查與移除流程，展開後的命中預覽，以及高風險條件彙總與條件篩選報告的匯出。命中與排序都交給後端分頁處理。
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
  var closeScenarioRename = forward('closeScenarioRename');
  var keepScenarioViewsAfterRename = forward('keepScenarioViewsAfterRename');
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
      return '已儲存「' + Ui.esc(FilterStep.viewState.lastSavedName) + '」';
    }
    if (!FilterStep.viewState.savedDraftKey || typeof draft.__editingIndex !== 'number') { return ''; }
    return scenarioContentKey(toWireDraft(draft)) === FilterStep.viewState.savedDraftKey
      ? '已儲存「' + Ui.esc(draft.name) + '」' : '變更尚未儲存';
  }

  // 草稿內容的比較鍵。它和儲存時送出的內容用同一個轉換（toWireDraft），
  // 所以只比較會送到後端的條件、名稱、動機、來源代碼與編輯來源（editorOrigins）。
  // 雙底線開頭的畫面專用鍵本身不會放進比較鍵。轉換時會讀其中幾個鍵來決定送出的內容，
  // 例如 __nameDirty 與 __rationaleDirty 會影響編輯來源裡的 nameIsAutomatic 與 rationaleIsAutomatic。
  // 所以這些鍵改變時，比較鍵也會跟著改變。
  function draftContentKey(draft) {
    return scenarioContentKey(toWireDraft(draft));
  }

  var draftIsBlank = Store.filterDraftIsBlank;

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

  // 判斷有沒有還沒存成情境的內容。剛複製、還沒改過的情境不算有修改，但它也還沒存成情境，
  // 不會納入底稿，離開案件後也不保留，所以另外看草稿是不是有內容卻沒有連到已儲存情境。
  function hasUnsavedConditions() {
    var state = Store.getState();
    return FilterStep.hasUnsavedScenarioChanges() || (!editedSavedScenario(state) && !draftIsBlank(state.filter.draft));
  }

  function replacementWording(kind, name) {
    var verb = kind === 'copy' ? '複製' : '編輯';
    return { effect: verb + '「' + name + '」會捨棄', verb: verb };
  }

  FilterStep.saveDraftForReplacement = null; // bind 時接上目前畫面的儲存動作，回傳 Promise。

  // 目前的情境有修改還沒儲存時，編輯或複製已儲存情境前都會先詢問，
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
        ? wording.effect + '情境「' + edited.name + '」尚未儲存的修改。'
        : wording.effect + '尚未儲存的條件。',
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
    if (!remaining) { return '已重新檢查 ' + data.savedCount + ' 個情境，全部已更新。'; }
    return '已重新檢查情境：' + (data.savedCount - remaining) + ' 個已更新，' + remaining +
      ' 個仍需修改。';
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

  // 比較基準是某個已儲存情境當時的內容。那個情境只改了名稱與動機時，基準裡的名稱、動機與兩個自動產生的標記也換成新的，條件不動。
  function renamedBaselineKey(key, renamed, nameDirty, rationaleDirty) {
    if (!key) { return key; }
    var baseline = JSON.parse(key);
    baseline.name = renamed.name;
    baseline.rationale = renamed.rationale;
    if (baseline.editorOrigins) {
      baseline.editorOrigins.nameIsAutomatic = !nameDirty;
      baseline.editorOrigins.rationaleIsAutomatic = !rationaleDirty;
    }
    return scenarioContentKey(baseline);
  }

  // 只改名稱與動機時，清單照回應換新，其他畫面狀態都保留。正在編輯的就是這個情境時，草稿裡沒有改過的名稱或動機跟著換成新的，
  // 比較基準也一起換，之後按「儲存變更」才不會把舊名稱寫回去。草稿裡已經改過的名稱或動機保留使用者打的內容。
  // 草稿的名稱是自動產生的、而且已經跟著改過的條件變了時，它和存好的名稱不同，但使用者並沒有在草稿裡打過名稱。
  // 這時就地打的名稱照樣帶進草稿並記成手打的，之後不會被自動名稱蓋回去。就地改名後仍是自動名稱時，草稿留著依自己條件算出的名稱。
  function completeScenarioRename(snapshot, data, index, previous) {
    if (!acceptsFilterCommit(snapshot)) { return false; }
    var before = Store.getState().filterResultRef;
    var draft = Store.getState().filter.draft;
    var renamed = data.scenarios[index];
    var patch = null;
    if (draft.__editingSavedRef === snapshot.savedRef && typeof draft.__editingIndex === 'number') {
      patch = { __editingSavedRef: data.scenarios };
      if (draft.__editingIndex === index && renamed) {
        var origins = renamed.editorOrigins;
        var nameDirty = !(origins && origins.nameIsAutomatic === true);
        var rationaleDirty = !(origins && origins.rationaleIsAutomatic === true);
        if (draft.name === previous.name || (!draft.__nameDirty && nameDirty)) { patch.name = renamed.name; patch.__nameDirty = nameDirty; }
        if (draft.rationale === previous.rationale || (!draft.__rationaleDirty && rationaleDirty)) {
          patch.rationale = renamed.rationale; patch.__rationaleDirty = rationaleDirty;
        }
        FilterStep.viewState.savedDraftKey = renamedBaselineKey(FilterStep.viewState.savedDraftKey, renamed, nameDirty, rationaleDirty);
        FilterStep.viewState.cleanDraftKey = renamedBaselineKey(FilterStep.viewState.cleanDraftKey, renamed, nameDirty, rationaleDirty);
      }
    }
    if (renamed && FilterStep.viewState.lastSavedName === previous.name) { FilterStep.viewState.lastSavedName = renamed.name; }
    keepScenarioViewsAfterRename(data.scenarios, data.resultRef, index);
    // 第六步勾選要納入底稿的情境是照版本記的。改名只換版本，情境還是原來那幾個，所以把勾選接到新版本上。
    if (Ui.keepExportScenarioSelection) {
      Ui.keepExportScenarioSelection(before ? before.revision || null : null, data.resultRef ? data.resultRef.revision || null : null);
    }
    Store.applyFilterCommit(data, patch, false);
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
      patch = { __editingIndex: index, __editingSavedRef: data.scenarios };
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

  // 就地改名稱與動機的欄位，和移除的確認區放在同一個位置。標籤與輸入框沿用條件組合下方「情境名稱」「篩選動機說明」的寫法。
  // 欄位的值取自 viewState，重畫後打到一半的內容還在。
  function scenarioRenameHtml(i, scenario) {
    var form = FilterStep.viewState.renameDraft || { name: '', rationale: '' };
    var notice = FilterStep.viewState.renameNotice;
    return '<div class="saved-scenario__rename" data-motion-key="' + Ui.esc('rename-' + scenario.name) + '" role="group" aria-label="修改情境名稱與篩選動機">' +
        '<label class="form__row"><span class="form__label">情境名稱</span>' +
          '<input class="form__input" type="text" data-bind="rename-name-' + i + '" maxlength="' + Ui.FILTER_MAX_SCENARIO_NAME_LENGTH + '" value="' + Ui.esc(form.name) + '"></label>' +
        '<label class="form__row"><span class="form__label">篩選動機說明</span>' +
          '<textarea class="form__input" rows="2" data-bind="rename-rationale-' + i + '">' + Ui.esc(form.rationale) + '</textarea></label>' +
        (notice ? '<p class="form-notice" data-bind="rename-notice-' + i + '" role="alert">' + Ui.esc(notice) + '</p>' : '') +
        '<div class="saved-scenario__confirm-actions">' +
          '<button type="button" class="btn btn--ghost" data-action="cancel-rename-scenario" data-index="' + i + '">取消</button>' +
          '<button type="button" class="btn" data-action="confirm-rename-scenario" data-index="' + i + '">儲存</button>' +
        '</div>' +
      '</div>';
  }

  function savedScenariosHtml(state) {
    var saved = state.filter.savedScenarios;
    var items = saved.length === 0
      ? '<p class="empty-state" data-motion-key="saved-empty">尚未儲存情境</p>'
      : saved.map(function (s, i) {
          // 展開狀態取自 viewState，草稿編輯觸發的 bump 重繪不能把已展開的詳情收回。
          // 內容由 restoreViewState 用快取回填，有快取時不重新讀取。
          var open = !!FilterStep.viewState.openScenarios[i];
          var confirmingRemoval = FilterStep.viewState.pendingRemovalIndex === i;
          var renaming = FilterStep.viewState.renamingIndex === i;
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
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="rename-scenario" data-index="' + i +
                      '"' + (renaming ? ' hidden' : '') + '>改名稱與動機</button>' +
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="copy-scenario" data-index="' + i + '">複製</button>' +
                    '<button type="button" class="jet-menu__item" role="menuitem" tabindex="-1" data-action="remove-scenario" data-index="' + i +
                      '"' + (confirmingRemoval ? ' hidden' : '') + '>移除</button>' +
                  '</div>' +
                '</span>' +
              '</div>' +
              (confirmingRemoval
                ? '<div class="saved-scenario__confirm" data-motion-key="' + Ui.esc('confirm-' + s.name) + '" role="group" aria-label="確認移除篩選情境">' +
                    '<p class="form-notice form-notice--warning">這個情境編輯中的條件也會清空</p>' +
                    '<div class="saved-scenario__confirm-actions">' +
                      '<button type="button" class="btn btn--ghost" data-action="cancel-remove-scenario" ' +
                        'data-index="' + i + '">取消</button>' +
                      '<button type="button" class="btn btn--danger" data-action="confirm-remove-scenario" ' +
                        'data-index="' + i + '">確認移除</button>' +
                    '</div>' +
                  '</div>'
                : '') +
              (renaming ? scenarioRenameHtml(i, s) : '') +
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
        // 有情境無法套用目前規則時，原因、下一步與「重新檢查並儲存情境」只在步驟標題下方說明一次。
        // 這裡和下面的彙總、報告只寫目前狀態，避免同一畫面重複說明。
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
    // 有已儲存的情境，而且曾經產生過報告或上游資料已變更時，按鈕叫「重新產生」，和第六步提示裡指的按鈕名稱一致。
    // 情境都清掉之後沒有可以重新產生的內容，下次儲存情境後產生的也是新的報告。
    var regenerate = state.filter.savedScenarios.length > 0 && (!!report || (state.staleState && state.staleState.filter) ||
      Ui.reportHistory(state, 'criteriaSelectionReport').length > 0);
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
          canExport ? '尚未產生目前版本的報告' :
            state.filterScenarioNeedsReload ? '暫時無法產生報告' :
            state.filter.savedScenarios.length > 0 && !committedScope ? '已儲存的篩選情境尚未套用目前規則，無法產生報告' :
            validationResultId ? '如需報告，請先儲存情境' :
            '尚未完成資料驗證，或尚未儲存篩選情境', { reveal: true, motion: 'criteria' }) +
      '</section>'
    );
  }

  /* ---- 高風險條件彙總：符合條件摘要與傳票符合的條件 ----
     這裡不做業務判斷，只把後端回傳的 matchedPositions 對應成 C 欄的 ✓ 或空白，再組成表格。
     查詢、樞紐、計算與 SQL 都在後端的三個 action（highRiskSummaryScenarios、VoucherPage、RowPage）。 */

  function unavailableSummaryHtml(state) {
    return '<p class="empty-state">' + (state.filterScenarioNeedsReload
      ? '彙總暫不顯示' : '已儲存的篩選情境尚未套用目前規則，彙總暫不顯示') + '</p>';
  }

  // 產生彙總的摺疊外殼，展開時才由 bind() 的 toggle 延遲載入內容。還沒有已儲存情境時不顯示展開按鈕，直接呈現空狀態說明。
  function highRiskSummaryHtml(state) {
    var saved = state.filter.savedScenarios;
    if (saved.length === 0) {
      return (
        '<section class="rule-card">' +
          '<h3 class="rule-card__title">高風險條件彙總</h3>' +
          '<p class="empty-state">尚未儲存任何篩選情境</p>' +
        '</section>'
      );
    }

    if (!committedPopulationScope(state)) {
      return (
        '<section class="rule-card">' +
          '<h3 class="rule-card__title">高風險條件彙總</h3>' +
          unavailableSummaryHtml(state) +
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

  // 情境摘要表列出每個 C 欄的表頭代號、情境名稱、傳票命中數與分錄筆數，表頭代號和工作底稿 step3 工作表的情境代號相同。
  // 分錄筆數用後端的 summaryRowCount，計算方式和條件篩選報告的摘要相同。只用「未預期借貸組合」一個條件時，這個數字是整張傳票的分錄數。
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
  // 表頭文字會把代號和隱藏的名稱黏在一起，所以調整欄寬用的欄名另外寫在 data-column-label，代號和名稱之間空一格。
  // 欄位識別用情境的位置，改情境名稱後這張表仍認得出是同一種表格，調整過的欄寬照樣套用。
  function tagColumnHeadHtml(columns) {
    return columns.map(function (c) {
      return '<th class="preview-table__tag" title="' + Ui.esc(c.name) + '" data-column-key="scenario-' + Ui.esc(String(c.position)) + '"' +
        ' data-column-label="' + Ui.esc(c.label + ' ' + c.name) + '">' +
        Ui.esc(c.label) + '<span class="visually-hidden filter-high-risk-summary-name">' + Ui.esc(c.name) + '</span></th>';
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

  // 已儲存情境展開後的傳票清單。s 帶著符合的傳票數、分錄筆數與 query.filterVoucherPage 的第一頁。
  // 後端一律回傳傳票清單。
  // stillCurrent 是讀回這份結果時用的回應檢查。案件、底層資料、已儲存的情境清單與版本都沒變，也沒有重新讀取過，這份結果才算還在使用。
  // 清單之後的換頁與展開分錄都沿用它，從快取畫回來時不必再提供。
  function renderScenarioHitPreview(previewEl, s, stillCurrent) {
    previewEl.innerHTML = Ui.FilterVouchers.summary(s);
    previewEl.setAttribute('data-loaded', '1');
    Ui.FilterVouchers.mount(previewEl.querySelector('.filter-voucher-host'), s, stillCurrent);
  }

  // 確保展開中的已儲存情境詳情有命中預覽。優先用 viewState 的快取，bump 重繪後不重新讀取。已儲存的定義只在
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
    // binding 記下這份結果屬於哪一份清單與版本。只改另一個情境的名稱時，清單與版本物件會換新，但這份結果仍然有效，
    // 那時由 keepScenarioViewsAfterRename 把這裡換成新的清單與版本。
    var binding = { savedRef: savedRef, resultRef: resultRef };
    var acceptResponse = scenarioResponseGuard(index).issue(function () {
      var latest = Store.getState();
      return !!latest.project && latest.project.projectId === projectId &&
        latest.project === projectRef && sameGeneration(dataGeneration(latest), generation) &&
        latest.filter.savedScenarios === binding.savedRef &&
        latest.filterResultRef === binding.resultRef &&
        (hasSavedVersion || selectedPopulationScope(latest) === populationScope);
    });

    previewEl.textContent = '載入中…';
    Ui.runBackground('預覽已儲存情境', function () {
      // savedScenarios 是後端回傳的情境摘要，還多帶了 populationScope 與 savedUtc 等欄位。這裡用 toWireScenario 轉成送出用的格式，和草稿送出時一致。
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
        // 等待回應期間，如果已儲存的情境清單被替換（例如儲存、移除情境或開啟案件時還原），index 對應的情境已經改變，這筆結果作廢，
        // 也不寫入剛被 syncViewState 重置的快取，以免舊定義的預覽掛到新清單的同一個位置上。
        if (!acceptResponse()) { return; }
        if (hasSavedVersion) { data.scenario.__binding = binding; FilterStep.viewState.scenarioPreviews[index] = data.scenario; }
        fillSmoothly(previewEl, function () { renderScenarioHitPreview(previewEl, data.scenario, acceptResponse); });
      }).catch(function (error) {
        // 舊案件或舊版本的請求失敗時，不能把錯誤混進目前案件的訊息。目前的請求失敗時，留下失敗原因與「重新載入」按鈕，並把錯誤交給共用訊息區。
        if (!acceptResponse()) { return; }
        // 會讓已儲存情境失效的上游修改都會清掉情境，這裡只剩暫時性的讀取失敗，提供重試即可。
        // 讀取被取消或被另一項作業擋下時不算失敗，改用一般提示寫出原因。
        var interruption = Ui.readInterruptionText(error);
        fillSmoothly(previewEl, function () {
          previewEl.innerHTML = interruption
            ? Ui.loadInterruptionHtml(interruption, { 'data-scenario-retry': true })
            : '<p role="status">載入失敗：' + Ui.esc(Ui.errorText(error, '請稍後重試。')) + '</p>' +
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
        '<p class="empty-state">尚無可用情境</p>';
      return;
    }

    body._highRiskSummaryColumns = columns;
    showHighRiskSummaryView(body);
    body.setAttribute('data-loaded', '1');
  }

  // 確保展開中的彙總有內容。優先用 viewState 的摘要快取，因為草稿編輯不影響已儲存情境的命中，重繪後保留快取是安全的。
  // 已儲存的情境清單、結果版本或底層資料改變時，這份快取由 syncViewState 清掉。只改情境名稱與動機時，由 keepScenarioViewsAfterRename 清掉。
  // 沒有快取時才送出 queryHighRiskSummaryScenarios，並把結果寫入快取。
  function ensureHighRiskSummaryContent(container) {
    var body = Ui.findLive(container, '[data-bind="high-risk-summary-body"]');
    if (!body || body.getAttribute('data-loaded') === '1') { return; }
    if (!committedPopulationScope(Store.getState())) {
      body.innerHTML = unavailableSummaryHtml(Store.getState());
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
        // 讀取被取消或被另一項作業擋下時不算失敗，改用一般提示寫出原因。
        if (!acceptResponse()) { return; }
        var interruption = Ui.readInterruptionText(error);
        scenariosBox.innerHTML = interruption
          ? Ui.loadInterruptionHtml(interruption, { 'data-high-risk-summary-retry': true })
          : Ui.loadFailureHtml('高風險條件彙總載入失敗', { 'data-high-risk-summary-retry': true });
        var retry = scenariosBox.querySelector('[data-high-risk-summary-retry]');
        if (retry) { retry.addEventListener('click', function () { ensureHighRiskSummaryContent(container); }); }
        throw error;
      });
    });
  }

  // 傳票符合的條件包含固定傳票欄位與動態 C 欄，每頁最多 200 筆。固定欄寫配對後的名稱，
  // 傳票總額是整張傳票的借方總額，沒有配對後的名稱，所以用固定欄名。
  // 彙總直接由共用分頁載入，欄位及命中判定都來自後端。
  function renderHighRiskSummaryVouchers(box, columns) {
    box.innerHTML =
      '<h4 class="rule-card__title">傳票符合的條件</h4>' +
      Ui.pageSearchHtml('依傳票號碼查看') +
      '<div class="preview-table__wrap">' +
        '<table class="preview-table">' +
          '<thead><tr>' + Ui.sortableHeadCellsHtml('query.highRiskSummaryVoucherPage', [
            { key: 'voucherNumber', label: Ui.glFieldReportName('voucherNumber') }, { key: 'glDate', label: Ui.glFieldReportName('glDate') },
            { key: 'createdBy', label: Ui.glFieldReportName('createdBy') }, { key: 'voucherTotal', label: '傳票總額' }]) +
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

  // 已儲存情境：編輯、改名稱與動機、複製、取消編輯、重新檢查、條件篩選報告、展開、移除與高風險條件彙總。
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
      // 改去編輯或複製情境時，收起先前按「移除」打開的確認區與「改名稱與動機」的欄位。
      FilterStep.viewState.workspacePane = 'filter'; FilterStep.viewState.lastSavedName = null; FilterStep.viewState.savedDraftKey = null;
      FilterStep.viewState.pendingRemovalIndex = null;
      closeScenarioRename();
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

    // 確認區與改名欄位直接在這一步裡重繪，交給 JetMotion 讓它們有長出來與收起來的動態。
    function redrawStep() {
      if (global.JetMotion) { global.JetMotion.morph(container, function () { render(container, Store.getState()); }); }
      else { render(container, Store.getState()); }
    }

    // 「改名稱與動機」在那一列打開兩個欄位，只改這兩項。命中不重算，「篩選與檢視」的草稿也不換掉。
    // 同一時間只開一個就地的問題，所以打開時收起移除的確認區，按「移除」時也收起這裡的欄位。
    function focusRenameName(index) {
      if (!global.JetFocus) { return; }
      global.JetFocus.defer(function () {
        return (FilterStep.shownContainer || container).querySelector('[data-bind="rename-name-' + index + '"]');
      });
    }

    function cancelRename(index) {
      closeScenarioRename();
      redrawStep();
      restoreScenarioRemovalFocus(container, index);
    }

    container.querySelectorAll('[data-action="rename-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        var target = Store.getState().filter.savedScenarios[index];
        if (!target) { return; }
        FilterStep.viewState.pendingRemovalIndex = null;
        FilterStep.viewState.renamingIndex = index;
        FilterStep.viewState.renameDraft = { name: target.name || '', rationale: target.rationale || '' };
        FilterStep.viewState.renameNotice = null;
        redrawStep();
        focusRenameName(index);
      });
    });

    var renamingIndex = FilterStep.viewState.renamingIndex;
    var renameName = renamingIndex === null ? null : container.querySelector('[data-bind="rename-name-' + renamingIndex + '"]');
    var renameRationale = renamingIndex === null ? null : container.querySelector('[data-bind="rename-rationale-' + renamingIndex + '"]');
    if (renameName && renameRationale) {
      [renameName, renameRationale].forEach(function (input) {
        input.addEventListener('input', function () {
          FilterStep.viewState.renameDraft = { name: renameName.value, rationale: renameRationale.value };
        });
        input.addEventListener('keydown', function (event) {
          // 輸入法還在選字時，Esc 是取消選字，不收起欄位。
          if (event.key !== 'Escape' || event.isComposing) { return; }
          event.preventDefault();
          event.stopPropagation();
          cancelRename(renamingIndex);
        });
      });
    }

    container.querySelectorAll('[data-action="cancel-rename-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () { cancelRename(Number(btn.getAttribute('data-index'))); });
    });

    container.querySelectorAll('[data-action="confirm-rename-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        var renamed = false, failureShown = false;
        // 名稱與動機都和存好的一樣時，沒有東西要存，直接收起欄位。名稱留白代表要改回自動名稱，照樣送出。
        var unchangedTarget = Store.getState().filter.savedScenarios[index], unchangedForm = FilterStep.viewState.renameDraft;
        if (unchangedTarget && unchangedForm && FilterStep.viewState.renamingIndex === index &&
            String(unchangedForm.name || '').trim() === unchangedTarget.name &&
            String(unchangedForm.rationale || '').trim() === String(unchangedTarget.rationale || '')) {
          cancelRename(index);
          return;
        }
        Ui.run('修改情境名稱與動機', function () {
          var state = Store.getState();
          var target = state.filter.savedScenarios[index];
          var form = FilterStep.viewState.renameDraft;
          if (!target || !form || FilterStep.viewState.renamingIndex !== index) { return Promise.resolve(null); }
          var snapshot = filterCommitSnapshot(state);
          // 只送出這一個情境的位置、畫面上的名稱，以及新的名稱與動機。名稱留白時由後端依條件補上。
          return global.JetApi.filterScenarioRename({
            populationScope: selectedPopulationScope(state),
            position: index + 1,
            expectedName: target.name,
            name: form.name,
            rationale: form.rationale
          }).then(function (data) {
            if (!completeScenarioRename(snapshot, data, index, target)) { return null; }
            renamed = true;
            return data;
          }).catch(function (error) {
            // 欄位還開著、清單也沒有換掉時，原因寫在欄位下方，欄位與打好的內容都留著，改好可以再按儲存。
            // 等待期間這一步可能已經重畫，按下時的那一塊未必還在畫面上，所以交給整個畫面重畫。
            if (!Ui.isCancelledOrInProgress(error) && acceptsFilterCommit(snapshot) && FilterStep.viewState.renamingIndex === index) {
              FilterStep.viewState.renameNotice = '儲存失敗：' + Ui.errorText(error, '請稍後再試。');
              failureShown = true;
              Store.touch();
            }
            throw error;
          });
        }, {
          inlineError: function () { return failureShown; },
          completionMessage: function (data) { return data ? '已儲存情境名稱與篩選動機。' : ''; },
          onError: function () { focusRenameName(index); }
        }).then(function () {
          if (renamed) { restoreScenarioRemovalFocus(container, index); }
        });
      });
    });

    container.querySelectorAll('[data-action="remove-scenario"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        FilterStep.viewState.pendingRemovalIndex = index;
        closeScenarioRename();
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
  FilterStep.hasUnsavedConditions = hasUnsavedConditions;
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
  FilterStep.renamedBaselineKey = renamedBaselineKey;
  FilterStep.completeScenarioRename = completeScenarioRename;
  FilterStep.scenarioRenameHtml = scenarioRenameHtml;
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
  FilterStep.unavailableSummaryHtml = unavailableSummaryHtml;
  FilterStep.bindSavedScenarios = bindSavedScenarios;
})(window);
