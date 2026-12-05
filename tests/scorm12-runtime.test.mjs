import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const source = readFileSync(new URL('../Samples/TemplateLibrary/runtimes/scorm12/1.0.0/course.js', import.meta.url), 'utf8');

class SessionStore {
  values = new Map();
  get length() { return this.values.size; }
  key(index) { return [...this.values.keys()][index] ?? null; }
  getItem(key) { return this.values.get(key) ?? null; }
  setItem(key, value) { this.values.set(key, String(value)); }
  removeItem(key) { this.values.delete(key); }
}

function node(attributes = {}) {
  const values = { ...attributes };
  return {
    hidden: true,
    textContent: '',
    listeners: {},
    getAttribute: name => values[name] ?? null,
    setAttribute: (name, value) => { values[name] = String(value); },
    addEventListener(type, handler) { this.listeners[type] = handler; }
  };
}

function createCourse({ api = false, store = new SessionStore(), page = 'q1', total = 2,
  pages = 'q1,q2', correctId = 'yes', setFailure = null, commitFailure = false, finishFailure = false,
  storageUnavailable = false, pageKind = 'quiz' } = {}) {
  const error = node();
  const feedback = node();
  const choices = [
    { value: 'yes', checked: false, getAttribute: name => name === 'data-correct' && correctId === 'yes' ? 'true' : 'false' },
    { value: 'no', checked: false, getAttribute: name => name === 'data-correct' && correctId === 'no' ? 'true' : 'false' }
  ];
  const form = node({
    'data-course': 'course', 'data-page': page, 'data-total': String(total), 'data-pages': pages,
    'data-correct-feedback': 'Correct.', 'data-incorrect-feedback': 'Incorrect.'
  });
  form.querySelector = selector => selector === '[data-quiz-error]' ? error :
    selector === '[data-quiz-feedback]' ? feedback : null;
  form.querySelectorAll = selector => selector === 'input[type="radio"]' ? choices : [];
  const coursePage = node({ 'data-course': 'course', 'data-total': String(total), 'data-pages': pages });
  const completion = node();
  const finish = node();
  const calls = [];
  let lastError = '0';
  const win = {
    parent: null, opener: null, listeners: {}, sessionStorage: store,
    addEventListener(type, handler) { this.listeners[type] = handler; }
  };
  win.parent = win;
  if (storageUnavailable) {
    Object.defineProperty(win, 'sessionStorage', { get() { throw new Error('blocked'); } });
  }
  if (api) {
    win.API = {
      LMSInitialize: () => { calls.push(['initialize']); return 'true'; },
      LMSGetLastError: () => lastError,
      LMSGetErrorString: code => `error ${code}`,
      LMSGetValue: () => 'not attempted',
      LMSSetValue: (key, value) => {
        calls.push(['set', key, value]);
        if (setFailure === key) { lastError = '101'; return 'false'; }
        lastError = '0';
        return 'true';
      },
      LMSCommit: () => { calls.push(['commit']); lastError = commitFailure ? '101' : '0'; return !commitFailure; },
      LMSFinish: () => { calls.push(['finish']); lastError = finishFailure ? '101' : '0'; return !finishFailure; }
    };
  }
  const document = {
    listeners: {},
    querySelector: selector => selector === '[data-scorm-course]' && pageKind === 'legacy' ? coursePage :
      selector === '.course-page[data-course]' && pageKind !== 'legacy' ? coursePage :
      selector === '.completion-status' ? completion : null,
    querySelectorAll: selector => selector === '[data-quiz-form]' ? (pageKind === 'quiz' ? [form] : []) :
      selector === '[data-action="finish-course"]' ? [finish] : [],
    addEventListener(type, handler) { this.listeners[type] = handler; }
  };
  runInNewContext(source, { window: win, document, console, Date, Math, JSON, Number, Array, String, Error });
  document.listeners.DOMContentLoaded();
  return {
    store, form, choices, error, feedback, completion, finish, calls, window: win,
    select(value) { choices.forEach(choice => { choice.checked = choice.value === value; }); },
    submit() { form.listeners.submit.call(form, { preventDefault() {} }); },
    finishCourse() { win.markCourseComplete?.(); }
  };
}

