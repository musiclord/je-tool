/*
  WebView2 bridge boundary.
  This file is reserved for the single JetApi action channel.
*/
(function (global) {
  'use strict';

  var pending = Object.create(null);
  var requestStartedHandlers = [];
  var requestFinishedHandlers = [];

  // 和主程式之間的通道還沒接上時的那一句。送不出請求時用它，畫面其他地方要說同一件事時也從 JetApi 讀這一句。
  var NOT_READY_MESSAGE = 'JET 尚未就緒，請重新開啟 JET。';

  function isReady() {
    return !!(global.chrome && global.chrome.webview && global.chrome.webview.postMessage);
  }

  function invoke(action, payload) {
    if (!isReady()) {
      return Promise.reject(new Error(NOT_READY_MESSAGE));
    }

    var requestId = createRequestId();
    var request = {
      requestId: requestId,
      action: action,
      payload: payload || {}
    };

    var promise = new Promise(function (resolve, reject) {
      pending[requestId] = {
        resolve: resolve,
        reject: reject
      };

      requestStartedHandlers.slice().forEach(function (handler) {
        try {
          handler({ requestId: requestId, action: action });
        } catch (error) {
          // 追蹤 request 只是為了支援畫面上的取消功能，所以訂閱者出錯時不能擋下真正的 bridge request。
          if (global.console) { global.console.error('JET request-start handler failed:', error); }
        }
      });

      global.chrome.webview.postMessage(request);
    });

    // 只對外公開 requestId，傳輸層的 pending 對照表不公開。要取消哪一個請求，由 onRequestStarted 的訂閱者依可取消的動作清單決定。
    promise.requestId = requestId;
    return promise;
  }

  function createRequestId() {
    if (global.crypto && typeof global.crypto.randomUUID === 'function') {
      return global.crypto.randomUUID();
    }

    return 'jet-' + Date.now().toString(36) + '-' + Math.random().toString(36).slice(2);
  }

  // request 有了結果（成功、失敗，或畫面卸載而放棄等待）時通知訂閱者。通知排在交出結果之前，
  // 所以接著送出的下一個 request 開始時，訂閱者已經知道上一個結束了。
  function notifyRequestFinished(requestId) {
    requestFinishedHandlers.slice().forEach(function (handler) {
      try {
        handler({ requestId: requestId });
      } catch (error) {
        // 追蹤 request 只是為了支援畫面上的取消功能，所以訂閱者出錯時，request 的結果仍要照常交出去。
        if (global.console) { global.console.error('JET request-finish handler failed:', error); }
      }
    });
  }

  // 主程式送往網頁的事件訂閱表。主程式的進度事件格式是 { event, requestId, data }，不屬於任何請求的事件沒有 requestId。
  var eventHandlers = Object.create(null);

  function receive(event) {
    var message = event.data;
    if (typeof message === 'string') {
      try {
        message = JSON.parse(message);
      } catch (error) {
        return;
      }
    }

    if (!message) {
      return;
    }

    if (message.event) {
      // 如果送出這則進度的請求已經有了結果，或根本不是這個畫面送的，這則進度就已經過時，交給畫面反而會蓋過下一項作業的進度。
      if (message.requestId && !pending[message.requestId]) {
        return;
      }
      var handlers = eventHandlers[message.event];
      if (handlers) {
        handlers.slice().forEach(function (handler) {
          try {
            handler(message.data);
          } catch (error) {
            // 單一訂閱者出錯時不能打斷其他訂閱者。進度事件只用來提示畫面，作業結果以請求的回應為準。
            if (global.console) { global.console.error('JET event handler failed:', error); }
          }
        });
      }
      return;
    }

    if (!message.requestId || !pending[message.requestId]) {
      return;
    }

    var callbacks = pending[message.requestId];
    delete pending[message.requestId];
    notifyRequestFinished(message.requestId);

    if (message.ok) {
      callbacks.resolve(message.data);
      return;
    }

    // 後端沒有附訊息時，改用非預期錯誤的固定說明，避免畫面出現英文或技術原文。
    var detail = message.error && message.error.message
      ? message.error.message
      : '發生非預期的錯誤，請再試一次。';

    // 把後端回傳的錯誤碼掛到 Error 物件上，讓 Ui.run 區分不同情境，例如 operation_in_progress 時改寫成另一項作業還在進行的提醒。
    var err = new Error(detail);
    err.code = message.error && message.error.code ? message.error.code : null;
    err.correlationId = typeof message.correlationId === 'string' ? message.correlationId : null;
    err.field = message.error && typeof message.error.field === 'string'
      ? message.error.field
      : null;
    // invalid_scenario 這類對得到條件列的錯誤會帶 details（group、rule、message），其他錯誤的 details 是 null。
    err.details = message.error && Array.isArray(message.error.details) ? message.error.details : null;
    callbacks.reject(err);
  }

  // WebView 卸載後，主程式不可能再回應這些請求，所以逐筆刪除並 reject，避免 pending 的 Promise 永遠等不到結果。
  // bridge_unloaded 只表示前端傳輸層的狀態，後端不會送出這個錯誤碼。
  function rejectAllPending() {
    Object.keys(pending).forEach(function (requestId) {
      var callbacks = pending[requestId];
      delete pending[requestId];
      notifyRequestFinished(requestId);
      var error = new Error('畫面在動作完成前重新載入，無法確認這個動作的結果。');
      error.code = 'bridge_unloaded';
      callbacks.reject(error);
    });
  }

  if (isReady() && typeof global.chrome.webview.addEventListener === 'function') {
    global.chrome.webview.addEventListener('message', receive);
  }
  if (typeof global.addEventListener === 'function') {
    global.addEventListener('pagehide', rejectAllPending);
  }

  // 正式契約中的 action。
  // 新增 action 時要先加進這份清單，UI 才能呼叫 JetApi.<method>。
  var SUPPORTED_ACTIONS = [
    'system.ping',
    'operation.cancel',
    'system.whoAmI',
    'project.listLocal',
    'project.create',
    'project.update',
    'project.load',
    'project.delete',
    'project.deletePreview',
    'project.saveProgress',
    'project.releaseLock',
    'project.loadDemo',
    'demo.exportGlFile',
    'demo.exportTbFile',
    'demo.exportAccountMappingFile',
    'demo.exportAuthorizedPreparerFile',
    'import.gl.fromFile',
    'import.tb.fromFile',
    'import.accountMapping.fromFile',
    'accountCategory.save',
    'accountMapping.save',
    'import.authorizedPreparer.fromFile',
    'import.authorizedPreparer.clear',
    'import.inspectFile',
    'import.previewFile',
    'import.holiday',
    'import.makeupDay',
    'import.holiday.fromFile',
    'import.makeupDay.fromFile',
    'calendar.setNonWorkingDays',
    'mapping.valueProfile',
    'mapping.restoreDraft',
    'mapping.commit.gl',
    'mapping.commit.tb',
    'validate.run',
    'prescreen.run',
    'filter.preview',
    'filter.commit',
    'filter.scenario.save',
    'filter.scenario.remove',
    'filter.scenario.recheck',
    'filter.scenario.rename',
    'query.dataPreview',
    'query.completenessDiffPage',
    'query.voucherBalancePage',
    'query.blankRecordsPage',
    'query.sourceQualityPage',
    'query.filterHitsPage',
    'query.filterVoucherPage',
    'query.filterVoucherRowsPage',
    'query.accountMappingBlankPage',
    'query.accountMappingDifferencePage',
    'query.accountMappingPage',
    'query.prescreenPage',
    'query.infSamplePage',
    'query.highRiskSummaryScenarios',
    'query.highRiskSummaryVoucherPage',
    'query.highRiskSummaryRowPage',
    'export.validationReports',
    'export.prescreenReport',
    'export.criteriaSelectionReport',
    'export.workingPaperStream',
    'export.accountMappingTemplate',
    'log.append',
    'log.recent',
    'support.log.export',
    'host.selectFile',
    'host.selectFiles',
    'host.openFolder',
    'host.exitApp',
    'dev.db.overview',
    'dev.db.tableData',
    'dev.log.exportFile'
  ];

  // 將 action 名稱轉成小駝峰（lowerCamelCase）方法名稱：第一段維持小寫，後續各段首字母大寫，
  // 例如 mapping.commit.gl 會轉成 mappingCommitGl。
  function toMethodName(action) {
    var parts = action.split('.');
    var name = parts[0];
    for (var i = 1; i < parts.length; i++) {
      name += parts[i].charAt(0).toUpperCase() + parts[i].slice(1);
    }
    return name;
  }

  // 訂閱主程式送往網頁的進度事件，事件觸發時 handler 會收到 data 物件。
  function on(eventName, handler) {
    (eventHandlers[eventName] = eventHandlers[eventName] || []).push(handler);
  }

  function off(eventName, handler) {
    var handlers = eventHandlers[eventName];
    if (!handlers) { return; }
    var index = handlers.indexOf(handler);
    if (index >= 0) { handlers.splice(index, 1); }
  }

  // UI 可以用這個和傳輸方式無關的通知，追蹤真正送出的 request。如果 JetApi 的 promise 已經接過 .then()，
  // 最外層的 promise 就不再帶 requestId 屬性，這時仍然可以用這個通知追蹤。
  function onRequestStarted(handler) {
    requestStartedHandlers.push(handler);
  }

  // request 有了結果時通知訂閱者，handler 收到 { requestId }。這個通知和 onRequestStarted 成對，UI 用它得知取消鈕對準的 request 已經結束。
  function onRequestFinished(handler) {
    requestFinishedHandlers.push(handler);
  }

  var JetApi = {
    NOT_READY_MESSAGE: NOT_READY_MESSAGE,
    isReady: isReady,
    invoke: invoke,
    on: on,
    off: off,
    onRequestStarted: onRequestStarted,
    onRequestFinished: onRequestFinished
  };

  SUPPORTED_ACTIONS.forEach(function (action) {
    JetApi[toMethodName(action)] = function (payload) {
      return invoke(action, payload);
    };
  });

  global.JetApi = JetApi;
})(window);
