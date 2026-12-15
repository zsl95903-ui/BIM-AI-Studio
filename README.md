# BIM-AI Studio

**[Revit 2024 v3.1.0](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v3.1.0/BIM-AI-Studio-Revit2024-v3.1.0.zip)** · [MCP 1.2](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v3.1.0/Revit2024-MCP-client-1.2.zip) · [接入指南](revit2024/V31.md) · [Free PDF grid audit skill](agent/revit-2024-drawing-audit/SKILL.md) · [教学综合楼 RVT](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v3.0.0/TeachingBuilding-Revit2024.rvt)

**让外部 Agent 读图、查族、规划建模，让 Revit 里的轻量 Agent 负责执行和核验。**

复杂建模往往需要同时看平面图、剖面图、族库和当前模型。把这些信息反复塞进插件里的对话循环，容易漏掉约束，也会增加等待时间。BIM-AI Studio 把任务拆开，让 Codex、Claude Code、Google Antigravity 等外部 Agent 通过本地桥接读取项目、调用族库、提交批次并检查结果。具体接入取决于客户端对 MCP stdio 或本地命令的支持。

[Revit 2024 快速开始](revit2024/) · [外部 Agent 接口](revit2024/AGENT-BRIDGE.md) · [2027 工具集](toolset/) · [2027 应用层](https://github.com/zsl95903-ui/BIM-AI-Studio-App)

## 选择项目

| 需求 | 开发入口 |
| --- | --- |
| 安装已发布的稳定版 | [Revit 2024 v3.1.0](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/tag/revit2024-v3.1.0) |
| 使用独立内嵌建模，或开发 Revit 工具、会话与执行流程 | [BIM-AI-Studio-Revit2024](https://github.com/zsl95903-ui/BIM-AI-Studio-Revit2024) · [独立版和连接版预览](https://github.com/zsl95903-ui/BIM-AI-Studio-Revit2024/releases/tag/v3.2.0-preview.1) |
| 对接外部 Agent、MCP、JavaScript SDK 或开发行业适配器 | [Industry-Agent-Channel](https://github.com/zsl95903-ui/Industry-Agent-Channel) |
| 维护 2027 应用及其工具 | [2027 应用](https://github.com/zsl95903-ui/BIM-AI-Studio-App) · [工具与运行时](src/) |

本仓库保留稳定发布、2027 工具、教学模型和开发历史。下方 revit2024 目录是拆分前基线。新增功能及问题反馈请按上表进入对应仓库。[开发归档与版本配对](docs/development-archive.md)

## 建筑效果参考 · 教学综合楼

[![教学综合楼的 Revit 三维视图，展示外廊、立面装饰框和斜翼入口](examples/teaching-building/overview.png)](examples/teaching-building/)

用 Revit 2024 打开[可编辑示例](https://github.com/zsl95903-ui/BIM-AI-Studio/releases/download/revit2024-v3.0.0/TeachingBuilding-Revit2024.rvt)，查看外廊、跨层凸窗、楼梯和坡道。可按[示例说明](examples/teaching-building/)测试只读工具。模型用于教学和效果参考，不作为施工依据。

## 先选版本

| 使用场景 | 入口 | 运行环境 |
|---|---|---|
| 2024 批量建模、图纸摘要、本地族库、外部 Agent 协作 | [revit2024](revit2024/) | Windows x64、.NET Framework 4.8、Node.js |
| 2027 工具契约、执行引擎、Bridge 与 MCP Server | [toolset](toolset/)、[src](src/) | Windows x64、.NET 10 |
| 2027 侧栏、模型接入和内嵌对话 | [BIM-AI-Studio-App](https://github.com/zsl95903-ui/BIM-AI-Studio-App) | 独立仓库 |

两个版本使用各自的加载项和桥接协议。2024 可直接下载安装包，也可从源码构建。

## 以跨层窗为例

1. 外部 Agent 从图纸提取窗型和目标标高，再读取当前项目的窗与宿主墙。
2. 2024 桥接工具 `revit2024_window_audit` 按同线墙段检查遮挡。无法判断的墙段会标记为待核实。
3. 外部 Agent 汇总需要处理的墙段、尺寸和依据。用户在 Revit 中确认写入后，重新查询墙段验证结果。

本地查询和批量预检无需给插件配置大模型密钥。外部客户端仍可能把上下文发给自己的模型服务。请先核对图纸授权和数据范围。地勘、结构计算、规范审查仍需专业复核。

> 项目自有代码采用 [Apache-2.0](LICENSE)。本项目与 Autodesk 无隶属关系，未获其背书。

---

## Revit 2027 技术文档

以下构建、测试和兼容性说明适用于 2027。2024 用户请使用[独立构建说明](revit2024/)。

### 2027 项目状态

- 主要目标平台为 Autodesk Revit 2027、Windows x64 和 .NET 10。
- 本项目由个人开发者维护，代码、兼容性和文档会持续改进。
- 工具层自动验证为 353 项通过、0 项失败；Bridge 与 MCP Server 可独立编译。
- 自动测试主要使用模拟 Revit 适配器，不等同于对所有 Revit 项目的完整现场
  验证。
- 复杂 MEP、道路、楼梯、地形、CAD 附件、批量族参数、明细表和多进程并发
  仍需在代表性项目中逐项验证。
- 写入模型前应备份项目，并先在测试模型中验证工具调用。

完整状态说明见 [docs/project-status.md](docs/project-status.md)。

## 组成

| 模块 | 目录 | 说明 |
| --- | --- | --- |
| Toolset | `toolset` | 120 项工具契约、121 个生成工具入口、服务层、注册表和测试 |
| Bridge | `src/ReVitAI.Bridge` | Revit 命名管道宿主、事务调度和 145 个统一工具 |
| MCP Server | `src/RevitAi.McpServer` | 将实时 Revit 工具目录暴露为 MCP tools |
| Agent Skill | `agent/revit-2027` | Codex 调用脚本、建模配方与工具目录 |
| Application | `BIM-AI-Studio-App` | WebView2 UI、OpenAI-compatible 模型客户端和 Revit 加载入口 |

## 架构

```text
Codex / MCP client / script
            |
            v
  Agent Skill / Application UI
            |  named pipe (current user)
            v
   Bridge / MCP Server
            |  ToolCallInfo(tool, arguments)
            v
   AIToolInvocationHandler
            |  model mutation
            v
   ExternalEvent + Transaction
            |  start -> tool -> regenerate -> commit / rollback
            v
   Service Layer -> Autodesk Revit API
```

协议 3.0 让 App 与独立 Bridge 共用 ToolDispatcher：119 项启用主契约 + 26 项专业扩展，共 145 项。同名工具采用主契约参数；升级后重新读取 Schema。详见 [桥接协议](docs/bridge-protocol.md)。

工具契约同时服务三个入口：

- WebView2 应用通过兼容层调用 `IAIToolRegistry`；
- Bridge 通过命名管道提供稳定的结构化工具目录；
- MCP Server 将实时目录转发给 Codex 或其他 MCP 客户端。

## 工具集

| 项目 | 数量 | 说明 |
| --- | ---: | --- |
| 工具契约 | 120 | `toolset/contracts/tool-contracts.json` |
| 生成工具入口 | 121 | 120 项契约工具和 `upsert_level` 扩展 |
| 自动验证 | 353 | 契约、参数解析、服务与工具行为 |
| 统一运行时工具 | 145 | App 与独立 Bridge 共用的实时目录 |

工具数量以运行时返回为准。新增工具时先定义 JSON Schema，再实现 `IAITool`
并通过宿主设定事务和线程要求。

## 构建与测试

前置条件：

- Autodesk Revit 2027
- .NET 10 SDK

```powershell
# Toolset build and smoke tests
powershell -ExecutionPolicy Bypass -File .\toolset\build.ps1

# Bridge and MCP server
powershell -ExecutionPolicy Bypass -File .\build\build.ps1

# Release package
powershell -ExecutionPolicy Bypass -File .\build\package.ps1
```

Revit 安装在非默认目录时：

```powershell
.\build\build.ps1 -RevitApiDir "D:\Autodesk\Revit 2027"
```

## 桥接发现

不同宿主会发布各自的发现文件：

```text
%LOCALAPPDATA%\RevitAi\bridge.json
%LOCALAPPDATA%\ReVitAI\revitai-bridge.json
```

第一个由应用仓库的 WebView2 宿主发布，第二个由独立 Bridge 加载项发布。
MCP Server 会读取可用的发现文件并连接当前用户命名管道。

## 扩展工具

1. 在契约目录中定义名称、分类、描述和 JSON Schema。
2. 实现 `IAITool` 并通过 `ToolImplementationRegistry` 注册。
3. 根据行为设置 `RequiresTransaction`、`RequiresModification` 和
   `RequiresActiveDocument`。
4. 为只读、dry-run、事务、回滚和结果读回增加测试。

见 [docs/tool-authoring-guide.md](docs/tool-authoring-guide.md)。

## 兼容性

| 项 | 状态 |
| --- | --- |
| Autodesk Revit 2027 | 编译和自动测试通过；真实项目验证持续进行 |
| Windows x64 | 已验证 |
| .NET 10 | 已验证 |
| Revit 2025 / 2026 | 未验证 |
| 多 Revit 进程并发 | 未充分验证 |
| 复杂 MEP / CAD / 道路 / 楼梯 | 部分自动测试，现场验证有限 |

## 开源边界

本仓库包含项目自有工具层、Bridge、MCP Server、Agent 脚本、测试和文档。
仓库不分发 Autodesk Revit API 二进制、代码签名材料、用户模型、日志、会话或
API Key。

项目自有代码采用 Apache-2.0。第三方依赖继续适用各自许可证，详见
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 文档

- [docs/project-status.md](docs/project-status.md)
- [docs/architecture.md](docs/architecture.md)
- [docs/bridge-protocol.md](docs/bridge-protocol.md)
- [docs/toolset.md](docs/toolset.md)
- [docs/tool-authoring-guide.md](docs/tool-authoring-guide.md)
- [docs/compatibility.md](docs/compatibility.md)
- [docs/open-source-scope.md](docs/open-source-scope.md)
