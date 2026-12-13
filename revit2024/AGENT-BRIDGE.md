2.3 版的 agent_ask、agent_poll、agent_stop 和 153 项桥接目录增量见 AGENT-DIALOGUE.md。

# Revit 2024 外部 Agent 接口 1.0

Revit 2024 插件负责读取模型、预检和执行事务。外部 Agent 可以使用 MCP stdio，也可以直接使用同一台 Windows 电脑上的命名管道。通过此接口查模型和准备任务不需要在插件里配置模型 API。

## 本地组合检查

以下工具由 MCP 适配器组合已有的只读管道操作，调用前先读 context。返回 ok 表示查询已执行，仍需查看每项结论。

- `revit2024_window_audit` 接收 documentToken 和 windowId。检查 opening、rows、blocked 与 hostCut。estimated_clear 表示在所查范围内未发现遮挡，review_obstruction 表示需要核查，incomplete 表示数据不足。墙端宿主的估算为空时会尝试核对实际剪切。未覆盖梁柱或链接模型。
- `revit2024_foundation_audit` 接收 documentToken、pairs 和可选 toleranceMm（默认 2，范围 0–100）。传入 1–50 对互不重复的 ID。按 XY 比较，Z 只作定位点参考。返回 rows 和待复核数量 review。示例使用虚构 ID。

```json
{"documentToken":"replace-me","pairs":[{"columnId":101,"foundationId":201,"expectedType":"Example A"}],"toleranceMm":2}
```

组合检查遇到 host_busy 只重试一次只读请求。写入不会自动重发。

## 连接

在 Revit 2024 中打开项目。在 PowerShell 中查看 2024 实例 IDs。

```powershell
Get-Process Revit | Where-Object { $_.Path -match 'Revit 2024[\\/]Revit\.exe$' } |
    Select-Object Id, MainWindowTitle
```

MCP 使用 Node.js 18 或更高版本，启动 `Revit2024.Mcp.cjs`。将路径和 PID 改成实际值。也可以通过环境变量 `BIMBATCH_REVIT_PID` 传 PID。多实例时请明确选中 2024 及目标窗口。

```json
{
  "mcpServers": {
    "revit-2024": {
      "command": "node",
      "args": ["C:\\BIM-Batch\\Revit2024.Mcp.cjs", "--pid", "12345"]
    }
  }
}
```

