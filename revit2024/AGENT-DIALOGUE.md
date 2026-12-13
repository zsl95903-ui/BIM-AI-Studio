# Revit 2024 Agent 2.3 对话与墙洞诊断

## 调用方式

加载新版本后，在安装包目录内用 PowerShell 运行。将进程号换成当前 Revit 2024 的进程号。脚本依赖同目录 Invoke-Agent.ps1。

```powershell
$first = ./Ask-RevitAgent.ps1 -RevitProcessId 12345 -Question '检查选中的跨层凸窗，粗略洞口和同线墙有哪些？'
$first | Format-List
./Ask-RevitAgent.ps1 -RevitProcessId 12345 -PreviousJobId $first.jobId -Question '2F 两面墙的遮挡量分别是多少？哪些还不能确定？'
```

助手通过本机命名管道调用插件里的 AgentSession 和 ModelClient。它有独立的对话记录，不读写用户侧栏历史。问题、选中构件 ID、调用回执及最多三轮历史将发给插件配置的模型服务，可能产生 API 费用。仅开放窗洞检查、窗尺寸估算、同线墙查询，禁止自动审批或提交写入。

## 接口

沿用协议 1.0。先请求 hello 检查 actions，再用 context 取得 documentToken。MCP 名称在下表的动作前加 revit2024_。

|动作|字段|用途|
|---|---|---|
|agent_ask|documentToken、requestId、query，可选 jobId|新请求。每轮使用新的 requestId。jobId 仅能接续同一项目最近成功的一轮。|
|agent_poll|documentToken、jobId|取 state、answer、trace、error、readOnly。|
|agent_stop|documentToken、jobId|请求停止正在进行的诊断。|

一次只运行一轮，单次上限 120 秒、8 次构件读取。状态只保留最近一次任务。trace 记录调度及调用名称，不返回内部思考。普通侧栏和外部 reference_stage 仍各自走原有文档绑定及人工确认流程。

## 新增工具

- estimate_window_opening 参数 windowId。可处理非剪切窗及 FamilyInstance 形式的幕墙嵌板。优先粗略洞口参数，再读族尺寸，最后以实体边和网格沿宿主方向投影估算包络。插入点和不对称凸窗的真实洞心可能不一致。
- find_aligned_walls 参数 wallId，可选 windowId。以宿主墙为基准，比较当前文件中直墙的两端到墙线的垂距（2 mm 容差）、平行性和投影重合。保留反向墙、分段墙和重合墙。传宿主窗 ID 时，segment 按候选墙高度截取估算范围。estimatedBlockedPercent 为估算矩形棱柱与墙实体的交集体积占比，null 表示缺证据。墙体外包框和遮挡率不能代替现场尺寸。
- create_rectangular_wall_opening 参数 wallId、centerMm、widthMm、bottomMm、topMm。中心从目标墙轴线起点量取，底顶使用项目内部绝对高度，单位均为毫米。直接指定墙，不要求它是窗的邻墙。使用 reference_stage 和唯一 requestId 排队，需在 Revit 确认。只处理可编辑的独立竖直直线基本墙。每面墙单独提交，切前检查墙材，切后核验开洞宿主及剩余墙材，失败回滚本次事务组。全高洞是否允许由 Revit 实际事务决定。不自动拆墙、改梁板、删除重合墙或缩小洞高。洞不跟随窗移动。

## 测试与配置

公开回归测试使用本地模拟回执，无需服务商密钥。使用可选对话接口时，请在本机填写自己的服务地址、模型和密钥。请勿提交 model-api.json、对话记录或实际工程数据。
