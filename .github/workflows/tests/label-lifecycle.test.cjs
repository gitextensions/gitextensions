const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { test } = require('node:test');

const workflows = path.resolve(__dirname, '..');
const feedbackLabel = ':mailbox_with_no_mail: needs: author feedback';
const noActivityLabel = ':zzz: status: no recent activity';
const readyLabel = 'status: ready';

function loadScript(file, index = 0) {
  const source = fs.readFileSync(path.join(workflows, file), 'utf8');
  const match = [...source.matchAll(/          script: \|\r?\n((?:            .*(?:\r?\n|$)|\r?\n)+)/g)][index];
  assert.ok(match, `Missing inline script in ${file}`);
  const AsyncFunction = Object.getPrototypeOf(async () => {}).constructor;
  return new AsyncFunction('context', 'github', 'core', 'require', 'process',
    match[1].replace(/^            /gm, ''));
}

const captureReview = loadScript('label-review-submitted.yml');
const reviewLabels = loadScript('label-lifecycle.yml');
const removeLabels = loadScript('label-lifecycle.yml', 1);

async function run({
  event = 'workflow_run',
  state = 'COMMENTED',
  body = 'Please address this.',
  reviewer = 'reviewer',
  actor = reviewer,
  author = 'author',
  labels = [noActivityLabel],
  artifact = { prNumber: 42, reviewId: 123 },
  associations = [{ number: 42, base: { repo: { id: 1 } } }],
  headRef = 'feature',
  headSha = 'event-sha',
  candidates = [{ number: 42, headRefOid: headSha }],
  baseRepoId = 1,
  isPr = true,
  apiError,
  submittedAt = '2026-12-07T08:00:00Z',
  reviews = [{ id: 123, user: { login: reviewer }, state, submitted_at: submittedAt }],
  reviewsError,
  removalErrors = {},
  removalAttempts = [],
} = {}) {
  const operations = [];
  const warnings = [];
  const reads = [];
  const messages = [];
  const context = {
    repo: { owner: 'gitextensions', repo: 'gitextensions' },
    eventName: event,
    actor,
    payload: {
      repository: { id: 1 },
      workflow_run: {
        actor: { login: actor }, pull_requests: associations,
        head_branch: 'feature', head_sha: 'event-sha',
      },
      pull_request: { number: 42, user: { login: author } },
      review: { id: 123, state, body, user: { login: reviewer } },
      issue: { number: 42, user: { login: author }, pull_request: isPr ? {} : undefined },
      comment: { user: { login: actor } },
    },
  };
  const github = {
    paginate: async (method, args) => {
      assert.equal(method, github.rest.pulls.listReviews);
      assert.deepEqual(args, { ...context.repo, pull_number: 42, per_page: 100 });
      if (reviewsError) {
        throw reviewsError;
      }

      reads.push('reviews');
      return reviews;
    },
    graphql: async (query, variables) => {
      assert.match(query, /pullRequests\(first: 2, headRefName: \$branch\)/);
      assert.deepEqual(variables, { ...context.repo, branch: 'feature' });
      reads.push('branch');
      return { repository: { pullRequests: { nodes: candidates } } };
    },
    rest: {
      pulls: {
        listReviews: () => {},
        get: async (args) => {
          assert.deepEqual(args, { ...context.repo, pull_number: 42 });
          reads.push('pull');
          return {
            data: {
              number: 42,
              user: { login: author }, base: { repo: { id: baseRepoId } },
              head: { ref: headRef, sha: headSha },
            },
          };
        },
        getReview: async (args) => {
          assert.deepEqual(args, { ...context.repo, pull_number: 42, review_id: 123 });
          if (apiError) {
            throw apiError;
          }
          reads.push('review');
          return { data: { id: 123, state, body, user: { login: reviewer }, submitted_at: submittedAt } };
        },
      },
      issues: {
        listLabelsOnIssue: async (args) => {
          assert.deepEqual(args, { ...context.repo, issue_number: 42 });
          reads.push('labels');
          return { data: labels.map(name => ({ name })) };
        },
        addLabels: async (args) => {
          assert.deepEqual(args, {
            ...context.repo,
            issue_number: 42,
            labels: [args.labels[0]],
          });
          assert.ok([feedbackLabel, readyLabel].includes(args.labels[0]));
          operations.push(['add', args.labels[0]]);
        },
        removeLabel: async (args) => {
          assert.equal(args.issue_number, 42);
          removalAttempts.push(args.name);
          if (removalErrors[args.name]) {
            throw removalErrors[args.name];
          }

          operations.push(['remove', args.name]);
        },
      },
    },
  };
  await (['workflow_run', 'pull_request_review'].includes(event) ? reviewLabels : removeLabels)(
    context, github, { info: message => messages.push(message), warning: message => warnings.push(message) },
    (name) => {
      assert.equal(name, 'fs');
      return {
        readFileSync: (file, encoding) => {
          assert.equal(file, 'review-context/review.json');
          assert.equal(encoding, 'utf8');
          return JSON.stringify(artifact);
        },
      };
    },
    { env: { FEEDBACK_LABEL: feedbackLabel, NO_ACTIVITY_LABEL: noActivityLabel, READY_LABEL: readyLabel } },
  );
  return { operations, warnings, reads, messages };
}

