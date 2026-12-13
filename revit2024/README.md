# BIM-AI Studio · Revit 2024

**[下载 Revit 2024 参考安装包 v2.3.1](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v2.3.1/BIM-AI-Studio-Revit2024-v2.3.1.zip)** · [安装说明与 SHA-256](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/tag/revit2024-v2.3.1)

插件在 Revit 中显示为 **BIM 批量建模 2024**。外部 Agent 可以通过本机命名管道或 MCP stdio 调用工具。侧栏保留自然语言对话、批量任务确认、附件和族库管理功能。

[开放桥接协议 1.0](AGENT-BRIDGE.md) · [MCP 适配器](Revit2024.Mcp.cjs) · [命名管道实现](AgentPipe.cs) · [PowerShell 调用示例](Invoke-Agent.ps1)

源码不含预设的模型服务地址或密钥。直接通过桥接接口读取模型、检索族库和提交批量预检，无需填写模型 API。

## 中文族库

[官方下载入口与配置方法](CHINESE-LIBRARY.md) · [检测本地 RFA 目录](Connect-ChineseLibrary.ps1)。族库按需安装，已有族库可以直接接入。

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

`reference2027/` 是为 2024 编译的工具适配源码，保留原许可及声明。请勿将 2027 的运行库直接复制进 2024。参见[第三方声明](THIRD-PARTY-NOTICES.md)。
