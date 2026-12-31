# 构建 MMU

当前开发版本为 MMU 0.2.1，面向 Windows x64。共享运行环境当前为 1.0.1，插件独立更新，目录格式和扩展 API 均为 1。发布时框架压缩包放在 GitHub Releases，运行环境和常规插件由 `plugins` 分支分发，见[插件协议](PLUGIN-PROTOCOL.md)。

以下示例使用 PowerShell 7，在仓库根目录运行。准备 .NET 10 SDK 和 64 位 Python 3.11 或更高版本。首次构建需能还原 .NET Windows Desktop 运行时包。

## 只构建安装器

```powershell
dotnet publish ./MaybeInstaller/maamaybeuseless.csproj -c Release -o ./publish
if ($LASTEXITCODE) { throw 'MMU publish failed' }
python -B -X utf8 ./MaybeInstaller/Release.py
```

生成 `publish/MMU.exe`、`MMU-v0.2.1-win-x64.zip` 和同名 `.zip.sha256` 文件。ZIP 仅含自包含的安装器、使用说明和许可证。此步骤无需 MAA、C++ 工具链、Mono.Cecil 或插件包。保持 `LocalPreview` 为默认值，以便发布的安装器从 GitHub 获取目录。

软件更新只识别本仓库形如 `v0.2.1` 的框架发行版，包括标为预发行版的条目。附件须有同名 ZIP 和 `.zip.sha256` 文件，供 GitHub API 受限时使用官方发布订阅源核对。更新仅替换 `MMU.exe`。隔离测试运行 `./tools/TestSelfUpdate/Run.ps1 -SelfContained`，升级与回滚均在临时目录进行。

## 构建插件与共享运行环境

### 规程等级的额外输入

规程等级插件使用共享运行环境 1.0.1。准备以下两个原始 ZIP 放入 `tools/local/protocol-rank/`，或用 `-RankArchives <目录>` 指定文件夹。[准备脚本](tools/PrepareProtocolRank.py) 按文件 SHA-256 校验，只提取所需的运行文件。模型仅限非商业用途，署名、版本及使用范围见[规程等级说明](ProtocolRank/README.md)。

