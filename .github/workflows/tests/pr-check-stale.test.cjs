const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { test } = require('node:test');

const feedbackLabel = 'status: needs author feedback';
const noActivityLabel = 'status: no recent activity';
const abandonedLabel = 'status: abandoned';
const now = Date.parse('2027-01-01T00:00:00Z');

const source = fs.readFileSync(path.resolve(__dirname, '..', 'pr-check-stale.yml'), 'utf8');
const match = source.match(/          script: \|\r?\n((?:            .*(?:\r?\n|$)|\r?\n)+)/);
assert.ok(match, 'Missing inline script in pr-check-stale.yml');
const AsyncFunction = Object.getPrototypeOf(async () => {}).constructor;
const staleScript = new AsyncFunction('context', 'github', 'core', 'process', match[1].replace(/^            /gm, ''));

const daysAgo = days => new Date(now - days * 24 * 60 * 60 * 1000).toISOString();
const labelled = (name, days) => ({ __typename: 'LabeledEvent', createdAt: daysAgo(days), label: { name } });
const comment = (login, days) => ({ __typename: 'IssueComment', createdAt: daysAgo(days), author: { login } });

async function run({ isPr = true, isDraft = false, labels = [feedbackLabel], timeline = [], pages, dryRun = false } = {}) {
  const operations = [];
  const timelinePages = pages || [timeline];
  const github = {
    paginate: async (method, args) => {
      assert.equal(method, github.rest.issues.listForRepo);
      assert.equal(args.labels, feedbackLabel);
      return [{
        number: 42,
        created_at: daysAgo(400),
        user: { login: 'Author' },
        labels: labels.map(name => ({ name })),
        pull_request: isPr ? {} : undefined,
      }];
    },
    graphql: async (query, { number, cursor }) => {
      assert.equal(number, 42);
      const index = cursor ? Number(cursor) : 0;
      return {
        repository: {
          issueOrPullRequest: {
            isDraft: isPr ? isDraft : undefined,
            timelineItems: {
              nodes: timelinePages[index],
              pageInfo: { hasNextPage: index + 1 < timelinePages.length, endCursor: String(index + 1) },
            },
          },
        },
      };
    },
    rest: {
      issues: {
        listForRepo: () => {},
        addLabels: async ({ labels: added }) => operations.push(['add', ...added]),
        removeLabel: async ({ name }) => operations.push(['remove', name]),
        createComment: async () => operations.push(['comment']),
        update: async ({ state, state_reason: reason }) => operations.push(['update', state, reason]),
      },
    },
  };

  const realNow = Date.now;
  Date.now = () => now;
  try {
    await staleScript(
      { repo: { owner: 'gitextensions', repo: 'gitextensions' } },
      github,
      { info: () => {} },
      {
        env: {
          DAYS_BEFORE_STALE: '30', DAYS_BEFORE_CLOSE: '7', DRY_RUN: String(dryRun),
          FEEDBACK_LABEL: feedbackLabel, NO_ACTIVITY_LABEL: noActivityLabel, ABANDONED_LABEL: abandonedLabel,
        },
      });
  } finally {
    Date.now = realNow;
  }

  return operations;
}

test('comments by others do not reset the stale timer', async () => {
  assert.deepEqual(await run({
    timeline: [labelled(feedbackLabel, 40), comment('maintainer', 2), comment('sonarqubecloud', 1)],
  }), [['comment'], ['add', noActivityLabel]]);
});

for (const [name, timeline] of [
  ['author comment', [labelled(feedbackLabel, 40), comment('author', 29)]],
  ['author review', [labelled(feedbackLabel, 40), { __typename: 'PullRequestReview', submittedAt: daysAgo(29), author: { login: 'AUTHOR' } }]],
  ['author force-push', [labelled(feedbackLabel, 40), { __typename: 'HeadRefForcePushedEvent', createdAt: daysAgo(29), actor: { login: 'author' } }]],
  ['reopen', [labelled(feedbackLabel, 40), { __typename: 'ReopenedEvent', createdAt: daysAgo(29) }]],
  ['recent feedback label', [labelled(feedbackLabel, 29)]],
]) {
  test(`${name} within the stale period keeps the item fresh`, async () => {
    assert.deepEqual(await run({ timeline }), []);
  });
}

test('feedback label found on a later timeline page is used', async () => {
  assert.deepEqual(await run({
    pages: [[labelled(feedbackLabel, 60)], [labelled(feedbackLabel, 10)]],
  }), []);
});

for (const [isPr, expected] of [
  [true, [['add', abandonedLabel], ['update', 'closed', undefined]]],
  [false, [['update', 'closed', 'not_planned']]],
]) {
  test(`stale ${isPr ? 'pull request' : 'issue'} without author response is closed`, async () => {
    assert.deepEqual(await run({
      isPr,
      labels: [feedbackLabel, noActivityLabel],
      timeline: [labelled(feedbackLabel, 50), labelled(noActivityLabel, 7), comment('maintainer', 1)],
    }), expected);
  });
}

test('stale item is not closed before the close period elapses', async () => {
  assert.deepEqual(await run({
    labels: [feedbackLabel, noActivityLabel],
    timeline: [labelled(feedbackLabel, 50), labelled(noActivityLabel, 6)],
  }), []);
});

test('author activity after marking stale removes the stale label', async () => {
  assert.deepEqual(await run({
    labels: [feedbackLabel, noActivityLabel],
    timeline: [labelled(feedbackLabel, 50), labelled(noActivityLabel, 10), comment('author', 1)],
  }), [['remove', noActivityLabel]]);
});

test('draft pull requests are skipped', async () => {
  assert.deepEqual(await run({ isDraft: true, timeline: [labelled(feedbackLabel, 40)] }), []);
});

test('dry run performs no writes', async () => {
  assert.deepEqual(await run({
    dryRun: true,
    timeline: [labelled(feedbackLabel, 40)],
  }), []);
});
