const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { test } = require('node:test');

const source = fs.readFileSync(path.resolve(__dirname, '..', 'pr-automation.yml'), 'utf8');
const match = [...source.matchAll(/          script: \|\r?\n((?:            .*(?:\r?\n|$)|\r?\n)+)/g)][1]?.[1];
assert.ok(match, 'Missing milestone script in pr-automation.yml');
const AsyncFunction = Object.getPrototypeOf(async () => {}).constructor;
const milestoneScript = new AsyncFunction(
  'context', 'github', 'core', match.replace(/^            /gm, ''));

async function run(existingMilestone) {
  const updates = [];
  const messages = [];
  const github = {
    paginate: async (method, args) => {
      assert.equal(method, github.rest.issues.listMilestones);
      assert.deepEqual(args, {
        owner: 'gitextensions',
        repo: 'gitextensions',
        state: 'open',
        per_page: 100,
      });
      return [{ number: 92, title: 'vNext' }];
    },
    rest: {
      issues: {
        listMilestones: () => {},
        update: async args => updates.push(args),
      },
    },
  };

  await milestoneScript(
    {
      repo: { owner: 'gitextensions', repo: 'gitextensions' },
      payload: { pull_request: { number: 13510, milestone: existingMilestone } },
    },
    github,
    { info: message => messages.push(message), warning: message => messages.push(message) },
  );

  return { messages, updates };
}

for (const existingMilestone of [undefined, { title: 'long list' }, { title: 'vNext+1' }]) {
  test(`merged PR with ${existingMilestone ? `milestone '${existingMilestone.title}'` : 'no milestone'} is assigned to vNext`, async () => {
    const result = await run(existingMilestone);
    assert.deepEqual(result.updates, [{
      owner: 'gitextensions',
      repo: 'gitextensions',
      issue_number: 13510,
      milestone: 92,
    }]);
  });
}

for (const title of ['vNext', 'v7.3.1', 'v8.0', '4.2', '3.00-RC1']) {
  test(`merged PR with milestone '${title}' keeps its milestone`, async () => {
    const result = await run({ title });
    assert.deepEqual(result.updates, []);
    assert.match(result.messages[0], new RegExp(`already has milestone '${title}'`));
  });
}
