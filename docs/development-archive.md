# 开发归档与版本配对

以下标记用于复现开发历史。旧版工具数量和测试结论以所在版本为准。

| 基线 | 用途 |
| --- | --- |
| [早期 2027 工具](https://github.com/zsl95903-ui/BIM-AI-Studio/commit/805e1f3) · [早期 2027 App](https://github.com/zsl95903-ui/BIM-AI-Studio-App/commit/30b353b) | 早期移植和对照报告引用的开源基线 |
| [2024 v3.0.0](https://github.com/zsl95903-ui/BIM-AI-Studio/commit/1d27826) | MCP 1.1、受限双 Agent 诊断、教学楼示例 |
| [拆分前归档](https://github.com/zsl95903-ui/BIM-AI-Studio/tree/archive/revit2024-v3.1.0) · [源代码 912c766](https://github.com/zsl95903-ui/BIM-AI-Studio/tree/912c766/revit2024) | v3.1.0 稳定版。几何批量查询、图纸索引、外部协作入口和可选侧栏 |
| [2027 App e7e8e4a](https://github.com/zsl95903-ui/BIM-AI-Studio-App/tree/e7e8e4a/host/hybrid-ui) | 本次对照 AgentLoop、会话管理、附件和结果格式。没有再发布旧闭源程序 |
| [2024 插件 352b06a](https://github.com/zsl95903-ui/BIM-AI-Studio-Revit2024/tree/352b06a) + [通道 7d04146](https://github.com/zsl95903-ui/Industry-Agent-Channel/tree/7d04146) | 3.2.0-preview.1 配对构建。独立版无需通道仓库。连接版额外编译宿主适配器 |

在 Windows 上并列克隆两个新仓库，分别检出表中提交。在插件目录运行 ./build.ps1 构建独立版，或运行 ./build.ps1 -ChannelRoot ../Industry-Agent-Channel 构建连接版。两个版本共用加载项 ID。协议升级后先读取能力清单，再使用适配器。

本次验证覆盖模拟工具调用、错误恢复、撤销重复写入请求的拦截、会话隔离、消息压缩、Windows 命名管道、页面离线渲染和隔离安装。新增 SDK 的 733 条记录为模拟数据。真实工程、不同模型服务以及旧闭源版的完整行为仍需实机对照。

不归档 API 密钥、私人测试日志、授权材料和未公开的工程数据。项目源代码许可见各仓库 LICENSE 与 NOTICE。
