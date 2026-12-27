# MMU 插件协议 · API 1

MMU 0.2.0 支持目录格式 `Schema = 1` 和扩展接口 `Api = 1`。安装器、共享运行环境与每个插件分别计版本。共享运行环境和三个插件均从 1.0.0 开始。协议号用于判断接口兼容性，发布组件时保留该编号。

## 分发结构

GitHub 的 `plugins` 分支提供在线目录。MMU 按需下载与目标 MAA 匹配的组件。开发时可用相同结构制作离线测试目录，将入口文件命名为 `local-plugins/catalog.json`。构建命令见 [BUILD.md](BUILD.md)。

| 文件 | 内容 |
| --- | --- |
| `catalog-v2.json` | UTF-8 JSON，根字段为 `Schema`、`Plugins`、`Runtimes` |
| `runtimes/<运行环境版本>/<MAA 版本>.zip` | 根目录仅有 `MAA.dll` 和 `MaaCore.dll`，一对文件对应一个官方构建 |
| `packages-v1/<id>/<插件版本>.zip` | 根目录的 `manifest.json` 和 `assets/` 下的插件模块与资源 |

运行环境和 MAA 宿主版本使用三段十进制整数。MMU 0.2.0 起，插件版本可带 SemVer 预发布后缀，例如 `1.0.0-beta.1`。同一基础版本下，`beta.2` 早于 `beta.10`，所有预发布版都早于稳定版。带后缀的插件显示为测试版，安装和更新时提示风险。版本字符串最长 96 字符，不支持构建元数据。旧版 MMU 无法解析带预发布后缀的插件目录。0.1.0 仍使用 `catalog-v1.json`。0.2.0 使用 `catalog-v2.json`，内部 Schema 仍为 1，缓存目录分开。

规程等级在线包由同仓库独立 Release 提供，标签为 `protocolrank-v<插件版本>`，附件为 `protocolrank-v<插件版本>.zip`。安装器根据受校验的版本号构造路径，限定下载重定向目标并核对完整文件的大小和 SHA-256。离线模式仍使用 `packages-v1/protocolrank/<插件版本>.zip`。

目录中的 `Sha256` 是 ZIP 的大写十六进制 SHA-256，`Bytes` 是 ZIP 字节数。目录最多 4 MiB，常规 ZIP 最多 100,000,000 字节。`protocolrank` 随包带 CPU 模型及识别运行库，压缩上限为 245,000,000 字节，解压合计上限为 512 MiB，单个文件仍限 128 MiB。每个「插件 ID、插件版本」和「运行环境版本、MAA 版本」组合只发布一次。更新时追加记录，保留已发布的清单供 MMU 核验安装状态。

### 共享运行环境

`Runtimes[]` 中的每条记录包含 `Version`、`Api`、`Features`、`Host`、`Bytes` 和 `Sha256`。`Host.Version` 指定 MAA 版本。`Host.Exe`、`Host.StockGui`、`Host.StockCore` 分别对应官方 `MAA.exe`、`MAA.dll`、`MaaCore.dll` 的散列，`Host.Gui` 和 `Host.Core` 对应打包后两份 DLL 的散列。相同宿主版本的官方散列必须一致。MMU 以 `MAA.exe` 的散列识别目标构建。

`Features` 是以英文逗号分隔的能力名称列表，不能重复或带空格。每项最长 64 个字符，可用小写英文字母、数字、点、连字符和下划线。整个列表最长 512 个字符。

### 插件清单

`Plugins[]` 记录插件的 `Id`、`Name`、`Summary`、`Details`、`Help`、`Icon` 和 `Releases`。每条 `Releases[]` 记录包含 `Manifest`、`Bytes` 和 `Sha256`。ZIP 内的 `manifest.json` 与该记录的 `Manifest` 一致。以下为训练室专精计划的清单输入，打包脚本会根据实际文件补齐 `Resources`。

```json
{
  "Id": "training",
  "Version": "1.0.0",
  "Builds": ["6.23.5", "6.23.4", "6.23.3"],
  "Extension": {
    "Api": 1,
    "Assembly": "Maybe.Training",
    "Hooks": "infrast.panel,infrast.submit,operprogress.filter"
  },
  "Runtime": {
    "Minimum": "1.0.0",
    "Features": "training.synthesis"
  },
  "Baseline": {}
}
```

- `Id` 使用 `[a-z][a-z0-9_-]{0,47}`，全局唯一，不使用 Windows 设备名、`transaction-` 或 `preserved-` 前缀。
- `Builds` 列出支持的宿主版本。每个版本都需要独立的 `assets/modules/<MAA 版本>/Plugin.dll`，单个模块最多 16 MiB。
- `Resources` 将相对于 `assets/` 的路径映射到文件的 SHA-256。`Baseline` 列出插件依赖的官方资源相对于 MAA 安装目录的路径和预期散列。无额外要求时填写空对象。
- 文件路径以 `/` 分隔，须包含子目录，按不区分大小写去重。禁止绝对路径、空段、`.`、`..`、设备名与非法文件名。资源首段不能是 `backup` 或 `install.json`，任何位置都不能携带 `MAA.dll` 或 `MaaCore.dll`。
- `Runtime.Minimum` 是运行环境最低版本。`Runtime.Features` 按共享环境的命名规则声明全部所需能力。每个目标构建都应存在满足要求的运行环境。

