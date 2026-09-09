/** 协议工具六件 + ask_question（全局注册，子会话按角色 toolFilter 注入，裁定 I4/I8）。 */
import { defineTool } from '@deepseek-ai/dsh-tools';
import { COMMON_REPORT_SCHEMAS, validateAgainstSchema } from './personas.js';

const textBlock = (t) => [{ type: 'text', text: t }];
const errStr = (e) => (e && e.message) ? e.message : String(e);

function defineProtocolTool(name, desc, params, run) {
  return defineTool({
    name,
    description: desc,
    parameters: params,
    output: { schema: { type: 'json' }, render: (_args, value) => textBlock(value && value.message ? value.message : JSON.stringify(value)) },
    execute: async (args, exec) => {
      try {
        return await run(args, exec);
      } catch (e) {
        return { success: false, message: errStr(e) };
      }
    },
  });
}

function workspaceOf(exec) {
  const a = exec && exec.agent;
  if (a && a.session && a.session.header && typeof a.session.header.cwd === 'string' && a.session.header.cwd) {
    return a.session.header.cwd.replace(/[\\/]+$/, '');
  }
  return '';
}

function sessionIdOf(exec) {
  const a = exec && exec.agent;
  return (a && (a.id || (a.session && a.session.id))) || '';
}

function workspaceOfExec(exec, service) {
  const ws = workspaceOf(exec);
  if (ws) return ws;
  const sid = sessionIdOf(exec);
  const own = sid ? service.findByChild(sid) : null;
  return own ? own.workspace : ''; // 嵌套委托：子会话 header 无 cwd 时回退到本边委托记录的工作区
}

function parentDelegationOf(exec, service) {
  const sid = sessionIdOf(exec);
  const rec = sid ? service.findByChild(sid) : null;
  return rec ? rec.delegationId : null;
}

function normalizeJson(v) {
  if (v === undefined || v === null) return null;
  if (typeof v === 'string') {
    try { return JSON.parse(v); } catch { return null; }
  }
  return v;
}

function reportOk(typeId) {
  return typeId !== 'Failure' && typeId !== 'Impossible' && typeId !== 'CapabilityGap';
}

async function submitDelegation(args, exec, deps) {
  const { service, backend } = deps;
  const agent = exec.agent;
  if (!agent) return { success: false, message: 'submit_delegation 需要调用方 agent' };
  const workspace = workspaceOfExec(exec, service);
  if (!workspace) return { success: false, message: '无法确定工作区' };
  await service.ensureLoaded(workspace);
  const form = service.catalog.get(args.formId, workspace);
  if (!form) return { success: false, message: '委托表单不存在: ' + args.formId + '。用 list_delegations 查可用表单。' };
  const delegationJson = normalizeJson(args.delegationJson);
  if (delegationJson === null) return { success: false, message: 'delegationJson 不是合法 JSON' };
  const err = validateAgainstSchema(delegationJson, form.jsonSchema);
  if (err) return { success: false, message: '委托内容校验失败: ' + err };
  const useGrill = args.useGrill !== undefined ? args.useGrill === true : form.grillDefault === true;
  const record = service.createRecord({
    formId: form.formId,
    delegationJson,
    useGrill,
    ownerSessionId: sessionIdOf(exec),
    workspace,
    docPath: null,
    parentDelegationId: parentDelegationOf(exec, service),
  });
  record.docPath = (typeof args.docPath === 'string' && args.docPath.trim())
    ? args.docPath.trim()
    : workspace + '/.ams-docs/' + record.delegationId + '/需求文档.md';
  service.update(record, { docPath: record.docPath });
  const outcome = await backend.runDelegation(record, agent, form, exec);
  const ok = reportOk(outcome.reportTypeId);
  return {
    success: ok,
    message: '委托 ' + form.formId + ' 完成（delegationId=' + record.delegationId + '）。\n汇报类型：' + outcome.reportTypeId + '\n汇报内容：\n' + JSON.stringify(outcome.reportJson, null, 2),
  };
}

