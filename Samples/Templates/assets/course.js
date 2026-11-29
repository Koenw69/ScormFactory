// Shared course behaviour, loaded on every page.
//
// DEVELOPER NOTE: Future SCORM integration must explicitly handle runtime lifecycle
// across navigation between separate HTML documents. Do not assume a JavaScript
// runtime stays initialized after changing pages.
(function () {
  "use strict";

  var PREVIEW_MESSAGE = "Course finished in preview mode. No LMS completion was recorded.";

  // The single application-owned completion handler.
  function handleCourseFinish() {
    if (typeof window.markCourseComplete === "function") {
      window.markCourseComplete();
      return;
    }
    showStatus(PREVIEW_MESSAGE);
  }

  function showStatus(message) {
    var el = document.querySelector(".completion-status");
    if (!el) { return; }
    el.textContent = message;
    el.hidden = false;
  }

  document.addEventListener("DOMContentLoaded", function () {
    var buttons = document.querySelectorAll('[data-action="finish-course"]');
    for (var i = 0; i < buttons.length; i++) {
      buttons[i].addEventListener("click", handleCourseFinish);
    }
  });
})();
