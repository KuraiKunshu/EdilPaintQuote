import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
import { isBusinessTime, photoDispatchInput, SYNC_CRON, TEN_MINUTE_CRON, PHOTO_RECOVERY_CRON } from './business-hours.mjs';

for (const [utc, expected] of [
  ['2026-11-23T05:59:59Z', false], ['2026-11-23T06:00:00Z', true],
  ['2026-11-23T16:59:59Z', true], ['2026-11-23T17:00:00Z', false],
  ['2026-11-21T12:00:00Z', false], ['2026-11-22T12:00:00Z', false],
  ['2026-07-20T04:59:59Z', false], ['2026-07-20T05:00:00Z', true],
  ['2026-07-20T16:00:00Z', false],
]) test('Italian business-time boundary ' + utc, () => assert.equal(isBusinessTime(utc), expected));

test('webhook cannot select recovery, another card without its ticket, or work outside office hours', () => {
  const body = { cardId: '64a111111111111111111111', dispatchToken: 'A'.repeat(64), mode: 'recovery' };
  assert.deepEqual(photoDispatchInput(body, '2026-11-21T12:00:00Z'), []);
  assert.deepEqual(photoDispatchInput({ ...body, dispatchToken: '' }, '2026-11-23T12:00:00Z'), []);
  assert.deepEqual(photoDispatchInput({ ...body, cardId: "' OR true--" }, '2026-11-23T12:00:00Z'), []);
  assert.equal(photoDispatchInput(body, '2026-11-23T12:00:00Z')[0].json.mode, 'dispatch');
});

test('generated workflows replace one-minute polling and restrict schedules to working days', () => {
  const photo = JSON.parse(fs.readFileSync(new URL('./photo-workflow.json', import.meta.url)));
  const sync = JSON.parse(fs.readFileSync(new URL('./trello-to-neon.workflow.json', import.meta.url)));
  assert.equal(photo.settings.timezone, 'Europe/Rome');
  assert.equal(sync.settings.timezone, 'Europe/Rome');
  const schedules = photo.nodes.filter(node => node.type.endsWith('.scheduleTrigger'));
  assert.equal(schedules.length, 1);
  assert.equal(schedules[0].parameters.rule.interval[0].expression, PHOTO_RECOVERY_CRON);
  assert.equal(sync.nodes.find(node => node.type.endsWith('.scheduleTrigger')).parameters.rule.interval[0].expression, SYNC_CRON);
  assert.equal(TEN_MINUTE_CRON, '0 */10 7-17 * * 1-5');
  const webhook = photo.nodes.find(node => node.type.endsWith('.webhook'));
  assert.equal(webhook.parameters.httpMethod, 'POST');
  assert.equal(webhook.parameters.options.responseCode.values.responseCode, 'customCode');
  assert.equal(webhook.parameters.options.responseCode.values.customCode, 202);
  assert.equal(photo.connections[webhook.name].main[0][0].node, 'Valida richiesta e orario');
  for (const utc of ['2026-11-21T12:00:00Z', '2026-11-23T17:00:00Z']) {
    const FixedDate = class extends Date { constructor(...args) { super(...(args.length ? args : [utc])); } };
    const code = photo.nodes.find(node => node.name === 'Valida richiesta e orario').parameters.jsCode;
    const output = vm.runInNewContext('(function(){' + code + '\n})()', {
      Date: FixedDate, Intl, $input: { all: () => [{ json: { body: { cardId: '64a111111111111111111111', dispatchToken: 'A'.repeat(64) } } }] },
    });
    assert.equal(output.length, 0, 'Closed-time requests must stop before the database claim');
    const config = sync.nodes.find(node => node.name === 'Configurazione').parameters.jsCode;
    assert.equal(vm.runInNewContext('(function(){' + config + '\n})()', { Date: FixedDate, Intl }).length, 0);
  }
});
