/** 委托目录：内置资产 + 工作区 .ams/forms 覆盖（裁定 Q9 热加载）。 */
import { readFileSync, existsSync, readdirSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import { ROLE_PROTOCOL_FRAGMENT, IMPLEMENTER_SUFFIX } from './personas.js';

const ASSET_DIR = join(dirname(fileURLToPath(import.meta.url)), 'assets', 'forms');
const BUILTIN_IDS = ['GenericDelivery', 'CodeImplementation', 'CodeResearch'];

function loadBuiltinForms() {
  const forms = new Map();
  for (const id of BUILTIN_IDS) {
    try {
      forms.set(id, JSON.parse(readFileSync(join(ASSET_DIR, id + '.json'), 'utf8').replace(/^\uFEFF/, '')));
    } catch (e) {
      console.error('[dsh-delegation] 内置表单加载失败', id, e);
    }
  }
  return forms;
}

/** 组装角色 persona：业务 persona + 协议段（有委托能力时）+ 交付纪律。 */
function hydrate(form) {
  const role = form.role || {};
  const allowed = Array.isArray(role.allowedForms) ? role.allowedForms : [];
  const parts = [role.persona || ''];
  if (allowed.length > 0) parts.push(ROLE_PROTOCOL_FRAGMENT);
  parts.push(IMPLEMENTER_SUFFIX);
  return { ...form, role: { ...role, allowedForms: allowed, persona: parts.join('\n') } };
}

/** 扫描工作区 .ams/forms/*.json（每次查询现扫，Q9 热加载）。 */
function loadWorkspaceForms(cwd) {
  const forms = new Map();
  if (!cwd) return forms;
  const dir = join(cwd, '.ams', 'forms');
  if (!existsSync(dir)) return forms;
  let entries = [];
  try {
    entries = readdirSync(dir);
  } catch (e) {
    return forms;
  }
  for (const name of entries) {
    if (!name.endsWith('.json')) continue;
    try {
      const form = JSON.parse(readFileSync(join(dir, name), 'utf8').replace(/^\uFEFF/, ''));
      if (form && typeof form.formId === 'string') forms.set(form.formId, hydrate(form));
    } catch (e) {
      console.error('[dsh-delegation] 工作区表单解析失败', name, e);
    }
  }
  return forms;
}

export function createCatalog() {
  const builtin = new Map([...loadBuiltinForms()].map(([k, v]) => [k, hydrate(v)]));
  return {
    list(cwd) {
      const ws = loadWorkspaceForms(cwd);
      const merged = new Map(builtin);
      for (const [id, form] of ws) merged.set(id, form); // 工作区覆盖内置（Q9）
      return [...merged.values()].map((f) => ({
        formId: f.formId,
        name: f.name,
        description: f.description,
        allowedForms: f.role.allowedForms,
        grillDefault: f.grillDefault === true,
      }));
    },
    get(formId, cwd) {
      const ws = loadWorkspaceForms(cwd);
      if (ws.has(formId)) return ws.get(formId);
      return builtin.get(formId) || null;
    },
    reportSchema(reportTypeId, cwd) {
      const ws = loadWorkspaceForms(cwd);
      for (const form of [...builtin.values(), ...ws.values()]) {
        if (form.reportSchema && form.reportSchema.typeId === reportTypeId) return form.reportSchema;
      }
      return null;
    },
  };
}