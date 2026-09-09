/** grill_delegate 兼容包装（S10/I6/R14）：同旧签名，内部走协议路径。 */
import { defineTool } from '@deepseek-ai/dsh-tools';

const textBlock = (t) => [{ type: 'text', text: t }];
const errStr = (e) => (e && e.message) ? e.message : String(e);
const reportOk = (t) => t !== 'Failure' && t !== 'Impossible' && t !== 'CapabilityGap';

export function registerCompat(tools, deps) {
  const { service, backend } = deps;
  tools.register(defineTool({
    name: 'grill_delegate',
    description: '以 grill 流程委托一个任务：对齐→实现→验收三阶段（兼容包装，内部走 submit_delegation 协议路径）。对齐作答模式由插件设置决定（user-led=GUI 逐题弹问 / temp-agent-led=临时父克隆代答）；验收驳回自动让实现者按反馈重做。一次调用跑完整个流程。',
    parameters: {
      task: { type: 'string', description: '要委托的任务描述', required: true },
      contextPath: { type: 'string', description: '需求文档路径（默认 {工作区}/.ams-docs/需求文档.md，与旧插件一致）' },
      skipAlignment: { type: 'boolean', description: '跳过对齐阶段（默认 false）' },
      skipReview: { type: 'boolean', description: '跳过验收阶段（默认 false）' },
    },
    output: { schema: { type: 'json' }, render: (_args, value) => textBlock(value.message) },
    execute: async (args, exec) => {
      try {
        const agent = exec.agent;
        if (!agent) return { success: false, message: 'grill_delegate 需要调用方 agent' };
        const a = exec.agent;
        const workspace = (a && a.session && a.session.header && a.session.header.cwd) ? a.session.header.cwd.replace(/[\\/]+$/, '') : '';
        if (!workspace) return { success: false, message: '无法确定工作区' };
        await service.ensureLoaded(workspace);
        const form = service.catalog.get('GenericDelivery', workspace);
        if (!form) return { success: false, message: '内置表单 GenericDelivery 缺失' };
        const record = service.createRecord({
          formId: 'GenericDelivery',
          delegationJson: { Goal: args.task, Deliverable: '按任务完成并提交汇报' },
          useGrill: args.skipAlignment !== true,
          ownerSessionId: (a && (a.id || (a.session && a.session.id))) || '',
          workspace,
          docPath: null,
          parentDelegationId: null,
          skipReview: args.skipReview === true,
        });
        record.docPath = (typeof args.contextPath === 'string' && args.contextPath.trim()) ? args.contextPath.trim() : workspace + '/.ams-docs/需求文档.md';
        service.update(record, { docPath: record.docPath });
        const outcome = await backend.runDelegation(record, agent, form, exec);
        const ok = reportOk(outcome.reportTypeId);
        return { success: ok, message: 'grill 流程完成' + (ok ? '' : '（未通过）') + '。delegationId=' + record.delegationId + '\n汇报类型：' + outcome.reportTypeId + '\n汇报内容：\n' + JSON.stringify(outcome.reportJson, null, 2) };
      } catch (e) {
        return { success: false, message: 'grill 流程失败：' + errStr(e) };
      }
    },
  }));
}