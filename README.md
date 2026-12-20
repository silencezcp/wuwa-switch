# 鸣潮 · 双服切换台

一个本机运行的原生 Windows 界面，用来在 **国服** 与 **国际服** 之间手动选择，自动切换唯一的当前目录入口，并**直接启动游戏主程序**。需要校验、更新时，也可以从同一界面打开对应的官方启动器。右上角 **设置** 可手动指定两服的客户端文件夹与启动器文件夹，并自动扫描实际安装的 **UHD / HD / SD** 档位；**主页直接嵌入实时账号状态**，每 5 分钟自动刷新；内置的 **抽卡档案** 可读取官方唤取记录、长期保存在本机，并支持 JSON 导入导出。

> 非官方本地目录管理工具。不修改官方启动器程序或游戏二进制，不代理登录，不拦截下载，不注入游戏进程。
> 本工具不会绕过游戏的强制更新或反作弊。

![最终主页：实时账号状态直接显示在切换台上](preview/verified/14-主页实时账号-国际服.png)

![新版主页右上角设置入口](preview/verified/16-主页-右上角设置入口.png)

## 直接启动游戏：必需参数

直接双击 `Client-Win64-Shipping.exe` 报错，主要原因是缺少**已安装画质档位的命令行参数**。从 3.7 起，客户端在命令行上检查该参数；缺少时会拒绝启动并提示 `kuro: Use launcher to start game!`，这不是游戏文件损坏。

参数写法：

```text
-krqlv=<档位>
```

| 实际安装的资源包 | 参数 |
|---|---|
| SD | `-krqlv=sd` |
| HD | `-krqlv=hd` |
| UHD | `-krqlv=uhd` |

您当前国服、国际服都是 UHD，所以两者都使用 **`-krqlv=uhd`**。切换台从所选快照的 `launcherDownloadConfig.json` 读取 `resourcePacks` 对应档位，不会把国服写死成 SD。本次实机验证的两条日志为：

```text
LAUNCH-DIRECT cn -> E:\KuroGames Launcher\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe -krqlv=uhd
LAUNCH-DIRECT global -> E:\KuroGames Launcher oversea\KuroGames Launcher\Wuthering Waves Game\Client\Binaries\Win64\Client-Win64-Shipping.exe -krqlv=uhd
```

手动从命令行启动当前生效的版本时，先确保已退出游戏和官方启动器，再使用：

```powershell
$dir = 'E:\WuWa Switch\active\game\Client\Binaries\Win64'
Start-Process -FilePath "$dir\Client-Win64-Shipping.exe" -ArgumentList '-krqlv=uhd' -WorkingDirectory $dir
```

快捷方式的“目标”可写为：

```text
"E:\WuWa Switch\active\game\Client\Binaries\Win64\Client-Win64-Shipping.exe" -krqlv=uhd
```

“起始位置”填 `E:\WuWa Switch\active\game\Client\Binaries\Win64`。手动启动只适用于当前生效的版本；要换服仍应先通过切换台或 `WuWaCli.exe switch cn|global` 切换。不要直接去 `library\...` 里双击另一份或多加一个参数。

### 其他可选参数

- `-dx11`（也识别为 `-d3d11`）：仅在需要强制 DirectX 11 时添加。它不是缺失档位报错的修复参数，也不是默认必需；不需要时不要添加，让游戏使用默认渲染后端。若官方启动器里启用了“使用 DX11 启动”，才与它对应。
- 不需要加 `-dx12`、`steamdeck=1`、管理员、兼容模式或第三方注入器。
- 参数值在社区工具中通常写小写；本次实机测试的小写 `-krqlv=uhd` 已成功。游戏二进制中同时存在 `HD`、`SD`、`UHD` 的档位字符串。

## 新版如何使用

1. 双击桌面的 **「鸣潮双服切换台」**，或运行 [WuWa Switch.exe](<E:/WuWa Switch/WuWa Switch.exe>)。
2. 点击 **国服** 或 **国际服** 卡片。彩色描边和“已选择”表示待启动选择；右上角“当前生效”是磁盘此刻实际指向的版本。
3. 右下角有两个按钮：
   - **渐变色主按钮「启动…游戏 →」**：直接运行 `Client-Win64-Shipping.exe -krqlv=uhd`，不再经过官方启动器。
   - 如果所选版本不是当前版本，主按钮变为「切换并启动…游戏 →」：先切换活动入口，再直接运行所选客户端。
   - **右侧深色「官方启动器」按钮**：需要登录、校验、修复或更新时使用。它同样会先确保所选版本生效，再打开对应的官方启动器。
4. 启动后切换台保持打开（可能被游戏或官方启动器遮住，可从任务栏切回）。无论游戏是直接启动还是由官方启动器拉起，只要检测到 `Client-Win64-Shipping.exe`，主按钮就会变成红色的 **「关闭客户端 / 游戏」**。同一时间只运行一个版本，退出游戏前不会切换目录。
5. **关闭游戏**：点击红色「关闭客户端 / 游戏」并确认。切换台先请求正常退出，短暂等待后结束仍存活的游戏进程；成功后主按钮自动恢复。若游戏以更高权限保护、普通权限无法结束，会询问是否通过 UAC 管理员权限重试（取消授权则不会结束进程）。
6. 要切换或更新：先关闭游戏；如果用官方启动器，也请完全退出它。关闭游戏功能只针对游戏进程树，不结束官方启动器、更新器、反作弊服务或无关进程。

