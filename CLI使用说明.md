# WuWaCli 命令行使用说明

鸣潮双服切换台的命令行工具，用于区服切换、目录修复、画质资源下载、抽卡档案与实时账号查询。所有命令与界面共用同一套逻辑和数据，输出为 UTF-8。

## 调用方式

| 位置 | 路径 |
| --- | --- |
| 安装目录（推荐） | `E:\WuWa Switch\tools\WuWaCli.exe` |
| 工作区构建产物 | `dist\WuWaCli.exe` |

路径含空格，PowerShell 里要用 `&` 调用运算符加引号：

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' status
```

cmd 下可直接写全路径：

```cmd
"E:\WuWa Switch\tools\WuWaCli.exe" status
```

**不带任何参数等价于 `status`**；`inspect` 是 `status` 的别名。命令名不区分大小写。

---

## 命令总览

```
WuWaCli status | switch cn|global | migrate [--initial cn|global] | repair | restore
WuWaCli gacha status | scan | sync-link <url> | import <json> | export <uid|all> <path> | webdav <config-show|config-set|test|sync|restore>
WuWaCli account [--cached] [--index N]
WuWaCli resources status|verify|plan|download|predownload|apply|update|delete [选项]
```

| 命令 | 作用 | 是否写磁盘 |
| --- | --- | --- |
| `status` | 当前生效版本、两服信息、体积、运行进程、联接校验 | 否 |
| `switch` | 切换活动入口到指定区服 | 是（仅联接） |
| `migrate` | 首次把两个官方目录整理成受管布局 | 是 |
| `repair` | 活动入口被误删但快照仍在时修复 | 是 |
| `restore` | 退回整理前的两个普通目录 | 是 |
| `gacha` | 抽卡档案查看 / 同步 / 导入导出 | 视子命令 |
| `account` | 实时账号数据或缓存快照 | 否 |
| `resources` | 官方资源通道状态 / 完整性校验 / 下载 / 预下载 / 增量应用 / 一键更新 / 删除档位资源 | 视子命令 |

---

## 区服切换与维护

### `status` — 查看整体状态

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' status
```

示例输出（节选）：

```
环境已就绪（受管布局已启用）
唯一的活动入口当前指向国服。
活动版本: cn
正在运行: 游戏=[Client-Win64-Shipping] 启动器=[] 更新器=[]

[国服] cn  AppID=10003  版本=3.8.0  画质包=UHD  启动器=3.2.0.2
  数据区: E:\KuroGames Launcher\Wuthering Waves Game  存在=True
  原始数据: E:\Wuthering Waves\Wuthering Waves Game  实体存在=False
  原入口: E:\KuroGames Launcher\Wuthering Waves Game  解析正确=True
  文件数=1991  字节=204865398763  (190.80 GiB)
```

### `switch cn|global` — 切换区服

只调整活动入口联接，**不会打开任何程序**。执行前先完全退出游戏与官方启动器。

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' switch cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' switch global
```

### `migrate [--initial cn|global]` — 首次整理

把两个官方目录搬迁为「快照 + 唯一活动入口」的受管布局。`--initial` 指定整理后初始生效的区服，**默认 `global`**；若已经是受管布局，直接返回当前状态，不会重复搬迁。

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' migrate --initial cn
```

### `repair` — 修复活动入口

活动入口被误删、但两个快照都还在时重建联接。

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' repair
```

### `restore` — 还原为普通目录

删除本工具创建的联接，把国服快照移回 `E:\Wuthering Waves\Wuthering Waves Game`、国际服快照移回其官方启动器目录，并把保留的缓存放回原处；**不删除游戏或启动器**。执行前必须完全退出游戏与官方启动器。

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' restore
```

---

## 画质资源下载：`resources`

直接读取官方启动器自己的配置通道（`KRApp.conf` → `index.json` → CDN / 分包清单），不需要打开官方启动器界面，也不修改启动器程序。

### 子命令

| 子命令 | 作用 |
| --- | --- |
| `status` | 显示配置来源、index、CDN、官方档位，以及 UHD/HD/SD 的官方版本、体积、本地版本、是否已安装 |
| `verify` | 按官方清单**逐档逐项**校验完整性（存在、大小），不下载、不写游戏目录；游戏自行管理的 `Client/Saved/Resources/Video/` 视频条目不计入 |
| `plan` | 只生成下载计划并打印，不下载、不写游戏目录（跳过由游戏/官方启动器维护的视频条目） |
| `download` | 按计划下载缺失项；`--dry-run` 时只打印不写文件 |
| `predownload` | 把下一大版本的分包缓存到游戏本体 `launcherDownload/<分包>/<版本>`（官方同款路径） |
| `apply` | 用 `hpatchz.exe` 应用分组差分、逐文件校验官方 MD5、删除旧文件、登记新版本 |
| `update` | **一键更新**：重新读取 index.json → 备齐全部分包 → 正式版开放后自动应用；版本不硬编码 |
| `delete` | 删除指定档位（SD / HD / UHD）的资源：内容目录、该档位可选/视频资源、预下载缓存与版本登记；需 `--tier` |

