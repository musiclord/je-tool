/*
  第二步：匯入資料（多來源匯入精靈）。
  每個 GL 或 TB 資料集對應一個批次，可由多個檔案或多個工作表組成：
  先用 host.selectFiles 選檔，再用 import.inspectFile 逐檔預覽工作表清單、偵測編碼與分隔符，
  確認後用一個 action 把所有來源在同一個交易裡整批 replace 或 append。
  前端不解析檔案，欄名集合比對、編碼偵測與合併語意都由後端處理。
*/
(function (global) {
  'use strict';

  var Store = global.JetStore;
  var Ui = global.JetUi;

  // 送出的值是後端接受的三種編碼名稱，畫面上則顯示一般常見的寫法。
  var ENCODING_OPTIONS = [
    { value: 'utf-8', label: 'UTF-8' },
    { value: 'big5', label: 'Big5（繁體中文）' },
    { value: 'utf-16', label: 'UTF-16' }
  ];

  function encodingLabel(value) {
    var option = ENCODING_OPTIONS.find(function (item) { return item.value === value; });
    return option ? option.label : value;
  }
  var DELIMITER_OPTIONS = [
    { value: ',', label: '逗號 ,' },
    { value: '\t', label: 'Tab' },
    { value: ';', label: '分號 ;' },
    { value: '|', label: '直線 |' }
  ];

  // 精靈區域狀態：一次只開一個資料集的精靈。
  // pending item = { filePath, fileName, fileType, sheetName, include, encoding, delimiter, headerRow（欄名在第幾列，第 1 列是 null）, columnCount,
  //                  notices（後端提醒文字）, inspectError（檢視失敗原因，有值時這一列不能送出）, inspectErrorCode（失敗的錯誤代碼） }
  var wizard = { kind: null, mode: null, pending: [] };
  var preparerDraft = null;

  // 匯入期間最後一次顯示的進度，依資料集（gl 或 tb）記下：忙碌狀態的重繪會重建精靈，
  // 有值時直接畫成已展開的進度，不會先收起再隨下一個進度事件重新長出來。匯入完成或失敗時清掉。
  var progressShown = {};

  // 更換或加入完成後，讓卡片顯示成功狀態的一次性旗標。{ kind, mode:'replace'|'append' } | null
  var justImported = null;
  var justImportedTimer = null;

  // 匯入時正被 Excel 等程式開著的來源檔，後端另外列出的提醒（openElsewhereWarnings），依匯入項目記下：
  // gl、tb、authorizedPreparer、holiday、makeupDay。畫面把它放在那一項的卡片裡，使用者不必打開訊息面板
  // 就看得到。訊息面板也另記一則當紀錄。同一項再匯入成功時換成這次的提醒，
  // 移除清單或換案件時清掉。它和 justImported 一樣只是這個檔案裡的畫面狀態，不放進 state.js，也不會儲存下來。
  var openElsewhere = {};

  // 任務清單各列就地展開的狀態。它和 wizard、justImported 一樣只是這個檔案裡的畫面狀態，不放進 state.js，也不會儲存下來。
  // key 對應 gl、tb、authorizedPreparer 與 calendar 四列。按動作按鈕切換，展開後在那一列下方嵌入原本卡片的完整畫面。
  var expanded = { gl: false, tb: false, authorizedPreparer: false, calendar: false };

  function resetWizard() {
    preparerDraft = null;
    progressShown = {};
    wizard = { kind: null, mode: null, pending: [] };
  }

  function resetExpanded() {
    expanded = { gl: false, tb: false, authorizedPreparer: false, calendar: false };
  }

  Ui.registerWorkflowReset(resetWizard);

  Ui.registerWorkflowReset(function () {
    justImported = null;
    if (justImportedTimer) { clearTimeout(justImportedTimer); justImportedTimer = null; }
    openElsewhere = {};
    resetExpanded();
  });

  // 來源檔正被其他程式開啟時，後端會在匯入的回應裡附上提醒。成功匯入後，用這次的提醒換掉同一項資料原本的提醒，這次沒有提醒時就清掉舊的。
  function rememberOpenElsewhere(key, data) {
    var warnings = data && Array.isArray(data.openElsewhereWarnings) ? data.openElsewhereWarnings : [];
    if (warnings.length) { openElsewhere[key] = warnings.slice(); } else { delete openElsewhere[key]; }
  }

  // 卡片裡的琥珀色提示，一個檔案一則。動畫用提醒文字本身當識別值，因為後端同一個檔案只回一則。
  // 換成別的檔案時，舊的收起、新的長出來。
  function openElsewhereHtml(key) {
    return (openElsewhere[key] || []).map(function (text) {
      return '<p class="form-notice form-notice--warning" role="status" data-open-elsewhere="' + key + '" ' +
        'data-motion-key="' + Ui.esc('open-elsewhere-' + key + '|' + text) + '">' + Ui.esc(text) + '</p>';
    }).join('');
  }

  /* ---- 畫面繪製 ------------------------------------------------------------- */

  // 匯入步驟頂部的四列任務清單，依序是 GL、TB、授權編製人員清單，以及國定假日與補班日。
  // 每列有狀態符號、名稱（附必要或選用標籤）、一個關鍵數字與一個動作鈕，按動作鈕就在原地展開那一列完整的匯入卡片。
  // 四張卡片的畫面與事件綁定都由各自的函式處理，任務清單只提供入口。
  function render(container, state) {
    if (!state.project) {
      container.innerHTML = Ui.noProjectPanel('匯入資料');
      Ui.bindNoProjectPanel(container);
      return;
    }

    var imp = state.importState;

    container.innerHTML =
      '<div class="panel" data-motion-key="import-panel">' +
        '<h2 class="panel__title">匯入資料</h2>' +
        Ui.downstreamResetNoticeHtml(state, { clearsAccountMapping: true }) +
        '<div class="import-tasklist">' +
          datasetTask('gl', 'GL (總帳明細)', imp.gl) +
          datasetTask('tb', 'TB (試算表)', imp.tb) +
          authorizedPreparerTask(imp.authorizedPreparer) +
          calendarTask(imp.calendar) +
        '</div>' +
        Ui.stepFooterHtml(state) +
      '</div>';

    bindTaskToggles(container);
    bindDatasetCard(container, 'gl', 'PBC-GL');
    bindDatasetCard(container, 'tb', 'PBC-TB');
    bindAuthorizedPreparerCard(container);
    bindCalendarCard(container);
    Ui.bindStepFooter(container);
    Ui.setStepEditing(container, (wizard.kind && expanded[wizard.kind]) ||
      (preparerDraft && expanded.authorizedPreparer) || (expanded.tb && !imp.tb));
  }

  /* ---- 任務清單（把四張卡片收成四列，展開時才嵌入完整的卡片）------------- */

  // 任務列的外框，裡面有狀態符號、名稱（附必要或選用標籤）、一個關鍵數字與一個動作鈕。
  // opts.done 決定狀態符號與名稱的顏色（✓ 代表已備妥，— 代表未匯入）。四列的按鈕是每列都有的同一種動作，所以一律用同一種低調按鈕。
  // 未匯入的授權編製人員清單也不另外標成主要動作，否則會多一圈外框，看起來像漏了樣式，而且它是選用項目。
  // 按鈕寫出這一列要做的事：還沒匯入寫「匯入」，國定假日與補班日還沒設定寫「設定」，已經有資料寫「更改」。
  // 展開（opts.open）時在列下方嵌入 cardHtml，也就是卡片的完整 UI。
  function taskItemHtml(key, opts, cardHtml) {
    var open = opts.open;
    var actionLabel = opts.done ? '更改' : (key === 'calendar' ? '設定' : '匯入');
    var markClass = opts.done ? ' import-task__mark--done' : ' import-task__mark--todo';
    var mark = opts.done ? '✓' : '—';
    var nameClass = opts.done ? '' : ' import-task__name--todo';
    var tag = opts.required
      ? '<span class="import-task__tag import-task__tag--req">必要</span>'
      : '<span class="import-task__tag import-task__tag--opt">選用</span>';

    return (
      '<div class="import-task' + (open ? ' import-task--open' : '') + '">' +
        '<div class="import-task__row">' +
          '<span class="import-task__mark' + markClass + '" aria-hidden="true">' + mark + '</span>' +
          '<span class="import-task__name' + nameClass + '">' + opts.name + tag + '</span>' +
          '<span class="import-task__meta">' + opts.meta + '</span>' +
          '<button type="button" class="import-task__action jet-disclosure" ' +
            'data-task-toggle="' + key + '" aria-label="' + actionLabel + '：' + Ui.esc(opts.name) + '"' + Ui.disclosureAttributes(open) + '>' +
            actionLabel + '</button>' +
        '</div>' +
        (open ? '<div class="import-task__panel" data-motion-key="' + Ui.esc('task-' + key) + '">' + cardHtml + '</div>' : '') +
      '</div>'
    );
  }

  // GL 與 TB 的任務列。關鍵數字一律讀 importState 的 rowCount、columns.length 與 sources.length，
  // 前端不自己計算或推測，Ui.countText 也只負責加千分位。按這一列的按鈕，會在原地展開這個資料集的匯入卡片。
  function datasetTask(kind, name, info) {
    var meta = info
      ? Ui.countText(info.rowCount) + ' 列，' + Ui.countText(info.columns.length) + ' 欄，' +
          Ui.countText((info.sources || []).length || 1) + ' 來源'
      : '未匯入';

    return taskItemHtml(kind, {
      open: expanded[kind],
      done: !!info,
      required: true,
      name: name,
      meta: meta
    }, datasetCard(kind, name, info));
  }

  // 授權編製人員清單列（選用）。列數讀 info.rowCount，前端不計算。
  function authorizedPreparerTask(info) {
    var meta = info
      ? Ui.countText(info.rowCount) + ' 人'
      : '未匯入';

    return taskItemHtml('authorizedPreparer', {
      open: expanded.authorizedPreparer,
      done: !!info,
      required: false,
      name: '授權編製人員清單',
      meta: meta
    }, authorizedPreparerCard(info));
  }

  // 國定假日與補班日這一列（選用）。完成狀態只看後端儲存的標記：成功匯入過（即使是零筆），
  // 或曾經儲存每週休息日設定。數量只用在摘要，不能用來反推流程狀態。
  function calendarTask(calendar) {
    var completed = !!(calendar && (calendar.calendarImported || calendar.nonWorkingDaysConfigured));
    var parts = [];
    if (calendar && calendar.calendarImported) {
      parts.push('國定假日 ' + Ui.countText(calendar.holidayCount || 0) + ' 天');
      parts.push('補班日 ' + Ui.countText(calendar.makeupDayCount || 0) + ' 天');
    }
    var nw = calendar && calendar.nonWorkingDaysConfigured
      ? nonWorkingSummary(calendar.nonWorkingDays)
      : '';
    // 沒動過星期勾選時仍以六、日當週末，所以摘要寫出這個預設值，不寫「尚未設定」。
    if (nw) { parts.push(nw); } else { parts.push('每週休息日 六、日'); }
    var meta = parts.join('，');

    return taskItemHtml('calendar', {
      open: expanded.calendar,
      done: completed,
      required: false,
      name: '國定假日與補班日',
      meta: meta
    }, calendarCard(calendar));
  }

  // 把非工作日的整數陣列轉成中文單字標籤，依週一到週日排列，和 weekdayCheckboxesHtml 用同一份對照。這只是顯示用的轉換。
  // 不是陣列時才當成沒有資料。明確給空陣列代表「整週都是工作日」。
  function nonWorkingSummary(nonWorkingDays) {
    if (!Array.isArray(nonWorkingDays)) { return ''; }
    if (!nonWorkingDays.length) { return '每週休息日 無'; }
    var order = [
      { v: 1, label: '一' }, { v: 2, label: '二' }, { v: 3, label: '三' },
      { v: 4, label: '四' }, { v: 5, label: '五' }, { v: 6, label: '六' }, { v: 0, label: '日' }
    ];
    var labels = order.filter(function (d) {
      return nonWorkingDays.indexOf(d.v) >= 0;
    }).map(function (d) { return d.label; });
    return labels.length ? '每週休息日 ' + labels.join('、') : '';
  }

  // 就地展開或收合：切換那一列的展開旗標並重畫。這只影響畫面，不會呼叫後端，也不改任何資料。
  function bindTaskToggles(container) {
    container.querySelectorAll('[data-task-toggle]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var key = btn.getAttribute('data-task-toggle');
        expanded[key] = !expanded[key];
        Store.touch();
      });
    });
  }

  // 來源檔預覽與匯入後的有效名單分開顯示，識別值的整理與比對只在後端執行。
  function authorizedPreparerCard(info) {
    var body = info
      ? '<p class="import-card__status import-card__status--ok">' + Ui.countText(info.rowCount) + ' 個人員代號或姓名' +
          (info.sourceColumn ? '，採用「' + Ui.esc(info.sourceColumn) + '」欄' : '') + '</p>' +
        openElsewhereHtml('authorizedPreparer')
      : '';
    if (info && info.sourceRowCount != null && info.blankRowCount != null && info.duplicateRowCount != null) {
      body += '<p>原始資料 ' + Ui.countText(info.sourceRowCount) + ' 列，略過空白 ' + Ui.countText(info.blankRowCount) +
        ' 列、重複識別值 ' + Ui.countText(info.duplicateRowCount) + ' 列</p>';
    }
    // 還沒有比對人數時，代表 GL 的傳票建立人員尚未確認配對，這時不顯示比對結果。
    if (info && info.matchedPreparerCount != null) {
      body += '<p>清單中有 ' + Ui.countText(info.matchedPreparerCount) + ' 位出現在 GL 傳票建立人員</p>';
      if (info.matchedPreparerCount === 0) {
        body += '<p class="form-notice form-notice--warning">清單中的人員都不在 GL 的傳票建立人員裡，' +
          '請確認所選欄位是人員代號或姓名。</p>';
      }
    }
    // 有清單時的摘要包成一塊並標上 data-motion-key：移除授權編製人員清單後這一塊整個不畫，JetMotion 會先晃一下再收起。
    // 沒有清單時不畫這個容器，JetMotion 才會把它當成消失的東西。
    if (body) { body = '<div class="authorized-preparer__summary" data-motion-key="preparer-summary">' + body + '</div>'; }
    var draft = preparerDraft;
    var pending = '';
    if (draft) {
      pending = '<div class="pending-preview" data-bind="authorized-preparer-draft" data-motion-key="preparer-draft">' +
        '<p>來源檔：' + Ui.esc(draft.fileName) + '</p>' +
        '<p>選擇與 GL「傳票建立人員」一致的姓名或員工代碼欄</p>' +
        '<label>工作表 <select data-ap-sheet>' + draft.worksheets.map(function (sheet) {
          return '<option value="' + Ui.esc(sheet.name) + '"' + (sheet.name === draft.sheetName ? ' selected' : '') +
            '>' + Ui.esc(sheet.name) + '</option>';
        }).join('') + '</select></label> ' +
        '<label>人員識別欄位 <select data-ap-column><option value="">請選擇欄位</option>' +
        draft.columns.map(function (column) {
          return '<option value="' + Ui.esc(column) + '"' + (column === draft.sourceColumn ? ' selected' : '') +
            '>' + Ui.esc(column) + '</option>';
        }).join('') + '</select></label>' +
        (draft.previewError ? '<p role="alert">來源檔預覽失敗：' + Ui.esc(draft.previewError) + '</p>' :
          previewTableHtml(draft, false)) +
        '<div class="import-card__actions"><button type="button" class="btn" data-action="commit-authorized-preparer"' +
        (draft.sourceColumn ? '' : ' disabled') + '>匯入選定欄位</button>' +
        '<button type="button" class="btn btn--ghost" data-action="retry-authorized-preparer-preview">重讀來源檔預覽</button>' +
        '<button type="button" class="btn btn--ghost" data-action="cancel-authorized-preparer">取消</button></div></div>';
    }
    return '<section class="import-card" data-bind="import-card-authorized-preparer">' +
      '<h3 class="import-card__title">授權編製人員清單</h3>' + body +
      // 這一排有沒有清單都帶同一個 key：兩個鈕同時消失時沒有留下的鄰居可以對齊，要靠這一排找回原本的位置，
      // 才能先晃一下再左右收起。
      '<div class="import-card__actions" data-motion-key="preparer-actions"><button type="button" class="btn btn--ghost" data-action="import-authorized-preparer">' +
      (info ? '重新選擇授權編製人員清單' : '選擇授權編製人員清單') + '</button>' +
      // 只在有清單時出現的兩個鈕各自帶 key，移除後在這一排左右收起，旁邊的鈕跟著平順移動。
      // 打開右側資料預覽的檢視一律寫「資料預覽」，字後面接面板圖示。
      (info ? '<button type="button" class="jet-view jet-view--preview" data-action="preview-authorized-preparer" ' +
          'aria-label="資料預覽：授權編製人員清單" data-motion-key="preparer-preview-action" data-motion="inline">資料預覽</button>' +
        '<button type="button" class="btn btn--ghost" data-action="clear-authorized-preparer" ' +
          'data-motion-key="preparer-clear-action" data-motion="inline">移除授權編製人員清單</button>' : '') +
      '</div>' + pending + '</section>';
  }

  // 讀取來源檔的前 10 列。被取消或另一項作業還在進行時不算讀檔失敗，畫面回到讀取前的樣子：
  // 重讀同一份草稿時，留著原本的預覽或失敗原因。剛選檔或換工作表時，呼叫端用 returnTo 指定要回到哪一份草稿，原本沒有草稿時是 null。
  function readPreparerPreview(draft, returnTo) {
    var earlier = { previewData: draft.previewData, previewError: draft.previewError };
    draft.previewData = null;
    draft.previewError = null;
    return global.JetApi.importPreviewFile({ filePath: draft.filePath, sheetName: draft.sheetName }).then(function (data) {
      if (preparerDraft !== draft) { return; }
      draft.previewData = data;
      Store.touch();
    }, function (error) {
      if (preparerDraft === draft) {
        if (!Ui.isCancelledOrInProgress(error)) {
          draft.previewError = Ui.errorText(error);
        } else if (returnTo !== undefined) {
          preparerDraft = returnTo;
        } else {
          draft.previewData = earlier.previewData;
          draft.previewError = earlier.previewError;
        }
        Store.touch();
      }
      throw error;
    });
  }

  function bindAuthorizedPreparerCard(container) {
    function bind(action, handler) {
      var button = container.querySelector('[data-action="' + action + '"]');
      if (button) { button.addEventListener('click', handler); }
    }
    bind('preview-authorized-preparer', function () { Ui.openDataPreview('authorizedPreparer'); });
    bind('cancel-authorized-preparer', function () { preparerDraft = null; Store.touch(); });
    bind('clear-authorized-preparer', function () {
      Ui.run('移除授權編製人員清單', function () {
        // 真的開始移除時，先告訴 JetMotion 要拿掉的是摘要與兩個只屬於清單的按鈕。等 JetApi 回應後的那次重畫，它們會先晃一下再收起。
        if (global.JetMotion && typeof global.JetMotion.removing === 'function') {
          global.JetMotion.removing({ keys: ['preparer-summary', 'preparer-preview-action', 'preparer-clear-action'], wait: 15000 });
        }
        // 移除的是已匯入的清單。使用者可能已經選好接著要匯入的新檔案，所以 preparerDraft 留著。
        return global.JetApi.importAuthorizedPreparerClear({}).then(function (result) {
          delete openElsewhere.authorizedPreparer;
          Store.setAuthorizedPreparerState(null);
          Store.applyMutationEffects(result);
          Store.addMessage('已移除授權編製人員清單。', 'info');
          return result;
        });
      });
    });
    bind('retry-authorized-preparer-preview', function () {
      if (preparerDraft) { Ui.run('讀取授權編製人員清單來源檔預覽', function () { return readPreparerPreview(preparerDraft); }); }
    });
    bind('commit-authorized-preparer', function () {
      var draft = preparerDraft;
      if (!draft || !draft.sourceColumn) { return; }
      Ui.run('匯入授權編製人員清單', function () {
        return global.JetApi.importAuthorizedPreparerFromFile({ filePath: draft.filePath, fileName: draft.fileName,
          sheetName: draft.sheetName, sourceColumn: draft.sourceColumn }).then(function (data) {
          if (preparerDraft === draft) { preparerDraft = null; }
          // 來源檔正被 Excel 開著時照樣匯入最後一次存檔的內容，提醒放在清單的匯入結果旁，訊息面板另記一則。
          rememberOpenElsewhere('authorizedPreparer', data);
          Store.setAuthorizedPreparerState(data);
          Store.applyMutationEffects(data);
          (data.warnings || []).forEach(function (warning) { Store.addMessage(warning, 'warn'); });
          return data;
        });
      }, { completionMessage: function (data) {
        // 完成訊息由 Ui.run 接上耗時後記一則，所以成功時只留一則。
        return data ? '授權編製人員清單匯入完成：' + Ui.countText(data.rowCount) + ' 個有效人員代號或姓名。' : '';
      } });
    });
    bind('import-authorized-preparer', function () {
      var projectId = Store.getState().project.projectId;
      Ui.run('選擇授權編製人員清單', function () {
        return global.JetApi.hostSelectFile({ title: '選擇授權編製人員清單', extensions: ['.xlsx'] }).then(function (file) {
          if (!file.filePath) { return; }
          return global.JetApi.importInspectFile({ filePath: file.filePath }).then(function (data) {
            if (!Store.getState().project || Store.getState().project.projectId !== projectId) { return; }
            var sheets = (data.worksheets || []).filter(function (sheet) { return sheet.columns.length > 0; });
            if (!sheets.length) { throw new Error('來源檔沒有可讀取的欄位，請確認工作表含有標頭。'); }
            var draft = { filePath: file.filePath, fileName: file.fileName, worksheets: sheets,
              sheetName: sheets[0].name, columns: sheets[0].columns, sourceColumn: '', previewData: null };
            var earlierDraft = preparerDraft || null;
            preparerDraft = draft;
            Store.touch();
            return readPreparerPreview(draft, earlierDraft);
          });
        });
      });
    });
    var column = container.querySelector('[data-ap-column]');
    if (column) { column.addEventListener('change', function () {
      preparerDraft.sourceColumn = column.value;
      var commit = container.querySelector('[data-action="commit-authorized-preparer"]');
      if (commit) { commit.disabled = !column.value; }
    }); }
    var sheet = container.querySelector('[data-ap-sheet]');
    if (sheet) { sheet.addEventListener('change', function () {
      var previous = preparerDraft;
      var selected = previous.worksheets.find(function (item) { return item.name === sheet.value; });
      var draft = Object.assign({}, previous, { sheetName: selected.name, columns: selected.columns,
        sourceColumn: '', previewData: null, previewError: null });
      // 真的開始讀新工作表時才換成新的草稿。另一項作業還在進行時，下拉選單改回原本的工作表，草稿與預覽照舊。
      Ui.run('讀取授權編製人員清單來源檔預覽', function () {
        preparerDraft = draft;
        Store.touch();
        return readPreparerPreview(draft, previous);
      }, { onBlocked: function () { sheet.value = previous.sheetName; } });
    }); }
  }

  // 國定假日與補班日：上傳國定假日與補班日的 .xlsx，並設定每週休息日，用來判斷週末。前端不做判斷，以後端為準。
  // 天數與每週休息日已寫在上方任務列的摘要，卡片內不再重寫。
  function calendarCard(calendar) {
    return (
      '<section class="import-card import-card--calendar" data-bind="import-card-calendar">' +
        '<h3 class="import-card__title">國定假日與補班日</h3>' +
        // 開著檔案的提醒只在日曆已匯入時才畫。畫面上沒有會清掉日曆的操作，這裡和科目配對托盤用同一個原則。
        (calendar && calendar.calendarImported ? openElsewhereHtml('holiday') + openElsewhereHtml('makeupDay') : '') +
        '<p class="calendar-nonworking__hint">國定假日清單讀 Date_of_Holiday 欄，補班日清單讀 Date_of_MakeUpday 欄，日期格式 2026-12-31，欄名放在第 2 列</p>' +
        '<div class="import-card__actions">' +
          '<button type="button" class="btn btn--ghost" data-action="import-holiday">上傳國定假日清單</button>' +
          '<button type="button" class="btn btn--ghost" data-action="import-makeup">上傳補班日清單</button>' +
        '</div>' +
        '<div class="calendar-nonworking">' +
          '<span class="calendar-nonworking__label">每週休息日</span>' +
          '<div class="calendar-nonworking__days" data-bind="nonworking-days">' +
            weekdayCheckboxesHtml(calendar && calendar.nonWorkingDays) +
          '</div>' +
        '</div>' +
      '</section>'
    );
  }

  // 一週七天的非工作日勾選。值用 .NET DayOfWeek 的數字（週日是 0，週六是 6），畫面依週一到週日排列。
  function weekdayCheckboxesHtml(nonWorkingDays) {
    var set = nonWorkingDays || [0, 6];
    var days = [
      { v: 1, label: '一' }, { v: 2, label: '二' }, { v: 3, label: '三' },
      { v: 4, label: '四' }, { v: 5, label: '五' }, { v: 6, label: '六' }, { v: 0, label: '日' }
    ];
    return days.map(function (d) {
      var checked = set.indexOf(d.v) >= 0 ? ' checked' : '';
      return '<label class="weekday-toggle">' +
        '<input type="checkbox" data-weekday="' + d.v + '"' + checked + '>' +
        '<span>' + d.label + '</span></label>';
    }).join('');
  }

  function sameNonWorkingDays(left, right) {
    var normalize = function (value) {
      var source = Array.isArray(value) ? value : [0, 6];
      return source.map(Number).filter(function (day, index, all) {
        return Number.isInteger(day) && day >= 0 && day <= 6 && all.indexOf(day) === index;
      }).sort(function (a, b) { return a - b; });
    };
    return JSON.stringify(normalize(left)) === JSON.stringify(normalize(right));
  }

  function bindCalendarCard(container) {
    var holidayBtn = container.querySelector('[data-action="import-holiday"]');
    if (holidayBtn) {
      holidayBtn.addEventListener('click', function () {
        Ui.run('上傳國定假日清單', function () {
          return global.JetApi.hostSelectFile({
            title: '選擇國定假日清單（Date_of_Holiday、Holiday_Name、IS_Holiday）',
            extensions: ['.xlsx']
          }).then(function (file) {
            if (!file.filePath) { return; }
            return global.JetApi.importHolidayFromFile({
              filePath: file.filePath,
              fileName: file.fileName
            }).then(function (data) {
              // 來源檔正被 Excel 開著時照樣匯入最後一次存檔的內容，提醒放在卡片標題下，訊息面板另記一則。
              rememberOpenElsewhere('holiday', data);
              var existing = Store.getState().importState.calendar || {};
              Store.setCalendarState({
                holidayCount: data.count,
                makeupDayCount: existing.makeupDayCount || 0,
                calendarImported: true,
                nonWorkingDays: existing.nonWorkingDays,
                nonWorkingDaysConfigured: !!existing.nonWorkingDaysConfigured
              });
              Store.applyMutationEffects(data);
              // 後端回的提醒逐則記進訊息面板，例如來源檔正被 Excel 開著，或有公式、卻沒有存計算結果的儲存格。
              (data.warnings || []).forEach(function (warning) { Store.addMessage(warning, 'warn'); });
              return data;
            });
          });
        }, {
          // 完成訊息由 Ui.run 接上耗時後記一則，所以成功時只留一則。沒有選檔時不記。
          completionMessage: function (data) { return data ? '國定假日清單上傳完成：' + Ui.countText(data.count) + ' 天。' : ''; }
        });
      });
    }

    var makeupBtn = container.querySelector('[data-action="import-makeup"]');
    if (makeupBtn) {
      makeupBtn.addEventListener('click', function () {
        Ui.run('上傳補班日清單', function () {
          return global.JetApi.hostSelectFile({
            title: '選擇補班日清單（Date_of_MakeUpday、MakeUpDay_Desc）',
            extensions: ['.xlsx']
          }).then(function (file) {
            if (!file.filePath) { return; }
            return global.JetApi.importMakeupDayFromFile({
              filePath: file.filePath,
              fileName: file.fileName
            }).then(function (data) {
              // 和國定假日清單一樣，開著檔案的提醒放在卡片標題下。
              rememberOpenElsewhere('makeupDay', data);
              var existing = Store.getState().importState.calendar || {};
              Store.setCalendarState({
                holidayCount: existing.holidayCount || 0,
                makeupDayCount: data.count,
                calendarImported: true,
                nonWorkingDays: existing.nonWorkingDays,
                nonWorkingDaysConfigured: !!existing.nonWorkingDaysConfigured
              });
              Store.applyMutationEffects(data);
              // 後端回的提醒逐則記進訊息面板，例如來源檔正被 Excel 開著，或有公式、卻沒有存計算結果的儲存格。
              (data.warnings || []).forEach(function (warning) { Store.addMessage(warning, 'warn'); });
              return data;
            });
          });
        }, {
          completionMessage: function (data) { return data ? '補班日清單上傳完成：' + Ui.countText(data.count) + ' 天。' : ''; }
        });
      });
    }

    // 非工作日（週幾）的勾選：任何一格變更時，收集所有勾選的 DayOfWeek 數字送到後端，回傳後更新狀態。
    // 這次勾選沒有存進去時（另一項作業還在進行、被取消或失敗），把這一格改回去，畫面上的勾選才和已存的設定一致。
    container.querySelectorAll('[data-bind="nonworking-days"] input[data-weekday]').forEach(function (cb) {
      cb.addEventListener('change', function () {
        var days = [];
        container.querySelectorAll('[data-bind="nonworking-days"] input[data-weekday]').forEach(function (b) {
          if (b.checked) { days.push(Number(b.getAttribute('data-weekday'))); }
        });
        var undoTick = function () { cb.checked = !cb.checked; };
        Ui.run('設定每週休息日', function () {
          return global.JetApi.calendarSetNonWorkingDays({ days: days }).then(function (data) {
            var existing = Store.getState().importState.calendar || {};
            var changed = !sameNonWorkingDays(existing.nonWorkingDays, data.nonWorkingDays);
            if (changed) {
              Store.setCalendarState({
                holidayCount: existing.holidayCount || 0,
                makeupDayCount: existing.makeupDayCount || 0,
                calendarImported: !!existing.calendarImported,
                nonWorkingDays: data.nonWorkingDays,
                nonWorkingDaysConfigured: true
              });
            }
            // 沒有變更時不記。
            if (changed) { Store.addMessage('已更新每週休息日設定。', 'info'); }
            Store.applyMutationEffects(data);
          });
        }, { onBlocked: undoTick, onError: undoTick });
      });
    });
  }

  // 卡片的三種狀態互斥：工作區啟動時不顯示摘要與入口按鈕，避免三個按鈕同時出現。
  // 卡片內容包在一層有識別的外框裡：摘要、空白與匯入工作區互換時，JetMotion 讓舊的收起、新的長出來，卡片高度平順改變。
  function datasetCard(kind, title, info) {
    var body;
    var face = wizard.kind === kind ? 'wizard' : (info ? 'summary' : 'empty');
    if (wizard.kind === kind) {
      body = wizardWorkspaceHtml(kind, info);
    } else if (info) {
      body = summaryFaceHtml(kind, info);
    } else {
      body = emptyFaceHtml(kind);
    }

    return (
      '<section class="import-card" data-bind="import-card-' + kind + '">' +
        '<h3 class="import-card__title">' + title + '</h3>' +
        '<div class="import-card__face" data-motion-key="' + Ui.esc(kind + '-' + face) + '">' + body + '</div>' +
      '</section>'
    );
  }

  function summaryFaceHtml(kind, info) {
    var justBadge = '';
    if (justImported && justImported.kind === kind) {
      var label = justImported.mode === 'append' ? '剛剛加入新檔' : (justImported.first ? '剛剛匯入' : '剛剛重新匯入');
      justBadge = '<p class="import-card__just" data-bind="just-imported-' + kind + '" data-motion-key="' + Ui.esc('just-' + kind) + '">' +
        '<span class="import-card__just-mark" aria-hidden="true">✓</span> ' + label + '</p>';
    }

    // 列數、欄數與來源數已寫在上方任務列的摘要，卡片內不再重寫。
    return (
      justBadge +
      openElsewhereHtml(kind) +
      sourceListHtml(info.sources || []) +
      '<div class="import-card__actions">' +
        '<button type="button" class="btn btn--ghost" data-action="wizard-append-' + kind + '">加入</button>' +
        '<button type="button" class="btn btn--ghost" data-action="wizard-replace-' + kind + '">更換</button>' +
      '</div>'
    );
  }

  // TB 和 GL 走同一條多檔路徑。這裡、下方建立與按「加入」時的說明，GL 與 TB 用同一套句子。
  function emptyFaceHtml(kind) {
    return (
      '<p class="import-card__status">可合併欄位相同的檔案、工作表或資料表</p>' +
      '<div class="import-card__actions">' +
        '<button type="button" class="btn" data-action="wizard-replace-' + kind + '">選擇來源檔</button>' +
      '</div>'
    );
  }

  function sourceListHtml(sources) {
    if (!sources.length) { return ''; }

    var rows = sources.map(function (s) {
      var name = Ui.esc(s.fileName) + (s.sheetName ? '<span class="source-list__sheet">' +
        Ui.esc(s.sheetName) + '</span>' : '');
      var detail = [];
      if (s.encoding) { detail.push('編碼 ' + Ui.esc(encodingLabel(s.encoding))); }
      if (s.delimiter) { detail.push('分隔符 ' + Ui.esc(s.delimiter === '\t' ? 'Tab' : s.delimiter)); }
      // 使用者指定過欄名在第幾列時，來源清單一直看得到這個選擇，沒指定時（第 1 列）不寫。
      if (s.headerRow) { detail.push('欄名在第 ' + Number(s.headerRow) + ' 列'); }

      return (
        '<tr>' +
          '<td class="source-list__no">' + s.sourceNo + '</td>' +
          '<td>' + name + (detail.length ? '<span class="source-list__detail">' + detail.join('，') + '</span>' : '') + '</td>' +
          '<td class="source-list__rows">' + Ui.countText(s.rowCount) + '</td>' +
          '<td class="source-list__time">' + new Date(s.importedUtc).toLocaleString('zh-Hant', { hour12: false }) + '</td>' +
        '</tr>'
      );
    }).join('');

    return (
      '<table class="source-list">' +
        '<thead><tr><th>#</th><th>來源</th><th class="source-list__rows">列數</th><th>匯入時間</th></tr></thead>' +
        '<tbody>' + rows + '</tbody>' +
      '</table>'
    );
  }

  // 模式橫幅：說清楚這次要做什麼和後果（append、會蓋掉現有資料的 replace，或第一次建立）。
  // 取代時用「需要注意」的琥珀色提示，它說明後果，但不擋住操作。
  // 匯入進行中改顯示中性的「匯入中」。使用者已經按下「開始匯入」，「即將取代」的預警已經過時。
  // 大檔匯入可能要數十秒，期間繼續掛著蓋掉資料的警告，會讓人以為完成後還有警告。
  function wizardBannerHtml(info) {
    if (wizard.importing) {
      return '<p class="wizard-pane__hint">匯入中…</p>';
    }
    if (wizard.mode === 'append') {
      return '<p class="wizard-pane__hint">加入：新檔資料附加到現有 ' +
        Ui.countText(info.rowCount) + ' 列，欄位名稱需一致</p>';
    }
    if (info) {
      return '<p class="form-notice form-notice--warning">匯入後，現有 ' +
        Ui.countText(info.rowCount) + ' 列會換成新檔</p>';
    }
    return '<p class="wizard-pane__hint">建立 ' + (wizard.kind === 'tb' ? 'TB' : 'GL') +
      '：可選擇一或多個檔案，且支援 Excel、CSV 及 Access</p>';
  }

  function wizardWorkspaceHtml(kind, info) {
    var hasFiles = wizard.pending.length > 0;
    var includedCount = wizard.pending.filter(function (i) { return i.include && !i.inspectError; }).length;
    var pickLabel = hasFiles ? '再加入檔案' : '選擇來源檔（可多選）';

    // 匯入進行中只保留橫幅與進度，收起所有動作按鈕，因為匯入途中不能改選來源或取消。
    var actions = wizard.importing ? '' : (
      '<div class="import-card__actions">' +
        '<button type="button" class="btn' + (hasFiles ? ' btn--ghost' : '') +
          '" data-action="wizard-pick">' + pickLabel + '</button>' +
        (hasFiles
          ? '<button type="button" class="btn" data-action="wizard-confirm"' +
              (includedCount === 0 ? ' disabled' : '') +
              '>開始匯入（' + Ui.countText(includedCount) + ' 個來源）</button>'
          : '') +
        '<button type="button" class="btn btn--ghost" data-action="wizard-cancel">取消</button>' +
      '</div>'
    );

    return (
      '<div class="wizard-pane">' +
        wizardBannerHtml(info) +
        (hasFiles ? pendingListHtml() : '') +
        wizardProgressHtml(kind) +
        actions +
      '</div>'
    );
  }

  // 進度區原地展開與收起（data-collapsible）。
  // 匯入中已有進度時照最後一次的內容畫成展開，重繪不重播展開動畫。
  function wizardProgressHtml(kind) {
    var shown = progressShown[kind];
    return '<div class="wizard-progress" data-bind="wizard-progress" data-collapsible' + (shown ? '' : ' hidden') + '>' +
      '<p class="wizard-progress__label" data-bind="wizard-progress-label">' + (shown ? Ui.esc(shown.label) : '') + '</p>' +
      '<div class="wizard-progress__track"><div class="wizard-progress__fill' +
        (shown && shown.indeterminate ? ' wizard-progress__fill--indeterminate' : '') + '" data-bind="wizard-progress-fill"' +
        (shown ? ' style="width: ' + shown.width + '"' : '') + '></div></div>' +
    '</div>';
  }

  // 每個來源一列。檢視失敗的來源留在清單上並寫出原因：文字檔可在這一列改選編碼或分隔符重試，其他格式按「重新檢視」。
  // 失敗的來源不能勾選送出。後端附帶的提醒（例如只讀到一欄、可能是報表格式）另起一行顯示，不擋住匯入。
  // 欄名列之後沒有內容或來源是空的（empty_workbook）時，後端的原因已經寫出該改哪一格，換編碼也讀不出內容，所以不再接重試的提示。
  function pendingListHtml() {
    var rows = wizard.pending.map(function (item, index) {
      var name = Ui.esc(item.fileName) + (item.sheetName
        ? '<span class="source-list__sheet">' + Ui.esc(item.sheetName) + '</span>' : '');
      var failed = !!item.inspectError;

      return (
        '<li class="pending-row' + (failed ? ' pending-row--error' : '') + '" data-motion-key="' + Ui.esc('pending-' + pendingMotionKey(item)) + '">' +
          '<div class="pending-row__head">' +
            '<label class="pending-row__main">' +
              '<input type="checkbox" data-pending-bind="include" data-index="' + index + '"' +
                (item.include && !failed ? ' checked' : '') + (failed ? ' disabled' : '') + '>' +
              '<span>' + name + '</span>' +
            '</label>' +
            pendingDetailHtml(item, index) +
            (failed
              ? '<button type="button" class="btn btn--ghost btn--tiny" data-action="pending-retry" ' +
                  'data-index="' + index + '">重新檢視</button>'
              // 就地展開的檢視是淡底小標籤，箭頭在字前面，和打開右側資料預覽的「資料預覽」是不同的按鈕。
              : '<button type="button" class="jet-view jet-view--expand pending-row__preview" data-action="pending-preview" ' +
                  'data-index="' + index + '"' + Ui.disclosureAttributes(item.previewOpen) + '>預覽</button>') +
            '<button type="button" class="btn btn--ghost btn--tiny" data-action="pending-remove" ' +
              // 螢幕報讀時念出是哪一個來源，每一列才分得出來。
              'data-index="' + index + '" aria-label="' + Ui.esc('移除來源 ' + item.fileName + (item.sheetName ? ' ' + item.sheetName : '')) +
              '">移除</button>' +
          '</div>' +
          // 讀不出的來源分兩行：標題一行，原因與可以怎麼重試放下一行。
          (failed
            ? '<p class="pending-row__error" role="alert" data-motion-key="' + Ui.esc('pending-error-' + pendingMotionKey(item)) + '">' +
                '<span class="pending-row__error-title">讀不出檔案</span>' +
                '<span class="pending-row__error-reason">' + Ui.esc(pendingErrorReason(item)) +
                Ui.esc(retryHintAfter(item.inspectError,
                  item.inspectErrorCode === 'empty_workbook' ? ''
                    : item.fileType === 'csv' ? '可改選編碼或分隔符重試'
                    : (keepsHeaderRowOnError(item) ? '可改「欄名在第幾列」重試' : ''))) + '</span></p>'
            : '') +
          // 失敗原因與提醒帶著來源自己的 key，重試成功或改選設定後原地長出、收起。
          // 提醒用文字本身區分，同一段文字重複時再加上第幾次，不用位置區分，所以前面的提醒消失時，後面的不會被當成換掉。
          (item.notices || []).map(function (notice, noticeIndex, notices) {
            var repeat = notices.slice(0, noticeIndex).filter(function (other) { return other === notice; }).length;
            return '<p class="pending-row__notice" data-motion-key="' +
              Ui.esc('pending-notice-' + pendingMotionKey(item) + '|' + notice + (repeat ? '|' + repeat : '')) + '">' +
              Ui.esc(notice) + '</p>';
          }).join('') +
          (item.previewOpen && !failed ? previewTableHtml(item, true) : '') +
        '</li>'
      );
    }).join('');

    return '<ul class="wizard-pane__list" data-motion-list="pending">' + rows + '</ul>';
  }

  function pendingDetailHtml(item, index) {
    if (item.fileType === 'csv') {
      var encodingOptions = '<option value=""' + (item.encoding ? '' : ' selected') + '>自動偵測</option>' +
        ENCODING_OPTIONS.map(function (enc) {
          return '<option value="' + enc.value + '"' + (item.encoding === enc.value ? ' selected' : '') + '>' + Ui.esc(enc.label) + '</option>';
        }).join('');

      var delimiterOptions = '<option value=""' + (item.delimiter ? '' : ' selected') + '>自動</option>' +
        DELIMITER_OPTIONS.map(function (d) {
          return '<option value="' + (d.value === '\t' ? '&#9;' : d.value) + '"' +
            (item.delimiter === d.value ? ' selected' : '') + '>' + d.label + '</option>';
        }).join('');

      return (
        '<span class="pending-row__detail">' +
          '<label>編碼 <select data-pending-bind="encoding" data-index="' + index + '">' +
            encodingOptions + '</select></label>' +
          '<label>分隔符 <select data-pending-bind="delimiter" data-index="' + index + '">' +
            delimiterOptions + '</select></label>' +
          headerRowControlHtml(item, index) +
        '</span>'
      );
    }

    if (item.inspectError) {
      return keepsHeaderRowOnError(item) ? '<span class="pending-row__detail">' + headerRowControlHtml(item, index) + '</span>' : '';
    }
    var estimate = item.rowCountEstimate != null
      ? '，約 ' + Ui.countText(item.rowCountEstimate) + ' 列' : '';
    return '<span class="pending-row__detail">' + Ui.countText(item.columnCount) + ' 欄' + estimate + headerRowControlHtml(item, index) + '</span>';
  }

  // 欄名在第幾列開放給 GL 與 TB 的一般匯入。來源檔前面有標題列時，
  // 使用者在這一格填欄名所在的列。Excel 與文字檔都有這一格。Access 資料表的欄名來自資料表本身，所以 Access 沒有這一格。
  // 改了就重新讀前 10 列，欄數、提醒與預覽跟著更新。它只處理表頭，表尾的合計列仍要在 Excel 刪掉。
  // 上限是 Excel 一張工作表的列數，超過的值不送出。
  var MAX_HEADER_ROW = 1048576;

  function headerRowControlHtml(item, index) {
    if (item.fileType === 'access') { return ''; }
    return '<label class="pending-row__header-row">欄名在第 ' +
      '<input class="form__input form__input--tiny" type="number" inputmode="numeric" min="1" max="' + MAX_HEADER_ROW + '" step="1" ' +
        'data-pending-bind="headerRow" data-index="' + index + '" value="' + (item.headerRow || 1) + '">' +
      ' 列</label>';
  }

  // 工作表先前檢視成功過（有 sheetName），這次是改了欄名列或重新讀取才失敗時，那一格照樣留在這一列，改小之後自動重新讀取。
  // 從來沒有檢視成功的來源沒有工作表可選，維持只顯示「重新檢視」。
  function keepsHeaderRowOnError(item) {
    return item.fileType !== 'csv' && item.fileType !== 'access' && !!item.sheetName;
  }

  // 文字檔讀不到任何內容時，原因指向畫面上「欄名在第幾列」那一格。後端不知道畫面有沒有這一格，所以由這裡寫。
  function pendingErrorReason(item) {
    return item.inspectErrorCode === 'empty_workbook' && item.fileType === 'csv' && (item.headerRow || 1) === 1
      ? '檔案「' + item.fileName + '」找不到欄名，請確認「欄名在第幾列」'
      : item.inspectError;
  }

  // 重試提示接在失敗原因後面。原因以中文句號結尾時直接接上，其他原因中間隔一個空格。
  function retryHintAfter(reason, hint) {
    if (!hint) return '';
    return /。$/.test(String(reason || '')) ? hint : ' ' + hint;
  }

  // 給 JetMotion 用的識別值：同一個來源（不分大小寫的檔案路徑加上工作表）在每次重畫之間都算同一列。
  function pendingMotionKey(item) {
    return String(item.filePath || item.fileName || '').toLowerCase() + '|' + (item.sheetName || '');
  }

  // 逐一預覽來源：顯示表頭與前 10 列的原貌（import.previewFile）。讀取的列數有上限，不會載入整份來源的資料。
  // headerRowAdjustable 為真表示是 GL 與 TB 的來源列，有「欄名在第幾列」這一格，欄名不在第一列時改那一格。
  // 授權編製人員清單沒有這一格，所以仍請使用者先在 Excel 刪掉標題列。Access 資料表的欄名來自資料表本身，所以提示不提標題列。
  function previewTableHtml(item, headerRowAdjustable) {
    var motion = ' data-motion-key="' + Ui.esc('pending-preview-' + pendingMotionKey(item)) + '"';
    if (!item.previewData) {
      return '<div class="pending-preview"' + motion + '><p class="pending-preview__hint">載入預覽中…</p></div>';
    }

    var data = item.previewData;
    var head = '<tr>' + data.columns.map(function (c) {
      return '<th>' + Ui.esc(c) + '</th>';
    }).join('') + '</tr>';

    var body = data.sampleRows.map(function (row) {
      return '<tr>' + row.map(function (cell) {
        return cell === null ? '<td class="is-null">—</td>' : '<td>' + Ui.esc(cell) + '</td>';
      }).join('') + '</tr>';
    }).join('');

    return (
      '<div class="pending-preview"' + motion + '>' +
        '<p class="pending-preview__hint">' +
          (item.fileType === 'access' ? '最上方一列作為欄名'
            : headerRowAdjustable ? '表頭是 JET 讀到的欄名，不對時改「欄名在第幾列」'
              : '最上方一列作為欄名，上方還有標題列時請先在 Excel 刪除') + '</p>' +
        '<div class="pending-preview__grid">' +
          '<table class="data-preview__table"><thead>' + head + '</thead><tbody>' + body + '</tbody></table>' +
        '</div>' +
      '</div>'
    );
  }

  /* ---- 匯入進度（import.progress 事件） ---------------- */

  // 進度只是給使用者看的提示：百分比用 inspect 的 rowCountEstimate 估算，這個值由工作表的 dimension 推估，可能過時。
  // 實際列數以匯入 action 的回應為準。沒有預估列數時（例如 CSV），只顯示已寫入的列數。
  function updateProgress(kind, item, itemIndex, totalItems, data) {
    var pane = document.querySelector('[data-bind="wizard-progress"]');
    var label = document.querySelector('[data-bind="wizard-progress-label"]');
    var fill = document.querySelector('[data-bind="wizard-progress-fill"]');

    var sourceName = data.fileName + (data.sheetName ? '［' + data.sheetName + '］' : '');
    var countText = Ui.countText(data.rowsRead) + ' 列';
    var position = totalItems > 1 ? '來源 ' + (itemIndex + 1) + '／' + totalItems + '：' : '';

    var shown;
    if (item && item.rowCountEstimate) {
      var percent = Math.min(99, Math.round(data.rowsRead / item.rowCountEstimate * 100));
      shown = { label: position + sourceName + '　已寫入 ' + countText + '（約 ' + percent + '%）', width: percent + '%', indeterminate: false };
    } else {
      shown = { label: position + sourceName + '　已寫入 ' + countText, width: '100%', indeterminate: true };
    }
    // 先記下內容再找進度區，因為進度區暫時不在畫面上時也要記住，之後重建精靈時才能直接畫成最後一次的進度，不會先收起再長出來。
    progressShown[kind] = shown;
    if (!pane || !label || !fill) { return; }
    // 先寫文字再展開。不定進度的樣式依這次的估計值切換，和忙碌重繪依 progressShown 畫出來的一致。
    label.textContent = shown.label;
    fill.style.width = shown.width;
    fill.classList.toggle('wizard-progress__fill--indeterminate', !!shown.indeterminate);
    pane.hidden = false;
  }

  /* ---- 事件 ------------------------------------------------------------------ */

  function bindDatasetCard(container, kind, label) {
    var card = container.querySelector('[data-bind="import-card-' + kind + '"]');
    if (!card) { return; }

    // 卡片的成功狀態約 4 秒後淡出，回到平常的樣子。計時器只設一次，避免每次重畫都多疊一個。
    if (justImported && justImported.kind === kind && !justImportedTimer) {
      justImportedTimer = setTimeout(function () {
        var badge = document.querySelector('[data-bind="just-imported-' + kind + '"]');
        if (badge) { badge.classList.add('is-fading'); }
        setTimeout(function () {
          justImported = null;
          justImportedTimer = null;
          Store.touch();
        }, 400);
      }, 4000);
    }

    // 摘要面與空狀態入口（只在工作區未啟動時顯示）
    var appendBtn = card.querySelector('[data-action="wizard-append-' + kind + '"]');
    if (appendBtn) {
      appendBtn.addEventListener('click', function () { openWorkspace(kind, label, 'append'); });
    }

    var replaceBtn = card.querySelector('[data-action="wizard-replace-' + kind + '"]');
    if (replaceBtn) {
      replaceBtn.addEventListener('click', function () { openWorkspace(kind, label, 'replace'); });
    }

    if (wizard.kind !== kind) { return; }

    // 工作區
    var pickBtn = card.querySelector('[data-action="wizard-pick"]');
    if (pickBtn) {
      pickBtn.addEventListener('click', function () { pickSources(kind, label); });
    }

    var confirmBtn = card.querySelector('[data-action="wizard-confirm"]');
    if (confirmBtn) {
      confirmBtn.addEventListener('click', function () {
        // 匯入會清除第四步已儲存和未儲存的科目分類，所以還有沒儲存的分類時先問，沒有時直接匯入。
        if (!Ui.pendingAccountCategoryCount() || !includedWizardItems().length) { confirmWizard(kind, label); return; }
        Ui.confirmPendingAccountCategories('匯入會清除全部科目分類，包含 {count} 個科目尚未儲存的變更', '繼續匯入', { saveable: false })
          .then(function (proceed) { if (proceed) { confirmWizard(kind, label); } });
      });
    }

    var cancelBtn = card.querySelector('[data-action="wizard-cancel"]');
    if (cancelBtn) {
      cancelBtn.addEventListener('click', function () {
        var opener = '[data-bind="import-card-' + kind + '"] [data-action="wizard-' + wizard.mode + '-' + kind + '"]';
        resetWizard();
        Store.touch();
        focusImport([opener, '[data-task-toggle="' + kind + '"]']);
      });
    }

    card.querySelectorAll('[data-action="pending-preview"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        togglePreview(kind, label, Number(btn.getAttribute('data-index')));
      });
    });

    card.querySelectorAll('[data-action="pending-retry"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        retryInspect(kind, label, Number(btn.getAttribute('data-index')));
      });
    });

    // 移除單一列：誤加的來源可以直接從待匯入清單拿掉，不必取消整個精靈。splice 之後重畫就會重新編號。
    // 焦點交給遞補上來那一列的「移除」，移除的是最後一列時交給前一列，清單空了就交給選擇來源檔的按鈕。
    card.querySelectorAll('[data-action="pending-remove"]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        var index = Number(btn.getAttribute('data-index'));
        wizard.pending.splice(index, 1);
        Store.touch();
        var scope = '[data-bind="import-card-' + kind + '"] ';
        focusImport([scope + '[data-action="pending-remove"][data-index="' + index + '"]',
          scope + '[data-action="pending-remove"][data-index="' + (index - 1) + '"]',
          scope + '[data-action="wizard-pick"]']);
      });
    });

    card.querySelectorAll('[data-pending-bind]').forEach(function (control) {
      var index = Number(control.getAttribute('data-index'));
      var key = control.getAttribute('data-pending-bind');

      control.addEventListener('change', function () {
        if (key === 'include') {
          wizard.pending[index].include = control.checked;
          Store.touch(); // 重畫，更新「開始匯入」按鈕上的來源數
          return;
        }
        var changed = wizard.pending[index];
        // 這一格照這一列目前記的值顯示：填的列數超過上限，或這次重新讀取沒有開始時，用它把控制項改回去。
        var showSetting = function () {
          control.value = key === 'headerRow' ? String(changed.headerRow || 1) : (changed[key] || '');
        };
        var value;
        if (key === 'headerRow') {
          // 第 1 列是預設值，不送出。填 1 以下或不是數字時也當成預設值。
          var headerRow = parseInt(control.value, 10);
          if (headerRow > MAX_HEADER_ROW) {
            showSetting();
            return;
          }
          value = headerRow >= 2 ? headerRow : null;
        } else {
          value = control.value || null;
        }
        // 文字檔的編碼與分隔符，以及每個來源的欄名在第幾列：改選後重新讀前 10 列，失敗的列也在這裡重試。
        refreshSource(changed, '重新讀取來源檔', { key: key, value: value, onBlocked: showSetting });
      });
    });
  }

  // 入口：開啟工作區，設定 kind 與 mode 並清空待匯入清單。
  // 第一次建立時資料集是空的，不會蓋掉資料，所以直接開啟選檔，少按一次。
  // 已有資料時不自動開啟選檔，讓使用者先看到模式橫幅，選檔前還能改變主意，尤其是會蓋掉資料的重新匯入。
  // 「加入」「更換」和工作區會互換，按下的那一個也跟著消失。所以打開時把焦點交給「選擇來源檔」，
  // 取消時交回打開它的按鈕，否則焦點會落到整個頁面。
  function focusImport(selectors) {
    if (global.JetFocus && global.JetFocus.deferFirst) { global.JetFocus.deferFirst(selectors); }
  }

  function openWorkspace(kind, label, mode) {
    var hasData = !!Store.getState().importState[kind];
    wizard = { kind: kind, mode: mode, pending: [] };
    Store.touch();
    if (mode === 'replace' && !hasData) {
      pickSources(kind, label);
      return;
    }
    focusImport(['[data-bind="import-card-' + kind + '"] [data-action="wizard-pick"]']);
  }

  // 選檔後逐檔 inspect，加到工作區的待匯入清單（Open XML 活頁簿的每個非空工作表各算一個來源）。
  // 某個檔案檢視失敗時，它留在清單上並寫出原因，其餘檔案繼續檢視。再選一次同一個檔案不會重複加入。
  function pickSources(kind, label) {
    var project = Store.getState().project, workspace = wizard;
    function requireCurrent() {
      if (Store.getState().cancellationRequested || Store.getState().project !== project || wizard !== workspace) {
        var error = new Error('來源檢視已取消，尚未開始的檔案不再讀取。');
        error.code = 'operation_cancelled';
        throw error;
      }
    }
    Ui.run('選擇來源檔', function () {
      return global.JetApi.hostSelectFiles({
        title: '選擇 ' + label + ' 來源檔（可多選）',
        extensions: ['.xlsx', '.xlsm', '.xls', '.csv', '.txt', '.mdb', '.accdb']
      }).then(function (data) {
        var files = data.files || [];
        if (files.length === 0) { return; }

        var skipped = [];
        return files.reduce(function (chain, file) {
          return chain.then(function () { requireCurrent(); return inspectAndQueue(file, skipped); });
        }, Promise.resolve()).then(function () {
          if (skipped.length) {
            Store.addMessage('已在清單中：' + skipped.join('、') + '。', 'info');
          }
          if (wizard.pending.length === 0) {
            Store.addMessage('選取的檔案沒有含欄位的工作表或資料表。', 'error');
          }
          Store.touch();
        }).finally(function () {
          // 中途取消時，仍顯示已經檢視完成的來源。案件或精靈已經換掉時不重畫，以免把上一個案件的清單帶回目前畫面。
          if (Store.getState().project === project && wizard === workspace) { Store.touch(); }
        });
      });
    });
  }

  function isTextFile(fileName) {
    return /\.(csv|txt)$/i.test(fileName || '');
  }

  function sameSource(item, filePath, sheetName) {
    return String(item.filePath).toLowerCase() === String(filePath).toLowerCase() &&
      (item.sheetName || null) === (sheetName || null);
  }

  function hasPending(filePath, sheetName) {
    return wizard.pending.some(function (item) { return sameSource(item, filePath, sheetName); });
  }

  function sourceLabel(file, sheetName) {
    return file.fileName + (sheetName ? '［' + sheetName + '］' : '');
  }

  // 把一個檔案的檢視結果加入待匯入清單，已在清單上的來源記到 skipped。檢視失敗時改加入一列失敗的來源，錯誤不往外拋。
  // 只有取消或另一項作業還在進行時，錯誤才會往外拋。
  function inspectAndQueue(file, skipped) {
    return global.JetApi.importInspectFile({ filePath: file.filePath }).then(function (info) {
      queueInspected(file, info, skipped);
    }, function (error) {
      // 取消，或另一項作業還在進行時，不代表這個檔案讀不出來，所以不列成失敗的來源，也不再讀後面的檔案。
      if (Ui.isCancelledOrInProgress(error)) { throw error; }
      if (hasPending(file.filePath, null)) { skipped.push(sourceLabel(file, null)); return; }
      wizard.pending.push({
        filePath: file.filePath,
        fileName: file.fileName,
        fileType: isTextFile(file.fileName) ? 'csv' : 'other',
        sheetName: null,
        headerRow: null,
        include: false,
        encoding: null,
        delimiter: null,
        columnCount: 0,
        previewOpen: false,
        previewData: null,
        notices: [],
        inspectError: Ui.errorText(error, '檔案讀取失敗。'),
        inspectErrorCode: (error && error.code) || null
      });
    });
  }

  function queueInspected(file, info, skipped) {
    if (Array.isArray(info.worksheets)) {
      (info.worksheets || []).forEach(function (ws) {
        if (ws.columns.length === 0) { return; } // 空工作表不列入
        if (hasPending(file.filePath, ws.name)) { skipped.push(sourceLabel(file, ws.name)); return; }
        wizard.pending.push({
          filePath: file.filePath,
          fileName: file.fileName,
          fileType: info.fileType,
          sheetName: ws.name,
          include: true,
          encoding: null,
          delimiter: null,
          headerRow: null,
          columnCount: ws.columns.length,
          rowCountEstimate: ws.rowCountEstimate != null ? ws.rowCountEstimate : null,
          previewOpen: false,
          previewData: null,
          notices: []
        });
      });
      return;
    }

    if (hasPending(file.filePath, null)) { skipped.push(sourceLabel(file, null)); return; }
    wizard.pending.push({
      filePath: file.filePath,
      fileName: file.fileName,
      fileType: 'csv',
      sheetName: null,
      include: true,
      encoding: info.encoding,
      delimiter: info.delimiter,
      headerRow: null,
      columnCount: (info.columns || []).length,
      previewOpen: false,
      previewData: null,
      notices: info.notices || []
    });
  }

  // 重新讀取來源的前 10 列。只有 import.previewFile 接受這一列選的編碼、分隔符與欄名在第幾列，所以重試檢視與改選都走這裡。
  // 欄數、提醒與預覽一起換新，「只讀到一欄」這類提醒才會跟著改選出現或消失。
  // 連續改選時只採用最後一次的結果。
  // 被取消或另一項作業還在進行時不算讀不出檔案，這一列的勾選、原因與預覽都回到重讀前的樣子。
  // setting 是使用者剛改的那一格（key 與 value）。重新讀取真的開始時才記進這一列，被取消時改回去，設定才會和留著的預覽一致。
  // 這次重新讀取沒有開始時，這一列完全不動，由 setting.onBlocked 把畫面上的控制項改回去。
  function refreshSource(item, label, setting) {
    var recovering = !!item.inspectError;
    Ui.run(label, function () {
      var token = item.refreshToken = (item.refreshToken || 0) + 1;
      var earlierPreview = item.previewData;
      var earlierSetting = setting ? item[setting.key] : null;
      if (setting) { item[setting.key] = setting.value; }
      var payload = { filePath: item.filePath, limit: 10 };
      if (item.sheetName) { payload.sheetName = item.sheetName; }
      if (item.encoding) { payload.encoding = item.encoding; }
      if (item.delimiter) { payload.delimiter = item.delimiter; }
      if (item.headerRow) { payload.headerRow = item.headerRow; }
      item.previewData = null;
      Store.touch();
      return global.JetApi.importPreviewFile(payload).then(function (data) {
        if (item.refreshToken !== token) { return; }
        item.inspectError = null;
        item.inspectErrorCode = null;
        if (recovering) { item.include = true; }
        item.columnCount = (data.columns || []).length;
        item.previewData = { columns: data.columns || [], sampleRows: data.sampleRows || [] };
        item.notices = data.notices || [];
        Store.touch();
      }, function (error) {
        if (item.refreshToken !== token) { return; }
        if (Ui.isCancelledOrInProgress(error)) {
          if (setting) { item[setting.key] = earlierSetting; }
          item.previewData = earlierPreview;
        } else {
          item.inspectError = Ui.errorText(error, '檔案讀取失敗。');
          item.inspectErrorCode = (error && error.code) || null;
          item.include = false;
          item.previewOpen = false;
        }
        Store.touch();
        throw error;
      });
    }, { onBlocked: setting ? setting.onBlocked : null });
  }

  // 重試檢視失敗的來源。文字檔與先前檢視成功過的工作表走 refreshSource，保留這一列的編碼、分隔符與欄名列。
  // 其他格式重新呼叫 import.inspectFile，成功後用檢視結果取代這一列，活頁簿會展開成多個工作表。
  function retryInspect(kind, label, index) {
    var item = wizard.pending[index];
    if (!item) { return; }
    if (item.fileType === 'csv' || keepsHeaderRowOnError(item)) {
      refreshSource(item, '重新檢視來源檔');
      return;
    }

    Ui.run('重新檢視來源檔', function () {
      return global.JetApi.importInspectFile({ filePath: item.filePath }).then(function (info) {
        var position = wizard.pending.indexOf(item);
        if (position >= 0) { wizard.pending.splice(position, 1); }
        var skipped = [];
        queueInspected({ filePath: item.filePath, fileName: item.fileName }, info, skipped);
        Store.touch();
      }, function (error) {
        // 取消，或另一項作業還在進行時，留著原本讀不出的原因。
        if (!Ui.isCancelledOrInProgress(error)) {
          item.inspectError = Ui.errorText(error, '檔案讀取失敗。');
          item.inspectErrorCode = (error && error.code) || null;
          Store.touch();
        }
        throw error;
      });
    });
  }

  // 展開或收合單一來源的表頭與前 10 列預覽。只讀前 10 列（limit 10），不會載入整份來源的資料。
  function togglePreview(kind, label, index) {
    var item = wizard.pending[index];
    if (!item) { return; }

    if (item.previewOpen) {
      item.previewOpen = false;
      Store.touch();
      return;
    }

    if (item.previewData) { item.previewOpen = true; Store.touch(); return; } // 已快取，直接顯示

    // 真的開始讀取時才展開。另一項作業還在進行時這一列維持收合，不會停在「載入預覽中…」。
    Ui.run('載入預覽', function () {
      item.previewOpen = true;
      Store.touch(); // 先顯示「載入預覽中…」
      var payload = { filePath: item.filePath, limit: 10 };
      if (item.sheetName) { payload.sheetName = item.sheetName; }
      if (item.encoding) { payload.encoding = item.encoding; }
      if (item.delimiter) { payload.delimiter = item.delimiter; }
      if (item.headerRow) { payload.headerRow = item.headerRow; }

      return global.JetApi.importPreviewFile(payload).then(function (data) {
        item.previewData = { columns: data.columns || [], sampleRows: data.sampleRows || [] };
        // 預覽也會帶回提醒，例如讀到的列裡有公式、卻沒有存計算結果。提醒和 refreshSource 一樣整份換新。
        item.notices = data.notices || [];
        Store.touch();
      }).catch(function (error) {
        item.previewOpen = false; // 失敗時收合，避免停在「載入預覽中…」
        item.previewData = null;
        Store.touch();
        throw error; // 交給 run() 顯示錯誤訊息
      });
    });
  }

  // 勾選的來源用一個 action 整批送出，最上層的 mode 套用到整批，任何一個來源失敗時，後端的交易會全部 rollback。
  // 失敗時保留完整的待匯入清單，讓使用者修正後直接重試同一批。
  function includedWizardItems() {
    return wizard.pending.filter(function (i) { return i.include && !i.inspectError; });
  }

  function confirmWizard(kind, label) {
    var items = includedWizardItems();
    if (items.length === 0) { return; }

    var invoke = kind === 'gl' ? global.JetApi.importGlFromFile : global.JetApi.importTbFromFile;
    var sources = items.map(function (item) {
      var source = {
        filePath: item.filePath,
        fileName: item.fileName
      };
      if (item.sheetName) { source.sheetName = item.sheetName; }
      if (item.encoding) { source.encoding = item.encoding; }
      if (item.delimiter) { source.delimiter = item.delimiter; }
      // 第 1 列是後端的預設，所以欄名在第幾列只在使用者改成第 2 列以後才送。
      if (item.headerRow) { source.headerRow = item.headerRow; }
      return source;
    });

    // 匯入期間訂閱 import.progress，結束時不論成功或失敗都解除訂閱
    var onProgress = function (data) {
      if (data.kind !== kind) { return; }
      var itemIndex = Math.max(0, Math.min(items.length - 1, Number(data.sourceNo || 1) - 1));
      updateProgress(kind, items[itemIndex], itemIndex, Number(data.sourceCount) || items.length, data);
    };
    var unsubscribe = function () { global.JetApi.off('import.progress', onProgress); };

    Ui.run('匯入 ' + label, function () {
      // 匯入真的開始時才訂閱進度並進入匯入狀態。另一項作業還在進行時這裡不會執行，精靈留在原本的樣子。
      // 作業開始時不會重畫中央面板，所以這裡重畫一次：橫幅換成「匯入中」、動作鈕收起。
      global.JetApi.on('import.progress', onProgress);
      wizard.importing = true;
      Store.touch();
      return invoke({ mode: wizard.mode, sources: sources }).then(function (data) {
        unsubscribe();
        justImported = { kind: kind, mode: wizard.mode, first: !Store.getState().importState[kind] };
        // 先收起匯入精靈再寫入新資料：寫入時的那次重繪就畫出結果與「剛剛匯入」這類徽章。順序反過來時，
        // 那次重繪仍是「匯入中」，收起精靈又不會再重繪，卡片會多停約 4 秒，徽章也不會出現。
        resetWizard();
        rememberOpenElsewhere(kind, data);
        applyResponse(kind, data);
        (data.warnings || []).forEach(function (warning) { Store.addMessage(warning, 'warn'); });
        // 匯入期間動作鈕收起，按下的「開始匯入」已經不見，所以完成後焦點交給這份資料集的「加入」。
        focusImport(['[data-bind="import-card-' + kind + '"] [data-action="wizard-append-' + kind + '"]', '[data-task-toggle="' + kind + '"]']);
        return data;
      }).catch(function (error) {
        unsubscribe();
        wizard.importing = false; // 離開匯入狀態，橫幅恢復預警，動作鈕也回來，讓使用者修正後重試
        delete progressShown[kind];
        Store.touch();
        focusImport(['[data-bind="import-card-' + kind + '"] [data-action="wizard-confirm"]',
          '[data-bind="import-card-' + kind + '"] [data-action="wizard-pick"]']);
        throw error; // 交給 run() 顯示錯誤訊息，例如 column_mismatch 說明兩邊欄位的差異
      });
    }, {
      // 完成訊息由 Ui.run 接上耗時後記一則，耗時用秒與分秒的共用寫法。
      completionMessage: function (data) {
        return data ? label + ' 匯入完成：新增 ' + Ui.countText(data.addedRowCount) + ' 列，共 ' +
          Ui.countText(data.rowCount) + ' 列、' + Ui.countText(data.columns.length) + ' 欄。' : '';
      }
    });
  }

  function applyResponse(kind, data) {
    var sources = data.sources || [];
    Store.setImportResult(kind, {
      batchId: data.batchId,
      rowCount: data.rowCount,
      columns: data.columns,
      fileName: sources.length ? sources[0].fileName : '',
      sources: sources
    });
    Store.applyMutationEffects(data);
  }

  Ui.registerStep('import', render);
})(window);
