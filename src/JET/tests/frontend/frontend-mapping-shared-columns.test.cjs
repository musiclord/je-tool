'use strict';
require('./support/resource-guard.cjs');
const { test } = require('node:test');
const assert = require('node:assert/strict');
const { mappingRenderFixture } = require('./support/frontend-fixtures.cjs');

// 測試故意讓配對的順序和欄位目錄相反，確認提示仍依目錄的順序列出同一個來源欄的所有用途。幾個用途對到報告上的同一欄時，那一欄只提示一次。
for (const confirmed of [false, true]) {
  const stage = confirmed ? '確認配對後' : '編輯時';
  function headers(kind, columns, mapping, mode) {
    const f = mappingRenderFixture();
    f.store.setMappingUiMode('grid');
    f.store.setImportResult('gl', { batchId: 'gl', columns: kind === 'gl' ? columns : ['Doc'], rowCount: 1 });
    if (kind === 'tb') f.store.setImportResult('tb', { batchId: 'tb', columns, rowCount: 1 });
    f.store.setMappingMode(kind, mode);
    f.store.replaceMappingDraft(kind, mapping);
    if (confirmed) f.store.setMappingCommitted(kind, { mapping, mode, projectedRowCount: 1 });
    f.timers.run();
    const section = f.body().querySelector('[data-bind="mapping-' + kind + '"]');
    assert.equal(!!section.querySelector('.mapping-summary'), confirmed);
    assert.deepEqual(section.querySelectorAll('.map-grid thead th').map(th => th.textContent), columns);
    if (confirmed) {
      const group = section.querySelector('.mapping-summary__list tbody.mapping-table__group');
      assert.ok(group);
      assert.equal(group.querySelectorAll('tr').length, 2);
      assert.equal(group.querySelector('.mapping-table__report').getAttribute('rowspan'), '2');
      assert.equal(group.querySelectorAll('.mapping-table__join').length, 1);
      assert.equal(section.querySelector('.mapping-summary__list p'), null);
    }
    return section.querySelectorAll(confirmed ? '.map-grid thead th' : '.map-grid__assign td');
  }

  function hint(cell, names) {
    const title = cell.getAttribute('title');
    assert.ok(title);
    if (confirmed) assert.equal(title.split('\n')[0], '配對欄位：' + names);
    else assert.equal(cell.textContent, names);
    assert.equal(cell.getAttribute('aria-description'), title);
    if (confirmed) assert.doesNotMatch(title, /簡易清單/);
    else assert.match(title, /共用此來源欄.*簡易清單/);
    return title;
  }

  test('GL 共用日期欄在' + stage + '列出兩個用途與兩個報告欄名', () => {
    const [date] = headers('gl', ['Date', 'Doc', 'Account', 'Name', 'Memo', 'Amount', 'Side'], {
      approvalDate: 'Date', glDate: 'Date', voucherNumber: 'Doc', accountNumber: 'Account', accountName: 'Name',
      description: 'Memo', amount: 'Amount', drCr: 'Side', drCrDebitCode: 'Date'
    }, 'side');
    const note = hint(date, '總帳日期、傳票核准日');
    assert.match(note, /總帳日期_JE/);
    assert.match(note, /傳票核准日_JE/);
    assert.doesNotMatch(note, /傳票金額_JE/, '借方代碼和欄名相同時，代碼不算來源欄');
  });

  test('TB 共用來源欄在' + stage + '列出各個用途，同一個變動金額只提示一次', () => {
    const [account, amount] = headers('tb', ['Account', 'Amount'], {
      accountName: 'Account', accountNumber: 'Account', creditAmount: 'Amount', debitAmount: 'Amount'
    }, 'debitCredit');
    const accountNote = hint(account, '會計科目編號、會計科目名稱');
    assert.match(accountNote, /會計科目編號_TB/);
    assert.match(accountNote, /會計科目名稱_TB/);
    const amountNote = hint(amount, '借方金額、貸方金額');
    assert.match(amountNote, /用來算出：試算表變動金額_TB/);
    assert.equal(amountNote.split('試算表變動金額_TB').length - 1, 1);
  });
}