键盘：`←` / `→`（或 `Tab` / `A` / `D`）选择，`Enter` / `Space` 直接启动所选游戏，`F5` 刷新，`Esc` 最小化。

> **直接启动不会执行官方启动器的更新流程。** 有版本更新或资源修复时，请点「官方启动器」完成校验/更新，退出官方启动器后再直接启动游戏。不要绕过强制更新，也不要在官方启动器运行时并行直启。

### “直启成功”的实机验证

本次已在真实安装上分别验证两服，不是只写快捷方式：

| 验证项 | 国服 | 国际服 |
|---|---|---|
| 界面按钮 | 启动国服游戏 | 切换并启动国际服游戏 |
| 实际命令行 | `Client-Win64-Shipping.exe -krqlv=uhd` | `Client-Win64-Shipping.exe -krqlv=uhd` |
| 结果 | 成功启动并进入可见窗口；进程持续运行约 80 秒，游戏日志/资源挂载/配置正常写入 | 成功启动并进入可见窗口；约 35 秒后内存约 2.6 GB、CPU 持续活动、进程响应正常，游戏标题为「鸣潮」 |
| 写入位置 | 仅国服快照 `library\cn\game\Client\Saved` | 仅国际服快照 `library\global\game\Client\Saved` |

直启期间，国服改动后国际服快照未动；切换后直启国际服，国服的 2035 个文件、121,478,391,897 字节保持不变，国际服的日志、配置与存档偏好只写入自己的快照。验证结束后，已将活动版本切回您原先选择的 **国服**，游戏、官方启动器、切换台都已退出。

也检查了两服 `Client-Win64-Shipping.exe` 的二进制字符串：存在 `-krqlv=`、`HD`、`SD`、`UHD` 以及 `launch not by commandlet, use kuro quality!`、`kuro: Use launcher to start game!`。外部资料也一致说明 3.7 起必须提供对应档位参数：

