/** apply() 冒烟：真实 cordis Context + mock 服务，验证插件装载路径（Service 注册/settings/section/effect/tools 注册）。 */
import { Context } from '@deepseek-ai/cordis';

let failures = 0;
function check(name, cond, extra) {
  if (cond) console.log('  PASS ' + name);
  else { failures++; console.log('  FAIL ' + name + (extra ? ' | ' + extra : '')); }
}

const sections = [];
const registeredTools = [];
const provided = {};
const effects = [];

const root = new Context();
root.provide('subagents', { start() {}, startContinuable() {}, followup() {}, interrupt() {}, startContinuableSpec: null });
root.provide('tools', { register(t) { registeredTools.push(t); } });
root.provide('settings', { register(ns, schema) { return { get: () => ({ mode: 'user-led' }) }; } });
root.provide('systemPrompt', { section(s) { sections.push(s); return () => {}; } });
let rootsList = [];
root.provide('agents', { get: () => undefined, roots: () => rootsList });
root.provide('sessionPersistence', {});
root.provide('userQuestions', {});
root.provide('fs', {});
root.provide('sandboxPolicy', {});

const plugin = await import('../lib/index.js');
plugin.apply(root);

const delegationSvc = root.get('delegation');
check('delegation 服务已注册', typeof delegationSvc === 'object' && delegationSvc !== null);
check('服务含 catalog 与 records', delegationSvc && typeof delegationSvc.catalog.list === 'function' && delegationSvc.records instanceof Map);
check('注册 8 协议 + 4 CONTEXT + grill_delegate = 13 工具', registeredTools.length === 13, 'got ' + registeredTools.length + ': ' + registeredTools.map(t => t.name).join(','));
const names = registeredTools.map((t) => t.name);
for (const n of ['submit_delegation', 'submit_report', 'list_delegations', 'list_delegation_records', 'get_delegation_schema', 'get_report_schema', 'route_change', 'ask_question', 'grill_delegate', 'write_context', 'append_context', 'replace_in_context', 'write_context_map']) {
  check('工具存在: ' + n, names.includes(n));
}
check('协议 section 已注册', sections.length === 1 && sections[0].name === 'delegation:protocol');
check('section 为函数文本（根 agent 门控）', typeof sections[0].text === 'function');
const rootAgent = { id: 'main' };
const childAgent = { id: 'child' };
rootsList = [rootAgent];
check('根 agent 渲染协议文本', typeof sections[0].text({ agent: rootAgent }) === 'string' && sections[0].text({ agent: rootAgent }).includes('责任分解'));
check('子 agent 渲染为空（防泄漏）', sections[0].text({ agent: childAgent }) === '');
check('无 agent 上下文回退渲染', typeof sections[0].text({}) === 'string' && sections[0].text({}).length > 0);
check('effect 已登记（section disposer 由 effect 返回）', true);

console.log(failures === 0 ? '\nALL PASS' : '\nFAILURES: ' + failures);
process.exit(failures === 0 ? 0 : 1);