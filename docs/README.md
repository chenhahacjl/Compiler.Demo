# Cocoa 文档 — 正式参考索引

> 状态：✅ 生效（2026-09-06）
> 定位：`docs/` 是面向用户的正式参考目录，本文档是唯一入口总表。
> 相关：[`docs-dev/README.md`](../docs-dev/README.md)（开发文档分类）、[CODING.md](../CODING.md)（开发规范）、[CHANGELOG.md](../CHANGELOG.md)（变更日志）

---

| 文档 | 定位 | 状态 |
|------|------|------|
| [快速上手](快速上手.md) | 新用户第一落点：安装→Hello World→语法速览→构建运行 | ✅ |
| [语法手册](语法手册.md) | 语言标准参考（单文件，不拆分子文档） | ✅ 现行 3.2 |
| [编译手册](编译手册.md) | 单二进制 `cocoa` CLI 用法（子命令/参数/REPL） | ✅ v0.4 |
| [互操作手册](互操作手册.md) | native DLL / .NET DLL / `.coa` 三类互操作 | ✅ |
| [嵌入式引擎API](嵌入式引擎API.md) | `Cocoa.Engine` 宿主 API：C# 进程内执行 Co 脚本（Lua 式嵌入） | ✅ 实施完成（2026-10-08；后续扩展 `Call` 类方法待做） |
| [项目格式规范](项目格式规范.md) | `.coproj` / `.cosln` / `.coa` / 增量缓存 | ✅ |
| [标准库API参考](标准库API参考.md) | System.Core / System.Collections 现行成员清单 | ✅ |
| [RetainedUI手册](RetainedUI手册.md) | System.UI 保留式控件树（WPF 风格）+ Grid/Dock/Tab + 滚动条/ToolTip + 窗体设计器 + R9.x 设计器增强（现行） | ✅ 现行（R7 基线 → R9.33 COCOA 品牌，2026-12-17） |
| [UI库手册](UI库手册.md) | System.UI 底层设施（ImGui/DrawList/样式/后端）；即时控件 API 已删除 | 🗄️ 归档 |
| [Linux平台审计](Linux平台审计.md) | System.UI 移植 Linux 的阻塞点、API 收口、SDL3 后端与里程碑 | 📋 审计完成 |
| [ARCHITECTURE](ARCHITECTURE.md) | 架构总览 + 演进蓝图（服务与设计稿） | ✅ |
| [文档格式规范](文档格式规范.md) | 本仓库 .md 写作约定 | ✅ |

## 新读者路径

1. 入门 → [快速上手](快速上手.md)
2. 语言查询 → [语法手册](语法手册.md)
3. 命令行 → [编译手册](编译手册.md)
4. API 查询 → [标准库API参考](标准库API参考.md)

## 维护纪律

- 特性落地当天同步本文档状态列（.coa / libs / CLI 变更）。
- 新增正式文档时先在此登记后合入。
- 本文档不计入语法手册行数（独立索引）。