test('capture writes only identifiers without API writes', async () => {
  let captured;
  await captureReview({
    payload: { pull_request: { number: 42 }, review: { id: 123, body: 'untrusted' } },
  }, {}, {}, (name) => {
    assert.equal(name, 'fs');
    return {
      writeFileSync: (file, data) => {
        assert.equal(file, 'review.json');
        captured = JSON.parse(data);
      },
    };
  });

  test('a follow-up same-repository change request restores feedback using only the submitted event', async () => {
    const result = await run({
      event: 'pull_request_review', state: 'CHANGES_REQUESTED', labels: [],
    });
    assert.deepEqual(result.operations, [['add', feedbackLabel]]);
    assert.deepEqual(result.reads, ['labels']);
  });
  assert.deepEqual(captured, { prNumber: 42, reviewId: 123 });
});

for (const associations of [
  [{ number: 42, base: { repo: { id: 1 } } }],
  [],
]) {
  test(`verified fork review applies original label rules: ${JSON.stringify(associations)}`, async () => {
    const result = await run({ associations });
    assert.deepEqual(result.operations, [['add', feedbackLabel], ['remove', noActivityLabel]]);
    assert.deepEqual(result.warnings, []);
    assert.ok(result.reads.length <= 5);
  });
}

for (const options of [
  { state: 'APPROVED' },
  { state: 'DISMISSED' },
  { state: 'approved' },
  { body: '  +1 Looks good' },
]) {
  test(`non-actionable review only clears inactivity: ${JSON.stringify(options)}`, async () => {
    assert.deepEqual((await run(options)).operations, [['remove', noActivityLabel]]);
  });
}

test('Copilot approval adds ready and removes stale feedback', async () => {
  const result = await run({
    reviewer: 'copilot-pull-request-reviewer[bot]',
    body: 'There are no open issues.',
    labels: [feedbackLabel, noActivityLabel],
  });
  assert.deepEqual(result.operations, [
    ['add', readyLabel],
    ['remove', noActivityLabel],
    ['remove', feedbackLabel],
  ]);
});

for (const options of [
  { body: null },
  { body: 'No open issues', reviewer: 'human' },
  { body: 'Please fix', reviewer: 'copilot-pull-request-reviewer[bot]' },
  { body: '+4 open issues', state: 'CHANGES_REQUESTED', reviewer: 'copilot-pull-request-reviewer[bot]' },
]) {
  test(`actionable review requires feedback: ${JSON.stringify(options)}`, async () => {
    assert.deepEqual((await run(options)).operations, [['add', feedbackLabel], ['remove', noActivityLabel]]);
  });
}

test('author review clears both labels without adding feedback', async () => {
  assert.deepEqual((await run({
    reviewer: 'AUTHOR', labels: [feedbackLabel, noActivityLabel],
  })).operations, [['remove', noActivityLabel], ['remove', feedbackLabel]]);
});

test('existing feedback label is not added twice', async () => {
  assert.deepEqual((await run({ labels: [feedbackLabel] })).operations, []);
});

