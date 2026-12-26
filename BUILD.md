# 构建 MMU

MMU 0.1.0 是 Windows x64 预发行版。共享运行环境和三个插件各自从 1.0.0 开始，目录格式和扩展 API 均为 1。发布时框架压缩包放在 GitHub Releases，运行环境和插件由 `plugins` 分支分发，见[插件协议](PLUGIN-PROTOCOL.md)。

以下示例使用 PowerShell 7，在仓库根目录运行。准备 .NET 10 SDK 和 64 位 Python 3.11 或更高版本。首次构建需能还原 .NET Windows Desktop 运行时包。

## 只构建安装器

```powershell
dotnet publish ./MaybeInstaller/maamaybeuseless.csproj -c Release -o ./publish
if ($LASTEXITCODE) { throw 'MMU publish failed' }
python -B -X utf8 ./MaybeInstaller/Release.py
```

生成 `publish/MMU.exe` 和 `MMU-v0.1.0-win-x64.zip`。ZIP 仅含自包含的安装器、使用说明和许可证。此步骤无需 MAA、C++ 工具链、Mono.Cecil 或插件包。保持 `LocalPreview` 为默认值，以便发布的安装器从 GitHub 获取目录。

## 构建插件与共享运行环境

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
├── catalog-v1.json
├── packages-v1/
│   ├── stronghold/1.0.1.zip
│   ├── training/1.0.0.zip
│   └── deeprecognition/1.0.0.zip
└── runtimes/1.0.0/
    ├── 6.23.3.zip
    ├── 6.23.4.zip
    └── 6.23.5.zip
```

[MMUCatalog.py](tools/MMUCatalog.py) 检查运行文件的宿主版本及功能标志，合并[追随者们任务](Stronghold/Followers.json)与独立模拟资源，计算模块、资源和 ZIP 的散列。脚本只写入本地文件。发布时将 `online/` **内的内容** 放在分支根目录，保持路径和文件字节不变。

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
