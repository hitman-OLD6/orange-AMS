/** dsh-delegation：DSH 委托体系插件（表单驱动协议栈）。 */
import z from '@deepseek-ai/schemastery';
import { DelegationService } from './service.js';
import { createBackend } from './backend.js';
import { registerTools } from './tools.js';
import { registerContextTools } from './context-tools.js';
import { registerCompat } from './compat.js';
import { DELEGATION_PROTOCOL } from './personas.js';

export const name = 'dsh-delegation';
export const inject = ['fs', 'subagents', 'tools', 'settings', 'sandboxPolicy', 'userQuestions', 'agents', 'sessionPersistence'];

export function apply(ctx) {
  const subagents = ctx.get('subagents');
  const tools = ctx.get('tools');
  if (!subagents || !tools) return;

  const service = new DelegationService();
  ctx.provide('delegation', service);

  // settings：对齐作答模式（全局切换，裁定 Q5/R11）
  let modeScope;
  try {
    const settings = ctx.get('settings');
    if (settings) {
      modeScope = settings.register('delegation', z.object({
        mode: z.union([z.const('user-led'), z.const('temp-agent-led')])
          .default('user-led')
          .description('对齐作答模式：user-led=GUI 逐题弹问真实用户；temp-agent-led=临时父克隆静默代答（嵌套边界自动降级此模式）'),
      }));
    }
  } catch (e) {
    console.error('[dsh-delegation] settings 注册失败:', e);
  }

  const backend = createBackend({
    service,
    subagents,
    agents: ctx.get('agents'),
    sessionPersistence: ctx.get('sessionPersistence'),
    userQuestions: ctx.get('userQuestions'),
    getMode: () => {
      if (modeScope) {
        const v = modeScope.get();
        if (v && v.mode === 'temp-agent-led') return 'temp-agent-led';
      }
      return 'user-led';
    },
  });

  registerTools(tools, { service, backend, subagents });
  registerContextTools(tools, { fs: ctx.get('fs'), sandboxPolicy: ctx.get('sandboxPolicy') });
  registerCompat(tools, { service, backend });

  // 主 agent 委托协议注入（I5/R5：只加段不改 persona）
  ctx.effect(() => {
    const sp = ctx.get('systemPrompt');
    if (!sp) return;
    const agentsReg = ctx.get('agents');
    return sp.section({
      name: 'delegation:protocol',
      order: 50,
      text: (context) => {
        const a = context && context.agent;
        if (!a) return DELEGATION_PROTOCOL;
        if (!agentsReg) return DELEGATION_PROTOCOL;
        try {
          return agentsReg.roots().includes(a) ? DELEGATION_PROTOCOL : '';
        } catch (e) {
          return DELEGATION_PROTOCOL;
        }
      },
    });
  });

  console.error('[dsh-delegation] apply ok');
}