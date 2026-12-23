/*
  流程總覽「分錄分析」區塊的圖表繪製程式（BI），命名空間是 JetOverviewBi。
  本檔繪製預篩選規則全期命中分布、分錄金額級距與累積分布，
  以及集中度分析（傳票建立人員分錄分布、較少使用之科目）。

  本檔只把後端 validate.run 回傳的 amountDistribution，以及 prescreen.run 回傳的 rulePeriod 與
  concentration 資料格式化後呈現。ECDF、符合比例、累積占比、「其他」彙總與前五占比都已由後端算好，
  前端不得再做任何數字的加總、排序或百分比換算。
  ECharts 隨程式附在本機，只負責用 SVG renderer 繪製圖表，不連外網，也不保存業務狀態。
*/
(function (global) {
  'use strict';

  var Ui = global.JetUi;
  // 數字與英文用 Instrument Sans，中文用 Noto Sans TC，和 app.css 的 --font-sans 相同。
  var CHART_FONT = '"Instrument Sans", "Noto Sans TC", "Microsoft JhengHei", sans-serif';
  // ECharts 把軸名畫在格線外。上方要留出軸名與軸端的間距，下方還要容納刻度文字。
  var GRID_TOP_WITH_AXIS_NAME = 36;
  var GRID_BOTTOM_WITH_AXIS_NAME = 48;
  // 圖表顏色和 app.css 的 --chart-* 與重點色同一色系，改色票時兩邊要一起改。
  var BAR_FILL = '#5b8db8';
  var BAR_HOVER = '#1f6c9f';
  var BAR_MANUAL_FILL = '#a9c7e1';
  var LINE_STROKE = '#183348';
  var DOT_FILL = '#5b8db8';
  var AXIS_STROKE = '#c9c5b9';
  var GRID_STROKE = '#eceadf';
  var LABEL_FILL = '#5e5b52';
  var VALUE_FILL = '#3f3d36';
  var PLACEHOLDER_FILL = '#716e64';
  // 圖表的提示框浮在圖表上，和選單用同一種玻璃樣式，因為整個 JE Tool 都採用 Liquid Glass 的質感。
  // 樣式值引用 app.css 的變數，所以關閉透明效果或開啟高對比時，提示框也會跟著改成不透明。
  var TOOLTIP_GLASS = 'background-color: var(--glass-fill) !important; border-color: transparent !important; ' +
    '-webkit-backdrop-filter: var(--glass-blur); backdrop-filter: var(--glass-blur); border-radius: var(--radius-group) !important; ' +
    'box-shadow: var(--glass-rim), 0 0 0 0.5px var(--glass-line), var(--shadow-overlay) !important;';

  // validate.run 金額級距的各個鍵在畫面上的標示。順序、數量與鍵名都和後端相同，由測試的
  // AmountDistributionWireKeys 核對。座標軸只顯示上界，完整區間放在提示框裡。
  var AMOUNT_BIN_META = [
    { key: 'zero', tick: '零元', range: '零元' },
    { key: 'lt1k', tick: '1k', range: '<1k' },
    { key: '1k-2k', tick: '2k', range: '1–2k' },
    { key: '2k-5k', tick: '5k', range: '2–5k' },
    { key: '5k-10k', tick: '10k', range: '5–10k' },
    { key: '10k-20k', tick: '20k', range: '10–20k' },
    { key: '20k-50k', tick: '50k', range: '20–50k' },
    { key: '50k-100k', tick: '100k', range: '50–100k' },
    { key: '100k-200k', tick: '200k', range: '100–200k' },
    { key: '200k-500k', tick: '500k', range: '200–500k' },
    { key: '500k-1M', tick: '1M', range: '500k–1M' },
    { key: '1M-2M', tick: '2M', range: '1–2M' },
    { key: '2M-5M', tick: '5M', range: '2–5M' },
    { key: '5M-10M', tick: '10M', range: '5–10M' },
    { key: 'gt10M', tick: '>10M', range: '>10M' }
  ];

  var mountedCharts = [];
  var resizeObserver = typeof global.ResizeObserver === 'function'
    ? new global.ResizeObserver(function () { resizeCharts(); })
    : null;

  // 座標軸上的筆數縮寫成 k、M、B，標籤才不會太長，完整筆數仍寫在 ECharts 的提示框裡。
  function fmtAxisCount(n) {
    var value = Number(n);
    if (isNaN(value)) { return '—'; }
    var magnitude = Math.abs(value);
    var scaled;
    var suffix;
    if (magnitude >= 1000000000) {
      scaled = value / 1000000000;
      suffix = 'B';
    } else if (magnitude >= 1000000) {
      scaled = value / 1000000;
      suffix = 'M';
    } else if (magnitude >= 1000) {
      scaled = value / 1000;
      suffix = 'k';
    } else {
      return String(value);
    }
    return scaled.toFixed(1).replace(/\.0$/, '') + suffix;
  }

  // 後端給的占比已經是一位小數。分母為 0 時後端回傳 null，這裡顯示「—」而不是 0%。
  function fmtPct(pct) {
    return (pct == null) ? '—' : Number(pct).toFixed(1) + '%';
  }

  // GL 分錄筆數很多時，預篩選規則的符合比例可能遠低於 0.1%，所以小數位數會隨數值大小調整，避免非零的比例顯示成 0.0%。
  // 真正是 0 時固定顯示 0.0%，極小的非零值在小數位數不夠表示時才改用科學記號。
  function fmtRulePct(pct) {
    if (pct == null) { return '—'; }
    var value = Number(pct);
    if (isNaN(value)) { return '—'; }
    if (value === 0) { return '0.0%'; }

    var magnitude = Math.abs(value);
    if (magnitude >= 1) { return value.toFixed(1) + '%'; }
    if (magnitude >= 0.01) { return value.toFixed(2) + '%'; }
    if (magnitude >= 0.000001) {
      return value.toFixed(6).replace(/0+$/, '').replace(/\.$/, '') + '%';
    }
    return value.toExponential(2) + '%';
  }

  function tooltipContent(title, lines) {
    return '<div class="overview-bi-tooltip">' +
      '<strong class="overview-bi-tooltip__title">' + Ui.esc(title) + '</strong>' +
      lines.map(function (line) {
        return '<span class="overview-bi-tooltip__line">' + Ui.esc(line) + '</span>';
      }).join('') +
      '</div>';
  }

  function amountMeta(key) {
    for (var index = 0; index < AMOUNT_BIN_META.length; index++) {
      if (AMOUNT_BIN_META[index].key === key) { return AMOUNT_BIN_META[index]; }
    }
    return { key: key, tick: key, range: key };
  }

  // 和第五步用同一個標籤函式，尾數規則知道個數時寫「金額尾數連續 N 個 0」。
  function prescreenLabel(key) { return Ui.prescreenConditionLabel(key); }

  function rulePeriodChartOption(rulePeriod) {
    // 橫軸最右側的刻度文字以軸端為中心，有一半會超出繪圖區，極小的百分比又會寫到六位小數，所以右側留 42px。
    var grid = { left: 198, right: 42, top: 20, bottom: GRID_BOTTOM_WITH_AXIS_NAME };
    var labelMargin = 12;
    // 不適用的規則不放進圖表，適用但沒有命中的規則仍以 0 保留。
    var rules = rulePeriod.rules.filter(function (rule) { return rule.naReason == null; });
    var labels = rules.map(function (rule) { return prescreenLabel(rule.key); });
    var data = rules.map(function (rule) {
      return {
        value: rule.ratePct,
        key: rule.key,
        hitLines: rule.hitLines,
        hitVouchers: rule.hitVouchers,
        ratePct: rule.ratePct
      };
    });

    return {
      animation: false,
      textStyle: { fontFamily: CHART_FONT, color: VALUE_FILL },
      aria: {
        enabled: true,
        description: '適用的預篩選規則全查核期間符合比例分布。沒有符合分錄的項目仍顯示為零。'
      },
      tooltip: {
        extraCssText: TOOLTIP_GLASS,
        trigger: 'axis',
        confine: true,
        axisPointer: { type: 'shadow' },
        formatter: function (params) {
          var item = params && params.length ? params[0].data : null;
          if (!item) { return ''; }
          var label = prescreenLabel(item.key);
          return tooltipContent(label, [
            '全查核期間',
            '符合條件的分錄 ' + Ui.countText(item.hitLines) + ' 筆',
            '傳票 ' + Ui.countText(item.hitVouchers) + ' 張（同號只算一張）',
            'GL ' + Ui.countText(rulePeriod.population) + ' 筆',
            '符合比例 ' + fmtRulePct(item.ratePct)
          ]);
        }
      },
      grid: grid,
      xAxis: {
        type: 'value',
        min: 0,
        name: '符合比例',
        nameLocation: 'middle',
        nameGap: 28,
        nameTextStyle: { fontFamily: CHART_FONT, fontSize: 12, color: LABEL_FILL },
        axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
        axisTick: { show: false },
        splitLine: { show: true, lineStyle: { color: GRID_STROKE } },
        axisLabel: {
          color: LABEL_FILL,
          fontFamily: CHART_FONT,
          fontSize: 12,
          formatter: function (value) { return fmtRulePct(value); }
        }
      },
      yAxis: {
        type: 'category',
        inverse: true,
        data: labels,
        axisLine: { show: false },
        axisTick: { show: false },
        axisLabel: {
          interval: 0,
          margin: labelMargin,
          align: 'right',
          color: LABEL_FILL,
          fontFamily: CHART_FONT,
          fontSize: 12,
          width: grid.left - 2 * labelMargin,
          overflow: 'truncate',
          ellipsis: '…'
        }
      },
      series: [{
        name: '符合比例',
        type: 'bar',
        barWidth: 12,
        data: data,
        itemStyle: { color: BAR_FILL },
        emphasis: { itemStyle: { color: BAR_HOVER } }
      }]
    };
  }

  function amountDistributionChartOption(amountDistribution) {
    var bins = amountDistribution.bins;
    var ticks = bins.map(function (bin) { return amountMeta(bin.key).tick; });
    var countData = bins.map(function (bin) {
      return {
        value: bin.count,
        key: bin.key,
        count: bin.count,
        ecdfPct: bin.ecdfPct
      };
    });
    var ecdfData = bins.map(function (bin) {
      return bin.ecdfPct == null ? null : bin.ecdfPct;
    });

    return {
      animation: false,
      textStyle: { fontFamily: CHART_FONT, color: VALUE_FILL },
      aria: {
        enabled: true,
        description: '分錄金額級距與累積分布。零元另計，累積分布以非零元分錄為分母。'
      },
      tooltip: {
        extraCssText: TOOLTIP_GLASS,
        trigger: 'axis',
        confine: true,
        axisPointer: { type: 'shadow' },
        formatter: function (params) {
          var bar = null;
          (params || []).forEach(function (param) {
            if (param.seriesName === '分錄筆數') { bar = param; }
          });
          if (!bar || !bar.data) { return ''; }
          var meta = amountMeta(bar.data.key);
          return tooltipContent('分錄金額級距與累積分布，' + meta.range, [
            '分錄 ' + Ui.countText(bar.data.count) + ' 筆',
            '累積分布 ' + fmtPct(bar.data.ecdfPct)
          ]);
        }
      },
      legend: { show: false },
      grid: { left: 54, right: 58, top: GRID_TOP_WITH_AXIS_NAME, bottom: 76 },
      xAxis: {
        type: 'category',
        data: ticks,
        axisLine: { lineStyle: { color: AXIS_STROKE } },
        axisTick: { show: true, alignWithLabel: true, lineStyle: { color: AXIS_STROKE } },
        axisLabel: {
          interval: 0,
          rotate: 45,
          color: LABEL_FILL,
          fontFamily: CHART_FONT,
          fontSize: 12
        }
      },
      yAxis: [
        {
          type: 'value',
          name: '分錄筆數',
          min: 0,
          nameTextStyle: { color: LABEL_FILL, fontFamily: CHART_FONT, fontSize: 12 },
          axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
          axisTick: { show: false },
          splitLine: { show: true, lineStyle: { color: GRID_STROKE } },
          axisLabel: {
            color: LABEL_FILL,
            fontFamily: CHART_FONT,
            fontSize: 12,
            formatter: fmtAxisCount
          }
        },
        {
          type: 'value',
          name: '累積分布',
          min: 0,
          max: 100,
          nameTextStyle: { color: LINE_STROKE, fontFamily: CHART_FONT, fontSize: 12 },
          axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
          axisTick: { show: false },
          splitLine: { show: false },
          axisLabel: {
            color: LABEL_FILL,
            fontFamily: CHART_FONT,
            fontSize: 12,
            formatter: function (value) { return value + '%'; }
          }
        }
      ],
      series: [
        {
          name: '分錄筆數',
          type: 'bar',
          yAxisIndex: 0,
          barWidth: '62%',
          data: countData,
          itemStyle: { color: BAR_FILL },
          emphasis: { itemStyle: { color: BAR_HOVER } }
        },
        {
          name: '累積分布',
          type: 'line',
          yAxisIndex: 1,
          data: ecdfData,
          connectNulls: false,
          symbol: 'circle',
          symbolSize: 5,
          lineStyle: { color: LINE_STROKE, width: 2 },
          itemStyle: { color: LINE_STROKE }
        }
      ]
    };
  }

  function preparerChartOption(preparers) {
    var rows = preparers.top.map(function (row) {
      return {
        label: row.createdBy == null || !String(row.createdBy).trim() ? '（空白）' : row.createdBy,
        entryCount: row.entryCount,
        manualCount: row.manualCount,
        cumulativePct: row.cumulativePct,
        aggregated: false
      };
    });
    if (preparers.othersEntryCount > 0) {
      rows.push({
        label: '其他',
        entryCount: preparers.othersEntryCount,
        manualCount: null,
        cumulativePct: null,
        aggregated: true
      });
    }

    return {
      animation: false,
      textStyle: { fontFamily: CHART_FONT, color: VALUE_FILL },
      aria: {
        enabled: true,
        description: '傳票建立人員分錄筆數、人工分錄與累積占比分布。'
      },
      tooltip: {
        extraCssText: TOOLTIP_GLASS,
        trigger: 'axis',
        confine: true,
        axisPointer: { type: 'shadow' },
        formatter: function (params) {
          if (!params || !params.length) { return ''; }
          var row = rows[params[0].dataIndex];
          var lines = ['分錄 ' + Ui.countText(row.entryCount) + ' 筆'];
          if (row.manualCount != null) {
            lines.push('其中人工分錄 ' + Ui.countText(row.manualCount) + ' 筆');
          }
          if (row.cumulativePct != null) {
            lines.push('累積占比 ' + fmtPct(row.cumulativePct));
          }
          if (row.aggregated) {
            lines.push('「其他」為其餘傳票建立人員的合計');
          }
          return tooltipContent(row.label, lines);
        }
      },
      grid: { left: 54, right: 56, top: GRID_TOP_WITH_AXIS_NAME, bottom: 72 },
      xAxis: {
        type: 'category',
        data: rows.map(function (row) { return row.label; }),
        axisLine: { lineStyle: { color: AXIS_STROKE } },
        axisTick: { show: true, alignWithLabel: true, lineStyle: { color: AXIS_STROKE } },
        axisLabel: {
          interval: 0,
          rotate: rows.length > 7 ? 35 : 0,
          color: LABEL_FILL,
          fontFamily: CHART_FONT,
          fontSize: 12,
          // 最窄的圖水平排列七位人員時，每個刻度約有 87px。傾斜時也要讓第一位人員的名稱留在圖內。
          width: 80,
          overflow: 'truncate',
          ellipsis: '…'
        }
      },
      yAxis: [
        {
          type: 'value',
          name: '分錄筆數',
          min: 0,
          nameTextStyle: { color: LABEL_FILL, fontFamily: CHART_FONT, fontSize: 12 },
          axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
          axisTick: { show: false },
          splitLine: { show: true, lineStyle: { color: GRID_STROKE } },
          axisLabel: {
            color: LABEL_FILL,
            fontFamily: CHART_FONT,
            fontSize: 12,
            formatter: fmtAxisCount
          }
        },
        {
          type: 'value',
          name: '累積占比',
          min: 0,
          max: 100,
          nameTextStyle: { color: LINE_STROKE, fontFamily: CHART_FONT, fontSize: 12 },
          axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
          axisTick: { show: false },
          splitLine: { show: false },
          axisLabel: {
            color: LABEL_FILL,
            fontFamily: CHART_FONT,
            fontSize: 12,
            formatter: function (value) { return value + '%'; }
          }
        }
      ],
      series: [
        {
          name: '分錄筆數',
          type: 'bar',
          yAxisIndex: 0,
          barWidth: '52%',
          data: rows.map(function (row) { return row.entryCount; }),
          itemStyle: { color: BAR_FILL },
          emphasis: { itemStyle: { color: BAR_HOVER } }
        },
        {
          name: '其中人工分錄',
          type: 'bar',
          yAxisIndex: 0,
          barWidth: '26%',
          barGap: '-78%',
          data: rows.map(function (row) { return row.manualCount; }),
          itemStyle: { color: BAR_MANUAL_FILL }
        },
        {
          name: '累積占比',
          type: 'line',
          yAxisIndex: 1,
          data: rows.map(function (row) { return row.cumulativePct; }),
          connectNulls: false,
          symbol: 'circle',
          symbolSize: 5,
          lineStyle: { color: LINE_STROKE, width: 1.75 },
          itemStyle: { color: LINE_STROKE }
        }
      ]
    };
  }

  function rareAccountChartOption(accounts) {
    var grid = { left: 218, right: 42, top: 18, bottom: GRID_BOTTOM_WITH_AXIS_NAME };
    var labelMargin = 8;
    var labels = accounts.map(function (account) {
      return account.accountNumber + (account.accountName ? ' ' + account.accountName : '');
    });
    var data = accounts.map(function (account, index) {
      return {
        value: [account.entryCount, labels[index]],
        accountNumber: account.accountNumber,
        accountName: account.accountName,
        entryCount: account.entryCount
      };
    });

    return {
      animation: false,
      textStyle: { fontFamily: CHART_FONT, color: VALUE_FILL },
      aria: {
        enabled: true,
        description: '分錄筆數最少的科目分布，依分錄筆數由少至多呈現。'
      },
      tooltip: {
        extraCssText: TOOLTIP_GLASS,
        trigger: 'item',
        confine: true,
        formatter: function (param) {
          var item = param.data;
          var label = item.accountNumber + (item.accountName ? ' ' + item.accountName : '');
          return tooltipContent(label, ['分錄 ' + Ui.countText(item.entryCount) + ' 筆']);
        }
      },
      grid: grid,
      xAxis: {
        type: 'value',
        min: 0,
        name: '分錄筆數',
        nameLocation: 'middle',
        nameGap: 28,
        nameTextStyle: { color: LABEL_FILL, fontFamily: CHART_FONT, fontSize: 12 },
        axisLine: { show: true, lineStyle: { color: AXIS_STROKE } },
        axisTick: { show: false },
        splitLine: { show: true, lineStyle: { color: GRID_STROKE } },
        axisLabel: { color: LABEL_FILL, fontFamily: CHART_FONT, fontSize: 12 }
      },
      yAxis: {
        type: 'category',
        inverse: true,
        data: labels,
        axisLine: { show: false },
        axisTick: { show: false },
        axisLabel: {
          interval: 0,
          color: LABEL_FILL,
          fontFamily: CHART_FONT,
          fontSize: 12,
          margin: labelMargin,
          width: grid.left - 2 * labelMargin,
          overflow: 'truncate',
          ellipsis: '…'
        }
      },
      series: [{
        name: '分錄筆數',
        type: 'scatter',
        data: data,
        symbolSize: 9,
        itemStyle: { color: DOT_FILL },
        emphasis: { itemStyle: { color: BAR_HOVER } }
      }]
    };
  }

  function chartContainerHtml(kind, modifier, label) {
    return '<div class="overview-bi__chart overview-bi__chart--' + modifier +
      '" data-overview-chart="' + kind + '" role="img" aria-label="' +
      Ui.esc(label) + '"></div>';
  }

  function tabsHtml(activeTab) {
    return [
      { key: 'preparers', label: '傳票建立人員分錄分布' },
      { key: 'accounts', label: '較少使用之科目' }
    ].map(function (tab) {
      var active = tab.key === activeTab;
      return '<button type="button" class="overview-bi__tab" data-overview-tab="' + tab.key + '"' +
        Ui.tabAttributes(active, 'overview-concentration-panel', 'overview-concentration-tab-' + tab.key) + '>' +
        Ui.esc(tab.label) + '</button>';
    }).join('');
  }

  function sectionHtml(inner, tabs, activeTab) {
    var content = tabs
      ? '<div class="overview-bi__tabs" role="tablist" aria-label="集中度檢視">' + tabs + '</div>' +
        '<div id="overview-concentration-panel" role="tabpanel" data-motion-key="overview-concentration-panel" tabindex="0" ' +
          'aria-labelledby="overview-concentration-tab-' + activeTab + '">' + inner + '</div>'
      : inner;
    return (
      '<details class="overview__bi overview__analysis" data-overview-analysis="concentration">' +
        '<summary class="overview__analysis-summary">' +
          '<span>預篩選</span><span class="overview__analysis-hint">展開</span>' +
        '</summary>' +
        '<div class="overview__analysis-content" aria-label="預篩選">' +
          content +
        '</div>' +
      '</details>'
    );
  }

  function messageHtml(modifier, title, body) {
    return (
      '<div class="overview-bi__message overview-bi__message--' + modifier + '">' +
        '<span class="overview-bi__message-title">' + Ui.esc(title) + '</span>' +
        (body ? '<p class="overview-bi__message-body">' + Ui.esc(body) + '</p>' : '') +
      '</div>'
    );
  }

  function rulePeriodSectionHtml(inner) {
    return (
      '<details class="overview__bi overview__bi--rule-period overview__analysis" data-overview-analysis="rule-period">' +
        '<summary class="overview__analysis-summary">' +
          '<span>預篩選結果分布</span>' +
          '<span class="overview__analysis-hint">展開</span>' +
        '</summary>' +
        '<div class="overview__analysis-content" aria-label="預篩選結果分布">' +
          inner +
        '</div>' +
      '</details>'
    );
  }

  function rulePeriodNaHtml(rulePeriod) {
    var rows = rulePeriod.rules.filter(function (rule) { return rule.naReason != null; });
    if (rows.length === 0) { return ''; }
    return (
      '<div class="overview-bi__na-list" aria-label="無法執行的規則">' +
        '<span class="overview-bi__na-title">無法執行的規則</span>' +
        rows.map(function (rule) {
          return '<div class="overview-bi__na-row"><span>' + Ui.esc(prescreenLabel(rule.key)) +
            '</span><span>' + Ui.esc(rule.naReason) + '</span></div>';
        }).join('') +
      '</div>'
    );
  }

  function rulePeriodPanelHtml(rulePeriod) {
    var applicable = rulePeriod.rules.filter(function (rule) { return rule.naReason == null; });
    var note = '符合比例＝符合條件的分錄數 ÷ GL 分錄數 ' + Ui.countText(rulePeriod.population) +
      ' 筆';

    return (
      (applicable.length > 0
        ? '<div class="overview-bi__body">' +
            chartContainerHtml('rule-period', 'rule-period', '適用的預篩選規則全期符合比例分布') +
          '</div>'
        : messageHtml('na', '沒有可繪製的規則', '')) +
      rulePeriodNaHtml(rulePeriod) +
      '<p class="overview-bi__note">' + Ui.esc(note) + '</p>'
    );
  }

  /**
   * 預篩選規則全期命中分布直接呈現後端的 rulePeriod，分母、傳票去重與符合比例都不在前端補算。
   * 預篩選結果一定帶有 rulePeriod，所以這裡不另外處理缺少它的情形。
   */
  function rulePeriodHtml(prescreen, stale) {
    if (stale || !prescreen) {
      return rulePeriodSectionHtml(prescreenUnavailableHtml(stale));
    }

    return rulePeriodSectionHtml(rulePeriodPanelHtml(prescreen.rulePeriod));
  }

  function prescreenUnavailableHtml(stale) {
    return stale
      ? messageHtml('empty', '預篩選結果無法沿用', '如需查看，請在「資料驗證與測試」執行預篩選')
      : messageHtml('empty', '尚未執行預篩選（選用）', '');
  }

  function amountDistributionSectionHtml(inner) {
    return (
      '<details class="overview__bi overview__bi--amount overview__analysis" data-overview-analysis="amount">' +
        '<summary class="overview__analysis-summary">' +
          '<span>分錄金額級距與累積分布</span>' +
          '<span class="overview__analysis-hint">展開</span>' +
        '</summary>' +
        '<div class="overview__analysis-content" aria-label="分錄金額級距與累積分布">' +
          inner +
        '</div>' +
      '</details>'
    );
  }

  function amountDistributionPanelHtml(amountDistribution) {
    return (
      '<div class="overview-bi__body">' +
        chartContainerHtml('amount', 'amount', '分錄金額級距與累積分布') +
      '</div>' +
      '<p class="overview-bi__legend">' +
        '<span class="overview-bi__key overview-bi__key--bar"></span>分錄筆數' +
        '<span class="overview-bi__key overview-bi__key--line"></span>累積分布' +
      '</p>' +
      '<p class="overview-bi__note">' +
        'X 軸為絕對金額級距，零元另計，' +
        '累積分布以 GL 中的非零金額分錄為分母' +
      '</p>'
    );
  }

  /**
   * validate.run 的金額級距直接呈現後端的 amountDistribution，前端不得從 stats 或其他畫面數字補算。
   * 開啟案件時讀回的驗證結果，級距已由後端檢查過，所以這裡不另外處理缺少級距的情形。
   */
  function amountDistributionHtml(validation) {
    return amountDistributionSectionHtml(
      amountDistributionPanelHtml(validation.amountDistribution));
  }

  function preparerPanelHtml(concentration) {
    var preparers = concentration.preparers;
    var denominator = '累積占比以查核期間全部 ' + Ui.countText(preparers.totalPreparerCount) +
      ' 位傳票建立人員、' + Ui.countText(preparers.totalEntryCount) + ' 筆分錄為分母';
    var lead = preparers.top5SharePct == null
      ? denominator
      : '前 5 位傳票建立人員占查核期間分錄 ' + fmtPct(preparers.top5SharePct) + '，' + denominator;

    return (
      '<div class="overview-bi__body">' +
        chartContainerHtml('concentration', 'concentration', '傳票建立人員分錄筆數與累積占比分布') +
      '</div>' +
      '<p class="overview-bi__legend">' +
        '<span class="overview-bi__key overview-bi__key--bar"></span>分錄筆數' +
        '<span class="overview-bi__key overview-bi__key--manual"></span>其中人工分錄' +
        '<span class="overview-bi__key overview-bi__key--line"></span>累積占比' +
      '</p>' +
      '<p class="overview-bi__note">' + Ui.esc(lead) + '</p>'
    );
  }

  function rareAccountPanelHtml(concentration) {
    var accounts = concentration.rareAccounts;
    var note = '分錄筆數最少的 ' + Ui.countText(accounts.length) + ' 個科目，' +
      '查核期間共 ' + Ui.countText(concentration.distinctAccountCount) + ' 個科目';

    return (
      '<div class="overview-bi__body">' +
        chartContainerHtml(
          'concentration',
          'concentration overview-bi__chart--rare-accounts',
          '分錄筆數最少的科目分布') +
      '</div>' +
      '<p class="overview-bi__note">' + Ui.esc(note) + '</p>'
    );
  }

  /**
   * 集中度分析區塊。prescreen 是 state.results.prescreen，可能是 null。
   * 尚未執行預篩選或後端判定不適用時，一律用文字說明取代圖表，避免把 0 當成統計結果顯示。
   */
  function concentrationHtml(prescreen, activeTab, stale) {
    if (stale || !prescreen) {
      return sectionHtml(prescreenUnavailableHtml(stale), '');
    }

    var concentration = prescreen.concentration;

    if (concentration.status !== 'V') {
      return sectionHtml(messageHtml(
        'na',
        '無法執行',
        concentration.naReason ||
          '查核期間沒有可彙總的分錄。'), '');
    }

    var tab = activeTab === 'accounts' ? 'accounts' : 'preparers';
    var panel = tab === 'accounts'
      ? rareAccountPanelHtml(concentration)
      : preparerPanelHtml(concentration);
    return sectionHtml(panel, tabsHtml(tab), tab);
  }

  function chartOption(kind, validation, prescreen, activeTab) {
    if (kind === 'rule-period' && prescreen) {
      return rulePeriodChartOption(prescreen.rulePeriod);
    }
    if (kind === 'amount' && validation) {
      return amountDistributionChartOption(validation.amountDistribution);
    }
    if (kind === 'concentration' && prescreen) {
      return activeTab === 'accounts'
        ? rareAccountChartOption(prescreen.concentration.rareAccounts)
        : preparerChartOption(prescreen.concentration.preparers);
    }
    return null;
  }

  function resizeCharts() {
    mountedCharts.forEach(function (entry) {
      if (!entry.chart.isDisposed()) { entry.chart.resize(); }
    });
  }

  function dispose() {
    if (resizeObserver) { resizeObserver.disconnect(); }
    mountedCharts.forEach(function (entry) {
      if (!entry.chart.isDisposed()) { entry.chart.dispose(); }
    });
    mountedCharts = [];
  }

  function disposeWithin(root) {
    if (!root) { return; }
    mountedCharts = mountedCharts.filter(function (entry) {
      if (!root.contains(entry.element)) { return true; }
      if (resizeObserver) { resizeObserver.unobserve(entry.element); }
      if (!entry.chart.isDisposed()) { entry.chart.dispose(); }
      return false;
    });
  }

  function mount(root, validation, prescreen, activeTab) {
    if (!root) { return; }
    var elements = root.querySelectorAll('[data-overview-chart]');
    elements.forEach(function (element) {
      var section = element.closest('details');
      if (section && !section.open) { return; }
      var alreadyMounted = mountedCharts.some(function (entry) { return entry.element === element; });
      if (alreadyMounted) { return; }
      var kind = element.getAttribute('data-overview-chart');
      var option = chartOption(kind, validation, prescreen, activeTab);
      if (!option) { return; }
      if (!global.echarts || typeof global.echarts.init !== 'function') {
        element.textContent = '圖表載入失敗，請重新開啟 JET。';
        element.classList.add('overview-bi__chart--error');
        return;
      }

      var chart = global.echarts.init(element, null, { renderer: 'svg' });
      chart.setOption(option, true);
      mountedCharts.push({ element: element, chart: chart });
      if (resizeObserver) { resizeObserver.observe(element); }
    });

    setTimeout(resizeCharts, 30);
    if (global.document && global.document.fonts && global.document.fonts.ready) {
      global.document.fonts.ready.then(resizeCharts);
    }
  }

  global.addEventListener('resize', resizeCharts);

  global.JetOverviewBi = {
    rulePeriodHtml: rulePeriodHtml,
    amountDistributionHtml: amountDistributionHtml,
    concentrationHtml: concentrationHtml,
    mount: mount,
    dispose: dispose,
    disposeWithin: disposeWithin,
    resize: resizeCharts,
    options: {
      rulePeriod: rulePeriodChartOption,
      amountDistribution: amountDistributionChartOption,
      preparers: preparerChartOption,
      rareAccounts: rareAccountChartOption
    }
  };
})(window);
