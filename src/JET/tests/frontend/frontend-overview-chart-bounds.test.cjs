'use strict';

const { test } = require('node:test');
const assert = require('node:assert/strict');
const { overviewDialogFixture, wwwroot } = require('./support/frontend-fixtures.cjs');
const echarts = require(wwwroot + '/vendor/echarts/6.1.0/echarts.min.js');

// 以流程總覽的正式設定繪製 SVG。圖表最窄為 720px，總覽展開到最大寬度時，扣掉邊框與內距後為 984px。
const options = overviewDialogFixture().window.JetOverviewBi.options;
const charts = [
  ['預篩選結果分布', 360, ['符合比例'], options.rulePeriod({
    population: 100, rules: [{ key: 'weekendPosting', hitLines: 3, hitVouchers: 2, ratePct: 3 }]
  })],
  ['分錄金額級距與累積分布', 360, ['累積分布', '分錄筆數'], options.amountDistribution({
    bins: [{ key: 'zero', count: 1, ecdfPct: null }, { key: 'lt1k', count: 4, ecdfPct: 100 }]
  })],
  ['傳票建立人員分錄分布', 340, ['分錄筆數', '累積占比'], options.preparers({
    top: [{ createdBy: '甲', entryCount: 5, manualCount: 2, cumulativePct: 100 }], othersEntryCount: 0
  })],
  ['較少使用之科目', 440, ['分錄筆數'], options.rareAccounts([{ accountNumber: '1001', entryCount: 2 }])]
];

for (const [title, height, labels, option] of charts) {
  test(title + '的座標軸名稱完整顯示在圖內', () => {
    for (const width of [720, 984]) {
      // ECharts 會在容器上寫入無障礙說明。繪圖與文字定位都交給隨程式提供的 SVG 繪圖器。
      const chart = echarts.init({ setAttribute() {} }, null, { renderer: 'svg', ssr: true, width, height });
      try {
        chart.setOption(option, true);
        const svg = chart.renderToSVGString();
        const elements = chart.getZr().storage.getDisplayList();
        if (option.xAxis.type === 'category') {
          const ticks = elements.filter(element => !element.invisible && element.type === 'line'
            && element.shape.x1 === element.shape.x2 && element.shape.y1 === height - option.grid.bottom
            && element.shape.y2 > element.shape.y1);
          assert.equal(ticks.length, option.xAxis.data.length, '每個類別下方都要有刻度');
        }
        for (const label of labels) {
          assert.ok(svg.includes('>' + label + '</text>'), label + ' 應完整畫出');
          const text = elements.find(element => element.style.text === label);
          const bounds = text.getBoundingRect().clone();
          bounds.applyTransform(text.getComputedTransform());
          // 文字外框與邊界間留一點空間，避免不同字型的實際字形超出估算範圍。
          const margin = Math.min(bounds.x, bounds.y, width - bounds.x - bounds.width, height - bounds.y - bounds.height);
          assert.ok(margin >= 4, `${width} × ${height} 圖內的「${label}」距最近邊界 ${margin}px`);
        }
      } finally {
        chart.dispose();
      }
    }
  });
}

// 比對實際繪製的文字。允許縮短長名稱，但每個類別仍須有可辨識的刻度，完整名稱可從資料點的提示讀到。
function checkTicks(option, height, checkLabels) {
  const overflow = [];
  for (const width of [720, 984]) {
    const chart = echarts.init({ setAttribute() {} }, null, { renderer: 'svg', ssr: true, width, height });
    try {
      chart.setOption(option, true);
      chart.renderToSVGString();
      const labels = [], boxes = [];
      for (const element of chart.getZr().storage.getDisplayList()) {
        if (element.invisible || !element.style.text) continue;
        const text = String(element.style.text);
        labels.push(text);
        const box = element.getBoundingRect().clone();
        box.applyTransform(element.getComputedTransform());
        boxes.push(box);
        const margin = Math.min(box.x, box.y, width - box.x - box.width, height - box.y - box.height);
        if (!(margin >= 0)) overflow.push({ width, text, margin });
      }
      checkLabels(labels, boxes);
    } finally {
      chart.dispose();
    }
  }
  assert.deepEqual(overflow, [], '刻度文字應留在圖內');
}

