'use strict';
// MARKER 是資源上限停止測試程序時，寫進 stderr 那一行的開頭。
// 標記獨立放在這支檔案，只需要辨認標記的程式就不必載入 resource-guard.cjs，也不會因此啟動資源上限。
//
// MAX_PARALLEL_TEST_FILES 是同時執行的前端測試檔數，理由寫在 resource-guard.cjs。
// 用 node --test 一次跑多個測試檔時，照這個值加上 --test-concurrency。
const MAX_PARALLEL_TEST_FILES = 4;

module.exports = { MARKER: 'JET test resource guard:', MAX_PARALLEL_TEST_FILES };
