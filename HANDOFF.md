# Scriptora Pony 会话交接

## 当前阶段与下次起点

- **Phase 5 于 2026-12-10 通过阶段性验收。** 本提交建立 Phase 5 基线。阶段范围及验收条件见[通用化计划](docs/GENERALIZATION_PLAN.md#phase-5)。
- 起始基线为 `codex/weekly-report-alpha` 的 `76d9df29a0000310f3115113e9b87a156e98d622`，开始时工作区干净，上一轮 509 项通过。续作时先核对实际 HEAD 和工作区。
- 产品面向个人本地 AI 办公辅助。优先易用性、响应速度、生成质量、Token 消耗和维护成本。遵守 KISS、YAGNI、SRP、DRY，复用现有 WPF、工作流和存储，保持 OJT 行为及现有文案。减少操作、重复确认和等待。证据用于核查，最终内容由用户编辑确认。
- Phase 1、Phase 2 已通过阶段性验收，Phase 3 暂通过阶段性验收，其遗留性能与真实环境验证纳入 Phase 6。
- Phase 1 已实现稳定模板 ID、不可变版本、固定布局结构指纹、语义字段映射、绑定复用、字段规则和模板级记忆访问隔离。定向修正补齐固定标签保护及注册、发布、恢复的共用领域校验。设计依据见 [领域模型设计](docs/design/GENERALIZATION_DOMAIN_MODEL.md)。
- Phase 0 Mock 已结束。26 项观察及五份自制工作簿的完整性结果见 [实验记录](docs/experiments/phase0/README.md)。

## Phase 2 实施

- `TemplateLearningService` 接收显式目标页、参考页和可空业务期间。复用现有分析器和缓存，参考页只传结构、值类型及填写状态。分析建议附带逐字段证据，校验来源角色和坐标。用户可补漏项、改类型或独立提交人工定义。确认时为新字段分配稳定 ID，并同步更新条件和历史映射。
- `JsonTemplateRegistry` 单独保存批准定义、版本、字段 ID 历史及绑定，按用户、工作区和模板隔离。同目录暂存文件写完并同步后原子发布。发布及重绑使用模板级文件锁，检查最新版本。重绑保存历史映射时沿用批准证据的文档和内容版本。已确认历史映射可计算填写频率，输出为计数。
- 当前由调用方显式提供模板 ID。相同结构不会自动取得同一身份。结构变化、改名、换页必须显式重绑。改值而结构及可写条件未变时可复用，参考页的正文改动只有在改变分析所用结构信号时才使分析缓存失效。获批数据损坏时报错，既有的较早版本仍可按版本号读取。
- 五份既有合成工作簿已精确放行并纳入测试输入，干净检出可运行测试，无需 Python 生成样本。其他工作簿继续由原规则忽略。

## Phase 3 实施

- 通用历史学习使用 Phase 2 已确认的工作簿和逐字段映射。历史事件、稳定事实、写作风格、字段规则与确认状态、显式用途授权分别存储。AI 候选始终待审且无授权，历史事件无事实复用权限。通用读取按用户、工作区、模板、文档、敏感级别、用途、有效期和当前语义字段契约过滤，仅返回授权正文及标识，省略历史证据原文。
- 字段契约签名覆盖稳定 ID、数据类型、语义描述、指示、约束和填写条件。升版时仅移动位置或改显示名可继续复用。移除字段或变更受检规则时暂停旧授权复用。字段含义或单位变化仍需确认人分配新 ID。
- 增量来源键按模板和文档隔离，SHA-256 比对已确认映射与实际输入。相同输入跳过抽取和写入，修改时只提取受影响的来源。使用既有来源锁和快照版本检查。只有明确完整观察的同一物理来源才可判定 Sheet 删除，保留其他来源与检查点引用。
- 迁移提供零写入预演、校验后复制、重复执行检测和按批撤销。旧 OJT 源记录和条目保持原样。迁移副本保留敏感级别和记录日期，重新确认前无复用权限。撤销保留同期新增和独立审查后的结果。缺来源或来源已变化的旧记录需要人工重新核对。
- 实施取舍：含通用元数据的快照使用 Schema 3，纯旧方式写入仍为 Schema 2。新程序能读取 Schema 1、2，旧程序遇到 Schema 3 拒绝读取。旧 JSON 交流导出继续限于旧条目，并过滤失效引用；导入不会转移模板授权。新同步每批一次原子提交，批中失败或取消时未提交的来源会在重试时重新提取。

## Phase 3 验证

- 定向 `dotnet test OjtAssistant.Tests --no-restore --disable-build-servers -m:1 --filter FullyQualifiedName~TemplateMemoryTests -v minimal` 共 **13 项通过**；全量 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal` 共 **490 项通过**，包含既有 477 项。日志见 `artifacts/phase3-focused.log` 和 `artifacts/phase3-regression.log`。
- 现有 WPF 回归通过，非增量 Release 构建 0 错误、0 警告，使用模拟连接。日志见 `artifacts/phase3-wpf.log`。
- 两个独立进程验证 v2 旧快照、v3 授权和迁移记录可读取，重复迁移不写入。日志见 `artifacts/phase3-restart.log`。

## Phase 4 实施与验证

- 优先修复授权回退。通用读取和审查要求最新可验证快照。损坏时拒绝从旧快照复用，回退后重新保存及显式恢复都会清除模板复用授权。旧 OJT 的内容回退策略保留。实施通用生成前先单独通过 **2 项授权回退测试**，日志见 `artifacts/phase4-authorization.log`。
- 通用入口使用已批准模板及映射，业务日期可空。单次生成支持润色、总结、跨字段多事实综合和已授权的历史写作风格。本期事实、稳定背景、风格及字段规则分开传递。证据 ID 可选，保留有效引用供核查。信息不足的草稿栏允许留空。
- 用户可自由编辑、补填或清空可选项，再明确确认最终值。保留绑定、源文件、审批有效性、必填条件和 Excel 类型检查。生成后既有草稿可继续审定，授权变更约束后续记忆读取。通用检查点使用 Schema 2，旧 OJT 继续使用 Schema 1。通用与 OJT 共用发布和恢复机制，后学习读取已验证发布检查点的审定值并按草稿 ID 去重。正式通用交互留待 Phase 5。
- 仅通用写入启用 Excel 原生数字、日期、布尔值和百分比。输入按明确区域格式或支持的 ISO 日期解析，含分组符或超出 Excel 15 位有效精度的输入会被拒绝。原单元格格式、公式及周报文本写入路径继续沿用。
- 写作定向 `dotnet test OjtAssistant.Tests --no-restore --disable-build-servers -m:1 --filter 'FullyQualifiedName~TemplateWorkflowTests|FullyQualifiedName~ContentGenerationTests|FullyQualifiedName~AuthorizationRollback' -v minimal` 共 **50 项通过**。全量 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal` 共 **509 项通过**。覆盖无证据人工补填、跨字段综合、风格复用、留空、审批编辑、五份合成 Excel 写入及源哈希。日志见 `artifacts/phase4-writing-focused.log` 和 `artifacts/phase4-writing-regression.log`。
- 非增量 Release 构建 0 错误、0 警告，WPF 回归通过。三个独立进程验证无证据的人工修改值在发布后中断时可恢复，输出文件未重写，最终审定值只学习一次。日志见 `artifacts/phase4-writing-wpf.log` 和 `artifacts/phase4-writing-restart.log`。本轮使用 Mock，真实生成质量、响应时间与 Token 消耗未实测。

## Phase 5 实施与验证

- 主窗沿用文件卡。OJT 默认选最新周，可显式切到通用模式。其他工作簿直接进入通用选择。参考页默认折叠，可恢复唯一有效绑定的选择，明确清空后保留空选择。按用户和工作区枚举最新本地登记，验证文档、页、结构、字段和参考页。结构相似的副本仅列为候选。主窗切换选择时取消过期查询。
- 首次在一个窗口确认项目、坐标、类型和历史映射，可增删项目，改名或调整必填。坐标重绑沿用原模板身份。更改定义时发布新版本，更改类型时分配新字段 ID。模板分析和首次审核可取消。创建窗复用现有进度窗、结果表和保存对话框，整段备忘可供多个字段使用；缺少草稿的栏也能补填。导出校验仍由已有工作流负责。发布后学习审定值，失败可在当前创建窗单独重试。
- 用户于 2026-12-09 确认：若已有模板需要用户另行回答一个条件（例如是否出差），仅对此类模板在创建窗显示相应问题，回答后可生成。普通表只填本次内容。由其他字段决定的条件沿用已有字段规则。
- 全量 `dotnet test OjtAssistant.Tests --no-restore -v minimal` **516 项通过**（原 509 项及新增 7 项）。覆盖本地候选隔离及歧义、整段输入、无证据补填、单独重试学习及幂等。五份合成表通过通用创建工作流导出，比较全部工作表中非目标单元格的值或公式，五份源文件的 SHA-256 均保持一致。日志见 `artifacts/phase5-regression.log`。
- Release 构建及 WPF 回归使用 `dotnet build tools/DesktopChecks -c Release --no-restore -v quiet` 和构建输出的 `DesktopChecks.dll`。五份合成表从主窗进入创建窗，首次每份分析一次、审核一次，回访均无分析或审核。另测审核取消后重试、参考页恢复和清空、长文件名及 31 字符页名、键盘焦点、条件确认和既有 OJT 快速生成及取消。144 条原有资源逐项对照 HEAD 一致，五条定稿逐字一致。日志见 `artifacts/phase5-wpf-build.log` 和 `artifacts/phase5-wpf.log`。
- WPF 使用模拟连接，导出及故障重试通过工作流驱动，系统保存对话框未做自动点击。真实 AI、Excel 客户端人工验收、性能与断电恢复仍按 Phase 6 计划处理。

## Phase 5 实施前调查（历史记录）

- 采用现有两屏流程。主窗复用文件卡和 `次へ`，通用模式选择可见目标页和可选参考页。唯一且仍有效的已批准绑定直接复用。仅有结构匹配时推荐模板，由用户确认。首次学习和变更集中在一处审核。
- 两项已核实的接入缺口。模板登记目前只能按 ID 读取，需要轻量本地候选查询。通用生成目前要求每条事实先归属字段，需要支持整段备忘，让用户在同一结果表里编辑、补填、确认并导出。
- 导出成功后自动学习最终审定值，学习失败可独立重试。用五份合成 Excel 验收首次及回访路径，复跑现有 **509 项**基线、新增用例和 WPF 回归。完整范围见 [Phase 5 实施方案](docs/GENERALIZATION_PLAN.md#phase-5)。

### 已确认日语文案

| 用途 | 最终文案 |
| --- | --- |
| 通用输入栏 | 今回の記入内容 |
| 目标页未选 | 作成対象シートを選択してください。 |
| 首次审核 | 記入項目の確認 |
| 匹配需要确认 | テンプレートを選択してください。 |
| 学习已保存 | 学習結果を保存しました。 |

以上逐字采用，无需重新讨论。其他新增文案优先复用 `Strings.xaml` 的现有表达，保持用词、叙述方式、敬语程度及术语一致。

## Git 基线

- 续作分支为 `codex/weekly-report-alpha`，跟踪 `origin/codex/weekly-report-alpha`。收尾提交覆盖 Phase 2–4 的实现和测试、五份合成 Excel 样本及 Phase 5 调查记录。使用 `git log -1 --oneline` 和 `git status --short --branch` 核对实际提交及本地状态。

## 验证记录

- 2026-12-08 清理构建输出、过期日志及临时探针后，从干净输出目录重建并执行 `dotnet test OjtAssistant.Tests --disable-build-servers -m:1 -p:NuGetAudit=false -v minimal`，**509 项通过，0 项失败、0 项跳过**。使用 `dotnet build tools/DesktopChecks -c Release --no-incremental --disable-build-servers -m:1 -p:NuGetAudit=false` 构建，0 错误、0 警告。运行 `DesktopChecks.dll` 的 WPF 回归通过，使用模拟连接。日志见 `artifacts/cleanup-20261208-regression.log` 和 `artifacts/cleanup-20261208-wpf.log`。保留已记录的阶段验收日志及 Phase 0 样本、标注和结果。
- Phase 1 定向修正后，**定向测试 52 项、全量自动化回归 460 项通过**。全量命令为 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal`。日志位于 `artifacts/phase1-fix-targeted.log` 和 `artifacts/phase1-fix-regression.log`。
- 正式实施前已重跑定向修正后的 Phase 1 WPF 基线，非增量 Release 构建 0 错误、0 警告，WPF 通过。日志见 `artifacts/phase2-wpf-baseline.log`。
- Phase 2 定向测试 17 项、全量 477 项通过。覆盖五份工作簿的有历史和无历史模式、源文件哈希、证据及标签保护、缓存失效、权限、用户隔离、并发发布、原子保存和故障恢复。命令为 `dotnet test OjtAssistant.Tests --no-restore --disable-build-servers -m:1 --filter FullyQualifiedName~TemplateLearningTests -v minimal` 及 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal`。日志见 `artifacts/phase2-focused.log` 和 `artifacts/phase2-regression.log`。
- Phase 2 非增量 Release 及 WPF 回归通过，另由第二个独立进程重开并复用批准绑定。日志见 `artifacts/phase2-wpf-regression.log` 和 `artifacts/phase2-restart.log`。WPF 使用模拟连接。

## 后续技术事项

- 绑定确认中的字段逐对重叠检查，以及复用时扫描单元格并匹配字段的嵌套遍历，在大固定布局上有待测量。后续以代表性样本评估。
- 模板候选查询已实现，大量本地模板的目录枚举耗时尚未测量。跨存储并发、极端授权回退和实际断电是低优先级技术债务，本轮未扩展相关机制。
- 原子发布和并发冲突在本地文件系统验证。异常恢复覆盖取消、失败重试、遗留暂存文件和损坏登记显式读取旧版本。实际断电恢复未验证。
- 单工作区 JSON 快照仍整体读取和写入。大规模记忆的时间、内存与快照吞吐、发布期间外部改动的真实环境验证纳入 Phase 6。删除依赖调用方提供完整工作簿观察及正确的观察来源标识。缺少可核对来源的旧条目保留在 OJT 路径。
- 导出后学习真实失败的根因仍待复现。现有 `memory-error.log` 提供脱敏诊断。真实连接、OAuth 复用和自动刷新、真实历史学习及恢复、Excel 端到端，以及准确率、稳定性、Token、性能、人工确认成本均待 Phase 6 验收。真实实验仅使用自制或明确获准外发的工作簿。

## 发布记录

- v0.1.0-alpha.2 已公开发布。公开 ZIP 和完整更新包的哈希及归档扫描曾通过。本地候选修复了 PDB 路径泄露，并通过便携启动检查，未发布。安装版在线升级及无开发环境的独立设备仍未验证。历史验收见 [代码审查](CODE_REVIEW.md)。
