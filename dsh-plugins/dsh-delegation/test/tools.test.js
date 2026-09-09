/** 工具层离线测试：参数 schema 定义合法性 + 校验错误路径 + 成功路径（mock backend）。 */
import { DelegationService } from '../lib/service.js';
import { registerTools } from '../lib/tools.js';
import { mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

let failures = 0;
function check(name, cond, extra) {
  if (cond) console.log('  PASS ' + name);
  else { failures++; console.log('  FAIL ' + name + (extra ? ' | ' + extra : '')); }
}

const service = new DelegationService({ reflect: { provide: () => {} } });
const backendCalls = [];
const backend = {
  runDelegation: async (record, agent, form, exec) => { backendCalls.push({ record, formId: form.formId }); return { reportTypeId: 'GenericDeliveryResult', reportJson: { summary: 'mock done' } }; },
  awaitReportCycle: async () => ({ reportTypeId: 'GenericDeliveryResult', reportJson: { summary: 'mock' } }),
};
const fakeTools = { registered: [], register(t) { this.registered.push(t); } };
registerTools(fakeTools, { service, backend, subagents: {} });
const byName = {};
for (const t of fakeTools.registered) byName[t.name] = t;
check('注册 8 协议工具', Object.keys(byName).length === 8, Object.keys(byName).join(','));

const ws = mkdtempSync(join(tmpdir(), 'dshdel-tools-'));
const mainExec = {
  agent: { id: 'main', session: { id: 'main', header: { cwd: ws } } },
  signal: new AbortController().signal,
  concludeTurn() {},
};
const childExec = {
  agent: { id: 'child-x', session: { id: 'child-x', header: { cwd: ws } } },
  signal: new AbortController().signal,
  concludeTurn() {},
};

(async () => {
  // 表单目录
  let r = await byName['list_delegations'].execute({}, mainExec);
  check('list_delegations 返回三表单', r.success && r.message.includes('GenericDelivery') && r.message.includes('CodeResearch'));
  r = await byName['get_delegation_schema'].execute({ formId: 'CodeResearch' }, mainExec);
  check('get_delegation_schema 含 allowedForms', r.success && r.message.includes('allowedForms'));

  // 错误路径
  r = await byName['submit_delegation'].execute({ formId: 'Nope', delegationJson: { Goal: 'x' } }, mainExec);
  check('未知表单拒绝', !r.success && r.message.includes('不存在'));
  r = await byName['submit_delegation'].execute({ formId: 'GenericDelivery', delegationJson: { Goal: 'x' } }, mainExec);
  check('缺必填字段拒绝', !r.success && r.message.includes('Deliverable'));
  r = await byName['submit_delegation'].execute({ formId: 'GenericDelivery', delegationJson: 'not-json', useGrill: false }, mainExec);
  check('非法 JSON 字符串拒绝', !r.success);
  r = await byName['submit_report'].execute({ reportTypeId: 'Failure', reportJson: { reason: 'x' } }, mainExec);
  check('非委托会话 submit_report 拒绝', !r.success && r.message.includes('仅被委托'));
  r = await byName['ask_question'].execute({ questionsJson: { questions: [{ text: 'q' }] } }, mainExec);
  check('非委托会话 ask_question 拒绝', !r.success && r.message.includes('仅对齐者'));
  r = await byName['get_report_schema'].execute({ reportTypeId: 'Nope' }, mainExec);
  check('未知汇报类型拒绝', !r.success);

  // 成功路径（mock backend）
  r = await byName['submit_delegation'].execute({ formId: 'GenericDelivery', delegationJson: { Goal: 'g', Deliverable: 'd' }, useGrill: false }, mainExec);
  check('submit_delegation 成功（mock）', r.success && r.message.includes('GenericDeliveryResult'), r.message);
  check('backend 被调用且表单正确', backendCalls.length === 1 && backendCalls[0].formId === 'GenericDelivery');
  const rec = backendCalls[0].record;
  check('默认 docPath 按委托隔离', rec.docPath === ws + '/.ams-docs/' + rec.delegationId + '/需求文档.md'.replace(/\\/g, '/') || rec.docPath.includes('/.ams-docs/' + rec.delegationId + '/'), rec.docPath);

  // 子会话（嵌套）工作区回退：header 无 cwd
  const nestedExec = {
    agent: { id: 'child-nested', session: { id: 'child-nested', header: {} } },
    signal: new AbortController().signal,
    concludeTurn() {},
  };
  // 先给 child-nested 挂一个委托记录（模拟它是被委托者）
  const own = service.createRecord({ formId: 'GenericDelivery', delegationJson: { Goal: 'g' }, useGrill: false, ownerSessionId: 'main', workspace: ws, docPath: null, parentDelegationId: null });
  service.linkChild(own, 'child-nested');
  r = await byName['list_delegations'].execute({}, nestedExec);
  check('嵌套子会话工作区回退（list_delegations 可用）', r.success);

  console.log(failures === 0 ? '\nALL PASS' : '\nFAILURES: ' + failures);
  process.exit(failures === 0 ? 0 : 1);
})();