- [ww-manager 文档：3.7 更新后 Fatal error 是缺少画质档位参数](https://pypi.org/project/ww-manager/2.3.5/)
- [Skip Wuthering Waves launcher 脚本说明：`-krqlv` 很重要，必须匹配 SD/HD/UHD](https://gist.github.com/RealNath/8d2ceeee260a262e1e0bbe169b192c02)
- [Wuthering Waves 3.8 跳过 Steam 启动器与参数说明](https://www.dtgre.com/2026/11/wuthering-waves-3-8-skip-steam-launcher.html?m=0)

截图：[新版国服就绪界面](preview/verified/06-直启新版-国服就绪.png)、[直启后显示红色关闭按钮](preview/verified/07-直启新版-检测到游戏运行.png)。

### 「关闭客户端 / 游戏」：强制结束进程实测

点击后先显示确认框，提示“未保存的游戏进度可能丢失”；默认焦点在“否”。确认后只结束以下游戏会话进程：

- 游戏主进程：`Client-Win64-Shipping.exe`，以及官方启动器拉起的包装进程 `Wuthering Waves.exe`。
- 本次会话的辅助进程：`KRSDKExternal.exe`、`KRWebClient.exe`、`KRWebRender.exe`。
- **不会结束**：`launcher_main.exe`、`KRInstallExternal.exe`、`launcher_updater.exe` 或其他官方更新进程、反作弊服务，以及任何无关程序。关闭游戏后，官方启动器保持打开；切换台会继续提示先退出官方启动器，不能同时再启动另一版本。

已实测两种启动来源，结果相同：

| 启动来源 | 界面状态 | 确认后的实际结果 |
|---|---|---|
| 新版直启国服 | 主按钮变红，文字「关闭客户端 / 游戏」 | 普通权限即成功；结束 `Client-Win64-Shipping.exe`，日志：`gameClosed=True; stopped=1; accessDenied=False; remainingMain=`；按钮恢复为「启动国服游戏」 |
| 官方启动器「进入游戏」 | 不区分来源，同样显示红色「关闭客户端 / 游戏」 | 普通权限即成功；共结束游戏包装进程、`Client-Win64-Shipping.exe` 及 5 个 SDK/Web 辅助进程，日志：`gameClosed=True; stopped=4; accessDenied=False; remainingMain=`；`launcher_main` 与 `KRInstallExternal` 保留 |

注意：这是一个会强制结束进程的按钮，不是正常存档退出。游戏卡死或需要立即释放进程时使用；能正常退出时仍建议优先在游戏内退出。日志在 [manager.log](<E:/WuWa Switch/logs/manager.log>)。

截图：[直启后红色关闭按钮](preview/verified/07-直启新版-检测到游戏运行.png)、[官方启动器拉起的游戏也显示关闭按钮](preview/verified/08-官方启动器启动-显示关闭按钮.png)、[关闭成功后官方启动器仍在运行](preview/verified/09-关闭游戏成功-官方启动器保留.png)。

## 路径设置：手动指定客户端与启动器，自动扫描画质档位

主页右上角、抽卡档案左侧新增带齿轮的 **「设置」** 按钮；也可按 `Ctrl + ,` 打开。设置窗口如下，实机打开时四个输入框均可点击编辑，也可用每行右侧的 **「浏览…」** 选择文件夹：

![路径与资源设置：填写两个原启动器入口时，国服识别为 AppID 10003，国际服识别为 AppID 50004](preview/verified/18-路径设置-原启动器入口识别正确.png)

### 可手动指定的路径

| 区域 | 客户端文件夹 | 启动器文件夹 |
|---|---|---|
| 国服 | 当前默认 `E:\WuWa Switch\library\cn\game` | 当前默认 `E:\KuroGames Launcher` |
| 国际服 | 当前默认 `E:\WuWa Switch\library\global\game` | 当前默认 `E:\KuroGames Launcher oversea\KuroGames Launcher` |

- 客户端文件夹是包含 `Wuthering Waves.exe` 与 `Client\Binaries\Win64\Client-Win64-Shipping.exe` 的游戏数据目录。保存前会解析目录联接/符号链接到实际目标，避免选到会循环指向自己的活动入口。
- 也可以直接填写两个官方启动器旁原有的 `Wuthering Waves Game` 入口。如果它们是切换台维护的联接，平时会同时指向“当前生效”的那一套数据，因此不能简单按最终目标判重；设置会结合该行填写的启动器目录识别所属区服，映射到该区服真正的受管数据目录，避免形成 `active → 启动器联接 → active` 的循环。如果还原后或原版安装中它们就是真实游戏目录，则直接记录为对应区服的客户端，不再尝试用联接覆盖这些真实目录；切换时只改 `active\game` 活动入口。
- 启动器文件夹是包含 `launcher.exe` 的官方启动器目录，可分别指定国服与国际服。两个区的客户端不能指向同一目录。
- 「恢复默认路径」只把四个输入框恢复成工具默认位置，尚未写入；点 **「保存并应用」** 才持久化并立即切换到新配置。取消、关闭窗口或验证失败不会改变原配置。
- 设置保存在 `E:\WuWa Switch\settings.json`，只包含四个目录路径、模式版本和更新时间，不包含账号会话、令牌或抽卡档案。写入先落到临时文件再替换；损坏或被截断的设置文件在启动时被安全忽略并回退默认值。

### 自动扫描 UHD / HD / SD

输入或选择客户端目录后立即重新扫描，窗口里对 **UHD、HD、SD** 三个档位分别显示结果：检测到的档位用该区服的强调色标记 `✓`，不存在的保持灰色。同时读取 `launcherDownloadConfig.json` 中的 `appId`、版本号与官方 `bundles`，显示 AppID、游戏版本、检测到的档位数量与优先使用的档位。

扫描依据包括：

1. 实际文件：`Client\Content\UHD\*.pak`、`Client\Content\HD\*.pak`、`Client\Content\SD\*.pak`。不是只看文件夹名称。
2. 官方 `launcherDownloadConfig.json` 的 `appId`、`bundles.<档位>.version` 与档位声明。
3. 若官方配置声明的档位与实际包都在，优先采用官方配置的主档位；否则在扫描到实际包的档位中按 `UHD > HD > SD` 选择。

保存后，主页两张服务器卡片显示的「画质资源」、就绪判定以及 **直接启动的 `-krqlv=` 参数** 都改用扫描得到的有效档位：UHD→`-krqlv=uhd`，HD→`-krqlv=hd`，SD→`-krqlv=sd`。HD/SD 或三个档位同时存在的识别与优先顺序已有自动化临时目录用例；当前两套真实客户端实际扫描结果均为 **仅 UHD 已安装、版本 3.8.0、AppID 国服 10003 / 国际服 50004**，主页已实际显示 UHD。

### 保存与切换行为

- 保存不移动、不复制、不重写任何游戏文件。它只记录路径，并在必要时把切换台管理的活动入口、两套官方启动器旁的 `Wuthering Waves Game` 联接重新指向所选客户端。
- 若新路径仍能让现有联接正确解析，无需退出其他程序即可保存；若需要重新连接入口，请先完全退出游戏、官方启动器和更新器。此时界面会说明原因并保持原设置，不会留下半应用配置。
- 设置变更只影响路径解析；实时账号条仍从官方启动器本机会话读取，抽卡档案仍保留在 `gacha`，不会因为改路径而清空。

## 主页实时账号状态

不需要另开面板：启动切换台后，主页顶部直接显示当前所选区服的官方实时账号卡片。上方是最终安装版实机截图。点击主页国服/国际服卡片时，账号条同步切换到该区服的官方启动器账号；右上角“当前生效”仍表示磁盘实际指向的版本。

### 显示内容与图标

- 身份区：游戏昵称、联觉等级、索拉等级、特征码 UID、区服账号头像首字母。
- **结晶波片**：当前/上限（本机按官方回满时间插值，随时间实时增长）、回满倒计时。
- **活跃度**：当前/上限，以及今日是否已满。
- **结晶波频**：当前/上限及储能说明。
- **先遣电台**：等级与本周经验/上限。
- 附加资料：拥有角色数、累计活跃天数、周本奖励次数、数据区服。
- 四个属性图标取自您提供的官方启动器截图，透明化后作为独立资源内嵌在程序中：[energy.png](assets/account-icons/energy.png)、[liveness.png](assets/account-icons/liveness.png)、[stored.png](assets/account-icons/stored.png)、[battlepass.png](assets/account-icons/battlepass.png)。不再用自绘符号代替这些图标。

![选择国服时，主页实时账号随之显示国服角色](preview/verified/15-主页实时账号-国服.png)

### 数据从哪来、多久刷新

- 实时数据来源是官方启动器自己维护的本机登录会话，以及官方 PC Launcher SDK 的 `queryRole` 读取接口。国际服使用官方 `.kurogame.net` 端点，国服使用官方 `.kurogame.com` 端点。切换台只是读取您这台电脑已登录的官方会话并显示，不模拟登录、不保存账号密码。
- 打开主页时立即刷新国际服与国服已有会话；以后 **每 300 秒（5 分钟）自动刷新一次**，账号条底部实时显示“上次更新时间”和“下次约几分几秒”。也点右侧圆形箭头或按 `F5` 手动刷新。即使五分钟后仍在主页停留，也会自动更新；无需打开游戏或抽卡。
- 如果官方接口暂时返回“数据正在同步”，程序会退避重试；网络失败或登录会话过期时，仍显示官方启动器最近一次缓存快照，并用琥珀色标注“缓存快照 · 非实时”，不会把旧数据伪装成实时。重新打开并登录官方启动器首页即可恢复绿色“实时数据”。
- 波片回复不需要频繁请求接口：拿到官方的 `Energy`、`MaxEnergy`、`EnergyRecoverTime` 后，本机按官方回满时间平滑预测当前波片及倒计时。实机中，国际服从最初截图/接口的 **8/240 增长到 9/240、10/240**，倒计时相应减少；国服实读 **137/240**，证明并非静态截图或固定文字。

### 本次实机读取结果

在您已登录的官方全球启动器仍运行时读取，主页顶部实际显示：

| 字段 | 国际服 | 国服（在主页选择国服卡片时查看） |
|---|---|---|
| 昵称 / 特征码 | silence / 802172336 | silence / 105047899 |
| 联觉等级 / 索拉等级 | 57 / 6 | 80 / 8 |
| 结晶波片 | 10 / 240（03:24:09 实时刷新；随后由本机预测回满倒计时） | 137 / 240 |
| 结晶波频 | 0 / 480 | 11 / 480 |
| 活跃度 | 100 / 100 | 100 / 100 |
| 先遣电台 | Lv.61 · 本周 0 / 12,000 | Lv.66 · 本周 9,850 / 12,000 |
| 角色 / 活跃天数 / 周本奖励 | 14 / 30 / 3 | 37 / 931 / 0 |
| 数据区服 | 港澳台 · HMT | 中国大陆 · China |

以上数值与您提供的官方启动器截图对应字段一致；波片随真实时间恢复而出现的差异正是实时刷新结果。管理日志只记录脱敏结果，例如 `ACCOUNT live refresh app=50004 uid=***336 energy=10/240 level=57`，不记录会话凭据。

### 隐私与权限

- 官方启动器保存在 WebView 本地存储里的会话只在读取时进入内存，仅用于向官方 HTTPS 接口发起只读查询；**不写入切换台档案、不写入日志、不显示在界面或导出文件**。
- 本功能对游戏文件与官方启动器只读；不修改缓存、不注入进程、不绕过登录或安全校验。账号面板刷新失败不会影响切服、直启、关闭游戏与抽卡档案。
- 主页刷新周期为 5 分钟；官方启动器关闭后若会话仍有效，可继续读取直到官方令其过期；过期后自动退回缓存快照并按周期重试。

命令行诊断（输出不含令牌）：

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' account
& 'E:\WuWa Switch\tools\WuWaCli.exe' account --index 1   # 查看第二个已保存账号会话的实时数据
```

## 点 X 缩到右下角后台

主界面和抽卡档案窗口右上角的 **X** 不再直接结束程序。点击后会收起大窗口，在屏幕右下角（当前屏幕工作区，留 18 像素边距）出现一个约 **326 × 62**、随 DPI 缩放的小型后台条：

![右下角后台小条](preview/verified/20-后台小条-右下角.png)

- **从抽卡档案点 X**：抽卡窗口关闭并释放，主界面一并隐藏到后台；不会丢档案，也不会停止正在运行的游戏。
- **从主界面点 X**：主界面隐藏，只留下右下角小条。不是普通的最小化到任务栏；即使主窗口隐藏，进程、账号定时刷新和后台消息循环仍在工作。
- **点击小条任意空白处**：恢复完整主界面（抽卡窗口不会自动重新打开，需要时再点主页入口即可）。恢复后仍保持原来的 1160 × 840 尺寸和原屏幕位置。
- **右键小条 →「退出 WuWa Switch」**：真正结束切换台。右键菜单也有「恢复主界面」。
- 后台期间右下角通知区域同时保留应用图标：双击恢复；右键可退出。恢复后小条与通知图标隐藏，下次点 X 再出现。
- 主界面的 `-` 最小化按钮仍保留系统原本的最小化行为；`Esc` 仍可正常关闭抽卡档案；真正退出请用后台小条的右键菜单。

实机验证：在抽卡档案右上角点 X 后，主界面与抽卡窗口均不再显示，只剩下方查询到的后台小条；点击小条后，主界面恢复且实时账号显示正常，国服游戏进程保持运行。

![点击后台小条恢复的主界面](preview/verified/21-点击后台小条恢复主界面.png)

## 抽卡档案：长期保存与导入导出

切换台顶部的金色 **「✦ 抽卡档案」**（快捷键 `G`）打开独立窗口。它参考 [ww-manager 2.3.5](https://pypi.org/project/ww-manager/2.3.5/) 的 `ww log`：先以相同的“跳过前 3 字节 + 按密文字节奇偶异或”算法解密 `Client.log`，找出打开唤取记录时写入的官方链接。ww-manager 只是把短时有效的链接输出给你；本工具进一步用该链接向官方抽卡接口读取记录，并入永久本地档案。

抽卡档案窗口的宽高已强制与主界面一致：同为无边框、不可拖拽缩放的 **1160 × 840 设计像素**，并随系统 DPI 按同样比例放大。布局针对加宽、加高的窗口重新排布，而不是把旧画面拉伸：统计卡片、卡池分布、最近五星、操作按钮和页脚均使用新增空间；空档案与档案损坏提示页也同步调整。实机从主界面打开后，两窗口位置与大小完全相同。

![真实账号存档：与主界面同为 1160 × 840 的抽卡档案](preview/verified/19-抽卡档案-与主界面同尺寸.png)

### 首次同步

1. 启动国际服或国服游戏，正常登录并进入 **「唤取 → 唤取记录」**，等页面加载出记录。此时游戏日志会写入新的官方记录链接；游戏可以保持运行。
2. 切回切换台，点击顶部 **「✦ 抽卡档案」**，再点金色 **「扫描日志并同步」**。程序读取国服、国际服两份受管快照的 `Client\Saved\Logs`，自动解密并采用最新链接。
3. 它会依次请求官方接口的 13 类卡池并显示进度。全部成功后会记录“上次完整同步”时间；若个别卡池失败，成功拿到的数据仍会保存并给出警告，不会谎报完整同步。
4. 也可以先用 `ww log` 或其他方式取得完整官方链接，复制到剪贴板，再点 **「粘贴链接同步」**。链接仅用于当次内存请求，不写入档案、不写入管理日志、不包含在导出文件里。

官方链接通常约一小时失效，官方历史记录通常只保留近期约 **6 个月**。失效时程序会提示重新在游戏内打开唤取记录，不会清空本地数据。同步是增量的：本次抓到的近 6 个月记录与历史档案按记录指纹及重复序号合并，旧记录不会因为官方滚动过期而被删除。因此建议至少每半年完整同步一次，平时抽完也可随手点一次。

### 实际同步结果与持久化验证

本次使用您已打开的国际服唤取记录完成真实同步：

- 国际服账号 `***336`：**234 抽**，五星 **3**、四星 **29**，五星出率 **1.28%**；记录范围 **2026-11-12 19:50:14 → 2026-11-25 01:09:22**。
- 13 个卡池请求全部成功；再次用界面扫描时官方仍返回 234 条，**新增 0 条、档案仍为 234 条**，证明重复同步不会制造重复记录。
- 同步后的真实档案位于 [gacha-data.json](<E:/WuWa Switch/gacha/gacha-data.json>)；再次保存时通过同卷原子替换并自动留下 [backups](<E:/WuWa Switch/gacha/backups>) 中的历史版本，当前保留策略为最近 **15 份**。
- 档案只存 UID、地区、卡池、每条抽卡结果、数量与时间、同步/导入状态。已检查真实档案、管理日志与导出文件均不含 `record_id`、`resources_id` 或 `aki-gm` 链接等临时期凭据。档案与导出文件含 UID 和抽卡记录，请妥善保管，不要公开上传。
- 用真实 234 条档案执行“导出全部 → 在隔离目录重新导入”：两边逐条规范化记录完全一致（UID、地区、卡池、时间、资源 ID、星级、名称、数量、重复序号全部相同）。

同步后可查看：总抽数、五星/四星数、五星出率、各卡池分布条形图、最近五星、记录时间范围和上次完整同步时间。多账号按 UID 分库，账号标签只展示脱敏 UID 后三位。

### 导入导出

底部按钮：

| 按钮 | 行为 |
|---|---|
| 导入 JSON | 选择文件后校验整个文件，再与现有档案合并；格式错误或含未知卡池会整体拒绝，原档案保持字节不变 |
| 导出当前账号 | 导出当前选中 UID，结构为 `{ "uid": "...", "1": [...], ..., "13": [...] }`，兼容 wuwa-gacha-tool 的原生卡池数组结构，不含内部指纹或同步元数据 |
| 导出全部 | 导出带 `schema: "wuwa-switch-gacha-bundle"` 的所有账号便携包，可整体重新导入 |
| 档案目录 | 打开 `E:\WuWa Switch\gacha`，可自行复制整个目录做离线备份 |
| 扫描日志并同步 / 粘贴链接同步 | 从官方接口新增记录；与已有记录重复的条目不重复写入，不删除任何本地历史 |

导入支持：

- 本工具“导出全部”的 bundle，或直接导入 `gacha-data.json` 内部档案。
- 本工具“导出当前账号”及 wuwa-gacha-tool 原生 `{uid,"1":[...]}`。旧官方常驻池名称“角色调谐（常驻池）/武器调谐（常驻池）”会归并到正确的常驻池。
- WaveTools / WWGF 的 `{info:{uid,...},list:[...]}`；字符串形式的 `gacha_id`、`item_id`、`rank_type`、`count` 可解析，`gacha_id` 可带前导零。

去重不是简单按“时间+物品”做集合：同一秒内抽到两个完全相同的三星也会各保留一条。指纹由 UID、卡池、时间、资源 ID、星级、数量计算，再用重复序号区分同组合的多条记录；合并时取同一指纹的**最大重数**，所以重复导入、跨工具导入都不会无限叠加，也不会吞掉真正的重复抽卡。导入只增不减。

可用 [7,899 条模拟数据预览](preview/verified/13-抽卡档案-7899条模拟数据预览.png) 查看满载界面；该模拟样本只用于界面与性能测试，没有混入您的真实档案。自动测试还覆盖日志解密、官方请求字段、13 池遍历、失效链接、部分失败、原子备份、损坏档案保护及真实样本导入。

### 命令行

```powershell
# 查看档案统计与上次完整同步时间
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha status

# 扫描当前最新游戏日志并从官方接口同步（会真实写入本机档案）
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha scan

# 导出所有账号到 JSON
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha export all 'D:\Backups\wuwa-gacha-all.json'

# 只导出指定账号：把 YOUR_UID 换成档案里显示的 UID
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha export YOUR_UID 'D:\Backups\wuwa-gacha-one.json'

# 导入并去重合并
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha import 'D:\Backups\wuwa-gacha-all.json'
```

`gacha sync-link <url>` 也可用命令行指定链接，但 URL 存在 shell 历史中的风险，日常建议使用界面的「粘贴链接同步」。界面空状态见 [实际空档案截图](preview/verified/11-抽卡档案-空状态.png)。

## 目录布局与两套数据

管理中心仍是 `E:\WuWa Switch`：

```text
切换台 UI ──► E:\WuWa Switch\active\game ──junction──► library\cn\game       （国服 UHD）
   ▲              │                               └────► library\global\game   （国际服 UHD）
   │              ├─ E:\KuroGames Launcher\Wuthering Waves Game
   │              └─ E:\KuroGames Launcher oversea\KuroGames Launcher\Wuthering Waves Game
   │
   └─ 指向活动入口启动 Client-Win64-Shipping.exe -krqlv=uhd
```

- 两个启动器目录里的 `Wuthering Waves Game` 都是目录联接（Junction），跟到当前所选版本。直启通过活动的官方路径运行同一个实体客户端。
- 两套官方启动器安装目录、自更新文件、缓存与账号数据独立；国服 UHD 来自 `E:\Wuthering Waves\Wuthering Waves Game`（已迁入），国际服 UHD 来自其启动器原目录（已迁入）。原国服 SD 残留缓存保存在 `backup`。
- 国服约 113.1 GiB，国际服约 107.2 GiB，合计约 220.4 GiB。两套客户端二进制、区域 SDK 和资源档并不相同，无法共用一份物理文件而仍让两服原样可用；同一个**活动入口**不等于只有一份实体数据。
- 更新隔离不变：官方启动器自更新只改自己的目录；游戏更新或直启产生的配置、日志、存档只写入当前所选快照。切换本身不复制、不重写另一版本。未选中的版本需先选它再用官方启动器更新。
- 直启时游戏可能更新自身的配置、缓存、存档偏好，所以文件数/字节数会小幅变化；这属于正常客户端写入。

## 命令行、修复与恢复

安装目录内：`E:\WuWa Switch\tools\WuWaCli.exe`；工作区：[dist\WuWaCli.exe](dist/WuWaCli.exe)。

```powershell
# 当前生效版本、两服信息、大小、运行进程、链接校验
& 'E:\WuWa Switch\tools\WuWaCli.exe' status

# 仅切换目录（先退出游戏与官方启动器；不会打开任何程序）
& 'E:\WuWa Switch\tools\WuWaCli.exe' switch cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' switch global

# 活动入口被误删但两个快照仍在时修复
& 'E:\WuWa Switch\tools\WuWaCli.exe' repair

# 退回整理前的两个普通目录（先完全退出游戏和官方启动器）
& 'E:\WuWa Switch\tools\WuWaCli.exe' restore
```

## 画质资源下载与预下载（官方数据通道）

### 界面一键下载（推荐）

主页每张服务器卡片右下角的 **「启动档位 UHD / HD / SD」** 按钮既是启动参数选择，也是下载入口：

1. 先完全退出游戏与官方启动器，确认磁盘空间充足。
2. 在对应服务器上点击尚未安装的档位（例如国服 **HD**，按钮原本是暗色）。
3. 弹窗确认后，工具在后台按官方通道下载；底部状态栏显示 `x/总项数` 进度、**已下载 / 总体积**、**实时网速**（按字节级下载回调测算，平滑显示）与目标目录。
4. 下载完成后自动刷新状态并把该区服启动档位切到刚安装的档位，之后可直接「切换并启动游戏」。

失败或中途关闭工具都不需要重下：再次点击同一档位会跳过已符合官方校验的文件，只补缺失项。国际服官方仅验证 HD，点 UHD/SD 时弹窗会提示为实验性档位。

### 资源完整性校验（每一档）

"目录里有 .pak" 不等于档位可用。程序启动时、每 5 分钟、下载完成后以及从设置返回时，会按官方 `index.json` → 分包 `indexFile.json` 清单**逐档逐项校验**（文件存在、大小，`--force-md5` 时加验 MD5）：

- 卡片统计区新增 **「资源校验」** 行，显示 `UHD ✓完整 / HD 缺104项 / SD 缺27项` 等结果；不完整档位的按钮带琥珀色边框与 `!` 标记。
- **确认不完整的档位不能选为启动档位，也不能启动游戏**：启动前还会同步复核选中档位，未通过校验时弹窗拒绝并提示待补体积；可点击该档位按钮直接补全，或改选完整档位。
- 官方通道不可达时保留上一次校验结论，不会把"已确认不完整"的档位悄悄变成可用；此时可用 `resources verify` 手动复核。
- 命令行同款校验：`resources verify --region cn`（加 `--force-md5` 做深度 MD5 复核，耗时较长）。

等价的命令行方式（适合脚本、需要 `--force-md5` 复核、或想先 `--dry-run` 演练）：

```powershell
# 查看两服官方档位、版本、体积、本地安装情况与是否开放预下载
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources status --region cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources status --region global

# 逐档校验资源完整性（不下载、不写游戏目录）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources verify --region cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources verify --region cn --force-md5

# 只生成计划，不下载、不写游戏目录
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources plan --region cn --tier hd

# 演练下载（只打印，不写文件）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier hd --dry-run

# 真正下载某个档位（请确认磁盘空间，先退出游戏与官方启动器）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier hd
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier sd --force-md5

# 预下载：默认写入官方同款路径 <游戏目录>\launcherDownload\<分包>\<目标版本>
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region cn --tier uhd
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region cn --tier sd --dry-run

# 完整更新需要 bundle 的全部分包（本机 UHD = common + uhd），用 --packs 一次备齐
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region cn --tier uhd --packs common,uhd

# 需要时改回隔离缓存，或显式指定增量起点版本
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region cn --tier uhd --cache-root 'E:\WuWa Switch\predownload'
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region global --tier hd --from-version 3.8.0

# 官方正式版本切到目标版本后，应用增量更新（先完全退出游戏与官方启动器）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources apply --region cn --tier uhd --dry-run
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources apply --region cn --tier uhd
```

可选参数：`--region cn|global`、`--tier uhd|hd|sd`、`--force-md5`、`--dry-run`、`--allow-untested`、`--cache-root <目录>`、`--from-version <版本>`、`--packs <分包,分包>`、`--allow-unopened`（仅演练）。国际服官方仅验证 HD 档，下载 UHD/SD 需显式 `--allow-untested`。

### 实现机制

`resources` 命令与界面下载入口共用同一套代码，直接读取官方启动器自己使用的配置通道，不需要打开官方启动器界面，也不修改启动器程序：

1. 从 `<启动器目录>\<版本>\Assets\KRApp.conf`（base64 + XOR 0x63）解出该区服的 `configUrl` / `backUpConfigUrl`，避免把 3.8 轮换后的 `appKey` 写死。
2. 读取官方 `index.json`，选择 `cdnList` 中 `K1=K2=1` 且 `P` 最大的 CDN，解析 `resourcePacks`（`common` + `UHD/HD/SD`）、`bundles`、`config.predownloadSwitch` 与 `predownload` 段。
3. 下载分包清单，先用官方 `indexFileMd5` 校验清单本身，再逐文件校验 `dest/size/md5`；安装档位时只允许写入 `Client/Content/<档位>/` 与官方版本化的 `Client/Saved/Resources/<版本>/`。4.0 预下载清单里整包条目自带 `fromFolder`（zip 目录）、`.krpdiff` 条目用 `patchConfig.baseUrl`，程序按官方协议分别拼 URL。
4. 下载使用 `.temp` 临时文件、HTTP Range 断点续传、MD5 复核后原子替换，最多重试 3 次。
5. 预下载起点版本优先读 `launcherDownloadConfig.json` 的 `bundles.<档位>.version`，回退到 `launcherDownloadConfig/<档位>.json`、官方 `launcherDownload/<档位>/<版本>/` 缓存，最后可用 `--from-version` 显式指定；绝不猜测版本路径。
6. `resources apply` 读取官方 `gameResources.json`（优先官方本地缓存，否则从 CDN 下载并用 `indexFileMd5` 校验），解析 `resource` / `groupInfos` / `deleteFiles`，用启动器自带的 `hpatchz.exe` 以 `hpatchz -f <旧目录>/ <krpdiff> <输出目录>/` 应用分组差分；输出逐文件比对官方 `size/md5`，不符或补丁失败时**回退下载完整文件**。全部输出先落在 `wuwa-switch-staging`，确认无误后才写入游戏目录（`.wuwa-apply.tmp` → 原子替换），随后删除 `deleteFiles` 并把 `launcherDownloadConfig.json` 的 bundle 版本登记为目标版本。`wuwa-switch-apply-state.json` 记录已完成分组与文件，中断后重跑可续做。

**安全边界**：
- `apply` 默认要求官方 `index.json` 的正式 `resourcePacks` 版本已切到目标版本，否则直接拒绝（避免维护结束前把客户端改成 4.0 却连不上 3.8 服务器）；`--allow-unopened` 只用于演练。
- 应用前强制校验预下载缓存全项 MD5，并拒绝在游戏/启动器进程运行时执行；路径一律经 `NormalizeDest` 与游戏目录边界检查。
- 应用只写游戏目录内清单指定的路径，不改动官方启动器二进制、不绕过强制更新或反作弊。若出现版本错配，仍可用官方启动器修复；使用第三方下载/应用通道可能受游戏条款约束。

### 界面「预下载」按钮

主界面顶部标题右侧新增 **「预下载」** 按钮（在「设置」左边），点击后打开预下载面板：

- 可选**区服**（国服/国际服）和**档位**（UHD/HD/SD）。
- **「官方同款路径（launcherDownload）」默认勾选**：预下载目录为 `<游戏目录>\launcherDownload\<分包>\<目标版本>`，与官方启动器缓存 4.0 清单（`gameResources.json` / `OriginResource.json`）的目录一致。取消勾选则退回隔离缓存 `E:\WuWa Switch\predownload\<区服>\<分包>`。
- 面板显示正式版本、预下载目标版本、CDN、待下载分包（`common + 档位`）与预下载目录；开始后写入 `wuwa-switch-plan.json` 并显示已下载体积与项数进度。预下载只写预下载目录，**不改动当前游戏文件**。
- 面板新增 **「应用更新」** 按钮：官方正式版本切到目标版本后自动启用，点击后确认进程已退出，即由工具完成分组差分应用、MD5 校验、旧文件清理与版本登记；失败可重跑续做。命令行等价 `resources apply`。
- 官方未开放时「应用更新」保持禁用并说明原因，**不会猜测版本路径**；已开放预下载时按官方 `patchConfig` 选择增量，实测国服 UHD 43 项 / 17.96 GiB、SD 30 项 / 7.79 GiB、common 39 项 / 15.87 GiB（3.8.0 → 4.0.0）。
- 国服与国际服共用同一游戏目录（活动入口联接）时，两服会写同一个 `launcherDownload`；官方启动器换服时也会清理该目录，跨服预下载/应用前请先确认档位与区服。

`restore` 删除本工具创建的联接，把国服快照移回 `E:\Wuthering Waves\Wuthering Waves Game`、国际服快照移回其官方启动器目录，并把保留的缓存放回原处，不删除游戏或启动器。还原由自动测试覆盖，真实安装目前保持受管布局。

## 自动测试与源码

- 自动测试 **209 项全部通过**：58 项目录/切换/运行保护测试、42 项抽卡测试、17 项实时账号测试、34 项路径设置与档位扫描测试、36 项官方资源通道/分包清单/逐档完整性/预下载计划测试、22 项增量应用测试（清单解析、分组差分结构、路径边界、计划守卫、缓存 MD5 校验、迁移/删除/版本登记、dry-run 与断点续做）。抽卡部分覆盖链接解析、加密日志提取、官方请求与 13 池遍历、同秒重复抽卡保真、幂等同步、部分失败、失效令牌、原子备份、损坏档案保护、原生/WaveTools/bundle 导入导出互操作；实时账号部分覆盖波片插值预测、账号字段解析、国服/国际服端点区分、Chromium 本地存储 LevelDB WAL 的 PUT/DELETE 与 UTF-8/UTF-16 值解码。国服用到的 Snappy 压缩 SSTable 读取也在真实官方缓存上验证通过。路径设置测试覆盖 UHD、HD、SD 独立识别、三个档位同时存在时的顺序、无效目录提示、手动路径保存/重读、损坏设置容错、两服路径到管理器选项的映射，以及两个原启动器联接同时指向同一活动快照时仍按区服分别解析的回归用例。
- 本次真实直启、两来源强制关闭与进程检测见上表及 [管理日志](<E:/WuWa Switch/logs/manager.log>)。`build.ps1` 的自动测试不会操作真实游戏，真实进程关闭仅在上述人工确认的实机验证中执行。
- 真实抽卡同步只读取本机日志并访问官方抽卡接口，不修改游戏文件。自动测试不访问真实账号；实时账号接口与抽卡同步的真实数据均是在您已登录官方启动器并打开唤取记录后单独实测。
- 源码：[src](src)、[tests](tests)、[build.ps1](build.ps1)；Windows 自带 .NET Framework 4.8 C# 编译器与 WinForms/GDI+，无第三方运行时依赖。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

产物在 [dist](dist)；安装目录内是同一 SHA-256 的副本。桌面快捷方式指向安装目录的新版。程序图标由 [make_icon.py](tools/make_icon.py) 原创生成；账号条四个属性图标来自您提供的截图。验证截图都在 [preview/verified](preview/verified)：直启与关闭游戏为 06–09，抽卡档案早期版本为 10–13、与主界面同尺寸的新布局为 19，主页实时账号为 14–15，设置入口与自动扫描为 16–17，修复原启动器入口误报后的实机验证为 18，右下角后台小条及恢复后的主界面为 20–21。
