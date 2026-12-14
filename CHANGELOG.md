# Changelog

## Revit 2024 v3.0.0

- MCP stdio 适配器 1.1.0 增加窗墙数据预览与限定共享，保持管道协议 1.0。
- 侧栏增加本地任务确认、单次自动、只读和经典模式。补充梁板接合、任务核验、窗洞尺寸及包络区分。
- 发布可编辑的教学综合楼模型与三维效果图。独立维护 runtime2024，保留中文族库配置工具。

## Unreleased

- Added a separate Revit 2024 source build, local MCP adapter, family lookup, drawing summaries, approval workflow and regression tests.
- Added read-only window and column/foundation checks. Existing Revit 2027 build paths remain unchanged.

- Added an application-to-toolset compatibility layer using `IAIToolRegistry`,
  `AIToolInvocationHandler` and `RevitToolHost`.
- Unified the maintained Revit 2027 UI in `BIM-AI-Studio-App/host/hybrid-ui`.
- Renamed the tool-layer directory to `toolset` and aligned build paths across
  both repositories.
- Consolidated tool execution on the project-owned registry and transaction
  host.
- Updated documentation to distinguish automated verification from live Revit
  validation.
- Documented the limited maintenance capacity of an individual developer and
  the features that still require representative project testing.

## 2.0.0 - 2026-10-21

- Published the Apache-2.0 toolset source, contracts, tests and build scripts.
- Added 120 contract tools and the `upsert_level` extension.
- Added Revit registry discovery, external-event routing, transaction handling
  and a 355-item smoke suite.
- Added the Revit 2027 bridge, MCP server and Agent invocation scripts.
- Added reproducible build and packaging workflows.

## 1.0.0 - 2026-10-17

- Introduced the BIM-AI Studio project structure.
- Added the typed Revit bridge and tool catalog.
- Added MCP forwarding, Agent scripts and tool-authoring documentation.
- Established the Apache-2.0 source and distribution boundaries.
