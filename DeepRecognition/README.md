# 深度干员识别

插件 1.0.0 适配 Windows x64 官方 MAA 6.23.3、6.23.4 和 6.23.5。通过 [MMU](../README.md) 0.1.0 预发行版安装，使用共享运行环境 1.0.0 的 `operbox.deep` 能力。安装、操作与卸载步骤见[使用说明](使用说明.txt)。

## 选择识别项目

在「一键长草 → 更新数据 → 常规设置」勾选「干员识别」。五项设置按 MAA 配置分别保存，默认全部关闭。关闭一图流干员同步后才可勾选深度识别项目。任务沿用 MAA 的触发间隔，工具箱中的立即识别入口保持原有行为。

| 项目 | 参数位值 | 识别范围 |
| --- | ---: | --- |
| 潜能 | 1 | 读取列表卡片。进入详情时结合图标形状和颜色复核。 |
| 等级 | 2 | 读取干员列表，按干员 ID 去重。 |
| 精英化状态 | 4 | 读取列表中的精英化标志。 |
| 各技能等级与专精 | 8 | 读取 RANK 和已解锁技能的专精标志。基础等级最高七级，专一至专三分别计为八至十级。 |
| 模组等级 | 16 | 根据精英化和等级判断开放条件，必要时进入模组管理页核对各个分支。 |

仅选择前三项时，程序只扫描列表。选择技能或模组后会逐个查看相关干员面板，耗时较长。程序只浏览当前职业形态，未切换到的职业不计入结果。扫描时请使用国服默认主题、16∶9 横屏，建议分辨率为 1280×720。请勿同时操作游戏。

## 数据保存与结果解释

[界面模块](Plugin.cs) 通过 [API 1](../PLUGIN-PROTOCOL.md) 的 `operbox.deep` 入口，给 `OperBox` 任务传入五项位值按位或得到的 `maybe_deep`。例如选择等级和精英化时传入 `6`。省略该字段或设为零时使用 MAA 的默认识别流程。

模块按任务 ID 关联发起识别时的 MAA 配置。文件位于 `<MAA>/DeepRecognition/`，文件名由配置名的 UTF-8 字节转成十六进制并追加 `.json`。多账号请使用独立配置。卸载会保留以下文件。

| 子目录 | 内容 |
| --- | --- |
| `settings/` | 当前配置勾选的字段 |
| `progress/` | 每页更新的扫描进度。再次启动任务会从头扫描。 |
| `reports/` | 上次完整结果。收到完成回调后才替换，并清除对应进度文件。 |

「查看识别结果」可在完整结果和进度间切换，支持按干员名搜索，悬停显示完整技能名、模组名及等级。报告保留干员身份和已选字段。技能的 `rank`、`mastery`、`level` 分别表示基础等级、专精和两者之和。模组 `level` 为 0 表示已看到锁，1 至 3 表示实际等级。「未开放」表示不满足开放条件或无对应分支，「未识别」表示未取得可靠结果。完整结果表示扫描到达列表末尾。筛选、遮挡、界面更新与识别误差都可能造成漏读或误读。

## 数据表和构建

仓库提供 [Roster.hpp](Native/Roster.hpp) 和 [Labels.json](Labels.json)，常规构建直接使用这两个文件。原生部分和界面模块分别由[共享核心构建脚本](../MaybeCoreBuild/distribution/BUILD.md)与 [BuildMMU.ps1](../tools/BuildMMU.ps1) 处理。

更新干员资料时，将同一批次的国服 `character_table.json`、`char_patch_table.json`、`uniequip_table.json` 和 `skill_table.json` 放入一个目录，在仓库根目录运行以下命令。脚本会重新生成上述两个文件，之后需重建共享核心和界面模块。模组分支按 `charEquipOrder` 排序，避免实际界面顺序与数据编号不同导致等级错位。

```powershell
python -B -X utf8 ./tools/DeepRoster.py ./tools/local/excel
```

模组资料来源见 [ArknightsGameData 的国服模组表](https://github.com/Kengxxiao/ArknightsGameData/blob/9aeb1e8b025ba6719a299dd915161b92a989af3e/zh_CN/gamedata/excel/uniequip_table.json)。[Marks.hpp](Native/Marks.hpp) 保存固定界面元素的明度特征。运行时识别使用本地资料与游戏画面。

## 验证

按[构建说明](../BUILD.md) 生成离线目录和模块后，从仓库根目录运行。第一条测试检查 WPF 控件、报告和实际设置面板中的插入位置。去掉 `--dark` 可验证浅色主题。

```powershell
$maa = (Resolve-Path ./official/v6.23.5).Path
$lab = "$PWD/tools/local/mmu"
$module = "$lab/bin/6.23.5/DeepRecognition/Maybe.DeepRecognition.dll"
New-Item -ItemType Directory -Force -Path "$lab/screens" | Out-Null
dotnet run -c Release --project ./DeepRecognition/Tests "-p:MaaPath=$maa/MAA.dll" "-p:ExternalDir=$maa/externals" "-p:DeepModule=$module" -- "$maa/externals" "$lab/screens" --actual --dark
```

[离线画面回放](../tools/TestDeep.py) 需要自备 1280×720 的 PNG 画面，文件名见脚本开头，并确保 `$maa/Python` 内有对应的 MAA Python 绑定。脚本通过本地文件模拟设备，无需连接模拟器。请勿将账号截图、识别结果、配置或日志放入分发包。

```powershell
python -B -X utf8 ./tools/TestDeep.py $maa "$lab/preview/local-plugins" ./tools/local/frames/deep 6.23.5
```