test('較少使用之科目的長中文名稱留在圖內，各科目的編號與完整名稱可查', () => {
  const accounts = Array.from({ length: 20 }, (_, i) => ({
    accountNumber: String(1001 + i), accountName: '合成測試用的長中文科目名稱包含部門與費用細目以及其他說明', entryCount: i + 1
  }));
  const option = options.rareAccounts(accounts);
  checkTicks(option, 440, labels => {
    for (const [i, account] of accounts.entries()) {
      assert.ok(labels.some(text => text.startsWith(account.accountNumber + ' 合成')), account.accountNumber);
      const tip = option.tooltip.formatter({ data: option.series[0].data[i] });
      assert.ok(tip.includes(account.accountNumber + ' ' + account.accountName));
    }
    assert.ok(labels.includes('20'));
  });
});

// 七位人員時刻度水平排列。十位人員再加「其他」時，第一個刻度往左下方傾斜。
for (const count of [7, 10]) {
  test('傳票建立人員分錄分布列出 ' + count + ' 位長中文姓名時，每個刻度都留在圖內', () => {
    const top = Array.from('甲乙丙丁戊己庚辛壬癸'.slice(0, count), (key, i) => ({
      createdBy: key + '組合成傳票建立人員的完整顯示名稱', entryCount: 1000, manualCount: 50,
      cumulativePct: Math.round(1000 * (i + 1) / (count === 10 ? 11 : 7)) / 10
    }));
    const option = options.preparers({ top, othersEntryCount: count === 10 ? 1000 : 0 });
    checkTicks(option, 340, (labels, boxes) => {
      let previousRight = 0;
      for (const [i, row] of top.entries()) {
        const index = labels.findIndex(text => text.startsWith(row.createdBy.slice(0, 2)));
        assert.ok(index >= 0, row.createdBy);
        if (count === 7) {
          const box = boxes[index];
          assert.ok(box.x >= previousRight, labels[index] + ' 不應與前一位人員的名稱重疊');
          previousRight = box.x + box.width;
        }
        assert.ok(option.tooltip.formatter([{ dataIndex: i }]).includes(row.createdBy));
      }
      if (count === 10) assert.ok(labels.includes('其他'));
      assert.ok(labels.includes('100%'));
    });
  });
}

test('預篩選結果分布的比例極小時，規則名稱與非零百分比刻度留在圖內', () => {
  const option = options.rulePeriod({ population: 20000000, rules: [
    { key: 'nonAuthorizedPreparer', hitLines: 1, hitVouchers: 1, ratePct: 0.000005 },
    { key: 'weekendPosting', hitLines: 0, hitVouchers: 0, ratePct: 0 }
  ] });
  checkTicks(option, 360, labels => {
    assert.ok(labels.includes('非授權編製人員') && labels.includes('週末過帳'));
    assert.ok(labels.includes('0.0%') && labels.includes('0.000005%'));
  });
});

test('分錄金額的十五個級距、百萬筆數與累積百分比的刻度都留在圖內', () => {
  const keys = ['zero', 'lt1k', '1k-2k', '2k-5k', '5k-10k', '10k-20k', '20k-50k', '50k-100k', '100k-200k',
    '200k-500k', '500k-1M', '1M-2M', '2M-5M', '5M-10M', 'gt10M'];
  const option = options.amountDistribution({
    bins: keys.map((key, i) => ({ key, count: 1000000, ecdfPct: i === 0 ? null : Math.round(i * 1000 / 14) / 10 }))
  });
  checkTicks(option, 360, labels => {
    for (const text of ['零元', '1k', '2k', '5k', '10k', '20k', '50k', '100k', '200k', '500k',
      '1M', '2M', '5M', '10M', '>10M', '100%']) assert.ok(labels.includes(text), text);
    assert.equal(labels.filter(text => text === '1M').length, 2, '金額級距與分錄筆數各一處');
  });
});
