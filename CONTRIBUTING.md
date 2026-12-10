# 参与贡献 / Contributing to TransIME

感谢你关注并愿意参与 **TransIME** 的共建！无论是提交 Bug 报告、提出新功能建议，还是直接贡献代码，都非常欢迎。

## 提交 Issue
- **反馈 Bug**：请使用 [Bug Report](https://github.com/zkai243/TransIME/issues/new?template=bug_report.yml) 模板，尽量附上 Windows 版本、目标应用名称、TransIME 版本号及复现步骤。
- **功能建议**：请使用 [Feature Request](https://github.com/zkai243/TransIME/issues/new?template=feature_request.yml) 模板描述使用场景与预期效果。

## 开发与提交流程

1. Fork 本仓库并创建特性分支（如 `feat/my-feature` 或 `fix/my-bug`）。
2. 在本地运行一键编译与全部自动化验收测试，确保 0 编译警告且全部测试通过：
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1
   ```
3. 遵循 [Conventional Commits](https://www.conventionalcommits.org/) 风格编写提交信息（例如 `feat(core): ...`、`fix(tsf): ...`、`docs: ...`）。
4. 向 `main` 分支发起 Pull Request，并简要说明改动内容与验证结果。

## 注意事项（C++ TSF 开发）
- `src/TransIme.Tsf` 会被注入到目标应用进程中，**禁止**引入阻塞调用或异常抛出；任何 IPC 均需严格遵守超时 `fail-open` 原则。
- 声明外部 COM 接口（`MIDL_INTERFACE`）时**严禁**放入匿名命名空间，避免 GCC `-O2` 去虚化引发崩溃。
