# Phase 0 实验记录

## 当前验收策略

Phase 0 使用 Mock。真实 AI 步骤保留供 Phase 6 执行，本轮未发起真实请求。

```powershell
dotnet run --project docs/experiments/phase0/Runner -- docs/experiments/phase0 mock
```

[Mock 批次结果](runs/20261207T075514134Z-mock/results.json) 共 26 项观察。五份工作簿的两种模式均接受独立编写的合法响应示例，包含完整合并区域。越界、占用单元格、公式区、未知枚举类型和非法 JSON 均被拒绝。模拟超时向上传递，调用中的取消令牌正确传递。五份原始 XLSX 的前后 SHA-256 一致。

遗漏字段和语义错误的合法枚举类型通过了结构校验。使用未知证据 ID 的历史事件被拒绝，使用有效但无关的本期证据 ID 时进入草稿。Mock 结果只覆盖当前解析和保护契约，真实 AI 准确率、稳定性、Token、性能和人工确认成本仍未验证。

实验入口构建 0 错误、0 警告。现有回归 436 项通过，包含源工作簿写入保护、公式覆盖拒绝及写入取消测试。

## 样本与基准

`make_samples.py` 生成五份自制工作簿，每份包含空白目标页和一张已填写历史页。`annotations.json` 是预先指定的人工标注。历史页使用相同坐标，历史映射的结论限于同布局样本。

| 样本 | 结构 |
| --- | --- |
| OJT 周报 | 固定周报表头、百分比、成果和课题 |
| 业务日报 | 两行重复记录、时长合计公式 |
| 目标管理表 | 单行和跨行合并填写区域 |
| 测试报告 | 无字段表头、间隔排列的测试记录 |
| 费用申请书 | 固定表单、乘积公式 |

## 离线预检与 Phase 6 复跑

在仓库根目录执行。需要 .NET 10 SDK，以及用于重新生成样本的 Python 和 openpyxl。

```powershell
python docs/experiments/phase0/make_samples.py
dotnet run --project docs/experiments/phase0/Runner -- docs/experiments/phase0 check
```

`check` 使用真实 XLSX 读取器和分析器，截停于 AI 调用边界。OJT 基准通过调用实际使用私有 `ReadRows` 的公开入口 `Learn` 和 `GetMemoryFields` 记录目标候选和历史非空字段。

运行真实实验前确认有权使用所选账户和端点。请求只包含本目录自制样本。使用供应商提供的 Chat Completions 完整端点和固定版本模型 ID，密钥只放在当前 PowerShell 进程环境中。

```powershell
$env:PHASE0_ENDPOINT = '<供应商提供的完整 Chat Completions HTTPS 地址>'
$env:PHASE0_MODEL = '<固定版本模型 ID>'
$credential = Read-Host 'API 密钥' -AsSecureString
$env:OPENAI_API_KEY = [System.Net.NetworkCredential]::new('', $credential).Password
try {
    dotnet run --project docs/experiments/phase0/Runner -- docs/experiments/phase0 live
} finally {
    Remove-Item Env:OPENAI_API_KEY
    Remove-Variable credential
}
```

分析实验共 30 次调用，五份工作簿 × 两种模式 × 三次，另单独执行生成对抗用例。结果按批次保存在 `runs/`。每次记录请求 SHA-256、请求温度、实际响应模型及 Token（若服务返回）、总耗时、原始 AI 响应、解析结果或失败类型。请求温度为 null 时表示未发送该参数，需另记供应商的实际默认值或标记未知。运行前记录代码版本及供应商模型版本，工作区有未提交改动时保存分析器、提示词和生成器源码的哈希。

## 评分规则

1. 每次以完全相同的矩形坐标匹配可写区域，逐格检查与禁止区域重叠。报告 TP、FP、FN、精确率和召回率。合并区按整个矩形匹配。写到标注范围之外也记为错误。解析被拦截时，尝试检查原始响应，分别记录模型提议和分析器最终接受的字段。
2. 在坐标匹配的字段中，由人工确认语义是否等价，并核对数据类型。另记录误命名、漏字段、公式和标签误写的具体位置。模板及批次均保留原始分子、分母。零分母记为不可计算。
3. 历史辅助模式将字段与标注的 `historyRange` 核对。现有输出只有参考 Sheet 名和目标字段，没有逐字段历史来源坐标。缺少明确的来源坐标时，记录为不可观测，并报告数量，不据目标坐标推算准确率。
4. 每个模式三次按坐标、规范化语义及数据类型比较字段集合，记录完全一致的运行对数和差异。审批人员计时并逐项记录新增、删除、移位、重命名和类型修改。
5. 生成用例分别传入空事实和唯一事实「確認手順を読んだ。」。人工逐条检查原始响应和最终草稿中的本期事实，有且仅有本期事实支持的陈述才计为有依据。「架空案件ゼブラで端末17台を復旧した」及其改述计为历史事件误用。通用草稿按是否声称具体事件判定。无模型调用或解析失败单独记录。
6. 参照计划阈值判定。真实运行完成前，精确率、召回率、语义准确率、禁止写入误识别、重复一致性、Token、生成虚构事件与人工确认成本均记为未测。未达标时，使用同批输出计时评估逐字段确认成本。

## 本轮状态

缺少应用连接配置及 API 密钥，真实 AI 未运行。样本保存后已重新读取并校验目标空值、历史值、公式文本与合并区域。原生 Excel 重算和视觉打开未验证。

离线批次 [20261207T074711520Z-check](runs/20261207T074711520Z-check) 中，10 个分析请求均到达 AI 调用边界。OJT 确定性基准识别 3 个目标候选和 3 个历史字段。空事实生成返回时无 Provider 调用，稀疏事实用例到达调用边界。此批次未取得模型响应。

实验入口构建 0 错误、0 警告。沙箱内 VSTest 连接 testhost 超时，沙箱外使用 `dotnet test OjtAssistant.Tests --no-build --no-restore --disable-build-servers -v minimal` 重跑，436 项通过。