async function submitReport(args, exec, deps) {
  const { service } = deps;
  const sid = sessionIdOf(exec);
  const record = sid ? service.findByChild(sid) : null;
  if (!record) return { success: false, message: '仅被委托子会话可提交汇报（当前会话无活动委托）' };
  const reportJson = normalizeJson(args.reportJson);
  if (reportJson === null) return { success: false, message: 'reportJson 不是合法 JSON' };
  let schema = COMMON_REPORT_SCHEMAS[args.reportTypeId] ? COMMON_REPORT_SCHEMAS[args.reportTypeId].schema : null;
  if (!schema) {
    const form = service.catalog.get(record.formId, record.workspace);
    if (form && form.reportSchema && form.reportSchema.typeId === args.reportTypeId) schema = form.reportSchema.schema;
  }
  if (!schema) return { success: false, message: '汇报类型未知: ' + args.reportTypeId + '。用 get_report_schema 查询。' };
  const err = validateAgainstSchema(reportJson, schema);
  if (err) return { success: false, message: '汇报校验失败: ' + err };
  const r = service.get(record.delegationId);
  service.update(r, { status: 'reported', reportTypeId: args.reportTypeId, reportJson, reportSeq: (r.reportSeq || 0) + 1 });
  if (typeof exec.concludeTurn === 'function') exec.concludeTurn();
  return { success: true, message: '汇报已提交（' + args.reportTypeId + '）。父 agent 将处理；本回合结束。' };
}

async function listDelegations(args, exec, deps) {
  const { service } = deps;
  const workspace = workspaceOfExec(exec, service);
  if (!workspace) return { success: false, message: '无法确定工作区' };
  await service.ensureLoaded(workspace);
  const items = service.list(workspace);
  if (items.length === 0) return { success: true, message: '当前工作区无委托记录。' };
  return { success: true, message: '委托记录（' + items.length + ' 条，delegationJson 为需求原文）：\n' + JSON.stringify(items, null, 2) };
}

async function listForms(args, exec, deps) {
  const { service } = deps;
  const workspace = workspaceOfExec(exec, service);
  const forms = service.catalog.list(workspace);
  if (forms.length === 0) return { success: true, message: '无可用委托表单。' };
  return { success: true, message: '可用委托表单：\n' + JSON.stringify(forms, null, 2) };
}

async function getDelegationSchema(args, exec, deps) {
  const { service } = deps;
  const workspace = workspaceOfExec(exec, service);
  const form = service.catalog.get(args.formId, workspace);
  if (!form) return { success: false, message: '委托表单不存在: ' + args.formId };
  return { success: true, message: '表单 ' + form.formId + '（' + form.name + '）：\n' + JSON.stringify(form, null, 2) };
}

async function getReportSchema(args, exec, deps) {
  const { service } = deps;
  const workspace = workspaceOfExec(exec, service);
  const common = COMMON_REPORT_SCHEMAS[args.reportTypeId];
  if (common) return { success: true, message: '汇报 schema（' + args.reportTypeId + '）：\n' + JSON.stringify(common.schema, null, 2) };
  const found = service.catalog.reportSchema(args.reportTypeId, workspace);
  if (!found) return { success: false, message: '汇报类型未知: ' + args.reportTypeId };
  return { success: true, message: '汇报 schema（' + args.reportTypeId + '）：\n' + JSON.stringify(found.schema, null, 2) };
}

async function routeChange(args, exec, deps) {
  const { service, backend, subagents } = deps;
  const agent = exec.agent;
  const workspace = workspaceOfExec(exec, service);
  if (!workspace) return { success: false, message: '无法确定工作区' };
  await service.ensureLoaded(workspace);
  const record = service.get(args.delegationId);
  if (!record) return { success: false, message: '委托不存在: ' + args.delegationId };
  if (!record.childSessionId) return { success: false, message: '该委托无子会话（未完成发起）' };
  const form = service.catalog.get(record.formId, record.workspace);
  await subagents.followup(agent, record.childSessionId, textBlock('需求变更（经读档链路由）。请先阅读变更，把裁定同步进需求文档（路径：' + (record.docPath || '（无）') + '），然后继续工作并在完成后重新 submit_report：\n' + args.changePrompt), { source: { kind: 'coordinator', form: 'relay', senderSessionId: sessionIdOf(exec) }, signal: exec.signal });
  const outcome = await backend.awaitReportCycle(record, agent, form, exec, record.reportSeq || 0);
  const ok = reportOk(outcome.reportTypeId);
  return {
    success: ok,
    message: '需求变更已处理（delegationId=' + record.delegationId + '）。\n新汇报类型：' + outcome.reportTypeId + '\n汇报内容：\n' + JSON.stringify(outcome.reportJson, null, 2),
  };
}

