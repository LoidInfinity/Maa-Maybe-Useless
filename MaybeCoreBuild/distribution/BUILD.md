# 从上游源码构建共享 MaaCore

MMU 共享运行环境 1.0.0 为每个 Windows x64 宿主分别生成 `MaaCore.dll`。这是对 [MaaAssistantArknights](https://github.com/MaaAssistantArknights/MaaAssistantArknights) 的第三方修改，随附上游 [LICENSE](LICENSE)、[LICENSE.spdx](LICENSE.spdx) 和[用户协议](terms-of-service.md)。

| MAA 版本 | 对应上游提交 | 本地构建目录 |
| --- | --- | --- |
| 6.24.0 | [4504d73](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/4504d730df223725be888a4b1e87ae63161a2409) | `tools/local/deep/src6240` |
| 6.23.5 | [c5a3115](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/c5a3115dd3d4fc7cd4d0c7d6e74974dfa5a8bb7f) | `tools/local/deep/src5` |
| 6.23.4 | [f380458](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/f380458967b54995db4faeb05e99a6c79c1f4914) | `tools/local/deep/src4` |
| 6.23.3 | [2ad2c02](https://github.com/MaaAssistantArknights/MaaAssistantArknights/tree/2ad2c02e12e58f0aa9e6204f0f79e9763339b6a5) | `tools/local/deep/src3` |

## 准备依赖

在 Windows x64 上使用 PowerShell 7、Git、Python 3.11 或更高版本、Visual Studio 2026 的 C++ 桌面开发组件和支持 `Visual Studio 18 2026` 生成器的 CMake。以下命令均在 **MMU 仓库根目录** 执行。请将 Visual Studio 随附的 CMake 加入当前会话的 PATH，或将 `$cmake` 改成其完整路径。

下载 [MaaDeps v2.15.1 Windows x64](https://github.com/MaaAssistantArknights/MaaDeps/releases/download/v2.15.1/MaaDeps-x64-windows.tar.xz) 到 `tools/local/MaaDeps-x64-windows.tar.xz`。校验归档后，将依赖解压到独立目录。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = "$PWD/tools/local"
$cmake = (Get-Command cmake.exe).Source
$archive = "$work/MaaDeps-x64-windows.tar.xz"
$deps = "$work/MaaDeps"
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne 'F6B657C147E38E67078C9F86687882524742693B6F0ADDDBF96A93F32DFC947C') {
    throw 'MaaDeps SHA-256 mismatch'
}
New-Item -ItemType Directory -Path $deps | Out-Null
tar.exe -xf $archive -C $deps
if ($LASTEXITCODE) { throw 'MaaDeps extraction failed' }
```

## 按宿主构建

以下示例以 6.23.5 为例。构建全部宿主时，分别将 `$version` 设为表中三个版本执行本段。每个版本使用新的源码目录与构建目录。只下载当前提交的必要源码及其锁定的子模块，核对提交后再应用补丁。

```powershell
$version = '6.23.5'
$commits = @{
    '6.24.0' = '4504d730df223725be888a4b1e87ae63161a2409'
    '6.23.5' = 'c5a3115dd3d4fc7cd4d0c7d6e74974dfa5a8bb7f'
    '6.23.4' = 'f380458967b54995db4faeb05e99a6c79c1f4914'
    '6.23.3' = '2ad2c02e12e58f0aa9e6204f0f79e9763339b6a5'
}
$src = "$work/MAA-$version"
$patch = (Resolve-Path ./MaybeCoreBuild/distribution/independent.patch).Path
git clone --branch "v$version" --depth 1 --filter=blob:none --sparse https://github.com/MaaAssistantArknights/MaaAssistantArknights.git $src
if ($LASTEXITCODE -or (git -C $src rev-parse HEAD) -ne $commits[$version]) { throw 'Unexpected upstream commit' }
git -C $src sparse-checkout set 3rdparty cmake include src/MaaCore
if ($LASTEXITCODE) { throw 'Sparse checkout failed' }
git -C $src submodule update --init --depth 1 src/MaaUtils 3rdparty/EmulatorExtras
if ($LASTEXITCODE) { throw 'Submodule checkout failed' }
git -C $src apply --check $patch
if ($LASTEXITCODE) { throw 'Patch does not apply' }
git -C $src apply $patch
if ($LASTEXITCODE) { throw 'Patch failed' }
python -B -X utf8 ./tools/DeepNative.py $src $deps $version --cmake $cmake
if ($LASTEXITCODE) { throw 'MaaCore build failed' }
```

源代码改动分三部分，缺一项都会影响运行环境打包。

1. [independent.patch](independent.patch) 修改卫戍协议配置和战斗策略。购买表包含 `"independent": true` 时启用独立模拟的经济决策与阵容评分，载入原表后恢复 MAA 默认策略。
2. [DeepNative.py](../../tools/DeepNative.py) 复制上述源码和依赖，为 `OperBox` 增加 `maybe_deep` 参数并加入[深度识别头文件](../../DeepRecognition/Native)。脚本会调用 [TrainingNative.py](../../tools/TrainingNative.py)，随后执行 CMake 的 `windows-x64` 预设并编译 Release 目标 `MaaCore`。
3. 训练室脚本接入 [MasteryMaterials.hpp](../../TrainingPlanner/Native/MasteryMaterials.hpp)，为 `Infrast` 和 `OperProgress` 增加 `maybe_training_synthesis` 参数，供续训与专精计划分别调用。

`DeepNative.py` 在构建目录中创建 `ready` 文件，之后会复用已复制的源码、依赖和 CMake 缓存。更换上游源码、卫戍补丁或依赖时，请使用干净的 MMU 工作副本重新构建。不要直接在已有的 MAA 安装目录操作。

## 交给 MMU 打包

输出位于各构建目录的 `build/bin/Release/MaaCore.dll`。按[根目录构建说明](../../BUILD.md) 运行 `BuildMMU.ps1` 即可自动读取。若在其他地方编译，将文件按 `<CoreRoot>/<MAA 版本>/MaaCore.dll` 排列并传入 `-CoreRoot`。

MMU 将同一宿主的 `MAA.dll` 与 `MaaCore.dll` 放入一个运行环境 ZIP。在线目录 `catalog-v1.json` 的 `Runtimes[].Host.Core` 记录实际分发的核心 SHA-256。工具链、编译时间或本地源码路径都可能影响重建文件的散列。请使用独立测试目录验证本地构建。
