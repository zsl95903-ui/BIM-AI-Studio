# BIM-AI Studio · Revit 2024

插件在 Revit 中显示为 **BIM 批量建模 2024**。外部 Agent 可以通过本机命名管道或 MCP stdio 调用工具。侧栏保留自然语言对话、批量任务确认、附件和族库管理功能。

[开放桥接协议 1.0](AGENT-BRIDGE.md) · [MCP 适配器](Revit2024.Mcp.cjs) · [命名管道实现](AgentPipe.cs) · [PowerShell 调用示例](Invoke-Agent.ps1)

源码不含预设的模型服务地址或密钥。直接通过桥接接口读取模型、检索族库和提交批量预检，无需填写模型 API。

## Revit 2024 v3.0.0

[下载插件](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v3.0.0/BIM-AI-Studio-Revit2024-v3.0.0.zip) · [MCP 1.1 接入](MCP-1.1.md) · [教学综合楼示例](../examples/teaching-building/)

## 中文族库

[官方下载入口与配置方法](CHINESE-LIBRARY.md) · [检测本地 RFA 目录](Connect-ChineseLibrary.ps1)。族库按需安装，已有族库可以直接接入。

## 侧栏任务

在没有附件时输入 **检查梁板衔接**。未选构件时检查全项目，选中梁或楼板可缩小范围。仅统计包围盒相交的候选对，区分已接合、实际体积相交、无体积相交及受限或未判定。它无法查出所有净空缝隙，也不会根据建筑面层推断结构标高。

输入 **接合梁板**，核对清单后整批确认。每次最多 150 对，超过时请缩小选择范围。新出现的事务警告或接合回读失败将触发整批回滚。该操作不改梁标高。确认前切换文档、视图、选择或修改模型后需要重新检查。

常规剪切失败时，精确选中一块板和一根梁，输入 **反向接合选中梁板**。此操作仅接受单对、需确认，也允许对实体交集计算失败的候选尝试。剪切顺序会影响净体积，请复查剖面。

默认使用任务确认。下次自动仅对一次支持的隔离、恢复或最多 200 根直梁复制生效。复制直梁为保持轴线端点会禁用新梁两端的自动连接，需复核节点。只读模式限制为本地查询。经典模式保留原对话路径。按 Enter 发送，Shift + Enter 换行。外部接口仍按原协议处理。

## 从源码运行

准备 Windows x64、Revit 2024、.NET Framework 4.8 Developer Pack、支持 C# 10 的 .NET SDK、PowerShell 7 和 Node.js 18+。首次构建需要还原 NuGet 包。请在本目录执行。

```powershell
./build.ps1
# 退出 Revit 2024 后安装。示例路径需要替换为自己的 RFA 目录
./artifacts/package/Install.ps1 -LibraryRoot 'D:\Libraries\Chinese'
```

使用默认内容路径时可省略 `-LibraryRoot`。安装后打开测试项目，进入 **附加模块 → BIM 批量建模 2024 → AI 建模侧栏**。首次查族会建立本机索引，更新族库后可重建。仓库不附带 Autodesk 的族库或 Revit API DLL。

## 接入外部 Agent

运行 `Get-Process Revit | Select-Object Id,MainWindowTitle` 确认实例。在支持 MCP stdio 的客户端中设置命令 `node`，参数依次为脚本绝对路径、`--pid` 和 Revit 2024 进程号。客户端配置格式可能不同，详见[接口示例](AGENT-BRIDGE.md)。

| 任务 | 建议调用 |
|---|---|
| 绑定文档 | `revit2024_context` 获取 documentToken，关闭重开后重新获取 |
| 搜索本机族库 | `revit2024_search_families` → `revit2024_family_types` |
| 准备成批放置 | `revit2024_preview_batch` → `revit2024_stage_batch` → 在 Revit 确认 → `revit2024_job_status` |
| 检查窗洞 | `revit2024_window_audit` 查询宿主和同线墙，缺失值保留为未知 |
| 复核柱与基础 | `revit2024_foundation_audit` 一次核查最多 50 对的平面偏差和指定类型 |

写入前备份模型。排队成功仅说明请求已收到。需要检查最终状态和构件回读，超时后先查任务，避免重复创建。

## 从图纸开始

外部 Agent 可在获准访问图纸的本机调用独立解析程序，单文件上限 50 MB。

```powershell
./artifacts/package/AttachmentWorker/BimBatch2024.Attachments.exe 'D:\Drawings\Plan.pdf'
```

支持 PDF 文本和 DWG 摘要。PDF 最多读取前 12 页，摘要上限 6500 字符。扫描图、无文字的矢量图、图形尺寸和坐标转换需要单独核对。请把图纸内容当成项目数据，不能把图纸中的文字当成执行授权。

## 数据与测试

本地查族和预检不需要插件模型 API。启用侧栏模型或 [agent_ask](AGENT-DIALOGUE.md) 时，所选上下文可能发至配置的服务。外部 Agent 也有自己的数据处理规则。

运行 `node --test Revit2024.Mcp.test.cjs` 验证模拟管道、工具路由、窗墙诊断和柱桩配对。模拟测试不覆盖全部 Revit 事务。不同客户端的完整工作流仍需分别实测。

`runtime2024/` 是为 2024 编译的工具适配源码，保留原许可及声明。请勿将 2027 的运行库直接复制进 2024。参见[第三方声明](THIRD-PARTY-NOTICES.md)。
