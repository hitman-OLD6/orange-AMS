# ADR 0042: DSH 委托能力重写为表单驱动协议栈（dsh-delegation 插件）

- 日期：2026-08（对齐记录见 `docs/dsh-delegation/`）
- 状态：已采纳
- 影响范围：DSH 侧新插件 dsh-delegation（本仓库 `dsh-plugins/dsh-delegation/`）、DSH profile `cordis.patch.yml`、旧插件 dsh-grill-orchestrator 退役

## 背景

DSH 采用主体责任制：主 agent 全权规划与执行，子 agent 是工具调用的瞬态语义（subagent/subagent_fork/workflow/ralph），委托返回后无身份、无状态、不可路由。实验插件 dsh-grill-orchestrator 把 grill 实现为"父端工具内部的集中编排"，责任未分出、协议结构缺失，未达预期。AMS（本仓库）以委托/汇报双信道 + grill 协议中间层 + 读档链实现分布式责任，经 `docs/dsh-ams-port/port-analysis.md` 分析与需求 grill（Q1–Q12）对齐，决定移植。

## 决策

1. **委托 = 表单驱动协议栈**：委托能力重写为协议工具六件（submit_delegation/list_delegations/get_delegation_schema/submit_report/get_report_schema/route_change），委托表单（JSON schema + 绑定角色 + workflowPrompt + 汇报 schema + grill 默认）是唯一契约入口；useGrill 是 submit_delegation 的 tool 参数。
2. **双信道纪律**：父子之间只有委托下行与汇报上行；原生 report 工具在协议子会话内被 submit_report 取代；原生委托工具（subagent 族）保留为低级原语但协议子会话一律 deny（Q1-b 渐进收编）。
3. **协议中间层**：grill 边界 = 对齐层（对齐者⇄作答方，产出对齐契约）→ 实现层（只见契约）→ 验收层（验收者对照契约+产物，accept 原样上行 / reject 反馈注入，上限 5）；对齐层→实现层是后端内部转交，不构成业务委托边；中间层克隆本边委托者。
4. **回合级接力变体**：AMS 的 AskQuestion 工具级阻塞在 DSH 不可行（userQuestions.ask 对 owned child 抛 DELEGATED_CALLER；长挂起工具调用撞工具超时策略），改为：子侧工具提交即回合结束，父侧 relay 后 followup 注入答案开启新回合。语义等价（子驱动协议保持），阻塞粒度从工具级变回合级。
5. **结构性守门**：对齐完成须契约文档存在且非空；对齐轮次上限 20、验收驳回上限 5；异常/取消 → Failure 汇报。
6. **读档链路由**：委托记录常驻（`.ams-docs/delegations/{id}.json`），主 agent 经记录列表（含 delegationJson 原文）选 delegationId 注入变更；grill 边界读档后新汇报仍走验收层。

## 权衡

- 回合级接力牺牲了 AMS"同一回合内问答"的连续性，换来 DSH 原生 followup 的稳定性与用户慢慢作答的容错；token 成本相近。
- 协议为主、原生共存（而非全量替换）保留 workflow/ralph 的编排价值，向全量收编的收敛通道 = 改预设行。
- 委托记录常驻不删除，换取读档链路由与追溯，代价是磁盘记录增长（清理机制后置）。

## 后果

- 主 agent 由"全能执行者"转为"责任分解者"（协议注入段），子 agent 同构——分布式责任模型落地。
- 范围外（后置）：MRA 角色切换、后台非阻塞委托、超时工具没收、按角色模型路由。
