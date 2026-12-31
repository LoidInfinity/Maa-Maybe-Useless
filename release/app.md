**Windows x64 预发行版**　支持官方 MAA v6.23.3、v6.23.4、v6.23.5 和 v6.24.0。

在 MMU v0.2.0 的「软件更新」中检查更新，或下载下方 **MMU-v0.2.1-win-x64.zip**，解压后运行 `MMU.exe`。管理器不内置插件，插件和共享环境在安装时按需下载。

## ✨ 新增功能

- **MAA 更新后自动迁移**　打开 MMU 并选中对应的 MAA 目录。正常退出 MAA 和更新器后，MMU 会校验并迁移已适配的插件，保留版本和个人设置，重新备份新版 MAA 原始文件。迁移完成后再启动 MAA。
- **本地插件导入**　打开本地插件目录，复制符合 MMU 协议的 ZIP，刷新插件目录后选择安装。请只安装可信来源的插件。
- **独立适配模块**　同一插件版本可为新版 MAA 单独提供模块，减少重复下载。

## 🔧 修复与改进

- 单个插件的文件冲突会显示具体原因，其他无冲突的插件仍可安装或更新。
- 共享环境和原版备份单独核验。发现文件异常或未完成的安装事务时停止写入，避免覆盖未知改动。

## 🧩 卫戍协议规程等级 [v1.0.0-beta.2](https://github.com/LoidInfinity/Maa-Maybe-Useless/releases/tag/protocolrank-v1.0.0-beta.2)

复用 MAA 的识别模型和操控，AlphaArk 负责决策。插件约 25.4 MiB，支持开局重抽和解锁 20 级后继续挑战。感谢 [AlphaArk](https://github.com/Archettto/alpha-ark) 和 [Arknights Stronghold AI](https://github.com/bluenight258/arknights-stronghold-ai) 的贡献者。模型仅限非商业使用。

> [!IMPORTANT]
> 自动迁移只保留已安装的插件版本。若正在使用规程等级 beta.1，请先在 MAA 6.23.x 上更新至 beta.2，再升级 MAA。未适配的版本不会自动启用。测试版可能存在未知问题，请谨慎使用。

[使用说明](https://github.com/LoidInfinity/Maa-Maybe-Useless/blob/v0.2.1/README.md) · [完整变更](https://github.com/LoidInfinity/Maa-Maybe-Useless/compare/v0.2.0...v0.2.1) · [反馈问题](https://github.com/LoidInfinity/Maa-Maybe-Useless/issues)