test('requires a choice and replaces the latest submitted result; preview is explicit', () => {
  const course = createCourse({ api: false });
  course.submit();
  assert.match(course.error.textContent, /select an answer/i);
  assert.equal([...course.store.values.keys()].some(key => key.startsWith('scorm12-quiz-result:')), false);

  course.select('no');
  course.submit();
  assert.equal(course.feedback.textContent, 'Incorrect. Current score: 0%. Preview only; no result was recorded by an LMS.');

  course.select('yes');
  course.submit();
  assert.equal(course.feedback.textContent, 'Correct. Current score: 50%. Preview only; no result was recorded by an LMS.');
  assert.equal(course.store.getItem('scorm12-quiz-result:course:' +
    course.store.getItem('scorm12-quiz-run:course') + ':q1'), '{"selectedId":"yes","correct":true}');
});

test('SCORM finish reports latest scores, counts unanswered pages wrong, and clears state on success', () => {
  const course = createCourse({ api: true });
  course.select('yes');
  course.submit();
  course.finishCourse();
  const scoreCalls = course.calls.filter(call => call[0] === 'set').map(call => call.slice(1));
  assert.deepEqual(scoreCalls.slice(-4), [
    ['cmi.core.score.min', '0'],
    ['cmi.core.score.max', '100'],
    ['cmi.core.score.raw', '50'],
    ['cmi.core.lesson_status', 'completed']
  ]);
  assert.deepEqual(course.calls.slice(-2).map(call => call[0]), ['commit', 'finish']);
  assert.match(course.completion.textContent, /score \(50%\).*LMS/i);
  assert.equal(course.store.getItem('scorm12-quiz-run:course'), null);
});

test('quiz state and SCORM session survive informational and legacy pages', () => {
  const store = new SessionStore();
  const first = createCourse({ api: true, store, total: 1, pages: 'q1', pageKind: 'info' });
  assert.equal(first.calls.filter(call => call[0] === 'initialize').length, 1);
  const quiz = createCourse({ api: true, store, total: 1, pages: 'q1' });
  assert.equal(quiz.calls.some(call => call[0] === 'initialize'), false);
  quiz.select('yes');
  quiz.submit();
  const run = store.getItem('scorm12-quiz-run:course');

  const info = createCourse({ api: true, store, total: 1, pages: 'q1', pageKind: 'info' });
  assert.equal(info.calls.some(call => call[0] === 'initialize'), false);
  assert.equal(store.getItem('scorm12-quiz-run:course'), run);

  const legacy = createCourse({ api: true, store, total: 1, pages: 'q1', pageKind: 'legacy' });
  assert.equal(legacy.calls.some(call => call[0] === 'initialize'), false);
  legacy.finishCourse();
  assert.deepEqual(legacy.calls.filter(call => call[0] === 'set').slice(-4).map(call => call.slice(1)), [
    ['cmi.core.score.min', '0'],
    ['cmi.core.score.max', '100'],
    ['cmi.core.score.raw', '100'],
    ['cmi.core.lesson_status', 'completed']
  ]);
  assert.match(legacy.completion.textContent, /score \(100%\).*LMS/i);
});

test('SCORM set failure preserves answers for retry and never commits or finishes', () => {
  const course = createCourse({ api: true, setFailure: 'cmi.core.score.raw' });
  course.select('yes');
  course.submit();
  course.finishCourse();
  assert.match(course.completion.textContent, /score.raw update failed/i);
  assert.equal(course.calls.some(call => call[0] === 'commit' || call[0] === 'finish'), false);
  assert.notEqual(course.store.getItem('scorm12-quiz-run:course'), null);
});

test('SCORM commit and finish failures retain submitted quiz state', () => {
  for (const options of [{ commitFailure: true }, { finishFailure: true }]) {
    const course = createCourse({ api: true, ...options });
    course.select('yes');
    course.submit();
    course.finishCourse();
    assert.notEqual(course.store.getItem('scorm12-quiz-run:course'), null);
    if (options.commitFailure)
      assert.equal(course.calls.some(call => call[0] === 'finish'), false);
    else
      assert.match(course.completion.textContent, /may be committed/i);
  }
});

test('non-quiz courses do not write assessment score fields', () => {
  const course = createCourse({ api: true, total: 0, pages: '' });
  course.finishCourse();
  assert.equal(course.calls.some(call => call[0] === 'set' && call[1].startsWith('cmi.core.score.')), false);
  assert.match(course.completion.textContent, /completion.*LMS/i);
});

test('unavailable browser storage is reported and prevents recording a quiz attempt', () => {
  const course = createCourse({ storageUnavailable: true });
  course.select('yes');
  course.submit();
  assert.match(course.error.textContent, /storage is unavailable/i);
  assert.equal(course.window.markCourseComplete, undefined);
});