### 参数

| 参数 | 说明 |
| --- | --- |
| `--region cn\|global` | 指定区服；省略时取当前活动区服，无活动区服则默认 `cn` |
| `--tier uhd\|hd\|sd` | 指定档位；`plan` / `download` 省略时默认 `uhd`，`delete` 必须显式指定 |
| `--force-md5` | 在文件大小之外再校验 MD5（深度复核，耗时较长） |
| `--dry-run` | 演练模式，只打印不落盘（对 `download` / `predownload` / `apply` / `update` / `delete` 有效） |
| `--allow-untested` | 允许国际服的实验性档位；国际服官方仅验证 HD，下载 UHD/SD 必须显式加上 |
| `--cache-root <目录>` | `predownload` / `apply` 改用隔离缓存；默认（省略）写官方同款 `launcherDownload` |
| `--from-version <版本>` | 显式指定增量起点版本，不自动推断 |
| `--packs common,uhd` | 指定要处理哪些分包；`update` / `apply` 省略时自动取 bundle 配置 |
| `--allow-unopened` | 允许在官方正式版本尚未切换时强制演练 `apply` |

`--region` 也可以直接写成位置参数，例如 `resources status cn` 等价于 `resources status --region cn`。

参数对所有子命令都能解析，但各子命令只使用与自己相关的部分：`--tier` 与 `--allow-untested` 只对 `plan` / `download` 生效，`--dry-run` 对 `download` / `predownload` / `apply` / `update` / `delete` 生效，`--force-md5` 对 `verify` / `plan` / `download` / `apply` 生效，`--cache-root` / `--from-version` / `--packs` 用于 `predownload` / `apply` / `update`。

**大版本自动适配**：`update` / `predownload` / `apply` 每次都重新读取官方 `index.json`，目标版本取自 `predownload.resourcePacks[*].version`、差分起点取自 `patchConfig[].version` 与本地登记，代码里不写死任何版本号。

### 常用示例

```powershell
# 查看两服官方档位、版本、体积、本地安装情况
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources status --region cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources status --region global

# 逐档校验资源完整性
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources verify --region cn
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources verify --region cn --force-md5

# 只生成计划
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources plan --region cn --tier hd

# 演练下载（只打印，不写文件）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier hd --dry-run

# 真正下载（先确认磁盘空间，并退出游戏与官方启动器）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier hd
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region cn --tier sd --force-md5

# 国际服实验性档位
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources download --region global --tier uhd --allow-untested

# 一键更新（推荐）：自动适配大版本，备齐分包并在正式开放后自动应用
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources update --region cn --tier uhd
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources update --region cn --tier uhd --dry-run

# 只预下载 common + 档位分包到游戏本体 launcherDownload
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources predownload --region cn --tier uhd --packs common,uhd

# 只应用增量更新（正式版本切换后才允许；--allow-unopened 仅演练）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources apply --region cn --tier uhd --dry-run --allow-unopened
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources apply --region cn --tier uhd
# 每成功应用一个分包就立即删除其 launcherDownload/<分包>/<版本> 下载缓存（应用一个、删除一个，含 staging 副本）；失败时停止并保留未完成分包缓存，重试只需应用剩余分包

# 删除档位资源：先演练查看会删哪些目录/文件与可释放空间，再执行（不可恢复）
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources delete --region cn --tier uhd --dry-run
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources delete --region cn --tier uhd
& 'E:\WuWa Switch\tools\WuWaCli.exe' resources delete --region global --tier sd
```

`resources status` 示例输出：

```
[国服] 官方资源通道
  启动器配置: E:\KuroGames Launcher\3.2.0.2\Assets\KRApp.conf
  index: https://prod-cn-alicdn-gamestarter.kurogame.com/launcher/game/.../official/index.json
  CDN: https://pcdownload-aliyun.aki-game.com/
  官方档位: HD, SD, UHD
  UHD: 官方 3.8.0 / 62.28 GiB；本地 3.8.0；已安装=True
  HD: 官方 3.8.0 / 42.64 GiB；本地 未登记；已安装=False
  SD: 官方 3.8.0 / 19.82 GiB；本地 未登记；已安装=True
```

`plan` / `download` 会先打印计划摘要：目标目录、清单项数、已符合 / 缺失 / 大小不符 / MD5 不符、待下载项数与总体积，以及前 12 项明细。下载结束输出 `成功 / 跳过 / 失败` 与总字节数。

**断点续做**：失败或中途中断不需要重下，再次执行同一档位会跳过已符合官方校验的文件，只补缺失项。下载内部使用 `.temp` 临时文件、HTTP Range 续传、MD5 复核后原子替换，最多重试 3 次。

**安全边界**：只写游戏目录内清单指定的路径（`Client/Content/<档位>/` 与官方版本化的 `Client/Saved/Resources/<版本>/`），不改动官方启动器二进制、不绕过强制更新或反作弊。若出现版本错配，仍可用官方启动器修复。

