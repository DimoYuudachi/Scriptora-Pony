# 通用化领域模型设计

状态为 Phase 1 设计稿，待审查及实施批准。依据当前工作树（HEAD `f1cd0a4`，含既有未提交修改）与 [Phase 0 实验](../experiments/phase0/README.md)。以下源码结论来自静态核实，真实 AI 验收留至 Phase 6。

建议在现有工作流外增加用户确认的模板版本，用稳定字段 ID 关联语义、坐标、历史样本和草稿。已绑定的模板版本和工作簿哈希共同约束导出。OJT 继续经现有入口执行，通用路径的规则独立启用。

## 已核实的业务耦合

| 位置 | 当前行为 | 设计边界 |
| --- | --- | --- |
| [MainWindowViewModel](../../OjtAssistant.Desktop/ViewModels/MainWindowViewModel.cs#L217) | 加载后只列可见且通过 `IsWeeklySheet` 的 Sheet，按名称默认选最新一张。打开生成窗时直接装配周报工作流。 | 周报保留选周行为。通用模式由用户确认模板、目标页及参考页。 |
| [DocumentCreationViewModel](../../OjtAssistant.Desktop/ViewModels/DocumentCreationViewModel.cs#L84) | 直接注入 `WeeklyDocumentWorkflow`，从 `OJT_yyMMdd` 解析日期，展示周标签，使用周日期生成，调用同一工作流导出和后学习。 | 日期与周报标签留在 OJT 接入层。通用实例可无业务日期。 |
| [WeeklyDocumentWorkflow](../../OjtAssistant.Application/Services/Workflow/WeeklyDocumentWorkflow.cs#L21) 与 [WeeklyReportLearner](../../OjtAssistant.Application/Services/Generation/WeeklyReportLearner.cs#L119) | 先校验工作簿哈希，再恢复导出并同步历史。固定表头解析、历史填充率与周报字段筛选，`TemplateId` 拼接文档类型和 Sheet。 | 保留周报策略。文件读写、发布及检查点复用现有服务。 |
| [WeeklyHistoryMemoryService.RecoverExportsAsync](../../OjtAssistant.Application/Services/Memory/WeeklyHistoryMemoryService.cs#L152) | 按周报截止日期筛任务，也包含当天有待确认输出哈希的任务。检查范围与文档别名，确认已发布后接续学习。其 `LearnExportAsync` 还以目标周次日为同步截止。 | 日期筛选及后学习属于策略。复用 [WorkflowRecoveryService](../../OjtAssistant.Application/Services/Workflow/WorkflowRecoveryService.cs#L153) 的发布哈希核对、并发恢复及状态补记。通用路径按持久化任务归属、已绑定版本和发布状态恢复。 |
| [WeeklyHistoryMemoryService.SynchronizeAsync](../../OjtAssistant.Application/Services/Memory/WeeklyHistoryMemoryService.cs#L40) 与 [SourceMemoryLearningService.RemoveMissingAsync](../../OjtAssistant.Application/Services/Memory/SourceMemoryLearningService.cs#L109) | 周报层按 `report:{documentId}:`、周报命名及当前文件曾观察到的 Sheet 找出删除项。共用方法只按前缀和现存集合移除分析，保留其他分析引用的条目，检查点仍引用的条目归档，并重试版本冲突。 | 共用清理的算法可复用。通用来源集必须限定在所属模板与文档，并具备可信的完整观察。用户取消参考页选择、读取失败、部分导入均不能当作删除。 |
| [DocumentWorkflowService](../../OjtAssistant.Application/Services/Workflow/DocumentWorkflowService.cs#L324) | 主体负责草稿与导出，挂载记忆时仍可依赖周报历史服务解析文档别名，并把目标日期用作记忆截止。 | 需要将文档身份解析与周报同步解耦。实现前保留现有存储与路径别名语义。 |
| [GenerationPromptBuilder](../../OjtAssistant.Application/Services/Generation/GenerationPromptBuilder.cs#L140) 与 [AiContentGenerator](../../OjtAssistant.Application/Services/Generation/AiContentGenerator.cs#L101) | 以 `DocumentType == "OJT週報"` 启用覆盖复核、评分及格式行为。 | 保留现有入口和策略。通用模板的显示名称或类型文本不能触发 OJT 专用规则。 |
| [AiTemplateAnalyzer](../../OjtAssistant.Application/Services/Templates/AiTemplateAnalyzer.cs#L52) | 桌面 DI 注册分析器与缓存服务，周报生成调用 `WeeklyReportLearner`。分析器校验响应与工作表结构，Phase 0 复现语义错误可通过。 | 接作候选来源。已批准的模板注册数据独立持久化，分析缓存可以重建。 |

## 模型与依赖

现有依赖为 Desktop 装配 Application、Infrastructure、Core，Application 和 Infrastructure 各自依赖 Core。保持这条依赖方向。Core 保存模板、实例与证据的数据约束。Application 处理确认、映射、事实选择及工作流。Infrastructure 负责 Excel 和持久化，Desktop 负责选择和审查。

| 对象 | 设计 |
| --- | --- |
| [TemplateDefinition](../../OjtAssistant.Core/Models/Templates/TemplateDefinition.cs) / [TemplateField](../../OjtAssistant.Core/Models/Templates/TemplateField.cs) | 保留现有运行时结构及 `Sections`、`Id`、`Range`、`DataType` 和约束。增加一份已批准版本记录，保存规范布局及字段规则。绑定实例时把确认后的坐标投影到运行时 `Range`，继续供生成、确认和写入使用。运行时目标及参考 Sheet 名继续从当前请求提供。 |
| [WorkflowDraft](../../OjtAssistant.Core/Models/Workflow/WorkflowDraft.cs) / [WorkflowCheckpoint](../../OjtAssistant.Core/Models/Workflow/WorkflowCheckpoint.cs) | 通用草稿固定模板 ID、版本及实例绑定，沿用已有草稿定义、源路径和文件哈希。恢复沿用该快照，即使已发布更新版本。检查点 Schema 与模板业务版本各自演进。 |
| [GenerationFact](../../OjtAssistant.Core/Models/Generation/GenerationFact.cs) / [GeneratedFieldValue](../../OjtAssistant.Core/Models/Generation/GeneratedFieldValue.cs) | 复用现有事实 ID 与字段值。通用路径在应用层保留每条声明和允许引用的事实，汇总为已有字段值及证据 ID。 |
| [MemoryScope](../../OjtAssistant.Core/Models/Memory/MemoryScope.cs) / [MemorySnapshot](../../OjtAssistant.Core/Models/Memory/MemorySnapshot.cs) | 用户和工作区继续确定存储归属。通用记忆查询和来源键增加模板维度。初期在同一工作区快照内隔离，避免同时改路径、锁和检查点归属。 |

### 三种身份

- `TemplateId` 为用户确认注册时产生的随机 GUID，在归属范围内唯一且稳定。文件改名、复制、移位、重发版本都不重算。用户确认相同业务模板时复用 ID，语义独立的模板注册新 ID。只按已确认绑定解析身份。
- `TemplateVersion` 为同一模板下单调递增的整数。每次批准发布产生不可变版本，包含确认人和时间、规范字段与布局。调整位置、字段约束或填写规则都产生新版本。回退时用旧定义发布一个新版本，既有草稿继续引用原版本。
- `DocumentId` 沿用文档谱系和显式复制别名，用于定位工作簿历史。实例绑定记录模板版本、文档和实际目标 Sheet。业务期间可为空。记录选择的历史 Sheet 与各自确认的映射。已绑定实例重新读取后，应检查映射所依赖的结构是否变化。生成和导出继续校验源文件哈希。

现有生成请求和结果使用非空的 `TargetDate`。通用工作流接入时须为无日期实例增加可空期间契约，先复核生成提示、结果校验、记忆截止和恢复排序的调用方。旧周报请求与检查点继续要求原有目标日期。

### 结构指纹

以带算法版本的 SHA-256 对规范化结构编码。第一版输入为相对布局内已标注的固定标签坐标及文本、合并矩形、公式单元格位置、字段槽位和类型相关格式。使用固定局部原点，按行列及种类排序，字符串 NFC 和统一换行，数字使用固定文化，无意义空值不参与。实例比较按同一锚点与结构规则计算。工作簿路径、Sheet 名、日期、输入值、公式计算结果及统计数据均不参与。公式表达式暂不进入第一版结构哈希，实际写入仍复核公式。无表头或标签模板的指纹区分度较低，同指纹可返回多个候选，经用户确认后才绑定。

三类哈希各有职责。结构指纹推荐布局，现有提示词缓存和历史内容哈希决定是否重新分析，源文件及发布文件的字节哈希负责导出与恢复。不同算法版本的指纹不可直接比较。初期支持确认后重绑，推迟模糊算法及自动迁移。

### 语义字段与坐标

`TemplateField.Id` 在通用版本中由注册流程分配，在同一模板内稳定，显示名可重命名。同义字段移动时保留 ID，只改变新版本的规范位置。语义或数据单位变化时分配新 ID，旧 ID 停用且不复用。分析器响应中的临时 ID 由应用确认时转换。OJT 继续使用现有字段 ID。

每个已绑定的目标字段指向一个 `CellRange`，历史映射按 `来源 Sheet + 字段 ID` 分别记录。单元格与完整合并范围复用现有写入约束。第一版已知固定行数的重复记录分配明确槽位，例如日报第一条的时长和第二条的时长各有稳定字段 ID。动态增行、排序后行匹配留待后续需求明确。绑定时验证标签、类型、可写范围、重叠、公式和占用。位置或语义存在歧义时进入待确认，避免把历史值按同名或同坐标直接配对。

### 字段存在、必填、历史频率和填写条件

| 概念 | 来源与执行 |
| --- | --- |
| 存在性 | 已批准版本中的字段声明。实例映射可已绑定、确认不存在或待确认。仅已绑定且复核可写的区域进入生成。必填字段失去绑定时提示结构异常并阻止该实例发布。历史从未填写也保留字段。 |
| 必填性 | 复用 `IsRequired` 表达业务要求。只对条件成立的字段检查，生成可返回待补信息，导出前由用户补齐。空字符串不代表已填写，数值零及布尔假按有效值处理。 |
| 历史频率 | 针对模板版本、字段和已确认的历史映射计算已填次数与可观测次数，附统计窗口或样本集合。分母为字段存在且可核对、条件适用的历史实例，空白计入分母，未确认、缺失和未知适用性排除并记录。零分母为未知。仅影响可选草稿的默认建议。 |
| 填写条件 | 第一版支持始终适用及基于已确认本期输入或字段的简单等值、是否存在条件。无依据时为待确认。条件为假跳过，未知时展示待确认，必填目标在条件未确认前不得发布。避免执行自由文本或任意表达式，依赖字段必须有效且无环。 |

## 逐字段证据与内容隔离

模板分析建议至少附证据类型（当前布局或历史结构）、文档标识、Sheet、观察时坐标及内容版本。应用校验证据属于请求选择范围且坐标确实存在。历史映射单独经用户确认。缺少证据可保留待审建议，准确率统计记不可观测。引用保留坐标及必要摘要，避免复制完整历史正文。

通用生成只向正文生成器提供本期 `GenerationFact`，外加经确认仍有效且允许外发的稳定事实及去事实化的风格和字段规则。历史事件全文只供独立去重及人工复核，在生成输入中移除，历史 Sheet 中内容也没有本期事实角色。用户本期明确确认某件事件后，可作为新本期事实记录，并保留引用来源。自由指示与数据分开，写作指令不授予正文事实权限。

事实性声明须引用本期事实或与该声明匹配的有效稳定事实。单独校验 ID、来源类别、有效期及对应的原始片段。自由文本的语义支持仍需人工确认，Phase 0 已复现有效 ID 与无关正文并存。通用路径将含未经核对事实的草稿标记待审，用户确认前不写入；没有事实时留空或只给明确无事实主张的结构草案。旧 OJT 路径继续沿用已有生成与审查行为。

## 旧模型兼容与记忆迁移

现有 `MemoryCategory` 含 `HistoricalFact` 等类别，但 [MemoryCandidateKind](../../OjtAssistant.Core/Models/Memory/MemoryCandidateKind.cs) 及 [MemoryEntryFactory](../../OjtAssistant.Application/Services/Memory/MemoryEntryFactory.cs) 的抽取映射没有可靠地区分历史事件、可复用稳定事实、纯风格及字段规则。旧的类别、已确认状态或文档日期都不能自动赋予新用途。类型映射应保留来源及核对记录。稳定事实还需确认时间及可选有效期，纯风格只能传递格式行为，字段规则受模板与兼容版本约束。

1. **先隔离并兼容读取。** 旧 OJT 入口、旧源键、快照、缓存及未完成检查点照旧读取和写入。新字段采用可选或独立版本记录。通用检索显式匹配用户、工作区、模板及业务所需的文档和字段。无模板归属的旧条目默认留在旧路径。跨模板共享仅经明确批准并受既有敏感级别及账户权限约束。
2. **显式迁移。** Phase 3 只迁移经用户确认的文档与模板关系，确认旧 Sheet、字段到新版本的映射。旧条目及来源键保持原样，建立带新模板 ID 的来源及条目关联，沿用现有分析记录的内容哈希、版本和引用。新版来源键使用带版本的无歧义编码，包含模板、文档谱系及明确的历史来源标识。保留旧来源到新来源的映射用于审计和幂等。歧义项及旧检查点留在原路径。
3. **一致性与回滚。** 以快照的期望版本保存来源、条目及迁移完成标记，沿用现有锁、版本冲突重试和引用保护。按快照范围校验来源和映射数量、引用完整性、机密属性、重复执行和跨模板读取。迁移冲突不得覆盖新写入。回滚先关闭新读取，仅撤销该批新增且无其他引用的映射或条目，保留迁移后有效的新写入。既有快照用于核对及必要时恢复。
4. **区分变化与删除。** 继续区分观察哈希和已成功分析哈希。只对确认完整且归属一致的文档观察判定删除，保留复制别名和共享条目保护。无业务日期的实例通过已选历史和明确来源范围组织，不能以默认日期冒充业务时间。导出或学习重试以现有任务 ID 和来源版本去重。

## 实施审查与验证边界

优先拆分注册确认、实例绑定、来源观察和生成事实选择。沿用现有分析、工作流、存储和写入接口。等第二条实际调用路径明确后，再抽取有共同职责的接口。

实施后需验证同模板跨文件及坐标变化、同结构不同模板、合并和固定重复行、条件未知、无日期实例、历史字段位置变化、工作簿保护、版本固定与崩溃恢复、旧快照及检查点读取、并发迁移和回滚、历史事件误挂本期 ID。保留 OJT 的生成、格式、周报历史、导出和记忆回归。Phase 0 的 436 项通过是既有基线，本轮仅静态核实和设计审阅。真实 AI 的准确率、稳定性、Token 和性能仍未验证。