## 扩展入口和冲突

`Extension.Assembly` 是模块的程序集短名称，以 `Maybe.` 开头，最多 64 个字符，只使用英文字母、数字和点。不同插件不能使用相同的程序集名，比较时忽略大小写。`Extension.Hooks` 使用英文逗号分隔，不加空格，不可重复。模块通过公开类型 `MaybeExtension.Plugin` 上的公开静态方法实现所声明的入口。

| 入口 | 占用规则 | 方法与职责 |
| --- | --- | --- |
| `infrast.panel` | 共享 | `void Attach(UserControl panel)` 按插件 ID 顺序调用。只追加自己的控件。 |
| `infrast.submit` | 独占 | `(bool?, IEnumerable<int>) Append(AsstProxy proxy, AsstProxy.TaskType kind, AsstBaseTask task)` 提交基建和附加任务，返回结果及有效任务 ID。 |
| `operprogress.filter` | 独占 | `bool Owns(AsstSubTaskMsg? msg)` 仅对自己接收的消息返回 true。 |
| `stronghold.mode`，未设置 `Mode` | 仅一个 | `Modes`、`IsBadge`、`Hint` 和 `Profile` 一起处理模式、角标参数、提示及资源选择。签名见[卫戍模块](Stronghold/Plugin.cs)。 |
| `stronghold.mode`，设置 `Mode` | 按模式 ID 独占 | `Entry()` 返回模式项，`Hint(original,mode)` 返回说明，`Start(proxy,season)` 仅运行自己的任务，`Reset()` 释放回调与子进程。见[规程等级模块](ProtocolRank/Plugin.cs)。 |
| `operbox.deep` | 独占 | `void AttachBox(UserControl panel)` 添加控件，`bool? QueueBox()` 返回空值时交给 MAA，`void ReadBox(JObject data, int id)` 按任务 ID 处理回调。 |

共享运行环境 1.0.1 新增 `stronghold.rank`，支持卫戍协议的具名模式。声明可选的 `Extension.Mode` 时，`Hooks` 必须仅为 `stronghold.mode`，标识以 `mmu_` 开头，只能包含小写英文字母、数字和下划线，最长 48 字符，须与 `Entry().Value` 一致。多个插件可以提供不同的模式，原角标插件保留未具名入口。具名模式应声明最低环境版本和所需能力。规程等级使用 `mmu_protocol_rank`，所有关卡任务和模板都用 `MMURank` 前缀。

协议校验见 [Protocol.cs](SharedGui/Protocol.cs)，入口绑定见 [Bridge.cs](SharedGui/Bridge.cs)。使用已有入口和能力的插件可单独发布。增加新的入口需要同步更新安装器校验和运行环境中的绑定，新增原生行为需要更新共享核心。请避免多个插件占用同一独占入口或修改同一份公共资源。

## 运行环境选择与安装

1. MMU 验证目标目录、已安装组件和原版备份，按操作后的完整插件集合检查入口冲突、最低版本与能力要求。无法同时满足时停止写入。
2. 优先复用满足条件的当前环境。首次安装、手动更新运行环境或现有能力不足时，为目标构建选择兼容的最高版本，禁止自动降级。插件单独更新时无需重新下载仍适用的环境。
3. 安装时必须退出目标 MAA。MMU 暂存并校验文件，在锁定目标后复核状态。提交期间发生可捕获的异常时尝试回滚。系统意外中断后如有 `transaction-*` 目录，请保留该目录及原版备份进行排查。
4. `<MAA>/maamaybeuseless/.runtime/` 保存一份 `install.json` 和原版 `backup/`。每个插件在 `<MAA>/maamaybeuseless/<id>/` 保存自己的 `install.json`、模块及资源。启动时共享桥接层验证运行文件、插件依赖、模块散列和方法签名。共享文件校验失败会停用扩展，单个模块损坏时跳过该模块。
5. 卸载单个插件保留其他插件需要的环境。卸载最后一个插件恢复两份原版 DLL。`Training/plans` 与 `DeepRecognition` 中的个人设置和数据会保留。

插件在 MAA 进程中运行，拥有和 MAA 相同的权限。散列用于校验文件完整性，无法证明发布者身份或隔离代码行为。请仅使用可信目录和构建来源。

## 已实现的能力

- `stronghold.independent` 供卫戍协议选择独立模拟。打包时将[追随者们规则](Stronghold/Followers.json)合并进独立模拟的导航任务，原生策略由购买表中的 `independent` 控制。
- `training.synthesis` 供训练室专精计划和当前技能续训使用。每个配置的 `Training/plans` 独立保存 `AutoSynthesis`，默认关闭。启用计划时接管当轮续训，通过 `maybe_training_synthesis` 向专精任务传参。仅续训时经 `Infrast` 传参。核心按需递归加工并复核材料，训练室占用或已经尝试确认开训时停止后续专精。自动合成会实际消耗材料、龙门币和干员心情。
- `operbox.deep` 供[深度干员识别](DeepRecognition/README.md)按配置选择字段，经 `maybe_deep` 传入识别任务。
