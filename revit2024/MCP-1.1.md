# Revit 2024 外部 Agent 接入指南

适用本地 MCP 服务端 1.1.0。MCP 协商版本为 2025-06-18，Revit 命名管道协议仍为 1.0。新增工具，不要求已有调用方改协议。只在 Windows 同用户会话内使用。无需开放 HTTP 端口。下文示例 ID 属于教学楼副本，其他项目需重新读取。

## 五分钟接通

本机已经装好。其他电脑安装 Revit 2024、Node.js 18 或更高版本、PowerShell 7。解压完整安装包到固定目录，退出 Revit 2024，打开该目录并运行命令。

```powershell
pwsh -File ./Install.ps1
```

打开项目后，查看进程并确认窗口标题。将示例 PID 替换成实际编号。新版安装需要启动新进程。多个 Revit 窗口不要盲选第一个。

```powershell
Get-Process Revit | Select-Object Id,MainWindowTitle
pwsh -File ./New-McpConfig.ps1 -RevitProcessId 21400
```

将输出合并到客户端 MCP 配置，保留已有服务。支持 stdio 的客户端可直接填写 command 和 args。以下为通用 JSON 模板，Node 与入口文件路径按本机调整。Claude Code 可在项目的 .mcp.json 使用此结构。Antigravity 等客户端可在其 MCP 配置里添加同名 stdio 服务。下列客户端示例未逐个做 GUI 联调。

```json
{"mcpServers":{"revit-2024":{"command":"node","args":["D:/BIM/Revit2024.Mcp.cjs","--pid","21400"]}}}
```

Codex 使用 TOML 时可写入以下配置。

```toml
[mcp_servers.revit-2024]
command = "node"
args = ["D:/BIM/Revit2024.Mcp.cjs", "--pid", "21400"]
```

每次重启 Revit 后刷新 PID 并重连。也可不传 --pid，在客户端进程环境中设置 BIMBATCH_REVIT_PID。只启动适配器时它会等待标准输入。调试时使用 MCP 客户端，按行发送 JSON-RPC 2.0，依次调用 initialize、notifications/initialized、tools/list 和 tools/call。回复读取 result.structuredContent，同时检查 isError 和 ok。工具名与参数以当前 tools/list 为准。

## 第一次只读验收

1. 调用 revit2024_capabilities，确认 actions 有 agent_preview 和 agent_share。再调用 revit2024_context，核对 context.document.title，取 context.document.documentToken。切换项目或重开文件重新取令牌。context 可能含选择集，向外部模型转发时按需裁剪。
2. 用 revit2024_elements 回读 ID，单次 1 至 100 项。用 revit2024_window_audit 传 documentToken 和 windowId 做本地窗洞诊断。revit2024_search_families 和 revit2024_family_types 可查本机族库。普通本地工具无需模型 API。
3. 可直接给外部 Agent 这段指令。

> 连接 revit-2024，核对活动窗口和文档。只用 capabilities、context、elements、window_audit、agent_preview。先汇报门窗表粗略尺寸、族尺寸、投影上下沿和对应楼层。未返回的数字标未知。不要发起模型外发、创建、阶段提交或确认。

## 新增的限定协作工具

以下示例使用 JSON-RPC，先替换文档令牌。预览只在本机执行，要求插件中配置 HTTPS 模型地址。预览返回给调用方的内容可能被外部客户端发给其自己的模型，客户端的外发策略仍需单独配置。

```json
{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"revit2024_agent_preview","arguments":{"documentToken":"<当前令牌>","elementIds":[354025,282184,284508,284482,291321],"query":"核对窗洞尺寸与包络差异，证据能否支持扩大洞口？"}}}
```

elementIds 依次为窗、宿主墙、最多 15 面同线候选墙。正整数且不重复。候选只返回查询实际命中的墙。query 为 1 至 800 字，原文会随摘要提交，不要粘贴密钥或无关项目资料。

返回 sent=false、origin、model、fingerprint、payload。payload 仅含问题、毫米单位和数字化窗墙检测数据。window 的 roughWidth/roughHeight 对应粗略洞口，familyWidth/familyHeight 为族尺寸，projectedBottomMm/projectedTopMm 是投影范围。bottomMm/topMm 为定位估算范围。cut 为剪切检测，可能为空。cut.walls 的 blockedPercent 与 walls 中 estimate.estimatedBlockedPercent 口径不同。楼层名形如 4F 时提供 floorNumber，其余格式可能缺失。按 wallId 关联，不能按返回顺序推断楼层。缺值不等于零。检测只覆盖局部墙体，不能替代梁、板、链接及剖面检查。

### 路径一 · 外部工作流接管

外部 Agent 直接处理经授权的 payload，不调用 agent_share。DeepSeek Harness 的 deepseek-dispatch 适用于这一方式。编排端把核准的 payload 作为 evidence.json 文本，调用 dispatch_plan 创建 analysis 作业，要求仅输出 review.md。用 plan_status 查询、read_artifact 取结果，核对构件 ID、标高、单位和实测值，再用 review_plan 记录接收或拒绝。该派工插件只处理指定文本，不能自行访问 Revit。不要转交完整的 context、文档令牌、密钥或 RVT。

### 路径二 · 插件内置模型单次诊断

核对发送目的地、模型和数据内容，取得适用授权后，保持原问题、ID 和文档令牌不变，填入预览返回的 origin 和 fingerprint，生成新的 requestId。

```json
{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"revit2024_agent_share","arguments":{"documentToken":"<当前令牌>","elementIds":[354025,282184,284508,284482,291321],"query":"核对窗洞尺寸与包络差异，证据能否支持扩大洞口？","origin":"<预览返回的 HTTPS 来源>","fingerprint":"<预览指纹>","requestId":"<本轮唯一 ID>"}}}
```

发送前重读证据，核对绑定文档、服务地址、模型和摘要的指纹。指纹用于一致性检查，不能证明用户同意，也不是完整模型版本。问题与数字摘要之外还会有固定系统指令和服务鉴权。该通道不附带之前的对话、选区、图纸或项目路径，不允许模型继续取数或执行写操作。

使用 revit2024_agent_poll 或 revit2024_agent_stop，参数为 documentToken、jobId。state 为 running、completed 或 failed。建议每秒查询一次，最长约 120 秒。只保留最近一轮，同一时刻一个任务。停止不能撤回已发送内容。不要把旧请求当作持久幂等记录。原 revit2024_agent_ask 仍使用原有的多轮模型及选区上下文，不受新摘要范围约束。需要限定共享时请在客户端禁用旧工具，并限制可调用的其他读取工具。

## 写入与故障处理

- 简单族放置先 preview_batch 再 stage_batch。组合计划先 preview_native_plan 再 stage_native_plan。参考工具按 reference_catalog 查询，用 reference_read 或 reference_stage。以上均带 revit2024_ 前缀。写入带独立 requestId，在 Revit 中按原有策略确认，再通过 job_status、elements 或对应查询核验。队列接收不等于模型已提交。
- 连不上时先核实 PID、附加模块已加载及同一 Windows 用户。host_busy 时退出草图、模态对话框或等待事务完成。写入响应丢失先查状态，不直接重放。目的地、摘要或项目变化时重新预览。
- 同名族类型先核对同族 ID 和粗略尺寸。重复创建会提示现有 ID，不会自动覆盖。窗扇、饰面和盖板可能超出净洞，不能仅凭百分比扩洞。

其余协议见包内 AGENT-BRIDGE.md。旧多轮接口见 AGENT-DIALOGUE.md。