test('Copilot change request removes stale ready label', async () => {
  const result = await run({
    reviewer: 'copilot-pull-request-reviewer[bot]',
    body: '+4 open issues',
    state: 'CHANGES_REQUESTED',
    labels: [readyLabel, noActivityLabel],
  });
  assert.deepEqual(result.operations, [
    ['add', feedbackLabel],
    ['remove', noActivityLabel],
    ['remove', readyLabel],
  ]);
});

for (const options of [
  { actor: 'different-user' },
  { baseRepoId: 999 },
  { associations: [{ number: 99, base: { repo: { id: 1 } } }] },
  { associations: [{ number: 42, base: { repo: { id: 999 } } }] },
  { associations: [{ number: 42 }, { number: 99 }] },
  { associations: [], headRef: 'different-branch' },
  { associations: [], headSha: 'new-head' },
  { associations: [], candidates: [] },
  { associations: [], candidates: [{ number: 99, headRefOid: 'event-sha' }] },
  { associations: [], candidates: [
    { number: 42, headRefOid: 'event-sha' }, { number: 99, headRefOid: 'event-sha' },
  ] },
]) {
  test(`unverifiable target warns and leaves all labels alone: ${JSON.stringify(options)}`, async () => {
    const result = await run(options);
    assert.deepEqual(result.operations, []);
    assert.equal(result.warnings.length, 1);
    assert.equal(result.reads.includes('labels'), false);
  });
}

for (const artifact of [
  { prNumber: '../42', reviewId: 123 },
  { prNumber: 42, reviewId: '123' },
  { prNumber: 0, reviewId: 123 },
  { prNumber: 42, reviewId: -1 },
  { prNumber: 42.5, reviewId: 123 },
  {},
]) {
  test(`invalid artifact warns without API access: ${JSON.stringify(artifact)}`, async () => {
    const result = await run({ artifact });
    assert.deepEqual(result.operations, []);
    assert.deepEqual(result.reads, []);
    assert.equal(result.warnings.length, 1);
  });
}

test('API failures are not hidden', async () => {
  const apiError = new Error('Review lookup failed');
  await assert.rejects(run({ apiError }), error => error === apiError);
});

test('follow-up fork review uses its artifact review ID', async () => {
  const result = await run({
    artifact: { prNumber: 42, reviewId: 123 },
    reviewer: 'reviewer',
    state: 'CHANGES_REQUESTED',
    labels: [readyLabel],
  });
  assert.deepEqual(result.operations, [
    ['add', feedbackLabel],
    ['remove', readyLabel],
  ]);
  assert.deepEqual(result.reads, ['pull', 'review', 'reviews', 'labels']);
  assert.deepEqual(result.warnings, []);
});

test('follow-up fork review may supersede an earlier review by the same reviewer', async () => {
  const result = await run({
    reviewer: 'copilot-pull-request-reviewer[bot]',
    body: 'There are no open issues.',
    labels: [feedbackLabel],
    reviews: [
      {
        id: 122,
        user: { login: 'copilot-pull-request-reviewer[bot]' },
        submitted_at: '2026-12-07T07:59:00Z',
      },
      {
        id: 123,
        user: { login: 'copilot-pull-request-reviewer[bot]' },
        submitted_at: '2026-12-07T08:00:00Z',
      },
    ],
  });
  assert.deepEqual(result.operations, [
    ['add', readyLabel],
    ['remove', feedbackLabel],
  ]);
});

test('stale fork review does not overwrite labels from a newer review', async () => {
  const result = await run({
    reviews: [
      { id: 123, user: { login: 'reviewer' }, submitted_at: '2026-12-07T08:00:00Z' },
      { id: 124, user: { login: 'reviewer' }, submitted_at: '2026-12-07T08:00:01Z' },
    ],
  });
  assert.deepEqual(result.operations, []);
  assert.equal(result.reads.includes('labels'), false);
  assert.match(result.warnings[0], /latest submission/);
});

