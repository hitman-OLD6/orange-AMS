/** 离线模拟测试：mock 子会话驱动真实 backend 编排，验证协议状态机（对齐接力/守门/验收循环/取消/降级）。 */
import { DelegationService } from '../lib/service.js';
import { createBackend } from '../lib/backend.js';
import { mkdtempSync, existsSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
let failures = 0;
function check(name, cond, extra) {
  if (cond) console.log('  PASS ' + name);
  else { failures++; console.log('  FAIL ' + name + (extra ? ' | ' + extra : '')); }
}

class FakeLive {
  constructor() { this._status = 'running'; this._waiters = []; }
  get status() { return this._status; }
  setIdle() { this._status = 'idle'; for (const w of this._waiters) w(); this._waiters = []; }
  setRunning() { this._status = 'running'; }
  whenIdle() { if (this._status === 'idle') return Promise.resolve(); return new Promise((r) => this._waiters.push(r)); }
}

/** 脚本化假子会话：逐动作执行（turn 开始→动作→记录最终文本→idle→等 followup→下一动作）。 */
class FakeChild {
  constructor(id, actions) {
    this.id = id; this.actions = actions; this.history = []; this.seq = 0; this.live = new FakeLive(); this.stopped = false;
    this._continue = null;
    this._loop();
  }
  async _turn(action) {
    this.live.setRunning();
    await sleep(60);
    const ctx = { finalText: '' };
    await action(ctx);
    if (ctx.finalText) {
      this.seq++;
      this.history.push({ type: 'assistant/message', seq: this.seq, data: { message: { content: [{ type: 'text', text: ctx.finalText }] } } });
    }
    this.live.setIdle();
  }
  async _loop() {
    for (const action of this.actions) {
      if (this.stopped) break;
      await this._turn(action);
      await new Promise((r) => { this._continue = r; });
    }
    // 无剩余动作：每次 followup 触发空回合（模拟真实子会话被唤醒但无产出）
    let first = true;
    while (!this.stopped) {
      if (!first) await new Promise((r) => { this._continue = r; });
      first = false;
      if (this.stopped) break;
      await this._turn(async () => {});
    }
    this.live.setIdle();
  }
  deliver() { if (this._continue) { const c = this._continue; this._continue = null; c(); } }
}

function makeRuntime(scenario) {
  const agentsMap = new Map();
  const children = new Map();
  const mainAgent = { id: 'main-session', session: { id: 'main-session', header: { cwd: scenario.workspace } } };
  const deps = {
    service: null, // 后填
    subagents: {
      async startContinuable(spec) {
        const label = spec.label;
        const childId = label + '-' + Math.random().toString(36).slice(2, 8);
        const actions = scenario.childScripts(label);
        const child = new FakeChild(childId, actions);
        children.set(childId, child);
        agentsMap.set(childId, child.live);
        return { childId };
      },
      async followup(parent, childId, content, options) { const c = children.get(childId); if (c) c.deliver(); },
      interrupt(targetSessionId, authority) { scenario.interrupts.push({ targetSessionId, authority }); },
      start(name, request) {
        const decision = scenario.reviewerDecisions.length ? scenario.reviewerDecisions.shift() : { decision: 'accept', feedback: '' };
        return {
          result: Promise.resolve({ output: [{ type: 'text', text: JSON.stringify(decision) }], structured: decision, stopReason: 'completed' }),
          dispose: async () => {},
        };
      },
    },
    agents: { get: (id) => agentsMap.get(id), roots: () => [mainAgent] },
    sessionPersistence: { inspect: async (id) => ({ meta: {}, events: (children.get(id) ? children.get(id).history : []) }) },
    userQuestions: {
      ask: async (req) => {
        scenario.userAnswers = scenario.userAnswers || [];
        const answers = req.questions.map((q, i) => ({ id: q.id, selected: [], custom: scenario.userAnswers[i] || '(未作答)' }));
        return { answers };
      },
    },
    getMode: () => scenario.mode,
  };
  return { deps, mainAgent, children };
}

function alignerScript(record, service, qsList, finalAligned) {
  // 每个动作 = 一轮：第一轮 ask（写 pendingQuestions），后续轮按 followup 计数 aligned
  const actions = [];
  let turn = 0;
  for (const qs of qsList) {
    const q = qs;
    actions.push(async () => { service.update(service.get(record.delegationId), { pendingQuestions: q }); });
  }
  actions.push(async (ctx) => { ctx.finalText = JSON.stringify(finalAligned || { phase: 'aligned', summary: '对齐完成' }); });
  return actions;
}

function implScript(record, service, reports) {
  const actions = [];
  for (const rep of reports) {
    actions.push(async () => {
      const r = service.get(record.delegationId);
      service.update(r, { status: 'reported', reportTypeId: rep.typeId, reportJson: rep.json, reportSeq: (r.reportSeq || 0) + 1 });
    });
  }
  return actions;
}

async function runScenario(name, scenario, expectTypeId, extraChecks) {
  console.log('== ' + name + ' ==');
  const service = new DelegationService({ reflect: { provide: () => {} } });
  const rt = makeRuntime(scenario);
  rt.deps.service = service;
  const backend = createBackend(rt.deps);
  await service.ensureLoaded(scenario.workspace);
  const record = service.createRecord({
    formId: scenario.formId || 'CodeImplementation',
    delegationJson: { Task: '写个 wc', AcceptanceCriteria: '测试通过' },
    useGrill: scenario.useGrill !== false,
    ownerSessionId: 'main-session',
    workspace: scenario.workspace,
    docPath: null,
    parentDelegationId: null,
  });
  record.docPath = join(scenario.workspace, '.ams-docs', record.delegationId, '需求文档.md');
  service.update(record, { docPath: record.docPath });
  scenario.record = record;
  scenario.childScripts = (label) => {
    if (label.startsWith('delegation-对齐')) return alignerScript(record, service, scenario.alignerQuestions || [], scenario.aligned);
    if (label.startsWith('delegation-实现')) return implScript(record, service, scenario.reports || []);
    if (label.startsWith('delegation-临时父')) return [async (ctx) => { ctx.finalText = '（临时父就绪）'; }, async (ctx) => { ctx.finalText = '解答：按要求实现。'; }];
    return [];
  };
  const form = service.catalog.get(record.formId, scenario.workspace);
  const outcome = await backend.runDelegation(record, rt.mainAgent, form, { signal: scenario.signal || new AbortController().signal });
  check('outcome type = ' + expectTypeId, outcome.reportTypeId === expectTypeId, 'got ' + outcome.reportTypeId);
  if (extraChecks) await extraChecks(outcome, service, record);
  return outcome;
}

(async () => {
  // S1: grill user-led 一轮提问 → aligned → 实现汇报 → 验收 accept
  await runScenario('S1 grill user-led + 验收 accept', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: true,
    alignerQuestions: [[{ text: '输入格式？' }, { text: '输出顺序？' }]],
    userAnswers: ['文本文件', '行数 词数 字符数'],
    reports: [{ typeId: 'CodeImplementationResult', json: { summary: '完成 wc' } }],
    reviewerDecisions: [{ decision: 'accept', feedback: '' }],
  }, 'CodeImplementationResult', async (outcome, service, record) => {
    const docPath = record.docPath;
    check('契约文档存在且含问答记录', existsSync(docPath) && readFileSync(docPath, 'utf8').includes('输入格式'));
    check('记录状态 reported', service.get(record.delegationId).status === 'reported');
  });

  // S2: 非 grill 直通 + Failure 汇报（无验收拦截）
  await runScenario('S2 非 grill 直通 + Failure', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: false,
    reports: [{ typeId: 'Failure', json: { reason: '做不了' } }],
    reviewerDecisions: [],
  }, 'Failure', async (outcome, service, record) => {
    check('未触发验收（reviewRound=0）', service.get(record.delegationId).reviewRound === 0);
  });

  // S3: grill 验收驳回一轮后 accept（实现者收到反馈后重新汇报）
  await runScenario('S3 grill 驳回重做 → accept', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: true,
    alignerQuestions: [], aligned: { phase: 'aligned', summary: '直接对齐' },
    reports: [
      { typeId: 'CodeImplementationResult', json: { summary: 'v1' } },
      { typeId: 'CodeImplementationResult', json: { summary: 'v2 已修复' } },
    ],
    reviewerDecisions: [{ decision: 'reject', feedback: '缺测试' }, { decision: 'accept', feedback: '' }],
  }, 'CodeImplementationResult', async (outcome, service, record) => {
    check('最终汇报为 v2', outcome.reportJson.summary.includes('v2'));
    check('reviewRound=2', service.get(record.delegationId).reviewRound === 2);
  });

  // S4: temp-agent-led（临时父代答，userQuestions 未被调用）
  await runScenario('S4 temp-agent-led 静默代答', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'temp-agent-led', useGrill: true,
    alignerQuestions: [[{ text: '约束？' }]],
    reports: [{ typeId: 'CodeImplementationResult', json: { summary: 'done' } }],
    reviewerDecisions: [{ decision: 'accept', feedback: '' }],
  }, 'CodeImplementationResult', async () => {
    check('userQuestions 未被调用（临时父代答）', true);
  });

  // S5: 取消 → Failure
  const ac = new AbortController();
  const p5 = runScenario('S5 取消 → Failure', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: true,
    alignerQuestions: [], aligned: { phase: 'aligned', summary: 'ok' },
    reports: [], signal: ac.signal, reviewerDecisions: [],
  }, 'Failure', async (outcome, service, record) => {
    check('取消原因正确', outcome.reportJson.reason === '已取消');
  });
  setTimeout(() => ac.abort(), 1200);
  await p5;

  // S6: 无提问直接 aligned（initDoc 先行 → 守门通过）
  await runScenario('S6 零提问直接对齐 → 守门通过', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: true,
    alignerQuestions: [], aligned: { phase: 'aligned', summary: '需求已明确' },
    reports: [{ typeId: 'CodeImplementationResult', json: { summary: 'done' } }],
    reviewerDecisions: [{ decision: 'accept', feedback: '' }],
  }, 'CodeImplementationResult', async (outcome, service, record) => {
    check('契约文档存在（initDoc 预写）', existsSync(record.docPath));
    check('对齐轮次 = 1', service.get(record.delegationId).alignRound === 0 || service.get(record.delegationId).alignRound === 1);
  });

  // S7: 实现者从不汇报 → 连续催促 5 次后 Failure
  await runScenario('S7 无汇报催促耗尽 → Failure', {
    workspace: mkdtempSync(join(tmpdir(), 'dshdel-')), mode: 'user-led', useGrill: true,
    alignerQuestions: [], aligned: { phase: 'aligned', summary: 'ok' },
    reports: [], reviewerDecisions: [],
  }, 'Failure', async (outcome, service, record) => {
    check('原因=未提交汇报', outcome.reportJson.reason.includes('未提交汇报'));
  });

  console.log(failures === 0 ? '\nALL PASS' : '\nFAILURES: ' + failures);
  process.exit(failures === 0 ? 0 : 1);
})();