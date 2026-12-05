import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';
import { test } from 'node:test';
import assert from 'node:assert/strict';

const script = readFileSync(new URL('../Samples/TemplateLibrary/components/accordion/1.0.0/accordion.js', import.meta.url), 'utf8');

test('sections start collapsed and toggle independently', () => {
  const panels = [{ hidden: false }, { hidden: false }];
  const buttons = panels.map((_, index) => {
    const attributes = { 'aria-controls': `panel-${index}`, 'aria-expanded': 'true' };
    return {
      getAttribute: name => attributes[name],
      setAttribute: (name, value) => { attributes[name] = value; },
      addEventListener: (type, handler) => { if (type === 'click') buttons[index].click = handler; }
    };
  });
  const document = {
    querySelectorAll: selector => selector === '.accordion-trigger' ? buttons : [],
    getElementById: id => panels[Number(id.at(-1))]
  };
  runInNewContext(script, { document, console });
  assert.deepEqual(panels.map(panel => panel.hidden), [true, true]);
  assert.deepEqual(buttons.map(button => button.getAttribute('aria-expanded')), ['false', 'false']);
  buttons[0].click();
  buttons[1].click();
  assert.deepEqual(panels.map(panel => panel.hidden), [false, false]);
  assert.deepEqual(buttons.map(button => button.getAttribute('aria-expanded')), ['true', 'true']);
  buttons[0].click();
  assert.deepEqual(panels.map(panel => panel.hidden), [true, false]);
  assert.deepEqual(buttons.map(button => button.getAttribute('aria-expanded')), ['false', 'true']);
});

test('missing panel is reported without disabling other sections', () => {
  const messages = [];
  const button = {
    getAttribute: () => 'missing',
    setAttribute: () => assert.fail('missing panel should not change state'),
    addEventListener: () => assert.fail('missing panel should not register a handler')
  };
  runInNewContext(script, {
    document: { querySelectorAll: () => [button], getElementById: () => null },
    console: { error: (...args) => messages.push(args) }
  });
  assert.match(messages[0][0], /panel not found/i);
});
