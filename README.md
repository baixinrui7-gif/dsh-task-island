# AI 任务岛屿 · dsh-task-island

[![CI](https://github.com/baixinrui7-gif/dsh-task-island/actions/workflows/ci.yml/badge.svg)](https://github.com/baixinrui7-gif/dsh-task-island/actions/workflows/ci.yml)

> **一句话：给你的 DeepSeek Harness 和豆包工作加一个置顶的桌面“任务指示灯”。**
> 哪个 AI 正在干什么、有没有在等你确认、刚刚完成了什么，都在屏幕边缘一个小岛里；不用来回切换窗口。

- 当前版本：**1.0.0**
- 运行环境：**Windows 10/11** · 本项目以 **DeepSeek Harness（DSH）桌面插件** 形式安装；可同时监控 **豆包工作（DoubaoWork）**
- 已验证：DSH **0.3.0-rc.4** / 豆包工作桌面端 / 2560×1600 @150% 缩放
- 许可：[MIT](LICENSE)

## 界面速览

收起时看三色数量，零数量自动变淡：

```text
● 需你处理 1     ● 已完成 1     ● 正在进行 2
  琥珀色             绿色             蓝色
```

鼠标悬停展开为三区（**状态大类在外，AI 来源在内**）：

```text
AI 任务
  需要你处理 1
    DeepSeek
      项目名   确认导出目录        01:30
               待你确认：工具 pwsh 在请求授权…

  已完成 1                                   已查看
    DeepSeek
      项目名   营销脚本已整理      01:20
               已完成，结果已准备好

  正在进行 2
    DeepSeek
      项目名   生成下一批视频      00:45
               正在运行 pwsh · ffmpeg …
    豆包工作
      内容周报 … 正在工作中
```

**右侧最小化**：把浮窗拖到右边，它会收起成一个贴右边缘的小竖条，只显示三色点和数字；鼠标移上去向左展开完整面板：

![右侧收起状态](docs/right-rail.png)

## 功能

- **收起看数量，悬停看详情**：三个状态区（需你处理 → 已完成 → 正在进行），区内按 AI 来源分组；展开超过高度可滚动。
- **需要你处理**：等待中的工具审批、提问、计划确认（琥珀高亮）；最近 5 分钟的失败任务也会放进这里并显示失败原因。
- **完成提醒**：每次完成单独记一笔，已完成区保留 **5 分钟**；点任务行或「已查看」只确认这一次完成；同一会话再次完成会重新提醒。
- **两种提示音**：
  - 新等待请求 → 短促提醒音 `attention.wav`；
  - 任务完成 → 上行两音 `done.wav`。
  - 同一请求不会反复响；同一会话的新请求会重新响；2.5 秒内的新请求会合并到下一声提示，但不会丢。
  - 提示音由程序在本地生成 WAV，右键菜单可开关和试听。
- **点一下跳回去**：点 DSH 行 → 激活 DSH 并切到对应会话；点豆包行 → 激活豆包工作并切到对应会话；双击浮窗 → 跳到当前主任务。
- **桌面吸附**：
  - 拖到上/下/左/右任一边缘或角落，松手自动吸附；
  - 拖到底部时，悬停向上展开；
  - **拖到右边时，最小化成右侧竖条**；悬停展开、移出收回；
  - 拖动不会让窗口跑出工作区；右键「回到顶部居中」恢复默认位置。
- **右键菜单**：回到顶部居中、试听提示音、提示音开关、已完成全部标为已查看、开机自启动、退出。
- **省心的生命周期**：没有任务时自动隐藏但进程常驻；DSH 关闭后还能继续监控豆包工作；双击 `hud.exe` 或由右键勾选开机自启动即可独立运行。
- **不把卡顿当断线**：DSH 状态超过 75 秒未更新才显示「DSH 状态待确认」；连续 12 秒请求失败才显示「DSH 未连接」，短暂超时会自动恢复。

## 快速开始

> 这是一个 **DSH profile 插件**，不是独立安装包。安装前请确认本机已安装并登录 DeepSeek Harness 桌面版（0.3.0-rc.4）。

1. **放到插件目录**（任选其一）：
   - `git clone https://github.com/baixinrui7-gif/dsh-task-island.git C:\Users\<你的用户名>\.dsh\plugins\dsh-task-island`
   - 或者下载 [Release 压缩包](https://github.com/baixinrui7-gif/dsh-task-island/releases/tag/v1.0.0)，解压到 `C:\Users\<你的用户名>\.dsh\plugins\dsh-task-island\`
2. **在 DSH profile 里挂上它**：编辑 `%USERPROFILE%\.dsh\profiles\desktop\cordis.patch.yml`，添加：

   ```yaml
   - insert:
       - id: task-hud
         name: "file:///C:/Users/<你的用户名>/.dsh/plugins/dsh-task-island/lib/index.js?v=1"
   ```

   路径用正斜杠；用户名不是 `baixi` 时请替换成自己的。该行是本地 `file://` 插件，**不会**出现在 DSH 侧栏「插件」的组合包列表里，这是正常的。

3. **完全退出并重新打开 DSH 桌面端**（Host 插件只在启动时读取 profile 的新增行；只刷新页面不够）。首次把鼠标移到屏幕顶部中央，就能看到收起胶囊；之后有任务才会显示。

> 改过 `lib/client.js` 后需要刷新一次 DSH 页面；改过 `lib/bridge.js` 后需要重启 DSH；重新编译过 `hud.exe` 后需要重启浮窗（右键「退出」后下一次 DSH 活动会自动拉起）。`package.json` 必须是无 BOM 的 UTF-8，否则 DSH 启动预检会静默禁用该插件。
>
> 详细安装、卸载与开机自启动见[下文](#安装与卸载)。

## 数据来源与已知边界

| 来源 | 接入方式 | 读什么 |
|---|---|---|
| DeepSeek Harness | 客户端插件 → 本机 Host 桥 → 浮窗 | DSH 的会话列表、`sessionStatus`（running / pendingInteraction）、事件流里的当前工具和 `turn/end` 结果 |
| 豆包工作（DoubaoWork） | 浮窗内 Windows UI Automation 只读扫描当前会话 | 当前可见会话的「正在工作中 / 正在思考」状态、审批按钮和提示文本 |
| 豆包桌面端（旧版） | 同上，兼容回退 | 找不到 `DoubaoWork.exe` 时使用旧豆包窗口 |

**限制（请先看）**

- 豆包工作没有可用的本地 HTTP 状态接口，本地数据库是加密的。这里通过 Windows UI Automation 读取**当前打开的豆包工作会话**；侧边栏里其他后台会话的状态豆包没有暴露给无障碍树，**无法可靠监控**。不会用进程存在、CPU 或文件修改时间来猜状态。
- 切换豆包会话时，原会话会保留为「状态待确认（已切换会话）」，不会误判为完成。
- 豆包工作“等待确认 / 等待回答”的识别是基于界面文本和按钮（如 允许/拒绝、提交/跳过）的启发式规则；已实现，但界面改版可能造成漏报或误报。
- 浮窗位置/吸附状态不持久化，重启后回到顶部居中；**豆包工作只监控当前打开的会话**；旧豆包桌面端仅使用 UI Automation 读取界面文本，不解密数据库，也不调用外部网络。
- DSH 升级可能修改客户端插件接口（见[故障排查](#故障排查)）；当前 `engines.dsh` 要求 `^0.3.0-rc.4`。

## 工作原理

```text
DSH 页面（lib/client.js）：读取 sessionStatus / 会话列表 / 事件流
        │ POST /state（状态变化 + 3 秒心跳）
        ▼
DSH Host 插件（lib/index.js → lib/bridge.js）：127.0.0.1:47654..47673
  维护 state、已查看记录 acks、点击跳转队列；发现浮窗没在跑时拉起它
        │ GET /widget/state · POST /ack · POST /focus · GET /bridge
        ▼
widget/hud.exe（WPF 独立进程）
  合并 DSH 行 + 豆包工作行，绘制界面、播提示音、处理拖拽吸附
        ▲
        │ Windows UI Automation（约每秒一次，只读）
   豆包工作 / 旧豆包窗口
```

- DSH 页面端只上报结构化状态，不承载可见界面。
- Host 桥运行在 DSH 进程里，**没有额外的 Node 常驻进程**；`acks.json` 记录最近 5 分钟已查看的完成。
- 浮窗是独立 WPF 进程：DSH 关闭后仍存在并继续监控豆包工作；已有浮窗运行时，DSH 通过 `widget.pid` 避免重复拉起；只有右键「退出」才会结束。
- 数据只在本机回环地址上流转，不访问外部网络、不上传内容。

## 安装与卸载

**前置条件**：Windows 10/11；DeepSeek Harness 桌面版（0.3.0-rc.4，`desktop` profile）。直接使用仓库里的 `widget/hud.exe` 不需要安装 Node；运行测试或从源码重新编译时才有额外依赖（见[测试](#测试)与[构建](#构建)）。

**安装步骤**

1. 把仓库放到 `%USERPROFILE%\.dsh\plugins\dsh-task-island\`（或任意目录，下一步使用实际路径）。
2. 在 `%USERPROFILE%\.dsh\profiles\desktop\cordis.patch.yml` 顶层 `- insert:` 下添加：

   ```yaml
   - insert:
       - id: task-hud
         name: "file:///C:/Users/<你的用户名>/.dsh/plugins/dsh-task-island/lib/index.js?v=1"
   ```

   路径必须用正斜杠，空格写成 `%20`。Windows 下完整路径形如 `C:/Users/你的用户名/.dsh/plugins/dsh-task-island/lib/index.js`。
3. 启动（或重启）DSH。浮窗默认顶部居中，有任务才显示。
4. 已有旧版时，把 URL 的 `?v=1` 递增并刷新 DSH 页面，以绕开 ESM 缓存。

**开机自启动**：右键浮窗勾选「开机自启动」，只写入当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `DSH Task HUD` 值，命令是直接运行插件目录下的 `widget\hud.exe`。浮窗启动后会自己探测 DSH 桥端口，不依赖 DSH 或 Node 先启动。

**没有 DSH 的应急启动**：双击 `start-hud.cmd` 会用 `standalone.mjs` 启动本地桥 + 浮窗（需要一个 Node 20+）。正常安装 DSH 插件时不需要这一步。`standalone.mjs` 设置 `DSH_TASK_HUD_STANDALONE=1` 并接受 `/shutdown`，方便 DSH 内的桥接替端口。

**卸载**

1. 从 `cordis.patch.yml` 删除 `task-hud` 的 insert 行；
2. 右键浮窗「退出」（或任务管理器结束 `hud.exe`）；
3. 删除插件目录；
4. 如果开启过自启动：删除 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `DSH Task HUD`；
5. 可选清理：`%APPDATA%\DSH Task HUD` 与 `%USERPROFILE%\.dsh\cache\dsh-task-hud`。

## 构建

需要 Windows 自带的 .NET Framework 4.x 编译器（`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

脚本会编译 `widget/Hud.cs` 与 `widget/DoubaoUia.cs`，输出 `widget/hud.exe`。也可以使用 Visual Studio / MSBuild，需引用 WPF、`System.Xaml`、`System.Web.Extensions`、`System.Net.Http`、`UIAutomationClient`、`UIAutomationTypes`。仓库内已包含预编译 `hud.exe`；它没有代码签名，首次运行可能触发 SmartScreen 提示。

## 测试

```bash
node tests/store.test.mjs
# 或 npm test
```

无第三方依赖。覆盖：状态分区、标题/项目读取、当前工具详情、等待请求去重与 2.5 秒合并、收尾、两种完成事件、再次完成、子代理排除。

需要在真实环境人工确认（验证过，但随应用版本变化）：

- DSH 授权请求出现时浮窗变琥珀色并提示；回答后回到运行区；
- 真实任务完成时响完成音，「已查看」有效；
- 点击行与双击跳转；
- 豆包工作进行中 / 完成后的显示；
- 右侧竖条收起、悬停展开、移出收回；底部向上展开；
- 开机自启动菜单勾选与取消。

## 提示音、设置与文件

- 运行缓存：`%USERPROFILE%\.dsh\cache\dsh-task-hud\`（`host.log`、`widget.log`、`acks.json`、`endpoint.json`、`widget.pid`、`attention.wav`、`done.wav`）。
- 提示音开关：`%APPDATA%\DSH Task HUD\settings.json`，或右键菜单。
- 可调参数：`lib/client.js` 的 `DONE_SETTLE_MS` / `RETENTION_MS` / `ATTENTION_COOLDOWN_MS`；`widget/Hud.cs` 的 `SnapThreshold` / `RightRailWidth` / 颜色等。
- 仓库里的 `widget/hud.exe` 是构建产物，修改源码后请重新编译再提交。

## 目录

```text
dsh-task-island/
├─ lib/
│  ├─ index.js         DSH Loader 入口
│  ├─ bridge.js        Host 桥：HTTP、acks、widget 生命周期
│  └─ client.js        DSH 页面端：状态采集 + focus 轮询
├─ widget/
│  ├─ Hud.cs           WPF 浮窗：界面、声音、拖拽吸附、右侧收起
│  ├─ DoubaoUia.cs     豆包工作 UI Automation 适配
│  └─ hud.exe          预编译的 .NET Framework WPF 可执行文件
├─ tests/store.test.mjs  状态机回归测试
├─ standalone.mjs      应急：不经过 DSH Loader 启动桥 + 浮窗
├─ start-hud.cmd/.ps1  应急启动脚本
├─ build.ps1           重新编译 hud.exe
├─ package.json        插件清单 / npm 脚本
├─ docs/right-rail.png 右侧收起预览图
├─ CHANGELOG.md
├─ LICENSE             MIT
└─ README.md
```

## 故障排查

| 现象 | 检查 |
|---|---|
| 看不到浮窗 | 无任务时按设计隐藏；看 `host.log` 是否有 `bridge listening`、`widget started`、`browser state`；确认 `Get-Process hud` 是否存在。 |
| 显示「DSH 状态待确认」 | DSH 页面心跳超过 75 秒未更新。打开 DSH「应用 → 开发者工具 → Console」看 `task-hud` 客户端是否激活；或看 `host.log` 是否仍在更新。 |
| 显示「DSH 未连接 · 仅监控豆包」 | 连续 12 秒访问 Host 桥失败（瞬时超时不会触发）。检查 `127.0.0.1:47654..47673` 的端口和 DSH 进程；浮窗会自动重探端口。 |
| DSH 升级后客户端插件不激活 | DSH 0.3 起 `uiSession.sessionStatus` 是独立注入子服务；`lib/client.js` 的 `inject` 必须含 `'uiSession.sessionStatus'`（跳转还需 `'uiWorkspace'`），否则 Console 会报 `Cannot read properties of undefined (reading 'getSnapshot')`。按当前 DSH 升级指南补注入后刷新页面。 |
| 豆包工作未识别 | 确认有可见的 `DoubaoWork.exe` 主窗口（不是登录/浏览器弹窗）；看 `widget.log` 的 `doubao found=... id=conversation_...`。旧豆包桌面端可兼容回退。 |
| 改代码后不生效 | 客户端脚本需刷新 DSH 页面；Host 桥需重启 DSH 或递增插件 URL 的 `?v=`；浮窗需重新编译并重启 `hud.exe`。 |

> DSH 启动时若 `package.json` 含 UTF-8 BOM 解析失败，插件行会被静默禁用；日志会提示 `disabling profile plugin row "task-hud": its declared dsh requirements cannot be validated`。请用无 BOM 的 UTF-8 保存。

## 安全与隐私

- 只读取 DSH 客户端内存里的会话元数据、状态与事件摘要；不读取或转发模型推理内容、登录凭据。
- 豆包工作仅读取 Windows UI Automation 可见文本，不解密其本地数据库，不发起网络请求。
- 仅在本机 `127.0.0.1` 回环通信；不向任何服务器上传数据。
- 日志会记录任务标题、工具摘要等本地排障信息；介意时可删除缓存目录。
- 本项目不是 DeepSeek Harness 或豆包工作的官方项目，相关名称归各自权利人所有。

## License

[MIT](LICENSE) © 2026 baixinrui7-gif
