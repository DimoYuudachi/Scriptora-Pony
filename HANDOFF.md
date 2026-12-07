# Scriptora Pony 会话交接

## 当前阶段

- **Phase 1 领域模型已通过阶段性验收**。下一步为 **Phase 2：模板学习通用化**，尚未开始，任务见 [通用化计划](docs/GENERALIZATION_PLAN.md)。
- Phase 1 已实现稳定模板 ID、不可变版本、固定布局结构指纹、语义字段映射、绑定复用、字段规则和模板级记忆访问隔离。定向修正补齐固定标签保护及注册、发布、恢复的共用领域校验。设计依据见 [领域模型设计](docs/design/GENERALIZATION_DOMAIN_MODEL.md)。
- Phase 0 Mock 已结束。26 项观察及五份自制工作簿的完整性结果见 [实验记录](docs/experiments/phase0/README.md)。

## 验证记录

- Phase 1 定向修正后，**定向测试 52 项、全量自动化回归 460 项通过**。全量命令为 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal`。日志位于 `artifacts/phase1-fix-targeted.log` 和 `artifacts/phase1-fix-regression.log`。
- Phase 1 实施版曾通过非增量 Release 构建和 WPF 桌面回归，日志见 `artifacts/phase1-desktop-release.log`。**定向修正后尚未重跑 WPF 回归**。收尾未重复执行测试。

## 后续技术事项

- Phase 2 接入模板候选、批准版本与绑定的跨进程持久化、历史样本选择及映射。当前绑定复用要求原 Sheet 名及结构一致，改名或换页需要显式重绑。模板版本并发唯一性由持久化阶段处理。
- 绑定确认中的字段逐对重叠检查，以及复用时扫描单元格并匹配字段的嵌套遍历，在大固定布局上有待测量。后续以代表性样本评估。
- Mock 已复现遗漏字段和语义错型通过结构校验，以及历史事件挂靠有效但无关的本期事实 ID 进入草稿。逐字段来源证据目前是领域契约，分析输出尚未提供历史来源坐标。后续需要接入证据核对、运行时定义投影及事实审查。
- 旧记忆迁移、通用草稿和检查点接入留待各自阶段。旧 OJT 路径及现有存储目录继续沿用。记忆与恢复的既有实现见 [代码审查](CODE_REVIEW.md)。
- 导出后学习真实失败的根因仍待复现。现有 `memory-error.log` 提供脱敏诊断。真实连接、OAuth 复用和自动刷新、真实历史学习及恢复、Excel 端到端，以及准确率、稳定性、Token、性能、人工确认成本均待 Phase 6 验收。真实实验仅使用自制或明确获准外发的工作簿。

## 发布记录

- v0.1.0-alpha.2 已公开发布。公开 ZIP 和完整更新包的哈希及归档扫描曾通过。本地候选修复了 PDB 路径泄露，并通过便携启动检查，未发布。安装版在线升级及无开发环境的独立设备仍未验证。历史验收见 [代码审查](CODE_REVIEW.md)。
