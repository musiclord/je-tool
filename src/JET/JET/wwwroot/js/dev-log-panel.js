/*
  開發者面板：按一個按鈕就輸出診斷日誌。這個面板只在 Debug 組建出現，不屬於正式的操作流程。
  按下「輸出診斷日誌」會送出 dev.log.exportFile。後端把診斷日誌裡屬於目前案件的紀錄寫成 .txt，存到目前案件資料夾，
  再回傳實際路徑與筆數。後端平常讀診斷日誌檔，讀不到時改用記憶體裡的日誌緩衝區（ring buffer），回應的 source 寫出用了哪一個。
  完整 DEV 日誌可能含有 SQL 與參數值，只供本機開發診斷使用。要分享給支援人員時，請用「輸出支援日誌」。
*/
(function (global) {
  'use strict';

  var Ui = global.JetUi;

  function initDevLogPanel() {
    var body = Ui.$('dev-log-panel-body');
    if (!body) { return; }

    body.innerHTML =
      '<div class="dev-panel__controls">' +
        '<button type="button" class="btn btn--ghost" data-action="dev-log-export-file">輸出診斷日誌</button>' +
        '<span class="dev-panel__info" data-bind="dev-log-info">完整 DEV 日誌可能含案件資料，僅限本機檢查。</span>' +
      '</div>';

    body.querySelector('[data-action="dev-log-export-file"]').addEventListener('click', devLogExportFile);
  }

  function devLogExportFile() {
    var project = global.JetStore.getState().project;
    if (!project) {
      Ui.setText('dev-log-info', '尚未開啟案件，無法輸出完整 DEV 日誌。');
      return;
    }
    Ui.run('輸出診斷日誌', function () {
      return global.JetApi.devLogExportFile({ projectId: project.projectId }).then(function (data) {
        Ui.setText('dev-log-info',
          '已輸出 ' + Ui.countText(data.lineCount) + ' 筆：' + data.filePath +
          (data.source === 'ringBuffer' ? '（sink 檔不可讀，內容為 ring buffer 快照）' : ''));
      });
    });
  }

  Ui.initDevLogPanel = initDevLogPanel;
})(window);
