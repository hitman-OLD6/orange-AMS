/** 服务层离线测试：记录持久化往返 + byChild 反查 + waitState 信号。 */
import { DelegationService } from '../lib/service.js';
import { mkdtempSync, existsSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

let failures = 0;
function check(name, cond, extra) {
  if (cond) console.log('  PASS ' + name);
  else { failures++; console.log('  FAIL ' + name + (extra ? ' | ' + extra : '')); }
}

const ws = mkdtempSync(join(tmpdir(), 'dshdel-svc-'));

(async () => {
  const s1 = new DelegationService({ reflect: { provide: () => {} } });
  const r1 = s1.createRecord({ formId: 'CodeResearch', delegationJson: { Target: 'x' }, useGrill: false, ownerSessionId: 'main', workspace: ws, docPath: null, parentDelegationId: null });
  s1.linkChild(r1, 'child-abc');
  s1.update(r1, { status: 'reported', reportTypeId: 'CodeResearchResult', reportJson: { summary: 's' }, reportSeq: 1 });
  const file = join(ws, '.ams-docs', 'delegations', r1.delegationId + '.json');
  check('记录落盘', existsSync(file));
  const onDisk = JSON.parse(readFileSync(file, 'utf8'));
  check('落盘含 reportTypeId 与 childSessionId', onDisk.reportTypeId === 'CodeResearchResult' && onDisk.childSessionId === 'child-abc');

  // 新服务实例（模拟重启）加载恢复
  const s2 = new DelegationService({ reflect: { provide: () => {} } });
  await s2.ensureLoaded(ws);
  check('重启后记录恢复', s2.get(r1.delegationId) !== null);
  check('byChild 反查恢复', s2.findByChild('child-abc') !== null && s2.findByChild('child-abc').delegationId === r1.delegationId);
  check('list 含记录', s2.list(ws).length === 1);

  // waitState 信号 + abort
  const p = s2.waitState(r1.delegationId, (r) => r.status === 'changed', undefined);
  s2.update(s2.get(r1.delegationId), { status: 'changed' });
  const got = await Promise.race([p, new Promise((_, rej) => setTimeout(() => rej(new Error('timeout')), 2000))]);
  check('waitState 状态信号触发', got && got.status === 'changed');

  const ac = new AbortController();
  const p2 = s2.waitState(r1.delegationId, (r) => r.status === 'never', ac.signal).then(() => 'resolved', (e) => 'rejected:' + e.message);
  ac.abort();
  const out2 = await p2;
  check('waitState abort 拒绝', out2 === 'rejected:已取消', out2);

  console.log(failures === 0 ? '\nALL PASS' : '\nFAILURES: ' + failures);
  process.exit(failures === 0 ? 0 : 1);
})();