test('newer review by another author does not suppress Copilot review', async () => {
  const result = await run({
    reviewer: 'copilot-pull-request-reviewer[bot]',
    body: 'There are no open issues.',
    labels: [feedbackLabel],
    reviews: [
      {
        id: 123,
        user: { login: 'copilot-pull-request-reviewer[bot]' },
        submitted_at: '2026-12-07T08:00:00Z',
      },
      {
        id: 124,
        user: { login: 'human-reviewer' },
        submitted_at: '2026-12-07T08:00:01Z',
      },
    ],
  });
  assert.deepEqual(result.operations, [
    ['add', readyLabel],
    ['remove', feedbackLabel],
  ]);
  assert.deepEqual(result.warnings, []);
});

test('review lookup failure is not hidden', async () => {
  const reviewsError = new Error('Review submissions unavailable');
  await assert.rejects(run({ reviewsError }), error => error === reviewsError);
});

for (const event of ['workflow_run', 'pull_request_target', 'issue_comment']) {
  const firstLabel = event === 'workflow_run' ? noActivityLabel : feedbackLabel;
  const remainingLabel = event === 'workflow_run' ? feedbackLabel : noActivityLabel;
  test(`${event} continues removing labels when the first label is already absent`, async () => {
    const removalAttempts = [];
    const result = await run({
      event, reviewer: 'author', labels: [feedbackLabel, noActivityLabel], removalAttempts,
      removalErrors: { [firstLabel]: Object.assign(new Error('Label not found'), { status: 404 }) },
    });
    assert.deepEqual(removalAttempts, [firstLabel, remainingLabel]);
    assert.deepEqual(result.operations, [['remove', remainingLabel]]);
    assert.ok(result.messages.some(message => message.includes('already absent')));
  });

  for (const status of [403, 429, 500, undefined]) {
    test(`${event} does not hide removal failure ${status}`, async () => {
      const error = Object.assign(new Error('Removal failed'), { status });
      await assert.rejects(run({
        event, reviewer: 'author', labels: [feedbackLabel, noActivityLabel],
        removalErrors: { [firstLabel]: error },
      }), actual => actual === error);
    });
  }
}

for (const event of ['pull_request_target', 'issue_comment']) {
  for (const actor of ['author', 'someone-else']) {
    test(`ordinary ${event} handling is unchanged for ${actor}`, async () => {
      assert.deepEqual((await run({
        event, actor, labels: [feedbackLabel, noActivityLabel],
      })).operations, actor === 'author'
        ? [['remove', feedbackLabel], ['remove', noActivityLabel]]
        : [['remove', noActivityLabel]]);
    });
  }
}

for (const actor of ['author', 'someone-else']) {
  test(`ordinary issue comment handling is unchanged for ${actor}`, async () => {
    assert.deepEqual((await run({
      event: 'issue_comment', actor, isPr: false, labels: [feedbackLabel, noActivityLabel],
    })).operations, actor === 'author' ? [['remove', feedbackLabel], ['remove', noActivityLabel]] : []);
  });
}

test('handoff only captures submitted reviews and never executes fork code', () => {
  const capture = fs.readFileSync(path.join(workflows, 'label-review-submitted.yml'), 'utf8');
  const lifecycle = fs.readFileSync(path.join(workflows, 'label-lifecycle.yml'), 'utf8');
  assert.match(capture, /pull_request_review:\r?\n    types: \[submitted\]/);
  assert.doesNotMatch(capture, /pull_request_target:|actions\/checkout/);
  assert.match(capture, /head\.repo\.id != github\.event\.repository\.id/);
  assert.match(capture, /&& 'Direct review' \|\| 'Fork review'/);
  assert.match(lifecycle, /github\.event_name == 'pull_request_review' && github\.event\.pull_request\.head\.repo\.id == github\.event\.repository\.id/);
  assert.match(lifecycle, /workflow_run\.display_title == 'Fork review'/);
  assert.doesNotMatch(lifecycle, /actions\/checkout|listCommits|listWorkflowRuns|HEAD_REF_FORCE_PUSHED_EVENT/);
  assert.match(lifecycle, /github\.event\.workflow_run\.conclusion == 'success'/);
  assert.match(lifecycle, /github\.event\.workflow_run\.event == 'pull_request_review'/);
  assert.match(lifecycle, /workflow_run\.head_sha/);
  assert.match(lifecycle, /listReviews/);
  assert.match(lifecycle, /latest submission/);
  assert.doesNotMatch(lifecycle, /unique submission|runCreatedAt/);
});