> 完整性校验与启动保护：界面在启动时、每 5 分钟、下载完成后都会按同一套清单逐档复核；**未通过校验的档位不能选为启动档位，也不能启动游戏**。命令行可用 `resources verify` 手动复核。

---

## 抽卡档案：`gacha`

| 子命令 | 作用 |
| --- | --- |
| `status` | 列出档案文件与每个账号的抽数、五星/四星、出率、时间范围、上次同步状态、各卡池分布 |
| `scan` | 从本机游戏日志提取抽卡链接并同步最新记录 |
| `sync-link <url>` | 用指定链接同步 |
| `import <json>` | 从本地 JSON 文件导入记录，输出读取条数 / 新增条数与详情 |
| `export <uid\|all> <path>` | 导出指定 UID 或全部账号到文件 |
| `webdav config-show` | 显示 WebDAV 配置（密码只显示是否已保存） |
| `webdav config-set --url <url> --dir <目录> --user <账号> --pass <应用密码> [--auto on\|off]` | 保存配置，密码加密存储 |
| `webdav test` | 测试连接与目录可读写 |
| `webdav sync` | 与远端合并去重后双向同步 |
| `webdav restore` | 从远端恢复（合并到本地，保留现有记录） |

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha status
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha scan
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha export all 'D:\Backups\wuwa-gacha-all.json'
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha export YOUR_UID 'D:\Backups\wuwa-gacha-one.json'
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha import 'D:\Backups\wuwa-gacha-all.json'

& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha webdav config-set --url https://dav.jianguoyun.com/dav/ --user you@example.com --pass YOUR_APP_PASSWORD
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha webdav test
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha webdav sync
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha webdav restore
& 'E:\WuWa Switch\tools\WuWaCli.exe' gacha webdav config-show
```

- 档案默认位于 `<安装目录>\gacha`，可用环境变量 `WUWA_GACHA_ROOT` 覆盖。
- `sync-link <url>` 的 URL 会留在 shell 历史里，日常更建议用界面的「粘贴链接同步」。
- WebDAV 配置保存在 `<安装目录>\gacha\webdav-settings.json`，密码经 DPAPI 加密；`config-set` 的 `--pass` 会留在 shell 历史里，介意的话请用界面的「云同步 WebDAV」面板输入。

---

## 实时账号：`account`

读取官方启动器账号会话，默认发起实时查询；令牌只保留在内存，不会输出。

```powershell
& 'E:\WuWa Switch\tools\WuWaCli.exe' account
& 'E:\WuWa Switch\tools\WuWaCli.exe' account --index 1   # 第二个已保存账号会话
& 'E:\WuWa Switch\tools\WuWaCli.exe' account --cached     # 只看缓存快照，不联网
```

| 参数 | 说明 |
| --- | --- |
| `--cached` | 使用官方启动器最近一次缓存快照，不发起实时查询 |
| `--index N` | 选择第 N 个会话（从 0 开始），越界时回退到 0 |

输出包含昵称、特征码、联觉等级、索拉等级、结晶波片（含回满时间）、结晶波频、活跃度、先遣电台等级与本周经验、角色数、活跃天数、周本次数。

前置条件：先启动并登录官方启动器，等首页账号卡片加载完成；否则提示「未找到官方启动器账号会话或缓存」。实时查询失败时会自动回退显示缓存快照。

---

## 退出码

| 码 | 含义 |
| --- | --- |
| `0` | 成功 |
| `1` | 未预期异常（详细堆栈输出到标准错误） |
| `2` | 操作被阻止（切换类异常）、无账号会话、或实时查询失败且无缓存快照 |
| `3` | 下载存在失败项；或实时查询失败但已显示缓存快照 |
| `4` | `apply` 守卫：官方正式版本仍未切到预下载目标版本，拒绝应用 |
| `5` | `apply` / `delete` 检测到游戏 / 官方启动器 / 更新器仍在运行，拒绝执行 |
| `64` | 命令 / 子命令无法识别或参数不足，打印用法 |

在 PowerShell 里可用 `$LASTEXITCODE` 判断，便于写脚本。

---

## 使用注意

1. `switch`、`migrate`、`repair`、`restore`、`resources download`、`resources apply` 与 `resources delete` 执行前，**先完全退出游戏与官方启动器**；工具会做进程检查并阻止危险操作。
2. 下载前确认磁盘空间充足；档位总体积可达数十 GiB。
3. 官方通道不可达时 `resources` 会报错退出，界面则保留上一次校验结论，不会把已确认不完整的档位悄悄变成可用。
4. 命令行同款功能都有界面入口（主界面顶部「清理资源」打开档位删除窗口；右侧「预下载」图标打开预下载卡片；本地版本与官方不符时主按钮自动变为「更新到 X」执行增量更新），日常操作界面更方便；命令行适合脚本、`--force-md5` 深度复核和 `--dry-run` 演练。
5. 更新链路完全不依赖官方启动器进程：工具自带 `tools\hpatchz.exe` 独立副本，直接读 `KRApp.conf` → `index.json` → 官方清单完成差分应用；只有账号会话仍需官方启动器曾登录过（只读）。