MCP 使用 JSON-RPC 2.0 和 stdio `2025-06-18`，支持 `initialize`、`notifications/initialized`、`ping`、`tools/list`、`tools/call`。工具参数的 JSON Schema 由 `tools/list` 返回。该条管道不需要 HTTP 监听或插件内置模型账号。[MCP stdio 规范](https://modelcontextprotocol.io/specification/2025-06-18/basic/transports) · [MCP 工具规范](https://modelcontextprotocol.io/specification/2025-06-18/server/tools)

原生端点是 `\\.\pipe\BimBatch2024.<PID>`。Windows ACL 允许当前用户访问。每次连接发送一行 UTF-8 JSON 并读取一行 JSON，输入最大 1 MiB。字段名可使用下表示例中的小驼峰。建议每项请求使用 `protocol: "1.0"`，长任务可以按模型状态分阶段提交。旧的 `search/types/stage/status` 无版本请求保留兼容。

## 工具目录

| MCP 工具 | 本地 action | 作用和参数 |
|---|---|---|
| `revit2024_capabilities` | `hello` | 返回 PID、协议、运行状态、工具名和上限。 |
| `revit2024_context` | `context` | 返回活动项目、视图、选中构件和实际标高。无打开项目时返回 `context.document = null`。 |
| `revit2024_elements` | `elements` | `documentToken` 和 1–100 个正整数 `elementIds`。读回类型、宿主、标高和点或曲线端点。 |
| `revit2024_search_families` | `search` | `query` 和可选 `section`。返回最多 12 个本地族库候选。 |
| `revit2024_family_types` | `types` | `assetId`。返回本地族文件的 TXT 类型目录，缺少时标为 `needs_revit`。 |
| `revit2024_preview_batch` | `preview` | `documentToken` 和 `batch`。只读预检，不打开修改事务或实际加载族。 |
| `revit2024_stage_batch` | `stage` | `documentToken`、调用端 `requestId` 和 `batch`。排队等 Revit 批准。 |
| `revit2024_job_status` | `status` | `jobId`。返回生命周期、状态计数及已知元素 ID。 |
| `revit2024_cancel_job` | `cancel` | `jobId`。只撤回还未被面板接收的任务。 |

`context` 返回当前 Revit 进程内的 `documentToken`。每个打开的文档有独立的令牌。切换模型、关闭后重开或重启 Revit 后，先重新读上下文。已绑定的任务不会改到另一个项目。标高 `elevationM` 按 Revit 标高的显示基准以米返回。`projectElevationMm` 是项目内部基准。`locationMm` 和批量坐标均为项目内部毫米坐标。曲线读取只返回端点。

## 一个批量任务

先获取能力和上下文。

```powershell
.\Invoke-Agent.ps1 -RevitProcessId 12345 -Json '{"protocol":"1.0","action":"hello"}'
.\Invoke-Agent.ps1 -RevitProcessId 12345 -Json '{"protocol":"1.0","action":"context"}'
```

将真实楼层、族、类型和项目位置填入请求。下列项目值是格式示例。

```json
{
  "protocol": "1.0",
  "action": "preview",
  "documentToken": "<context.document.documentToken>",
  "batch": {
    "batchId": "家具布置-001",
    "rows": [{
      "key": "F-001",
      "level": "标高 1",
      "family": "示例族",
      "type": "示例类型",
      "x": 1000,
      "y": 2200,
      "offset": 0
    }]
  }
}
```

1. 检查 `result.canSubmit` 和每行状态。**待载入族**只能确认索引和路径，实际载入和族类型由写入事务校验。
2. 使用同一个 `documentToken`、同一批数据调用 `stage`，另加唯一的 `requestId`。相同 ID 和同一规范化有效载荷会返回同一个 `jobId`。
3. 在 Revit 侧栏点「工具 → 查族与批量任务 → 接收 Agent 任务」，检查预检并确认整批。插件在同一 Revit 文档上执行事务，失败时回滚。
4. 调用 `status` 读结果，再拿实际返回的 `ElementId` 调 `elements`，核对位置和宿主。一批最多 2,000 行，接口回执最多返回 200 行明细。完整逐行结果在 Revit 二级页面。

`family` 与 `assetId` 至少填写其一。`x/y` 必须显式提供。`offset` 缺省为零，墙宿主门窗要提供实际 `wallId`。同一个 `batchId` 和行 `key` 在同一项目中重复执行时，插件会识别相同放置记录。改变任务内容时，使用新请求 ID，不要用同一个请求 ID 重试另一份内容。

## 状态、错误和恢复

- `queued → received → ready/blocked → executing → committed/not_committed`。收到后可因用户在面板替换任务变成 `replaced`。`cancel` 只能把 `queued` 变成 `cancelled`。
- 顶层 `ok` 表示一次协议调用完成。`queued` 表示收到提案，实际写入以 `state=committed`、行级结果和读回核对为准。版本请求会回显 `protocol` 和请求中的 `requestId`。
- `document_required` 或 `document_changed` 时重新读上下文。`host_not_ready` 时等待宿主启动，必要时用功能区打开一次 AI 侧栏。`host_busy` 时等待 Revit 空闲。
- `queue_busy` 时先处理已入队提案。`request_conflict` 表示同一 ID 携带了另一批数据。`job_not_found` 和 `job_expired` 时先读回项目。会话保留最多 64 个任务结果，幂等记录最多 4,096 个，Revit 重启后清空。
- 网络或管道等待超时后，使用相同 `requestId` 查询已有结果或重试同一提案。任务日志过期或宿主重启后，应检查构件，确认还缺哪些。接口取消不会撤销已提交事务。

## 能力边界

外部写入提案支持批量放族、原生多步骤建模计划和参考运行时的工具。内置聊天的“移动选中门”走侧栏专用流程。参考工具可在明确审批后保存项目或向本机文件导出。上游的代码入口采用受限的声明式计划。

外部 Agent 可解析图纸、查标准、安排多阶段流程，然后调用以上工具处理平台内工作。复杂建模仍由 Revit API、插件已实现的可用操作和目标模型条件约束。


## Revit 2027 参考能力移植的扩展动作

| MCP | action | 参数 |
|---|---|---|
| `revit2024_native_catalog` | `native_catalog` | 无。返回原生步骤和查询清单。 |
| `revit2024_query_model` | `query_model` | `documentToken`、`modelQuery`，包含 `tool` 和可选 `match/limit/elementId`。 |
| `revit2024_preview_native_plan` | `preview_plan` | `documentToken`、`plan`。只读。 |
| `revit2024_stage_native_plan` | `stage_plan` | `documentToken`、`requestId`、`plan`。进侧栏待确认。 |

```json
{"protocol":"1.0","action":"preview_plan","documentToken":"<token>","plan":{"planId":"P-001","steps":[
  {"key":"L","op":"create_level","name":"测试层","elevationM":3.6},
  {"key":"W","op":"create_straight_wall","levelRef":"L","typeId":123,"heightMm":3000,"points":[[0,0],[5000,0]]}
]}}
```

示例的 `typeId` 要换成在该项目查询到的 ID。原生计划沿用批量提案的接收、预检、确认、状态和读回链路。完整步骤参数、单位和限制见 `PORTING-2027.md`。


## 参考运行时工具

| MCP 工具 | 管道 action | 参数与结果 |
|---|---|---|
| `revit2024_reference_catalog` | `reference_catalog` | 可选 `query`，按名称或类别过滤。返回 `total`、`count` 和带 JSON Schema 的 `tools`。 |
| `revit2024_reference_read` | `reference_read` | `documentToken`、`reference`。只接受目录中 `approvalRequired=false` 的工具。 |
| `revit2024_reference_stage` | `reference_stage` | `documentToken`、`requestId`、`reference`。入队前验证工具参数，在侧栏确认后执行。 |

`reference` 包含 `tool` 和 `arguments`。各工具使用目录中定义的单位，2024 新增工具的坐标和长度使用项目内部坐标系毫米，坡角使用度。外部 Agent 先取 `context.document.documentToken`，再提交。例如：

```json
{"protocol":"1.0","action":"reference_catalog","query":"屋顶"}
{"protocol":"1.0","action":"reference_read","documentToken":"<token>","reference":{"tool":"get_all_levels","arguments":{}}}
{"protocol":"1.0","action":"reference_stage","documentToken":"<token>","requestId":"roof-17","reference":{"tool":"create_roof_profile","arguments":{"levelId":123,"typeId":456,"outline":[[0,0],[10000,0],[10000,8000],[0,8000]],"edgeSlopesDeg":[25,0,25,0]}}}
```

示例 ID 需替换成该项目实际标高和类型。使用返回的 `jobId` 查 `status`。参考工具会以 `completed` 或 `failed` 返回工具结果或错误；`completed` 只表示处理器完成了请求，原生点坡度等 UI 工具有自己的结果状态，需检查返回内容。确认之前再次校验文档。需要一个撤消组的多步任务可以使用支持的 `apply_drawing_plan`。普通独立工具请求各自生效。使用参考工具 `batch` 可一次提交多个事务内操作；它会预先校验每步。导出、保存、楼梯编辑范围和原生点坡度需分别提交。

MCP 客户端可设置 `"env": {"BIMBATCH_REFERENCE_FILTER":"MEP"}`，自动注册名称形如 `revit2024_ref_route_mep_polyline` 的单独函数。函数沿用工具的 `arguments` schema，写入类还要求 `requestId`。设置为 `*` 可在列表中展开全部工具。保持默认时，由 Agent 查询目录来按需获取工具合同。无需修改插件里的模型提供方设置。


## 当前视图的临时隔离与隐藏

用 `reference_stage` 提交 `temporary_view_control`。设置 `ISOLATE_ELEMENTS` + `CURRENT_SELECTION` 隔离执行时的 Revit 选择集，或用 `SPECIFIC_IDS`、`CACHE_ID` 指定目标。类别使用 `ISOLATE_CATEGORIES` 或 `HIDE_CATEGORIES`，配合 `CATEGORY_NAMES` 和 `category_names`，例如 `["墙"]`。建议传入从 `context.view.id` 读取的 `viewId`。如果切换了视图，执行会中止。

`RESET` 恢复当前视图的临时隐藏和隔离。用 `reference_read` 配合 `QUERY_STATUS` 读取当前视图的隔离状态。动态 MCP 工具的 QUERY_STATUS 也走只读通道，无需 requestId；变更动作仍须提交 requestId。
