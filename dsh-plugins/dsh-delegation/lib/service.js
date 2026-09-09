/** 委托后端服务：委托记录（运行时权威 + 文件持久化）+ 状态变更信号（裁定 I1/I2）。 */
import { EventEmitter } from 'node:events';
import { randomUUID } from 'node:crypto';
import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { createCatalog } from './catalog.js';

const RECORDS_DIR = '.ams-docs/delegations';

export class DelegationService { // 不继承 cordis Service：由 index.js 直接 ctx.provide('delegation', service)（规避运行时双 cordis 实例风险）
  constructor() {
    this.records = new Map();   // delegationId -> record
    this.byChild = new Map();   // childSessionId -> delegationId
    this.emitters = new Map();  // delegationId -> EventEmitter
    this.loadedWorkspaces = new Set();
    this.catalog = createCatalog();
  }

  emitRecord(record) {
    const em = this.emitters.get(record.delegationId);
    if (em) em.emit('state', record);
  }

  /** 等待记录满足谓词（状态信号 + abort）。 */
  waitState(delegationId, predicate, signal) {
    return new Promise((resolve, reject) => {
      const em = this.emitters.get(delegationId);
      if (!em) return reject(new Error('委托不存在: ' + delegationId));
      let done = false;
      const finish = (fn, v) => { if (done) return; done = true; cleanup(); fn(v); };
      const onState = () => {
        const r = this.records.get(delegationId);
        if (!r || predicate(r)) finish(resolve, r);
      };
      const onAbort = () => finish(reject, new Error('已取消'));
      const cleanup = () => {
        em.off('state', onState);
        if (signal) signal.removeEventListener('abort', onAbort);
      };
      em.on('state', onState);
      if (signal) {
        if (signal.aborted) return onAbort();
        signal.addEventListener('abort', onAbort, { once: true });
      }
      onState();
    });
  }

  async ensureLoaded(workspace) {
    if (!workspace || this.loadedWorkspaces.has(workspace)) return;
    this.loadedWorkspaces.add(workspace);
    const dir = join(workspace, RECORDS_DIR);
    if (!existsSync(dir)) return;
    let entries = [];
    try { entries = readdirSync(dir); } catch { return; }
    for (const name of entries) {
      if (!name.endsWith('.json')) continue;
      try {
        const record = JSON.parse(readFileSync(join(dir, name), 'utf8'));
        if (record && typeof record.delegationId === 'string' && !this.records.has(record.delegationId)) {
          this.records.set(record.delegationId, record);
          this.emitters.set(record.delegationId, new EventEmitter());
          if (record.childSessionId) this.byChild.set(record.childSessionId, record.delegationId);
        }
      } catch (e) { /* 忽略坏记录 */ }
    }
  }

  createRecord({ formId, delegationJson, useGrill, ownerSessionId, workspace, docPath, parentDelegationId, skipReview }) {
    const delegationId = randomUUID();
    const record = {
      delegationId,
      formId,
      delegationJson,
      useGrill: !!useGrill,
      ownerSessionId,
      workspace,
      docPath,
      childSessionId: null,
      status: 'creating',
      reportTypeId: null,
      reportJson: null,
      alignRound: 0,
      reviewRound: 0,
      pendingQuestions: null,
      parentDelegationId: parentDelegationId || null,
      skipReview: skipReview === true,
      createdAt: new Date().toISOString(),
    };
    this.records.set(delegationId, record);
    this.emitters.set(delegationId, new EventEmitter());
    this.persist(record);
    return record;
  }

  get(delegationId) {
    return this.records.get(delegationId) || null;
  }

  findByChild(childSessionId) {
    const id = this.byChild.get(childSessionId);
    return id ? this.records.get(id) : null;
  }

  linkChild(record, childSessionId) {
    record.childSessionId = childSessionId;
    this.byChild.set(childSessionId, record.delegationId);
    this.emitRecord(record);
    this.persist(record);
  }

  update(record, patch) {
    Object.assign(record, patch);
    this.emitRecord(record);
    this.persist(record);
  }

  /** 原子写盘（插件自身状态文件，走 node:fs；委托记录是协议权威数据）。 */
  persist(record) {
    if (!record.workspace) return;
    try {
      const dir = join(record.workspace, RECORDS_DIR);
      mkdirSync(dir, { recursive: true });
      writeFileSync(join(dir, record.delegationId + '.json'), JSON.stringify(record, null, 2), 'utf8');
    } catch (e) {
      console.error('[dsh-delegation] 记录持久化失败', record.delegationId, e);
    }
  }

  list(workspace) {
    const out = [];
    for (const r of this.records.values()) {
      if (r.workspace === workspace) {
        out.push({
          delegationId: r.delegationId,
          formId: r.formId,
          status: r.status,
          useGrill: r.useGrill,
          delegationJson: r.delegationJson,
          reportTypeId: r.reportTypeId,
          createdAt: r.createdAt,
        });
      }
    }
    return out;
  }
}