async function askQuestion(args, exec, deps) {
  const { service } = deps;
  const sid = sessionIdOf(exec);
  const record = sid ? service.findByChild(sid) : null;
  if (!record) return { success: false, message: '仅对齐者（被委托子会话）可提问' };
  const parsed = normalizeJson(args.questionsJson);
  if (parsed === null) return { success: false, message: 'questionsJson 不是合法 JSON' };
  const qs = (Array.isArray(parsed.questions) ? parsed.questions : []).filter((q) => q && typeof q.text === 'string' && q.text.trim());
  if (qs.length === 0) return { success: false, message: 'questions 为空' };
  const r = service.get(record.delegationId);
  service.update(r, { pendingQuestions: qs });
  if (typeof exec.concludeTurn === 'function') exec.concludeTurn();
  return { success: true, message: '提问已提交（' + qs.length + ' 条），等待作答。本回合结束。' };
}

export function registerTools(tools, deps) {
  const { service } = deps;
  const catalogNote = '（可用表单与用途见 list_delegations）';
  tools.register(defineProtocolTool('submit_delegation', '按委托表单提交委托，阻塞等待汇报（分布式责任的核心工具）。复杂/需求模糊的步骤设 useGrill=true 启用对齐+验收协议中间层。', {
    formId: { type: 'string', description: '委托表单 id ' + catalogNote, required: true },
    delegationJson: { type: 'json', description: '委托内容 JSON 对象（按表单 schema 填写，先 get_delegation_schema 查询）', required: true },
    useGrill: { type: 'boolean', description: '是否启用 grill 协议中间层（对齐+验收）。缺省取表单默认（通常 false）' },
    docPath: { type: 'string', description: '需求文档路径（可选；默认 .ams-docs/{delegationId}/需求文档.md）' },
  }, (args, exec) => submitDelegation(args, exec, deps)));

  tools.register(defineProtocolTool('submit_report', '被委托子会话提交 schema 化汇报（唯一上行信道）。调用后本回合结束；grill 边界成功类汇报会经验收。', {
    reportTypeId: { type: 'string', description: '汇报类型 id（get_report_schema 查询；通用：Failure/Impossible/CapabilityGap）', required: true },
    reportJson: { type: 'json', description: '汇报内容 JSON 对象（按汇报 schema 填写）', required: true },
  }, (args, exec) => submitReport(args, exec, deps)));

  tools.register(defineProtocolTool('list_delegation_records', '列出当前工作区的全部委托记录（含 delegationJson 原文、状态、delegationId），供需求变更路由与追溯。', {}, (args, exec) => listDelegations(args, exec, deps)));

  tools.register(defineProtocolTool('list_delegations', '列出当前可用的委托表单（内置 + 工作区 .ams/forms 资产，工作区覆盖内置）。', {}, (args, exec) => listForms(args, exec, deps)));

  tools.register(defineProtocolTool('get_delegation_schema', '查询单条委托表单的完整 schema（字段说明、角色、可再委托表单、汇报 schema）。', {
    formId: { type: 'string', description: '委托表单 id', required: true },
  }, (args, exec) => getDelegationSchema(args, exec, deps)));

  tools.register(defineProtocolTool('get_report_schema', '查询汇报 schema（三常驻通用 + 表单专有成功汇报）。', {
    reportTypeId: { type: 'string', description: '汇报类型 id', required: true },
  }, (args, exec) => getReportSchema(args, exec, deps)));

  tools.register(defineProtocolTool('route_change', '需求变更沿委托链路由：按 delegationId 唤醒责任子会话注入变更，阻塞等待新汇报（grill 边界新汇报仍走验收）。', {
    delegationId: { type: 'string', description: '责任委托记录的 id（list_delegations 查询）', required: true },
    changePrompt: { type: 'string', description: '需求变更描述（注入给责任子会话）', required: true },
  }, (args, exec) => routeChange(args, exec, deps)));

  tools.register(defineProtocolTool('ask_question', '对齐者专用：向作答方提交一轮提问（回合级接力——调用后本回合结束，答案将在下一回合注入）。', {
    questionsJson: { type: 'json', description: '{"questions":[{"text":"问题"}, ...]}（一轮 1-3 个问题）', required: true },
  }, (args, exec) => askQuestion(args, exec, deps)));
}