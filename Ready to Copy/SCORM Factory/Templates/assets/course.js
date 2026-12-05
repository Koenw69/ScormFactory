// Shared course behaviour, loaded on every page.
(function () {
  "use strict";

  var PREVIEW_MESSAGE = "Course finished in preview mode. No LMS completion was recorded.";
  var ACTIVE_KEY = "scorm12-active";
  var ACTIVE_COURSE_KEY = "scorm12-active-course";
  var NAVIGATION_KEY = "scorm12-internal-navigation";
  var QUIZ_RUN_PREFIX = "scorm12-quiz-run:";
  var QUIZ_RESULT_PREFIX = "scorm12-quiz-result:";
  var runtimeError = null;
  var api = null;
  var apiReady = false;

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

  function getQuizStorage() {
    try {
      var storage = window.sessionStorage;
      storage.setItem("scorm12-storage-check", "true");
      storage.removeItem("scorm12-storage-check");
      return storage;
    } catch (e) {
      return null;
    }
  }

  function quizRunKey(courseId) {
    return QUIZ_RUN_PREFIX + courseId;
  }

  function quizResultKey(courseId, runId, pageId) {
    return QUIZ_RESULT_PREFIX + courseId + ":" + runId + ":" + pageId;
  }

  function getCourseMetadata() {
    return document.querySelector("[data-scorm-course]") || document.querySelector(".course-page[data-course]");
  }

  function clearCourseQuizResults(storage, courseId) {
    var prefix = QUIZ_RESULT_PREFIX + courseId + ":";
    var keys = [];
    for (var index = 0; index < storage.length; index++) {
      var key = storage.key(index);
      if (key && key.indexOf(prefix) === 0) { keys.push(key); }
    }
    for (var removeIndex = 0; removeIndex < keys.length; removeIndex++) {
      storage.removeItem(keys[removeIndex]);
    }
    storage.removeItem(quizRunKey(courseId));
  }

  function showQuizError(form, message) {
    var error = form.querySelector("[data-quiz-error]");
    if (!error) { return; }
    error.textContent = message;
    error.hidden = false;
  }

  function showQuizResult(form, record, restored) {
    var error = form.querySelector("[data-quiz-error]");
    var feedback = form.querySelector("[data-quiz-feedback]");
    if (!feedback) { return; }
    if (error) { error.hidden = true; error.textContent = ""; }
    var choices = form.querySelectorAll('input[type="radio"]');
    for (var i = 0; i < choices.length; i++) {
      choices[i].checked = choices[i].value === record.selectedId;
    }
    feedback.textContent = record.correct
      ? form.getAttribute("data-correct-feedback")
      : form.getAttribute("data-incorrect-feedback");
    feedback.hidden = false;
    var score = currentQuizScore(form, record.storage, record.runId);
    feedback.textContent += " Current score: " + score + "%.";
    if (!apiReady) {
      feedback.textContent += " Preview only; no result was recorded by an LMS.";
    } else if (restored) {
      feedback.textContent += " Your last submitted answer was restored.";
    }
  }

  function currentQuizScore(form, storage, runId) {
    var total = Number(form.getAttribute("data-total"));
    var courseId = form.getAttribute("data-course");
    var pageList = form.getAttribute("data-pages");
    var pages = pageList ? pageList.split(",") : [];
    if (!Number.isInteger(total) || total < 1 || !Array.isArray(pages) || pages.length !== total) {
      throw new Error("The quiz page list does not match the course.");
    }
    var correct = 0;
    for (var i = 0; i < pages.length; i++) {
      var saved = storage.getItem(quizResultKey(courseId, runId, pages[i]));
      if (saved) {
        var result = JSON.parse(saved);
        if (result && result.correct === true) { correct++; }
      }
    }
    return Math.floor((100 * correct / total) + 0.5);
  }

  function initializeQuizForms() {
    var forms = document.querySelectorAll("[data-quiz-form]");
    var coursePage = getCourseMetadata();
    if (!coursePage || Number(coursePage.getAttribute("data-total")) < 1) { return; }
    var storage = getQuizStorage();
    if (!storage) {
      for (var unavailable = 0; unavailable < forms.length; unavailable++) {
        showQuizError(forms[unavailable], "Browser session storage is unavailable. This answer cannot be saved.");
      }
      for (var disabled = 0; disabled < forms.length; disabled++) {
        forms[disabled].addEventListener("submit", function (event) {
          event.preventDefault();
          showQuizError(this, "Browser session storage is unavailable. This answer cannot be saved.");
        });
      }
      return;
    }

    var courseId = coursePage.getAttribute("data-course");
    var runKey = quizRunKey(courseId);
    var runId = storage.getItem(runKey);
    if (!runId) {
      runId = String(Date.now()) + "-" + String(Math.random()).slice(2);
      try {
        storage.setItem(runKey, runId);
      } catch (e) {
        for (var failed = 0; failed < forms.length; failed++) {
          showQuizError(forms[failed], "The quiz session could not be saved. Check browser storage and try again.");
        }
        return;
      }
    }
    if (!forms.length) { return; }

    for (var index = 0; index < forms.length; index++) {
      (function (form) {
        if (form.getAttribute("data-course") !== courseId) {
          showQuizError(form, "Quiz pages from different courses cannot be combined.");
          return;
        }
        try {
          var saved = storage.getItem(quizResultKey(courseId, runId, form.getAttribute("data-page")));
          if (saved) {
            var record = JSON.parse(saved);
            if (record && typeof record.correct === "boolean" && typeof record.selectedId === "string") {
              showQuizResult(form, { correct: record.correct, selectedId: record.selectedId,
                storage: storage, runId: runId }, true);
            } else {
              throw new Error("Saved quiz answer has an invalid format.");
            }
          }
        } catch (e) {
          showQuizError(form, "The previous answer could not be restored. Submit your answer again.");
        }

        form.addEventListener("submit", function (event) {
          event.preventDefault();
          var error = form.querySelector("[data-quiz-error]");
          if (error) { error.hidden = true; error.textContent = ""; }
          var selected = null;
          var correct = null;
          var choices = form.querySelectorAll('input[type="radio"]');
          for (var choiceIndex = 0; choiceIndex < choices.length; choiceIndex++) {
            if (choices[choiceIndex].checked) { selected = choices[choiceIndex]; }
            if (choices[choiceIndex].getAttribute("data-correct") === "true") { correct = choices[choiceIndex]; }
          }
          if (!selected) {
            showQuizError(form, "Select an answer before submitting.");
            return;
          }
          if (!correct) {
            showQuizError(form, "This question has no valid correct answer. Contact the course author.");
            return;
          }
          var record = { selectedId: selected.value, correct: selected.value === correct.value };
          try {
            storage.setItem(quizResultKey(courseId, runId, form.getAttribute("data-page")), JSON.stringify(record));
          } catch (e) {
            showQuizError(form, "Your answer could not be saved in this browser session. Check storage and try again.");
            return;
          }
          showQuizResult(form, { correct: record.correct, selectedId: record.selectedId,
            storage: storage, runId: runId }, false);
        });
      })(forms[index]);
    }
  }

  function clearQuizSession(storage, form) {
    var courseId = form.getAttribute("data-course");
    var runId = storage.getItem(quizRunKey(courseId));
    if (!runId) { return; }
    var pageList = form.getAttribute("data-pages");
    var pages = pageList ? pageList.split(",") : [];
    for (var i = 0; i < pages.length; i++) {
      storage.removeItem(quizResultKey(courseId, runId, pages[i]));
    }
    storage.removeItem(quizRunKey(courseId));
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

    var storage = getQuizStorage();
    if (!storage) {
      runtimeError = "SCORM could not maintain its session across course pages: browser session storage is unavailable.";
      showStatus(runtimeError);
      return;
    }

    var coursePage = getCourseMetadata();
    var courseId = coursePage ? coursePage.getAttribute("data-course") : "";
    var alreadyInitialized = storage.getItem(ACTIVE_KEY) === "true" &&
      storage.getItem(ACTIVE_COURSE_KEY) === courseId;
    if (alreadyInitialized) {
      storage.removeItem(NAVIGATION_KEY);
    } else {
      if (courseId) { clearCourseQuizResults(storage, courseId); }
      if (!succeeded(api.LMSInitialize(""))) {
        runtimeError = runtimeMessage("SCORM initialization");
        showStatus(runtimeError);
        return;
      }
      storage.setItem(ACTIVE_KEY, "true");
      storage.setItem(ACTIVE_COURSE_KEY, courseId);

      var status = api.LMSGetValue("cmi.core.lesson_status");
      if (hasNoError() && (!status || status === "not attempted")) {
        if (!succeeded(api.LMSSetValue("cmi.core.lesson_status", "incomplete"))) {
          runtimeError = runtimeMessage("SCORM status update");
          showStatus(runtimeError);
          return;
        }
      }
    }

    apiReady = true;
    window.markCourseComplete = function () {
      var coursePage = getCourseMetadata();
      var totalQuizPages = coursePage ? Number(coursePage.getAttribute("data-total")) : 0;
      var quizScore = null;
      var quizStorage = null;
      if (totalQuizPages > 0) {
        quizStorage = getQuizStorage();
        if (!quizStorage) {
          showStatus("Browser session storage is unavailable; no score or completion was recorded.");
          return false;
        }
        var courseId = coursePage.getAttribute("data-course");
        var runId = quizStorage.getItem(quizRunKey(courseId));
        if (!runId) {
          showStatus("The quiz session is unavailable; no score or completion was recorded.");
          return false;
        }
        try {
          quizScore = currentQuizScore(coursePage, quizStorage, runId);
        } catch (e) {
          showStatus("The quiz score could not be calculated; no score or completion was recorded.");
          return false;
        }
        var scoreValues = [
          ["cmi.core.score.min", "0"],
          ["cmi.core.score.max", "100"],
          ["cmi.core.score.raw", String(quizScore)]
        ];
        for (var scoreIndex = 0; scoreIndex < scoreValues.length; scoreIndex++) {
          if (!succeeded(api.LMSSetValue(scoreValues[scoreIndex][0], scoreValues[scoreIndex][1])) || !hasNoError()) {
            showStatus(runtimeMessage("SCORM " + scoreValues[scoreIndex][0] + " update") +
              ". The score and completion were not recorded; submit may be retried.");
            return false;
          }
        }
      }

      if (!succeeded(api.LMSSetValue("cmi.core.lesson_status", "completed")) || !hasNoError()) {
        runtimeError = runtimeMessage("SCORM completion update");
        showStatus(runtimeError + ". Completion was not recorded; retry when the LMS session is available.");
        return false;
      }
      if (!succeeded(api.LMSCommit("")) || !hasNoError()) {
        runtimeError = runtimeMessage("SCORM commit");
        showStatus(runtimeError + ". Completion was not recorded; retry when the LMS session is available.");
        return false;
      }
      if (!succeeded(api.LMSFinish("")) || !hasNoError()) {
        runtimeError = runtimeMessage("SCORM finish");
        showStatus(runtimeError + ". The LMS result may be committed, but local quiz state was kept for a retry.");
        return false;
      }
      storage.removeItem(ACTIVE_KEY);
      storage.removeItem(ACTIVE_COURSE_KEY);
      storage.removeItem(NAVIGATION_KEY);
      if (quizStorage && totalQuizPages > 0) {
        try {
          clearQuizSession(quizStorage, coursePage);
        } catch (e) {
          showStatus("The LMS recorded completion, but local quiz-session data could not be cleared.");
          return false;
        }
      }
      showStatus(totalQuizPages > 0
        ? "Course completion and score (" + quizScore + "%) recorded by the LMS."
        : "Course completion recorded by the LMS.");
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
        storage.removeItem(ACTIVE_COURSE_KEY);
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
    initializeQuizForms();
    var buttons = document.querySelectorAll('[data-action="finish-course"]');
    for (var i = 0; i < buttons.length; i++) {
      buttons[i].addEventListener("click", handleCourseFinish);
    }
  });
})();
