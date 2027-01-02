# 弈仙牌 · 换牌概率推演（牌序玉简）

基于《弈仙牌》牌池与牌序机制（前部移除顺序统计量 + 累计加入数选堆 + 重抽规则）实现的**实时换牌概率推演 MOD**、**独立原生侧边悬浮窗**与**牌序论研究代码库**。

![牌序玉简界面预览](docs/overlay-share.png)

## 安装与使用（玩家）

1. 在 [弈仙牌 MOD 管理器](https://github.com/Airexplosion/yixianpai-mods) 的「浏览」列表搜索 **换牌概率推演** 一键安装并启用（也可从本仓库 [Releases](https://github.com/Airexplosion/yixianpai-drawpredict/releases) 下载 `com.yx.drawpredict-*.zip` 拖入管理器）。
2. 在游戏设置中开启 **「换牌时显示牌池变化」**。
3. 通过 MOD 管理器启动游戏，对局侧边自动唤出 **牌序玉简** 悬浮窗（**零 Python 依赖**，仅依赖 Windows 10/11 自带的 Edge WebView2 Runtime）：
   - **目标牌星标、单牌期望张数与搜牌**：按 `/` 快速搜索全境界当季牌池，点击牌行打星标；已标星目标支持行内 **`− / +`**（或滚轮）设置期望张数（默认 `∞` 不限，例如灵植师设 `剑枝竹 × 3`）。MOD 自动统计手牌 + 牌桌 + 五行玉瓶的持有张数（常规合成牌 1 级=1 张、2 级=2 张、3 级=4 张；灵植成长牌自动升星始终按 1 张统计）：**集齐后自动移出目标概率重算，抽到溢出张（如第 4 张）自动纳入换牌推荐范围**（且优先亮最低星级牌光圈，不误换高星牌）；预设、五境自动路线与 `YXP1:` 分享码全部自动保存数量设置。
   - **动态规划**（默认关闭）：点击侧栏「动态规划」，即可点每张手牌左上方、牌面外的星标。鼠标悬停牌面时，该牌的星标会暂时隐藏，移开后恢复。黎承云还可在「悟剑天赋」中直接点已领悟剑牌名称前的星标。空心星加入目标，实心星取消目标。同名牌与侧栏同步，期望张数仍在侧栏调整。收起侧栏后仍可点星，关闭动态规划只隐藏游戏内星标。开关状态会保存，启用的五境路线仍按原设置切换目标。
   - **精准换牌推荐光圈**：所有概率与优化计算完全运行在游戏进程外的原生宿主中（Unity 主线程 0 算力开销），仅在推荐换出的手牌周围绘制贴边金玉光圈，未达标或恰好达标的目标牌永远不会被推荐换掉；按 `F8` 可随时开关光圈。
   - **余量与命中率**：优先推荐牌池还有余量的手牌，只有其他候选都不可用时才考虑「剩 0」的牌。没有牌池计数的特殊牌仍参与正常排序。「换后抽中目标」表示换出这张手牌后抽到任一未达标目标的概率。优先考虑余量时，推荐牌的命中率可能低于其他候选。
   - **自定义预设 & 五境自动路线**：保存自定义目标预设，或在「境变自动」里为炼气 / 筑基 / 金丹 / 元婴 / 化神绑定不同预设，突破时自动切换。
   - **玉简传书（导出码 / 导入码）**：点击 `导码` 可生成紧凑单行 `YXP1:...` 分享码，一键导出或合并导入全部配置、单条五境路线、单个预设或当前星标。
   - **全屏边缘自动收起 & `F9` 随时呼出**：窗口化时贴附在游戏窗口外侧；全屏/最大化时自动收起成一条 **12px 可点击的墨金玉简边条**（带折箭提示），鼠标贴近屏幕右侧（或切换靠左后的左侧）边缘即平滑滑出，点击边条或随时按 **`F9`** 均可一键呼出/收起。游戏中点击 `×` 只收起侧栏，星标、光圈与五境自动路线仍会同步，按 `F9` 可重新展开。用户预设与路线保存在 `%LOCALAPPDATA%\YxDrawPredict\`，更新 MOD 不丢配置。

游戏语言为英语时，玉简启动后自动使用英文界面和游戏内英文牌名。其他语言仍显示中文。两种界面共用星标、预设、路线和分享码。

**English** — Set the game language to English and restart the game. Press `F9` to show or hide Draw Predictor, `F8` to toggle the recommended card highlight and `/` to search by English or Chinese name. Enable **Quick stars** to toggle targets on hand cards and beside learned swords in the talent tooltip. Hiding these stars keeps your targets. Stars, presets, routes and share codes work across both languages.

> **安全说明**：本 MOD 含原生代码（`YxDrawOverlay.dll`、`YxDrawOverlayHost.exe`、`YxWebView.dll`），仅只读获取当前对局牌池与手牌并在本地回环端口运行计算与悬浮窗，不发任何游戏网络包、不修改游戏逻辑。

---

## 核心研究：为什么「牌序论」比普通记牌器准得多？

普通记牌器只按「剩余张数 / 牌池总数」估算抽牌概率，但游戏在两次突破之间**不重洗牌堆**，且每次换牌会**从牌堆最前端移除最多 3 张（门派）或 2 张（副职）同名牌**。这意味着刚换走某种牌后，该牌剩余拷贝会被整体推向牌堆更深处：

- **50,000 次蒙特卡洛仿真验证**（[research/FINDINGS.md](research/FINDINGS.md)）：Ghost-Prefix 顺序统计量解析模型平均绝对误差仅 **0.0393 个百分点**；门派堆换出后下一次立刻抽回同名牌的真实概率下降约 **2,500 倍**，副职堆下降约 **72 倍**。
- **10,836 份排位录像回测**（[research/HF_BACKTEST.md](research/HF_BACKTEST.md)）：跨轮次前部移除同名牌立刻回抽命中 **0 / 46**（均匀模型预期 2.90 次，Ghost-Prefix 模型预期 0.02 次）。
- **AI 打牌参考手册**：完整物理模型、$O(K)$ 精确求解算法与 6 条策略规律见 [docs/DECK_ORDER_THEORY_FOR_AI.md](docs/DECK_ORDER_THEORY_FOR_AI.md)。

---

## 目录结构

- `mod/` — 弈仙牌 MOD 本体（`com.yx.drawpredict`）
  - `src/` — ILRuntime `net40` 轻量化传感器与贴边光圈（`DrawPredict.dll`）
  - `native-src/overlay.c` — 原生通道启动器（`YxDrawOverlay.dll`）
  - `native-src/webview.cpp` — 静态链接 Edge WebView2 的轻量封装（`YxWebView.dll`）
  - `native-src/OverlayHost/` — .NET 9 NativeAOT 独立宿主（按换牌记录联合推演两堆牌序，旧版快照沿用 Ghost-Prefix；本地 HTTP API、`YXP1:` 分享码编解码、Win32 吸附窗口）
  - `tests/` & `native-src/OverlayHost.Tests/` — C# 单元测试与跨语言数值一致性测试
- `engine/` — Python 牌池状态机、Ghost-Prefix 顺序统计量引擎与换牌决策优化器
- `research/` — 蒙特卡洛仿真验证脚本与排位录像回测脚本
- `web/` + `server.py` + `overlay.py` — 界面源码与本地离线调试工具
- `tests/` — Python 引擎与接口单元测试

---

## 从源码构建

环境要求：Windows x64、Visual Studio 2022（C++ 桌面开发工具链）、.NET 9 SDK（含 NativeAOT 支持）、[yixianpai-mod-sdk](https://github.com/Airexplosion/yixianpai-mod-sdk)（提供 SDK DLL、游戏引用程序集与 `yx-patch`）。

```powershell
# 1. 编译原生启动器、WebView2 封装与 NativeAOT 宿主，并同步界面与兜底图鉴
.\mod\native-src\build.ps1

# 2. 编译 ILRuntime 插件（通过参数指定 SDK 与游戏引用目录，或放进 mod/sdk-bin 与 mod/refs）
# 游戏引用目录需包含游戏自带的 netstandard.dll
dotnet build mod/DrawPredict.csproj -c Release `
  -p:YxSdkDir="<path-to-sdk>" `
  -p:YxRefs="<path-to-refs>"

# 3. 静态检查与打包
yx-patch check mod/plugins/DrawPredict.dll --manifest mod/manifest.json
yx-patch pack (Resolve-Path mod).Path

# 4. 运行全部测试
dotnet test mod/tests/DrawPredict.Tests.csproj
dotnet test mod/native-src/OverlayHost.Tests/OverlayHost.Tests.csproj
python -m unittest discover -s tests -v
```

## License

[MIT](LICENSE)
