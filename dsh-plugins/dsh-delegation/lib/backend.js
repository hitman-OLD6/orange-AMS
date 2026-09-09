/** 委托后端编排：对齐 → 实现 → 验收；回合级接力 relay（裁定 I12/I13/I14/I15/I16）。 */
import { existsSync, mkdirSync, readFileSync, writeFileSync, appendFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { ALIGNER_PERSONA, TEMP_PARENT_PERSONA, REVIEWER_PERSONA, reviewerOutputSchema } from './personas.js';

const MAX_ALIGN_ROUNDS = 20;   // 裁定 Q10
const MAX_REVIEW_ROUNDS = 5;   // 需求 R6
const MAX_IDLE_NUDGES = 5;     // 实现者连续回合未提交汇报的催促上限（本实现内定，见 S6）
const NATIVE_DENY = ['subagent', 'subagent_fork', 'workflow', 'ralph', 'report', 'grill_delegate'];
const ANSWER_TIMEOUT_MS = 8 * 60 * 1000;

const textBlock = (t) => [{ type: 'text', text: t }];
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const errStr = (e) => (e && e.message) ? e.message : String(e);
const delegatorSessionId = (a) => (a && (a.id || (a.session && a.session.id))) || '';

function extractText(content) {
  if (!Array.isArray(content)) return '';
  return content.filter((b) => b && b.type === 'text').map((b) => b.text).join('\n');
}

function tryParseAligned(text) {
  if (!text) return null;
  const m = String(text).match(/\{[\s\S]*\}/);
  if (!m) return null;
  try {
    const obj = JSON.parse(m[0]);
    return obj && obj.phase === 'aligned' ? obj : null;
  } catch {
    return null;
  }
}

export function createBackend(deps) {
  const { service, subagents, agents, sessionPersistence, userQuestions, getMode } = deps;

  // —— 回合观察（e.data.message.content 正确形状，移植修正）——
  async function lastAssistantText(sessionId, sinceSeq) {
    if (!sessionPersistence) return null;
    try {
      const inspection = await sessionPersistence.inspect(sessionId);
      const events = Array.isArray(inspection && inspection.events) ? inspection.events : [];
      let best = null;
      for (const e of events) {
        if (e.type !== 'assistant/message') continue;
        const seq = typeof e.seq === 'number' ? e.seq : -1;
        if (sinceSeq != null && seq <= sinceSeq) continue;
        const msg = e.data && e.data.message;
        const text = extractText(msg && msg.content);
        if (!text) continue;
        if (!best || seq > best.seq) best = { seq, text };
      }
      return best;
    } catch {
      return null;
    }
  }

  async function waitForNewAssistant(childId, sinceSeq, signal, timeoutMs) {
    const deadline = Date.now() + timeoutMs;
    for (;;) {
      if (signal && signal.aborted) throw new Error('已取消');
      const found = await lastAssistantText(childId, sinceSeq);
      if (found) return found;
      if (Date.now() >= deadline) throw new Error('等待子会话产出超时');
      const live = agents ? agents.get(childId) : undefined;
      if (live && live.status === 'running') {
        await Promise.race([live.whenIdle().catch(() => {}), sleep(Math.min(5000, Math.max(250, deadline - Date.now())))]);
      } else {
        await sleep(500);
      }
    }
  }

  async function waitTurnIdle(childId, signal) {
    let seenRunning = false;
    for (;;) {
      if (signal && signal.aborted) throw new Error('已取消');
      const live = agents ? agents.get(childId) : undefined;
      if (!live) {
        if (seenRunning) return;
        await sleep(500);
        continue;
      }
      if (live.status === 'running') {
        seenRunning = true;
      } else if (seenRunning) {
        return;
      }
      await Promise.race([live.whenIdle().catch(() => {}), sleep(1200)]);
    }
  }

  // —— 文档契约（R15：默认 .ams-docs/{delegationId}/需求文档.md；docPath 可覆盖）——
  function initDoc(record) {
    try {
      mkdirSync(dirname(record.docPath), { recursive: true });
      if (!existsSync(record.docPath)) {
        writeFileSync(record.docPath, '# 需求文档（委托 ' + record.delegationId.slice(0, 8) + '）\n\n## 任务\n\n```json\n' + JSON.stringify(record.delegationJson, null, 2) + '\n```\n\n## 对齐问答记录\n', 'utf8');
      } else {
        appendFileSync(record.docPath, '\n## 对齐问答记录（委托 ' + record.delegationId.slice(0, 8) + '）\n', 'utf8');
      }
    } catch (e) {
      console.error('[dsh-delegation] 需求文档初始化失败', e);
    }
  }

  function appendQa(record, round, questions, answers) {
    try {
      const lines = ['### 第 ' + round + ' 轮'];
      questions.forEach((q, i) => { lines.push('- 问题' + (i + 1) + '：' + q.text); });
      lines.push('- 解答：' + answers);
      appendFileSync(record.docPath, lines.join('\n') + '\n', 'utf8');
    } catch (e) {
      console.error('[dsh-delegation] 问答记录写入失败', e);
    }
  }

  function contractOk(record) {
    try {
      if (!record.docPath || !existsSync(record.docPath)) return false;
      return readFileSync(record.docPath, 'utf8').trim().length > 0;
    } catch {
      return false;
    }
  }

  // —— 临时父（I15：单实例跨轮复用，startContinuable fork）——
  async function ensureTempParent(record, delegator, signal) {
    if (record.tpChildId) {
      const live = agents ? agents.get(record.tpChildId) : undefined;
      if (live) return;
    }
    const start = await subagents.startContinuable({
      provider: 'fork',
      label: 'delegation-临时父',
      request: {
        prompt: textBlock('你是 grill 对齐阶段的临时父克隆。等待对齐提问；收到提问后逐条解答，并把问题原文与解答写入需求文档（路径见提问消息）。'),
        parent: delegator,
        persona: TEMP_PARENT_PERSONA,
        toolFilter: { allow: ['read', 'write', 'edit', 'glob', 'grep', 'write_context', 'append_context', 'replace_in_context', 'write_context_map'], deny: NATIVE_DENY },
      },
      signal,
    });
    record.tpChildId = start.childId;
    service.persist(record);
    const init = await waitForNewAssistant(record.tpChildId, -1, signal, ANSWER_TIMEOUT_MS);
    record.tpBaselineSeq = init.seq;
    service.persist(record);
  }

  async function askTempParent(record, delegator, questions, signal) {
    await ensureTempParent(record, delegator, signal);
    const content = '第 ' + (record.alignRound || '?') + ' 轮对齐提问。需求文档路径：' + record.docPath + '\n\n请逐条解答以下问题（每条编号对应，并把问题原文 + 解答 + 考虑过的其他选项与不选理由写入需求文档）：\n' + questions.map((q, i) => (i + 1) + '. ' + q.text).join('\n');
    await subagents.followup(delegator, record.tpChildId, textBlock(content), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal });
    const ans = await waitForNewAssistant(record.tpChildId, record.tpBaselineSeq, signal, ANSWER_TIMEOUT_MS);
    record.tpBaselineSeq = ans.seq;
    service.persist(record);
    return ans.text;
  }

  /** user-led：GUI 逐题弹问（根边界）；子 agent 发起会抛 DELEGATED_CALLER → 返回 null 降级。 */
  async function askUser(delegator, questions, signal) {
    if (!userQuestions) return null;
    try {
      const items = questions.map((q, i) => ({ id: 'q' + (i + 1), question: q.text, header: 'grill 对齐提问（委托者作答）' }));
      const ans = await userQuestions.ask({ questions: items, agent: delegator, signal });
      const answers = Array.isArray(ans && ans.answers) ? ans.answers : [];
      const lines = ['问题：' + questions.map((q) => q.text).join('；'), '解答：'];
      questions.forEach((q, i) => {
        const a = answers[i];
        const t = a ? ((a.custom && a.custom.trim()) ? a.custom : (Array.isArray(a.selected) ? a.selected.join('、') : '')) : '';
        lines.push((i + 1) + '. ' + (t || '(未作答)'));
      });
      return lines.join('\n');
    } catch (e) {
      if (signal && signal.aborted) throw e; // 用户取消 = 真取消，不得静默降级
      return null; // DELEGATED_CALLER 等 → 降级临时父（I12）
    }
  }

  async function relayAnswers(record, delegator, questions, exec) {
    const mode = getMode ? getMode() : 'user-led';
    if (mode === 'user-led') {
      const ans = await askUser(delegator, questions, exec.signal);
      if (ans !== null) return ans;
    }
    return askTempParent(record, delegator, questions, exec.signal);
  }

  // —— 对齐层（S5）——
  async function runAlignment(record, delegator, form, exec) {
    const signal = exec.signal;
    initDoc(record);
    service.update(record, { status: 'aligning' });
    const start = await subagents.startContinuable({
      provider: 'spawn',
      label: 'delegation-对齐',
      request: {
        prompt: textBlock('任务描述：\n' + JSON.stringify(record.delegationJson, null, 2) + '\n\n需求文档路径（作答方会把对齐内容写入此文件，你可 read 它）：' + record.docPath + '\n\n请先审视需求：有问题就调 ask_question；需求已全部阐明就只输出 aligned JSON。'),
        parent: delegator,
        persona: ALIGNER_PERSONA,
        toolFilter: { allow: ['read', 'glob', 'grep', 'ask_question'], deny: NATIVE_DENY },
      },
      signal,
    });
    const childId = start.childId;
    service.linkChild(record, childId);
    let round = 0;
    while (round < MAX_ALIGN_ROUNDS) {
      round++;
      await waitTurnIdle(childId, signal);
      const r = service.get(record.delegationId);
      if (r && r.pendingQuestions && r.pendingQuestions.length > 0) {
        const qs = r.pendingQuestions;
        service.update(r, { pendingQuestions: null, alignRound: round });
        const answers = await relayAnswers(r, delegator, qs, exec);
        appendQa(r, round, qs, answers);
        await subagents.followup(delegator, childId, textBlock('第 ' + round + ' 轮解答：\n' + answers + '\n\n请继续审视：仍有问题就继续 ask_question；需求已全部阐明就只输出 aligned JSON。'), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal });
        continue;
      }
      const last = await lastAssistantText(childId, null);
      const parsed = last ? tryParseAligned(last.text) : null;
      if (parsed) {
        if (contractOk(r || record)) {
          service.update(r || record, { status: 'aligned' });
          return { ok: true };
        }
        await subagents.followup(delegator, childId, textBlock('契约文档缺失或为空（结构守门未通过）。请确认需求文档已写入，或继续提问补齐需求。'), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal });
        continue;
      }
      await subagents.followup(delegator, childId, textBlock('未检测到对齐完成声明。有问题请调 ask_question；无问题请只输出一行 JSON：{"phase":"aligned","summary":"..."}。'), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal });
    }
    return { ok: false, reason: '对齐超过 ' + MAX_ALIGN_ROUNDS + ' 轮上限' };
  }

  // —— 实现层（S6）：spawn 实现者（fresh 上下文，角色 persona，协议工具注入 I8/I10）——
  function protocolToolFilter(form, extraAllow) {
    const role = form.role || {};
    const tf = { allow: undefined, deny: [] };
    if (role.toolFilter) {
      if (Array.isArray(role.toolFilter.allow)) tf.allow = role.toolFilter.allow.slice();
      if (Array.isArray(role.toolFilter.deny)) tf.deny = role.toolFilter.deny.slice();
    }
    for (const n of NATIVE_DENY) if (!tf.deny.includes(n)) tf.deny.push(n);
    const extras = ['submit_report', 'get_report_schema'];
    if ((role.allowedForms || []).length > 0) extras.push('submit_delegation', 'list_delegations', 'get_delegation_schema', 'route_change');
    for (const n of (extraAllow || [])) if (!extras.includes(n)) extras.push(n);
    if (tf.allow) for (const n of extras) if (!tf.allow.includes(n)) tf.allow.push(n);
    return tf;
  }

  async function spawnImplementer(record, delegator, form, exec) {
    const signal = exec.signal;
    const docLine = record.useGrill ? ('\n\n需求文档路径（你的契约，必须先 read 它）：' + record.docPath) : '';
    const start = await subagents.startContinuable({
      provider: 'spawn',
      label: 'delegation-实现',
      request: {
        prompt: textBlock('委托任务（表单 ' + form.formId + '）：\n' + JSON.stringify(record.delegationJson, null, 2) + docLine + '\n\n完成契约后必须调 submit_report 提交汇报（先 get_report_schema 查汇报 schema）。'),
        parent: delegator,
        persona: form.role.persona,
        toolFilter: protocolToolFilter(form),
      },
      signal,
    });
    const childId = start.childId;
    service.linkChild(record, childId);
    service.update(record, { status: 'implementing' });
    return childId;
  }

  // —— 回合结束检测（实现者报告后/空闲）——
  async function awaitReportOrIdle(record, baseSeq, signal) {
    let seenRunning = false;
    const started = Date.now();
    for (;;) {
      if (signal && signal.aborted) throw new Error('已取消');
      const r = service.get(record.delegationId);
      if (r && (r.reportSeq || 0) > baseSeq) return 'report';
      const live = agents ? agents.get(record.childSessionId) : undefined;
      if (live) {
        if (live.status === 'running') seenRunning = true;
        else if (seenRunning) return 'idle';
      } else if (seenRunning) {
        return 'idle';
      }
      if (!seenRunning && Date.now() - started > 60000) throw new Error('子会话未启动或已失效');
      await sleep(1200);
    }
  }

  // —— 验收层（S6）：验收者 one-shot fork + outputSchema 判定（I11）——
  async function runReviewCycle(record, delegator, form, exec) {
    const signal = exec.signal;
    let r = service.get(record.delegationId);
    const round = (r.reviewRound || 0) + 1;
    service.update(r, { reviewRound: round, status: 'reviewing' });
    if (round > MAX_REVIEW_ROUNDS) {
      service.update(service.get(record.delegationId), { reviewFeedback: '验收驳回达到 ' + MAX_REVIEW_ROUNDS + ' 轮上限' });
      return 'failed';
    }
    const reviewPrompt = '需求文档路径：' + (record.docPath || '（无）') + '\n\n实现汇报（reportTypeId=' + r.reportTypeId + '）：\n' + JSON.stringify(r.reportJson, null, 2);
    const run = await subagents.start('fork', {
      label: 'delegation-验收',
      prompt: textBlock(reviewPrompt),
      parent: delegator,
      signal,
      persona: REVIEWER_PERSONA,
      toolFilter: { allow: ['read', 'glob', 'grep', 'pwsh'] },
      outputSchema: reviewerOutputSchema(),
    });
    const result = await run.result;
    await run.dispose().catch(() => {});
    const s = result && result.structured;
    if (!s || !s.decision) {
      service.update(service.get(record.delegationId), { reviewFeedback: '验收者未产出有效结论（stopReason=' + (result && result.stopReason) + '）' });
      return 'failed';
    }
    if (s.decision === 'accept') {
      service.update(service.get(record.delegationId), { status: 'reported' });
      return 'accepted';
    }
    const fb = (s.feedback && s.feedback.trim()) ? s.feedback : '（无具体反馈）';
    service.update(service.get(record.delegationId), { reviewFeedback: fb, status: 'implementing' });
    await subagents.followup(delegator, record.childSessionId, textBlock('验收驳回（第 ' + round + ' 轮）。请逐条回应并修改，然后重新 submit_report：\n' + fb), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal });
    return 'rejected';
  }

  /** 实现+验收循环：等汇报（空闲则催促）→ grill 成功类走验收 → reject 反馈注入后继续等。 */
  async function awaitReportCycle(record, delegator, form, exec, baseSeq) {
    let nudges = 0;
    for (;;) {
      const got = await awaitReportOrIdle(record, baseSeq, exec.signal);
      if (got === 'idle') {
        nudges++;
        if (nudges > MAX_IDLE_NUDGES) {
          const r = service.get(record.delegationId);
          service.update(r, { status: 'failed', reportTypeId: 'Failure', reportJson: { reason: '实现者连续 ' + nudges + ' 回合未提交汇报' }, reportSeq: (r.reportSeq || 0) + 1 });
          return { reportTypeId: 'Failure', reportJson: { reason: '实现者连续 ' + nudges + ' 回合未提交汇报' } };
        }
        await subagents.followup(delegator, record.childSessionId, textBlock('你尚未提交汇报。完成契约后必须调 submit_report 提交汇报（reportTypeId + reportJson JSON 字符串）。'), { source: { kind: 'coordinator', form: 'relay', senderSessionId: delegatorSessionId(delegator) }, signal: exec.signal });
        continue;
      }
      nudges = 0;
      const r = service.get(record.delegationId);
      baseSeq = r.reportSeq || 0;
      const successClass = form.reportSchema && form.reportSchema.typeId === r.reportTypeId;
      if (!record.useGrill || !successClass || record.skipReview) {
        return { reportTypeId: r.reportTypeId, reportJson: r.reportJson };
      }
      const verdict = await runReviewCycle(record, delegator, form, exec);
      if (verdict === 'accepted') return { reportTypeId: r.reportTypeId, reportJson: r.reportJson };
      if (verdict === 'failed') {
        const rr = service.get(record.delegationId);
        service.update(rr, { status: 'failed', reportTypeId: 'Failure', reportJson: { reason: '验收未通过：' + (rr.reviewFeedback || '达到最大轮次') }, reportSeq: (rr.reportSeq || 0) + 1 });
        return { reportTypeId: 'Failure', reportJson: { reason: '验收未通过：' + (rr.reviewFeedback || '达到最大轮次') } };
      }
      // rejected：反馈已注入，等待实现者重新提交汇报
    }
  }

  /** 委托总编排（S3）：对齐（可选）→ 实现 → 验收。 */
  async function runDelegation(record, delegator, form, exec) {
    const signal = exec.signal;
    try {
      if (record.useGrill) {
        const aligned = await runAlignment(record, delegator, form, exec);
        if (!aligned.ok) {
          const r = service.get(record.delegationId);
          service.update(r, { status: 'failed', reportTypeId: 'Failure', reportJson: { reason: aligned.reason }, reportSeq: (r.reportSeq || 0) + 1 });
          return { reportTypeId: 'Failure', reportJson: { reason: aligned.reason } };
        }
      }
      await spawnImplementer(record, delegator, form, exec);
      return await awaitReportCycle(record, delegator, form, exec, record.reportSeq || 0);
    } catch (e) {
      // 取消/异常 → Failure（I16：中断子会话与临时父，不销毁会话本身）
      try {
        if (record.childSessionId && subagents.interrupt) subagents.interrupt(record.childSessionId, { kind: 'ancestor', agent: delegator });
        if (record.tpChildId && subagents.interrupt) subagents.interrupt(record.tpChildId, { kind: 'ancestor', agent: delegator });
      } catch (e2) { /* 忽略 */ }
      const reason = (signal && signal.aborted) ? '已取消' : errStr(e);
      const r = service.get(record.delegationId) || record;
      service.update(r, { status: 'failed', reportTypeId: 'Failure', reportJson: { reason }, reportSeq: (r.reportSeq || 0) + 1 });
      return { reportTypeId: 'Failure', reportJson: { reason } };
    }
  }

  return { runDelegation, awaitReportCycle };
}