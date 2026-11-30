// Shared course behaviour, loaded on every page.
(function () {
  "use strict";

  var PREVIEW_MESSAGE = "Course finished in preview mode. No LMS completion was recorded.";
  var ACTIVE_KEY = "scorm12-active";
  var NAVIGATION_KEY = "scorm12-internal-navigation";
  var runtimeError = null;
  var api = null;

  function showStatus(message) {
    var el = document.querySelector(".completion-status");
    if (!el) { return; }
    el.textContent = message;
    el.hidden = false;
  }

  function findApi() {
    var current = window;
    for (var depth = 0; depth < 500; depth++) {
      try {
        if (current.API) { return current.API; }
        if (current.parent === current) { break; }
        current = current.parent;
      } catch (e) {
        break;
      }
    }

    current = window.opener;
    for (var openerDepth = 0; current && openerDepth < 500; openerDepth++) {
      try {
        if (current.API) { return current.API; }
        if (current.parent === current) { break; }
        current = current.parent;
      } catch (e) {
        break;
      }
    }
    return null;
  }

  function succeeded(result) {
    return result === true || result === "true";
  }

  function hasNoError() {
    var code = api.LMSGetLastError();
    return code === 0 || code === "0";
  }

  function runtimeMessage(operation) {
    var code = api.LMSGetLastError();
    var detail = api.LMSGetErrorString(code);
    return operation + " failed" + (detail ? ": " + detail : " (error " + code + ")");
  }

  function initializeRuntime() {
    api = findApi();
    if (!api) { return; }
    var requiredMethods = ["LMSInitialize", "LMSGetLastError", "LMSGetErrorString",
      "LMSGetValue", "LMSSetValue", "LMSCommit", "LMSFinish"];
    for (var methodIndex = 0; methodIndex < requiredMethods.length; methodIndex++) {
      if (typeof api[requiredMethods[methodIndex]] !== "function") {
        runtimeError = "SCORM API is present but does not implement " + requiredMethods[methodIndex] + ".";
        showStatus(runtimeError);
        return;
      }
    }

    var storage;
    try {
      storage = window.sessionStorage;
      storage.setItem("scorm12-storage-check", "true");
      storage.removeItem("scorm12-storage-check");
    } catch (e) {
      runtimeError = "SCORM could not maintain its session across course pages: browser session storage is unavailable.";
      showStatus(runtimeError);
      return;
    }

    var alreadyInitialized = storage.getItem(ACTIVE_KEY) === "true";
    if (alreadyInitialized) {
      storage.removeItem(NAVIGATION_KEY);
    } else {
      if (!succeeded(api.LMSInitialize(""))) {
        runtimeError = runtimeMessage("SCORM initialization");
        showStatus(runtimeError);
        return;
      }
      storage.setItem(ACTIVE_KEY, "true");

      var status = api.LMSGetValue("cmi.core.lesson_status");
      if (hasNoError() && (!status || status === "not attempted")) {
        if (!succeeded(api.LMSSetValue("cmi.core.lesson_status", "incomplete"))) {
          runtimeError = runtimeMessage("SCORM status update");
          showStatus(runtimeError);
        }
      }
    }

    window.markCourseComplete = function () {
      if (!succeeded(api.LMSSetValue("cmi.core.lesson_status", "completed"))) {
        runtimeError = runtimeMessage("SCORM completion update");
      } else if (!succeeded(api.LMSCommit(""))) {
        runtimeError = runtimeMessage("SCORM commit");
      }

      var finishSucceeded = succeeded(api.LMSFinish(""));
      if (!finishSucceeded && !runtimeError) {
        runtimeError = runtimeMessage("SCORM finish");
      }
      if (finishSucceeded) {
        storage.removeItem(ACTIVE_KEY);
        storage.removeItem(NAVIGATION_KEY);
      }
      if (runtimeError) {
        showStatus(runtimeError);
        return false;
      }
      showStatus("Course completion recorded by the LMS.");
      return true;
    };

    document.addEventListener("click", function (event) {
      if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) { return; }
      var link = event.target;
      while (link && link !== document) {
        if (link.tagName === "A" && (link.rel === "next" || link.rel === "prev")
            && (!link.target || link.target === "_self")) {
          storage.setItem(NAVIGATION_KEY, "true");
          return;
        }
        link = link.parentNode;
      }
    });

    window.addEventListener("beforeunload", function () {
      if (storage.getItem(ACTIVE_KEY) !== "true") { return; }
      if (storage.getItem(NAVIGATION_KEY) === "true") {
        api.LMSCommit("");
        return;
      }
      api.LMSCommit("");
      if (succeeded(api.LMSFinish(""))) {
        storage.removeItem(ACTIVE_KEY);
      }
    });
  }

  // The single application-owned completion handler.
  function handleCourseFinish() {
    if (typeof window.markCourseComplete === "function") {
      window.markCourseComplete();
      return;
    }
    showStatus(runtimeError || PREVIEW_MESSAGE);
  }

  document.addEventListener("DOMContentLoaded", function () {
    initializeRuntime();
    var buttons = document.querySelectorAll('[data-action="finish-course"]');
    for (var i = 0; i < buttons.length; i++) {
      buttons[i].addEventListener("click", handleCourseFinish);
    }
  });
})();