- `reference.zip` 来自 [Arknights Stronghold AI 源码归档](https://codeload.github.com/bluenight258/arknights-stronghold-ai/zip/0df9f8ab853593bb5dc1756fe7196aa39651d6f4)。
- `match-ai.zip` 使用 [v8.3.4-2.8.01](https://github.com/bluenight258/arknights-stronghold-ai/releases/tag/v8.3.4-2.8.01) 下的 `StrongholdAI-V8.3.4-FullExperience-Portable-win64.zip`。

`-OnlineLayout` 会把规程等级包独立写入输出目录旁的 `release-assets/`，避免大文件进入 Git 历史。先为插件创建同名标签和 Release，例如 `protocolrank-v1.0.0-beta.1`，上传 `protocolrank-v1.0.0-beta.1.zip` 后再更新 `plugins/catalog-v2.json`。旧版使用的 `catalog-v1.json` 保持不变。全新生成的目录只包含当前构建，测试已安装的旧环境时需保留原有目录中的历史记录和对应压缩包。请勿将本地测试目录覆盖到已发布的分支。

### 准备输入

1. 将 Windows x64 官方 MAA 6.23.3、6.23.4、6.23.5 完整解压到 `official/v6.23.3/`、`official/v6.23.4/`、`official/v6.23.5/`。每个目录应直接包含 `MAA.exe`、`MAA.dll`、`MaaCore.dll`、`externals/` 和 `resource/`。请使用原版 GUI，脚本按 [manifest.json](manifest.json) 校验其 SHA-256。
2. 依照[原生核心构建说明](MaybeCoreBuild/distribution/BUILD.md) 为三个版本分别构建 `MaaCore.dll`。默认读取 `tools/local/deep/src3`、`src4`、`src5` 下的 `build/bin/Release/MaaCore.dll`。也可用 `-CoreRoot` 指向按 `<MAA 版本>/MaaCore.dll` 排列的独立目录，此处版本号不带 `v`。
3. 准备 Mono.Cecil，将下方 `$cecil` 改为实际路径。脚本为每个宿主编译 [SharedGui](SharedGui)、[卫戍协议](Stronghold)、[训练室专精计划](TrainingPlanner) 和[深度干员识别](DeepRecognition)，通过 [Patch.ps1](SharedGui/Patch.ps1) 将桥接程序集嵌入一份新的 `MAA.dll`。保留 [.gitattributes](.gitattributes) 对 `IndependentBuild` 文件的字节处理规则，以确保资源散列一致。

### 生成离线测试目录

```powershell
$lab = "$PWD/tools/local/mmu"
$official = "$PWD/official"
$cecil = 'C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\Extensions\Microsoft\AppCAT\Mono.Cecil.dll'
./tools/BuildMMU.ps1 -InputRoot $official -CecilPath $cecil -Stage "$lab/bin" -Output "$lab/preview"
```

`$lab/bin/<MAA 版本>/` 存放编译产物。`$lab/preview/` 包含本机测试用的 `MMU.exe` 及同级 `local-plugins/`。该测试程序只读取 `local-plugins/catalog.json`。每次初始化请使用新的输出目录，已存在同名索引时脚本会停止。

| 可选参数 | 用途 |
| --- | --- |
| `-Versions 6.23.5` | 只构建选定宿主。完整分发与下方全套测试请使用全部三个版本。 |
| `-ExternalDir <目录>` | 为所有宿主指定一份兼容的 `externals` 依赖。默认读取每个宿主自己的依赖。 |
| `-BuildModulesOnly` | 编译桥接层和插件并生成 GUI，暂不复制核心或打包。 |
| `-PackOnly` | 复用 `-Stage` 下已编译的模块及两份运行文件，可与 `-OnlineLayout` 或 `-CatalogOnly` 组合。 |
| `-CatalogOnly` | 生成 `<Output>/local-plugins/`，跳过本机测试程序。 |
| `-OnlineLayout` | 直接生成分发目录，跳过本机测试程序。 |

### 生成在线目录

复用刚才的完整构建，生成供 `plugins` 分支使用的文件。也可直接将 `-OnlineLayout` 加到完整构建命令并指定新的 `-Output`。

```powershell
./tools/BuildMMU.ps1 -PackOnly -Stage "$lab/bin" -Output "$lab/online" -OnlineLayout
```

```text
online/
├── catalog-v2.json
├── packages-v1/
│   ├── stronghold/1.0.1.zip
│   ├── training/1.0.1.zip
│   └── deeprecognition/1.0.0.zip
└── runtimes/1.0.1/
    ├── 6.23.3.zip
    ├── 6.23.4.zip
    └── 6.23.5.zip
```

[MMUCatalog.py](tools/MMUCatalog.py) 检查运行文件的宿主版本及功能标志，合并[追随者们任务](Stronghold/Followers.json)与独立模拟资源，计算模块、资源和 ZIP 的散列。脚本只写入本地文件。发布时将 `online/` **内的内容** 放在分支根目录，保持路径和文件字节不变。

## 扩展已有的本地目录到 MAA 6.24.0

先按共享核心的构建说明生成 `src6240`。以下命令基于已含规程等级 beta.2 的本地目录，为四个现有版本追加适配模块和共享环境 1.0.1。输出到新目录，不替换任何旧版 ZIP。使用升级后尚未迁移的 MAA 目录运行第二条测试，测试只写入临时副本。

```powershell
python -B -X utf8 ./tools/ExtendHost.py ./official/v6.24.0 ./preview/local-plugins ./tools/local/preview624 ./tools/local/deep/src6240/build/bin/Release/MaaCore.dll
dotnet run --project ./MaybeInstaller/Tests -c Release -- --migration $updatedMaa ./tools/local/preview624/local-plugins
```

## 独立更新

对现有分发目录的本地副本使用 `plugin` 或 `runtime` 子命令。每条命令只追加一个版本。已有环境满足要求时，只需发布插件。新增能力时先为相关宿主分别追加运行环境，再发布依赖该能力的插件。开发用离线目录省略 `--online-layout`，路径指向 `local-plugins/`。

- 插件元数据 JSON 使用目录中插件的 `Id`、`Name`、`Summary`、`Details`、`Help`、`Icon`，再加上清单中的 `Version`、`Builds`、`Extension`、`Runtime` 和 `Baseline`。指定新版本，将各宿主模块放进 `assets/modules/<MAA 版本>/Plugin.dll`。其他资源放在 `assets/` 的独立子目录。脚本生成 `Resources` 和包内清单。
- 运行环境元数据 JSON 提供新 `Version`、`Features` 和 `Host`。`Host` 保留该构建的官方宿主信息。输入目录只放对应的 `MAA.dll` 和 `MaaCore.dll`。脚本重新计算两份文件的散列。

下例中的 `$lab/input` 是自行准备的输入目录。按所需操作选用命令。

```powershell
python -B -X utf8 ./tools/MMUCatalog.py runtime "$lab/online" "$lab/input/runtime.json" "$lab/input/runtime" --online-layout
python -B -X utf8 ./tools/MMUCatalog.py plugin "$lab/online" "$lab/input/plugin.json" "$lab/input/assets" --online-layout
```

## 本地回归测试

### 打开和关闭指定目录的 MAA

下面的测试构建专用模拟程序，验证选中目录与进程的对应关系，不需要安装真实 MAA。

```powershell
dotnet run --project ./tools/TestProcess -c Release
```

### 安装、共存与独立更新

先生成上述三宿主离线目录。以下命令为 6.23.5 单独编译一份测试用桥接层，供 [TestMMUPackages.py](tools/TestMMUPackages.py) 构造可区分的运行环境更新。测试数据写入新的 `fixtures` 目录，不参与分发。安装器回归在临时 MAA 副本中进行。

```powershell
$store = "$lab/preview/local-plugins"
$maa = "$official/v6.23.5"
$ref = "$maa/MAA.dll"
$deps = "$maa/externals"
dotnet build ./SharedGui/SharedGui.csproj -c Release -p:Version=1.1.0 "-p:MaaPath=$ref" "-p:ExternalDir=$deps" -o "$lab/alternate" --no-incremental
./SharedGui/Patch.ps1 -Source $ref -Bridge "$lab/alternate/Maybe.Bridge.dll" -Output "$lab/alternate/MAA.dll" -CecilPath $cecil
python -B -X utf8 ./tools/TestMMUPackages.py $store "$lab/fixtures" "$lab/alternate/MAA.dll"
dotnet run --project ./MaybeInstaller/Tests -c Release -- $maa $store "$lab/fixtures"
foreach ($v in '6.23.5','6.23.4','6.23.3') {
    ./tools/TestRuntime.ps1 -LocalStore $store -ExternalDir "$official/v$v/externals" -Versions $v -Scenarios stronghold,training,both,deeprecognition,all,damaged,unsupported,broken-runtime
}
```

单独核对现有 MAA 的插件状态可以使用以下只读命令。此命令读取本地目录，不执行安装或更新。

```powershell
dotnet run --project ./MaybeInstaller/Tests -c Release -- --inspect $maa $store
```

### 插件行为与画面回放

先运行训练室界面测试生成 `sample.json`，再检查原生专精参数。深度识别界面测试见[深度干员识别](DeepRecognition/README.md)。

```powershell
$module = "$lab/bin/6.23.5/TrainingPlanner/Maybe.Training.dll"
dotnet run -c Release --project ./TrainingPlanner/Tests "-p:MaaPath=$ref" "-p:ExternalDir=$deps" "-p:TrainingModule=$module" -- $deps --actual
python -B -X utf8 ./tools/TestTrainingCore.py $maa $store shared
```

以下回放使用文件模拟设备，需要对应版本的 MAA Python 绑定和自备的 1280×720 游戏画面。请按[加工站](tools/TestTrainingWorkshop.py)、[追随者们](tools/TestFollowers.py)和[深度识别](tools/TestDeep.py)脚本中的文件名准备素材。录屏、个人配置与测试产物不参与发布。

```powershell
python -B -X utf8 ./tools/TestTrainingWorkshop.py $maa $store ./tools/local/frames/workshop
python -B -X utf8 ./tools/TestFollowers.py $maa $store ./tools/local/frames/followers 6.23.5
python -B -X utf8 ./tools/TestDeep.py $maa $store ./tools/local/frames/deep 6.23.5
```

## 规程等级 beta.2 的发布目录

1. 用已发布的 beta.1 ZIP 和校验过的本地目录，按 [beta.2 构建说明](ProtocolRank/Beta2/README.md) 编译原生读取器及 6.23.3、6.23.4、6.23.5 模块，用 `ProtocolRank/Beta2/Package.py` 生成新目录。
2. 在此目录上运行上节的 `ExtendHost.py`，生成 6.24.0 的独立模块。不要改写已发布的插件 ZIP。
3. 发布时将插件包重命名为 `protocolrank-v1.0.0-beta.2.zip`，上传到同名标签的 Release。先核对附件的字节数和 SHA-256，再把新增的 `modules-v1/`、`runtimes/1.0.1/6.24.0.zip` 和目录索引一起提交到 plugins 分支。线上索引名为 `catalog-v2.json`，本地对应 `catalog.json`。保留历史包、旧版索引和所有已发布版本的校验值。
