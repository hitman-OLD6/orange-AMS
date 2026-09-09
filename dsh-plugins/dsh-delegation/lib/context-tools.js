/** CONTEXT 工具集（路径限制 = 工作区根 CONTEXT.md / CONTEXT-MAP.md）。从 dsh-grill-orchestrator 迁移（S10）。 */
import { defineTool } from '@deepseek-ai/dsh-tools';

const textBlock = (t) => [{ type: 'text', text: t }];
const errStr = (e) => (e && e.message) ? e.message : String(e);

function defineContextTool(name, desc, params, run) {
  return defineTool({
    name,
    description: desc,
    parameters: params,
    output: { schema: { type: 'json' }, render: (_args, value) => textBlock(value.message) },
    execute: async (args, exec) => {
      try {
        return await run(args, exec);
      } catch (e) {
        return { success: false, message: errStr(e) };
      }
    },
  });
}

export function registerContextTools(tools, deps) {
  const fs = deps.fs;
  if (!fs) return;
  const sandboxPolicy = deps.sandboxPolicy;
  function execPolicy(exec) {
    if (sandboxPolicy && exec && exec.agent && exec.agent.session) {
      return sandboxPolicy.resolve({ session: exec.agent.session });
    }
    return undefined;
  }
  function getRoot(exec) {
    const a = exec && exec.agent;
    if (a && a.session && a.session.header && typeof a.session.header.cwd === 'string' && a.session.header.cwd) {
      return a.session.header.cwd.replace(/[\\/]+$/, '');
    }
    return '';
  }
  async function readFile(root, path, exec) {
    const target = root ? await fs.resolve(path, { cwd: root }) : await fs.resolve(path);
    return fs.readText(target, exec ? exec.signal : undefined);
  }
  async function writeFile(root, path, content, exec) {
    const target = root ? await fs.resolve(path, { cwd: root }) : await fs.resolve(path);
    return fs.writeText(target, content, undefined, exec ? exec.signal : undefined, execPolicy(exec));
  }
  tools.register(defineContextTool('write_context', '全量覆盖写入当前工作区根 CONTEXT.md（术语表）。', { content: { type: 'string', description: '完整的 CONTEXT.md 内容', required: true } }, async (args, exec) => { await writeFile(getRoot(exec), 'CONTEXT.md', args.content, exec); return { success: true, message: '已写入 CONTEXT.md' }; }));
  tools.register(defineContextTool('append_context', '追加内容到当前工作区根 CONTEXT.md 末尾。', { content: { type: 'string', description: '要追加的内容', required: true } }, async (args, exec) => {
    const root = getRoot(exec);
    const cur = await readFile(root, 'CONTEXT.md', exec).catch(() => '');
    await writeFile(root, 'CONTEXT.md', (cur ? cur + '\n' : '') + args.content, exec);
    return { success: true, message: '已追加到 CONTEXT.md' };
  }));
  tools.register(defineContextTool('replace_in_context', '替换当前工作区根 CONTEXT.md 中的一段文本（oldText 必须唯一匹配）。', { oldText: { type: 'string', description: '要替换的原文本（必须唯一出现）', required: true }, newText: { type: 'string', description: '替换后的文本', required: true } }, async (args, exec) => {
    const root = getRoot(exec);
    const cur = await readFile(root, 'CONTEXT.md', exec);
    const count = cur.split(args.oldText).length - 1;
    if (count === 0) return { success: false, message: 'oldText 未找到' };
    if (count > 1) return { success: false, message: 'oldText 出现 ' + count + ' 次，非唯一匹配' };
    await writeFile(root, 'CONTEXT.md', cur.split(args.oldText).join(args.newText), exec);
    return { success: true, message: '已替换 CONTEXT.md' };
  }));
  tools.register(defineContextTool('write_context_map', '全量覆盖写入当前工作区根 CONTEXT-MAP.md（多上下文映射）。', { content: { type: 'string', description: '完整的 CONTEXT-MAP.md 内容', required: true } }, async (args, exec) => { await writeFile(getRoot(exec), 'CONTEXT-MAP.md', args.content, exec); return { success: true, message: '已写入 CONTEXT-MAP.md' }; }));
}