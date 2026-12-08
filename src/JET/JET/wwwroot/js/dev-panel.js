/*
  開發者面板：以唯讀方式檢視資料庫內容。這個面板只在 Debug 組建出現，不屬於正式的操作流程。
  資料庫種類的標籤依後端回傳的 provider 顯示。
*/
(function (global) {
  'use strict';

  var Ui = global.JetUi;

  // 這個面板的狀態只供開發使用，所以存在面板自己的變數裡，沒有放進 Store。
  var dev = { tables: [], selected: null, offset: 0, limit: Ui.TABLE_PAGE_SIZE, totalCount: 0 };

  function initDevPanel() {
    var body = Ui.$('dev-panel-body');
    if (!body) { return; }

    body.innerHTML =
      '<div class="dev-panel__controls">' +
        '<button type="button" class="btn btn--ghost" data-action="dev-refresh">重新整理</button>' +
        '<select class="dev-panel__select" data-bind="dev-table-select"></select>' +
        '<button type="button" class="btn btn--ghost" data-action="dev-query">查詢</button>' +
      '</div>' +
      '<p class="dev-panel__info" data-bind="dev-info">尚未載入。</p>' +
      '<div class="dev-panel__grid" data-bind="dev-grid"></div>' + Ui.pageControlsHtml(1, 0, {
        previousAttribute: 'data-action="dev-prev"', nextAttribute: 'data-action="dev-next"'
      });

    body.querySelector('[data-action="dev-refresh"]').addEventListener('click', devRefresh);
    body.querySelector('[data-action="dev-query"]').addEventListener('click', function () {
      devQuery(0);
    });
    body.querySelector('[data-action="dev-prev"]').addEventListener('click', function () {
      devQuery(Math.max(dev.offset - dev.limit, 0));
    });
    body.querySelector('[data-action="dev-next"]').addEventListener('click', function () {
      devQuery(dev.offset + dev.limit);
    });
  }

  function devRefresh() {
    Ui.run('讀取資料庫總覽', function () {
      return global.JetApi.devDbOverview({}).then(function (data) {
        dev.tables = data.tables || [];

        var select = Ui.$('dev-table-select');
        select.innerHTML = dev.tables.map(function (t) {
          return '<option value="' + Ui.esc(t.name) + '">' + Ui.esc(t.name) + '（' + Ui.countText(t.rowCount) + '）</option>';
        }).join('');

        // provider 標籤只放在 dev-info 這一行，面板標題不寫資料庫種類（見 index.html）。
        var providerLabels = { sqlite: 'SQLite ' };
        var providerLabel = providerLabels[data.databaseProvider] || (data.databaseProvider + ' ');
        var sizeKb = Math.round((data.fileSizeBytes || 0) / 102.4) / 10;
        Ui.setText('dev-info',
          data.databasePath + ' ｜ ' + providerLabel + data.engineVersion + ' ｜ ' + Ui.countText(sizeKb) + ' KB');
      });
    });
  }

  // 查詢真的開始時才記下這次查的資料表與起始列。另一項作業還在進行時，頁次停在畫面上那一頁。
  function devQuery(offset) {
    var select = Ui.$('dev-table-select');
    if (!select || !select.value) { return; }

    var table = select.value;

    Ui.run('查詢資料表', function () {
      dev.selected = table;
      dev.offset = offset;
      return global.JetApi.devDbTableData({
        tableName: dev.selected,
        limit: dev.limit,
        offset: dev.offset
      }).then(function (data) {
        dev.totalCount = data.totalCount;
        renderDevGrid(data);

        var prev = document.querySelector('[data-action="dev-prev"]');
        var next = document.querySelector('[data-action="dev-next"]');
        prev.disabled = dev.offset <= 0;
        next.disabled = dev.offset + dev.limit >= data.totalCount;
        var devPages = Math.max(1, Math.ceil(data.totalCount / dev.limit));
        Ui.$('dev-panel-body').querySelector('[data-page-position]').textContent =
          (Math.floor(dev.offset / dev.limit) + 1) + '/' + devPages;
        Ui.$('dev-panel-body').querySelector('.table-pager').hidden = devPages <= 1 && dev.offset <= 0;

        Ui.setText('dev-info',
          data.tableName + ' ｜ 共 ' + Ui.countText(data.totalCount) + ' 列 ｜ 顯示 ' +
          (data.totalCount === 0 ? 0 : data.offset + 1) + ' – ' +
          Math.min(data.offset + data.limit, data.totalCount));
      });
    });
  }

  function renderDevGrid(data) {
    var grid = Ui.$('dev-grid');
    if (!grid) { return; }

    var head = '<tr>' + data.columns.map(function (c) {
      return '<th>' + Ui.esc(c) + '</th>';
    }).join('') + '</tr>';

    var body = data.rows.map(function (row) {
      return '<tr>' + row.map(function (cell) {
        return cell === null
          ? '<td class="is-null">NULL</td>'
          : '<td>' + Ui.esc(cell) + '</td>';
      }).join('') + '</tr>';
    }).join('');

    grid.innerHTML =
      '<table class="dev-table"><thead>' + head + '</thead><tbody>' +
      (body || '<tr><td colspan="' + data.columns.length + '">（無資料）</td></tr>') +
      '</tbody></table>';
  }

  Ui.initDevPanel = initDevPanel;
})(window);
