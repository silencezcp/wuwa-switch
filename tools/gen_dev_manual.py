"""从源码 AST 生成《开发手册.md》中的完整函数参考。

用法：`.venv/Scripts/python.exe tools/gen_dev_manual.py`
每次修改代码后可重新运行，更新函数签名、行号与自动归纳的用途说明。
"""
from __future__ import annotations

import ast
import datetime as dt
import html
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "开发手册.md"

MODULE_ORDER = [
    "main.py",
    "wuwa_switch/__init__.py",
    "wuwa_switch/region.py",
    "wuwa_switch/native.py",
    "wuwa_switch/process.py",
    "wuwa_switch/settings.py",
    "wuwa_switch/core.py",
    "wuwa_switch/account.py",
    "wuwa_switch/background.py",
    "wuwa_switch/gacha_data.py",
    "wuwa_switch/gacha_icons.py",
    "wuwa_switch/gameupdate.py",
    "wuwa_switch/predownload.py",
    "wuwa_switch/incremental_apply.py",
    "wuwa_switch/integrity.py",
    "wuwa_switch/tier_cleanup.py",
    "wuwa_switch/tier_download.py",
    "wuwa_switch/redeem.py",
    "wuwa_switch/webdav.py",
    "wuwa_switch/toolbox.py",
    "wuwa_switch/cli.py",
    "wuwa_switch/ui/__init__.py",
    "wuwa_switch/ui/app.py",
    "wuwa_switch/ui/painter.py",
    "wuwa_switch/ui/theme.py",
    "wuwa_switch/ui/windowing.py",
    "wuwa_switch/ui/message_dialog.py",
    "wuwa_switch/ui/main_window.py",
    "wuwa_switch/ui/gacha_dialog.py",
    "wuwa_switch/ui/cleanup_dialog.py",
    "wuwa_switch/ui/predownload_dialog.py",
    "wuwa_switch/ui/gameupdate_dialog.py",
    "wuwa_switch/ui/settings_dialog.py",
    "wuwa_switch/ui/toolbox_dialog.py",
    "wuwa_switch/ui/webdav_dialog.py",
    "tools/bump_version.py",
    "tools/make_bg.py",
    "tools/make_gacha_icons.py",
    "tools/make_icon.py",
    "tools/make_setup_exe.py",
    "tools/patch_launcher.py",
    "tools/publish_release.py",
    "tools/slim_package.py",
    "tools/gen_dev_manual.py",
]

MODULE_INTROS = {
    "main.py": "统一入口：解析命令行参数，支持 `--selftest` 环境自检、`--ui-preview` 截图调试、CLI 子命令与默认 GUI 启动。",
    "wuwa_switch/__init__.py": "包元数据：从仓库根 `VERSION` 读取并暴露 `__version__`。",
    "wuwa_switch/region.py": "区服枚举与命名转换：`Region.CHINA` / `Region.GLOBAL`、命令行键名（cn/global）、中英文显示名。",
    "wuwa_switch/native.py": "Windows 原生能力封装：目录联接（junction）创建/识别/解析、路径比较、文件版本读取、跨进程互斥锁与执行路径解析。",
    "wuwa_switch/process.py": "进程相关工具：枚举进程、查找游戏/启动器相关进程、结束主窗口与进程树、以 ShellExecute 方式分离启动外部程序。",
    "wuwa_switch/settings.py": "设置模型与读写：用户数据 JSON 统一路径与旧版自动迁移（`data_file`）、`settings.json` 持久化、路径解析、资源档位扫描（UHD/HD/SD 识别）、设置应用与自动探测客户端目录。",
    "wuwa_switch/core.py": "核心管理逻辑：`ManagerOptions` 路径选项、`Manager.inspect()` 状态快照、切换当前区服符号链接、首次整理/迁移、目录修复/还原、直接启动游戏与官方启动器、结束游戏/启动器进程、日志写入与滚动。",
    "wuwa_switch/account.py": "官方启动器实时账号状态：解析 Chromium LevelDB/缓存/日志获取登录态与账号数据（昵称、等级、结晶波片、结晶单质、活跃度、先约电台等），含本地缓存与过期刷新。",
    "wuwa_switch/background.py": "主界面官方动态背景：官方背景配置解析、视频下载、WWBG 帧包编解码、缓存状态判定、使用 Media Foundation 将视频转为帧包、运行时动画加载与逐帧绘制。",
    "wuwa_switch/gacha_data.py": "抽卡档案数据层：记录/账号/档案模型与原子化存储、统计洞察（出金、垫抽、UP/歪、欧皇评级）、官方抽卡接口同步与链接失效判断、游戏日志解密与链接扫描、链接有效期预估、导入导出与格式兼容。",
    "wuwa_switch/gacha_icons.py": "抽卡角色/武器图标读取：解码内嵌 `assets/gacha/gacha-icons.bin` 并按名称/类型提供 `QPixmap`。",
    "wuwa_switch/gameupdate.py": "官方版本与更新检查：解析官方渠道 index/分包清单、KRAPP 解码、本地版本与官方预下载目录判定、组装 `UpdateInfo`。",
    "wuwa_switch/predownload.py": "官方预下载资源通道：完整索引解析、分包/补丁清单、下载与安装计划（校验路径白名单）、多线程下载器（断点续传、并发、限速、暂停/继续）与完成标记。",
    "wuwa_switch/incremental_apply.py": "预下载缓存增量应用：将已下载的分包/补丁应用到游戏目录（复用/复制/打补丁/删除旧文件）、状态登记、恢复缓存地址、清理已下载缓存。",
    "wuwa_switch/integrity.py": "官方资源完整性校验：按官方清单检查各档位文件 MD5、缓存校验报告、按目录/版本指纹判断结果是否过期、后台异步检查接口。",
    "wuwa_switch/tier_cleanup.py": "画质档位清理：扫描 UHD/HD/SD 资源、预估可释放空间与文件数、生成并执行安全删除计划（保护链接、共享数据与范围外路径）。",
    "wuwa_switch/tier_download.py": "档位补全下载适配：把主界面 UHD/HD/SD 档位按钮转成官方资源补全下载计划与执行入口。",
    "wuwa_switch/redeem.py": "兑换码模块：解析官方页面兑换码列表、拉取最新数据、本地缓存与过期/可见性过滤。",
    "wuwa_switch/webdav.py": "WebDAV 抽卡档案云同步：配置读写与密码加密（DPAPI + XOR 混淆）、连接测试、目录创建、manifest/账号记录上传下载、双向合并与恢复。",
    "wuwa_switch/toolbox.py": "工具箱后端：启动参数/DX11、下载并发与限速、暂停控制、游玩时长统计、库街区 App 网页登录与签到、数据中心（角色/深塔/海墟/全息/探索）、活动资讯、DLSS/XeSS 检测、深塔历史记录、深塔格式化文本等。",
    "wuwa_switch/cli.py": "命令行模式：status / inspect / switch / migrate / repair / restore / launch / launcher / kill-game / kill-launcher 等命令的分发与输出。",
    "wuwa_switch/ui/__init__.py": "UI 包子模块占位文件。",
    "wuwa_switch/ui/app.py": "GUI 入口：设置 AppUserModelID、创建 QApplication、加载字体/样式/图标/托盘、创建并显示 `MainWindow`，支持截图调试后退出。",
    "wuwa_switch/ui/painter.py": "自绘公共工具：设计尺寸常量、颜色/字体缓存、圆角路径/渐变/发光绘制、文本对齐与截断、容量/时长/倒计时格式化。",
    "wuwa_switch/ui/theme.py": "全局主题：QSS 样式表、资源路径解析、应用图标与标题。",
    "wuwa_switch/ui/windowing.py": "窗口定位辅助：将对话框对齐到父窗口附近并限制在可用屏幕内。",
    "wuwa_switch/ui/message_dialog.py": "统一弹窗：自绘错误/警告/信息/确认/文本输入对话框，供全局调用 `md.error/warning/confirm/ask_text`。",
    "wuwa_switch/ui/main_window.py": "主窗口（1280×760 自绘）：双服卡片与状态展示、占用空间/完整性/账号/背景动画、托盘与窗口隐藏、启动/切换/下载/清理/抽卡/设置/工具箱入口，以及定时刷新与后台任务调度。",
    "wuwa_switch/ui/gacha_dialog.py": "抽卡档案对话框（自绘）：账号标签与链接失效预估、抽卡总结/卡池分布/五星展示/出金记录、同步/导入/导出/WebDAV 操作与错误提示。",
    "wuwa_switch/ui/cleanup_dialog.py": "资源清理对话框（自绘）：选择区服与档位、扫描/预估释放空间、确认后后台删除并回调主窗口重算。",
    "wuwa_switch/ui/predownload_dialog.py": "预下载对话框（自绘）：后台下载进度、速度/ETA、暂停/继续、错误提示与完成回调。",
    "wuwa_switch/ui/gameupdate_dialog.py": "游戏更新对话框（自绘）：显示官方版本/预下载信息、下载进度、准备与应用更新、任务状态与关闭处理。",
    "wuwa_switch/ui/settings_dialog.py": "设置对话框（自绘）：编辑区服客户端/启动器目录、画质档位、浏览/自动探测与保存校验。",
    "wuwa_switch/ui/toolbox_dialog.py": "工具箱独立窗口（自绘+控件混合）：卡片式首页与 9 个详情页（启动/提醒、启动器增强、下载设置、游玩统计、实时账号、库街区签到、角色数据、深塔海墟、活动资讯）及通用下拉框/图表组件。",
    "wuwa_switch/ui/webdav_dialog.py": "WebDAV 云同步对话框（自绘）：服务器地址/账号/密码输入、连接测试、立即同步/从远端恢复与状态显示。",
    "tools/bump_version.py": "发布工具：读取 `VERSION` 并按补丁号 +0.0.1 递增（`--sync-only` 仅回写）。",
    "tools/make_bg.py": "开发工具：用 ffmpeg 从官方背景视频重新生成内置背景帧包 `assets/bg/official-bg.bin`。",
    "tools/make_gacha_icons.py": "开发工具：从官方接口/资源生成 `assets/gacha/gacha-icons.bin` 角色与武器图标包。",
    "tools/make_icon.py": "开发工具：生成应用图标资源。",
    "tools/make_setup_exe.py": "发布工具：将 `dist/WuWa-Switch.exe` 与 `dist/pyappify` 打包为自解压安装程序 `dist/WuWa-Switch-Setup.exe`。",
    "tools/patch_launcher.py": "打包工具：在 pyappify 启动器二进制中定位并修改自动启动延迟常量（默认 10 秒改为 1 秒），幂等、可重复执行。",
    "tools/publish_release.py": "发布工具：调用 Gitee API 创建/更新版本 Release 并上传 `WuWa-Switch-Setup.exe` 与便携包，从环境变量/注册表读取 `GITEE_TOKEN`。",
    "tools/slim_package.py": "打包工具：裁剪 pyappify 打包输出中的 PySide6 与标准库冗余文件，并写入 pip 镜像/启动器配置，保持最小运行时。",
    "tools/gen_dev_manual.py": "文档工具：通过 AST 扫描全部源码函数签名、类与测试清单，结合人工注释生成 `开发手册.md`。",
}

KEY_NOTES = {
    "main": "统一入口：解析命令行参数，支持 `--selftest` 打包环境自检、`--ui-preview` 界面截图预览、CLI 子命令与默认 GUI 启动。",
    "data_file": "返回 `<app_root>/data/userdata/<filename>`；首次访问时把旧版根目录同名 JSON 原子迁移到该目录，新文件已存在时不覆盖、也不删除旧文件，保证升级不丢数据。",
    "md5_file": "按分块读取文件并计算其 MD5 校验值。",
    "_commit_file": "校验临时文件后原子替换目标文件，避免下载中断留下半成品。",
    "_measure_dir": "递归统计目录占用字节数与文件数。",
    "apply_step_count": "返回增量应用计划需要执行的步骤总数。",
    "anything_to_remove": "判断清理计划中是否存在可移除的文件或目录。",
    "same_path": "比较两个路径是否指向同一文件/目录（Windows 下忽略大小写与分隔符差异）。",
    "_normalize_for_compare": "规范化路径字符串（大小写、分隔符与结尾斜杠），用于路径比较。",
    "join_url": "拼接基础地址与相对路径，返回完整的资源 URL。",
    "_is_alive": "检查指定 PID 的进程是否仍在运行。",
    "decode_oauth_code": "从官方回调地址中解析并解码 OAuth 授权码。",
    "BackgroundAnimation.from_file": "从动画帧包文件读取字节并构造 `BackgroundAnimation` 实例，失败返回 None。",
    "BackgroundAnimation.from_bytes": "从内存中的动画帧包字节构造 `BackgroundAnimation` 实例，失败返回 None。",
    "BackgroundAnimation._get_frame_locked": "在已持有缓存锁的前提下按索引读取/解码一帧图像并维护 LRU 缓存。",
    "AppSettings.to_options": "把 `AppSettings` 转换为 `ManagerOptions`，供管理器执行目录操作。",
    "apply_work_bytes": "统计增量应用计划中迁移与覆盖操作预计需要写入的总字节数。",
    "remember_url": "记录本次使用的背景地址并加入历史 URL 列表（最多保留 8 条）。",
    "MainWindow._select": "切换主界面当前选中的区服：显示对应本地缓存账号并触发版本检查。",
    "DownloadControl.wait_if_paused": "若下载任务处于暂停状态则阻塞等待，直到恢复、完成或取消。",
    "_kill_edge_profile": "结束网页登录所用的临时 Edge 浏览器配置进程。",
    "_CdpWebSocket.close": "关闭与浏览器调试端口的 CDP WebSocket 连接。",
    "Manager.inspect": "扫描双服目录、符号链接、进程、版本与启动器状态，返回主界面所需的完整状态快照；`include_sizes=True` 时递归遍历客户端目录统计各服占用字节数与文件数。",
    "Manager.switch_to": "在加锁且检查无运行中进程后，原子替换当前区服目录联接并校验目标，写入 `state.json`，返回最新状态。",
    "Manager.migrate": "首次整理：把旧目录/客户端目录迁移为双服快照布局，创建受管目录与联接，保留历史数据。",
    "Manager.repair_to": "修复当前联接与目录结构，必要时重建联接或恢复备份别名，返回最新状态。",
    "Manager.restore_legacy": "还原为旧版单目录布局：移除受管联接并把选中的快照恢复为独立客户端目录。",
    "Manager.launch_game_direct": "按区服与启动档位拼出 `-krqlv=<tier>`（及工具箱自定义/DX11 参数）直接启动游戏主程序。",
    "Manager.launch_official": "切换当前区服后启动对应区服的官方启动器。",
    "Manager.terminate_game_processes": "结束游戏主进程及相关辅助进程，返回包含已停止进程与剩余主进程的 `KillResult`。",
    "Manager.terminate_launcher_processes": "结束官方启动器及相关进程，返回 `KillResult`。",
    "MainWindow._refresh": "后台刷新管理器状态；`include_sizes=True` 时重算占用空间；刷新进行中收到大小刷新请求会置 pending 并在完成后自动补跑。",
    "MainWindow._preserve_status_sizes": "不重新扫描大小的状态刷新会沿用上一次统计到各服的占用字节数与文件数，避免启动/下载完成后占用空间显示为 `--`。",
    "MainWindow._sync_anim_timer": "根据窗口可见/最小化状态启动或暂停动画与状态轮询定时器，降低后台占用，恢复显示时补一次刷新。",
    "MainWindow._start_tier_download": "为指定区服/档位生成补全下载计划并在后台执行（支持并发、限速、暂停），完成后刷新完整性并切换启动档位。",
    "MainWindow._on_primary": "主按钮动作：按当前状态启动游戏（必要时先切换到选中区服）；游戏运行中再次点击则结束游戏进程。",
    "GachaDialog._run_async": "以 `_Worker` 线程异步执行抽卡操作，并在主线程处理成功/失败状态、弹窗提示与自动云同步。",
    "sync_from_url": "按链接区服请求官方 13 个卡池接口，解析并合并记录到本机档案；链接失效抛 `GachaLinkExpired`，单池错误累加带区服与卡池名的警告。",
    "sync_latest_from_logs": "扫描国服/国际服游戏日志中的抽卡链接，每区取最新链接依次同步，失效时自动尝试另一区服，全部失败给出区分区服的错误。",
    "kuro_web_login": "打开库街区官方网页（Edge/Chrome 应用窗口），通过 CDP 拦截手机验证码登录请求并换取 App 登录态，结束清理临时浏览器配置。",
    "KujiequClient.request_access": "用当前账号的 token 调用库街区数据中心 `requestToken` 换取访问令牌；仅接受 App（android）登录态并区分失效/禁止访问错误。",
}

KEY_NOTES.update({
    "region_key": "把 `Region` 枚举转换为配置/状态文件使用的键名（`cn` / `global`）。",
    "ManagerLock.__enter__": "进入上下文：尝试获取跨进程互斥锁并返回锁对象。",
    "ManagerLock.__exit__": "退出上下文：释放互斥锁句柄。",
    "ManagerLock.release": "释放已持有的跨进程互斥锁，避免阻塞后续进程。",
    "_strip_exe": "去掉进程名末尾的 `.exe` 后缀并转小写，便于统一比较。",
    "snapshot_targets": "生成需要排查/结束的游戏与启动器目标进程名（含主进程与辅助进程）。",
    "_same_fold": "比较两个路径是否指向同一文件/目录（Windows 下忽略大小写与分隔符差异）。",
    "AppSettings.from_options": "根据 `ManagerOptions` 的当前路径选项构造 `AppSettings` 对象。",
    "AppSettingsStore.try_load": "尝试加载 `settings.json` 并转为 `AppSettings`；文件缺失或损坏时返回 None。",
    "SettingsPathResolver.canonical_client": "把客户端路径规范化（绝对路径、统一大小写/分隔符），用于比较与保存。",
    "SettingsPathResolver.canonical_launcher": "把启动器路径规范化为绝对路径，用于比较与保存。",
    "_in_set": "从给定进程名列表中筛出属于目标名称集合的项（忽略大小写）并排序返回。",
    "_stamp": "生成 `YYYYMMDD-HHMMSS-mmm` 格式的本地时间戳，用于备份/临时文件名。",
    "ManagerOptions.defaults": "读取本地设置并合并默认路径，返回当前生效的 `ManagerOptions`。",
    "ManagerOptions.with_saved_settings": "返回应用了 `settings.json` 中已保存路径设置的新 `ManagerOptions`。",
    "ManagerOptions.launcher_exe": "返回指定区服官方启动器可执行文件路径（`launcher.exe`）。",
    "ManagerOptions.legacy_game_dir": "返回指定区服旧版/传统单目录布局下的游戏客户端路径。",
    "ManagerStatus.for_region": "从状态列表中取出指定区服对应的 `RegionSnapshotInfo`；不存在时抛 `KeyError`。",
    "Manager._try_read_state_active": "尝试从 `state.json` 读取 `active` 字段并解析为区服；失败返回 None。",
    "Manager._replace_junction": "在已有目录联接处安全替换为指向新目标的联接（先建临时链接再替换），失败时清理暂存。",
    "Manager.log": "向 `logs/manager.log` 追加带时间戳的管理日志；超过 2MB 时滚动为 `.1`。",
    "Manager._lock_ctx": "返回跨进程互斥锁上下文管理器，确保切换/修复等操作同一时间只执行一个。",
    "Manager.repair": "修复入口：调用 `repair_to()` 检查并恢复活动联接与启动器别名，返回最新状态。",
    "_file_number": "解析 `MANIFEST-000123` 或 `.log` / `.ldb` 文件名中的文件编号，用于排序 LevelDB 文件。",
    "_snappy_decompress": "实现 Snappy 块解压（读取 varint 长度、字面量与回溯拷贝），失败抛异常。",
    "_post_json": "向官方接口发送表单 POST 请求并解析 JSON 响应，统一处理网络/HTTP 错误。",
    "_entry_from_snapshot": "把缓存快照中的账号数据转换为 `account-cache.json` 存储条目。",
    "_snapshot_from_entry": "把 `account-cache.json` 的存储条目还原为 `AccountSnapshot` 对象。",
    "AccountData.predicted_energy": "按当前时间与恢复时间预测结晶波片当前值（不超过上限）。",
    "_pack_header": "构造/校验 WWBG 背景帧包头（魔数、尺寸、帧数、帧率等）。",
    "_as_int": "把值安全转换为整数，转换失败时返回默认值。",
    "_http_text": "发送 HTTP(S) GET 请求并返回响应文本，设置超时与基础请求头。",
    "_project_root": "定位仓库/应用根目录（用于读取内置资源）。",
    "_mf_modules": "加载 Windows Media Foundation 相关 COM 接口与函数指针。",
    "_com_method": "从 COM 对象虚表中取出指定序号的接口方法指针。",
    "_com_release": "释放 COM 接口引用（调用 `Release`）并清空引用。",
    "_mf_check": "检查 Media Foundation 调用返回值 `HRESULT`，失败时抛异常。",
    "_capture_frame": "把解码出的视频帧转换为 RGB 图像字节，供 JPEG 编码使用。",
    "BackgroundAnimation.from_bytes": "从 WWBG 帧包字节流解析帧索引并构造背景动画对象。",
    "BackgroundAnimation._trim_locked": "在持锁状态下按 LRU 规则裁剪帧缓存，释放多余帧。",
    "BackgroundAnimation._worker_loop": "后台预取线程循环：按播放顺序提前解码后续帧并放入缓存。",
    "BackgroundAnimation._cover_source": "按 cover 方式计算源画幅到目标画幅的裁剪/缩放区域。",
    "BackgroundAnimation.dispose": "停止后台预取线程并释放帧缓存/资源。",
    "_name_key": "把角色/武器名称规范化为比较键（繁简映射、去空格与装饰符）。",
    "category_of": "根据卡池编号返回所属分类（角色活动/武器活动/常驻/其他）。",
    "region_from_uid": "按 UID 首位判断所属区服（首位 1 为 `cn`，其余为 `global`）。",
    "mask_uid": "把 UID 脱敏显示为 `***` 加后三位。",
    "fingerprint": "为一条抽卡记录生成稳定指纹（用于同步去重）。",
    "_validate": "校验抽卡记录字段合法性（卡池、资源 ID、星级、数量、名称、时间），失败抛 `GachaException`。",
    "store_default": "返回默认位置（应用根目录下 `gacha/`）的 `GachaStore` 实例。",
    "_post": "向官方抽卡记录查询接口发送 JSON POST 请求并返回响应文本。",
    "parse_link": "解析抽卡记录链接中的 `player_id/record_id/svr_id/resources_id/lang` 参数并返回 `GachaLink`。",
    "_looks_plain": "判断日志文件内容是否为未加密的明文日志。",
    "_record_from_dict": "把 JSON 字典转换为 `GachaRecord`；可指定卡池编号覆盖原记录。",
    "Insights.pad_for_category": "返回指定分类（角色/武器）当前垫抽与最近五星信息，供出金记录展示。",
    "local_bundle_version": "读取/解析本地客户端当前版本对应的分包登记信息。",
    "official_predownload_root": "返回官方预下载缓存目录路径（按区服与客户端目录推导）。",
    "OfficialIndex.__post_init__": "数据类初始化后校验/补充索引字段。",
    "http_bytes": "发送 HTTP(S) 请求（可带 Range 头）并返回字节内容，用于下载与清单读取。",
    "infer_patch_source": "根据分包/补丁信息与本地文件推断补丁源文件（本地缓存或远程地址）。",
    "normal_tier": "把档位值规范化并校验为 `uhd` / `hd` / `sd` 之一。",
    "applied_packs": "读取已应用分包登记集合，避免重复应用同一分包。",
    "record_applied_pack": "把已应用的分包编号写入登记文件，供后续增量判断。",
    "_recover_cached_urls": "当官方清单缺少下载地址时，从本地下载缓存/日志中恢复可用 URL。",
    "blocking_processes": "返回阻止更新/应用操作的游戏、启动器或更新器进程列表。",
    "_group_work_bytes": "统计一个补丁组内各文件的工作字节数，用于进度估算。",
    "_file_matches": "判断本地文件是否与期望的 MD5/大小一致。",
    "_link_or_copy": "把源文件硬链接/复制到目标路径（跨盘或失败时回退复制）。",
    "_try_patch_group": "尝试对差分补丁组执行打补丁并应用到目标目录，返回是否成功。",
    "ApplyPackPlan.migration_targets": "列出应用该计划时需要迁移/删除的旧文件路径。",
    "failed_report": "构造一份校验失败（或未完成）的 `TierReport`，携带概要说明。",
    "_utc_ticks": "把时间转换为 .NET UTC ticks（100ns 单位），用于与官方清单时间比较。",
    "_int": "把值安全解析为整数，失败返回默认值。",
    "flag_matches": "判断已保存的完整性校验标记是否仍匹配当前指纹。",
    "snapshot": "获取当前完整性校验状态快照（进行中/结果/错误）。",
    "_full": "补全相对路径为规范化绝对路径。",
    "_within": "判断目标路径是否位于允许的根目录范围内（防目录穿越）。",
    "plan_for": "为指定区服与档位生成资源清理计划（可删除文件/目录、释放空间统计）。",
    "_visible_map": "按当前筛选条件与显示规则构建兑换码可见性映射。",
    "CodeRow.applies_to": "判断兑换码是否适用于指定区服。",
    "CodeRow.visible": "判断兑换码当前是否应展示（未过期且在可见映射中）。",
    "_dpapi": "调用 Windows DPAPI 对 WebDAV 密码做加密/解密保护。",
    "_xor": "对字节做 XOR 混淆/还原（WebDAV 密码落盘前的附加混淆）。",
    "describe_http_error": "把 WebDAV 响应状态码转成可读的中文错误说明（认证失败、路径不存在、服务器错误等）。",
    "WebDavSettings.should_auto_sync": "判断本次新增记录是否达到自动云同步阈值（开关开启且新增数≥阈值）。",
    "WebDavSync._send": "向 WebDAV 服务器发送 HTTP 请求（自动创建远端目录、附带认证头）并返回响应。",
    "WebDavSync._ok": "判断 HTTP 状态码是否表示成功（2xx）。",
    "WebDavSync._native_export": "把本机账号记录转换为与抽卡模块兼容的原生导出结构。",
    "default_app_root": "返回工具箱数据根目录（`WUWA_SWITCH_HOME` 或默认安装目录）。",
    "_atomic_write_json": "以临时文件 + `os.replace` 原子写入 JSON 文件。",
    "_form": "把键值对编码为 `application/x-www-form-urlencoded` 表单字符串。",
    "_device_headers": "构造库街区 App 请求头（来源、设备码、版本、语言、token 等）。",
    "kuro_fetch_roles": "携带登录态调用库街区 `/gamer/role/list` 拉取鸣潮角色列表并校验返回码。",
    "kuro_refresh_account": "刷新单个库街区账号的角色列表并保存到 `kuro-accounts.json`。",
    "kuro_sign_account": "对指定库街区账号下的全部鸣潮角色执行每日签到并汇总成功/已签/失败条数。",
    "_cdp_json": "访问本地 Chrome DevTools HTTP 接口（如 `/json/list`）并解析返回 JSON。",
    "_paused_request_post_data": "从 CDP `Fetch.requestPaused` 事件中还原请求体（支持 `postData` 与 base64 `postDataEntries`）。",
    "_unwrap_json": "解析接口返回的 `data` 字段（可能是 JSON 字符串或对象），失败返回空结构。",
    "_remaining_ms": "把毫秒值安全转换为非负整数，用于赛季剩余时间计算。",
    "obfuscate": "对/解码库街区账号存储中的敏感字段（本地混淆）。",
    "ToolboxSettings.__post_init__": "校验并规范化工具箱设置字段（档位/档位行为/数值范围）。",
    "RateLimiter.consume": "按当前限速速率阻塞等待直到允许发送 `count` 字节（支持暂停控制）。",
    "DownloadControl.pause": "暂停下载：清空继续事件标志，下载线程会在下一块前等待。",
    "DownloadControl.resume": "继续下载：设置继续事件标志并唤醒等待中的下载线程。",
    "DownloadControl.toggle": "切换暂停/继续状态并返回切换后是否处于暂停。",
    "PlayTimeTracker.stats": "读取会话记录并汇总为今日/近 7 天/累计等游玩统计。",
    "KuroStore.add": "新增或更新库街区账号记录（按 token 哈希去重并保存到本机文件）。",
    "_CdpWebSocket._exact": "从 WebSocket 缓冲区精确读取指定字节数，连接关闭时抛异常。",
    "_CdpWebSocket._send_frame": "发送带客户端掩码的 WebSocket 文本/控制帧。",
    "_CdpWebSocket._recv_message": "读取完整 WebSocket 消息，自动回复 PING 并处理分片帧。",
    "_CdpWebSocket.call": "发送 CDP 命令并按消息 ID 等待响应（超时/错误转 `KuroException`）。",
    "_CdpWebSocket.evaluate": "在页面上下文中执行 JavaScript 表达式并返回结果值。",
    "KujiequClient._token_headers": "构造数据中心请求头（`token`、`source`、`did`、`devCode`、`B-At` 等）。",
    "KujiequClient._web_headers": "构造库街区网页请求头（来源 `h5`、设备码、token 等）。",
    "KujiequClient._post": "向库街区数据中心接口发送带访问令牌的 POST 请求并校验业务返回码。",
    "KujiequClient._data": "从数据中心接口响应中取出并解析 `data` 字段。",
    "KujiequClient.role_list": "获取当前角色的角色数据列表（等级、星级、属性、武器、共鸣链、突破）。",
    "KujiequClient.tower": "获取逆境深塔本期数据（难度、区域、层数星级与赛季结束时间）。",
    "KujiequClient.new_tower": "获取终焉矩阵本期数据（稳态/奇点分数、通过进度与队伍记录）。",
    "KujiequClient.slash": "获取再生海域（海墟）本期数据（难度、总分与各关评级）。",
    "KujiequClient.challenge_index": "获取全息战略各地区 BOSS 的最高通关难度。",
    "KujiequClient.explore_index": "获取地图探索度数据（地区/区域进度与探索物完成度）。",
    "_fmt_gib": "把字节数格式化为 GiB 文本。",
    "print_status": "命令行 `status` 输出：打印两服路径、版本、档位、占用与当前状态等信息。",
    "run_gui": "GUI 启动入口：创建 QApplication、加载字体/样式/图标，创建并显示主窗口后进入事件循环。",
    "_font": "按字号/粗体/字体族返回缓存的 `QFont`。",
    "_col": "把 RGB 元组转换为带透明度的 `QColor`。",
    "_mix": "按比例混合两个 RGB 颜色。",
    "_rect": "构造设计坐标下的 `QRectF`。",
    "_grad": "构造线性渐变（可指定角度与起止透明度）。",
    "_fill_round": "用颜色/画刷填充圆角矩形。",
    "_stroke_round": "绘制圆角矩形描边。",
    "_glow": "绘制径向柔光光斑，用于卡片/图标氛围光。",
    "_text": "按字体在指定坐标绘制文本（统一基线校正），可选透明度。",
    "_text_right": "在指定右边界左对齐绘制文本（自动计算宽度）。",
    "_text_center": "在矩形区域内水平垂直居中绘制文本。",
    "_spaced": "绘制带额外字距的文本（用于英文装饰标题）。",
    "_elide": "按最大宽度截断文本并追加省略号，保留末尾后缀。",
    "_format_size": "把字节数格式化显示为 `X.Y GB`，0 显示 `--`。",
    "_format_duration": "把毫秒时长格式化为中文可读文本（小时/分钟/秒）。",
    "_format_countdown": "把剩余毫秒格式化为倒计时文本。",
    "app_qss": "返回全局 Qt 样式表（深色半透明主题、控件圆角、滚动条与字体样式）。",
    "app_title": "返回应用窗口标题。",
    "resource_path": "解析资源文件在开发目录或打包目录下的实际路径。",
    "app_icon_path": "返回应用图标文件路径（存在时用于窗口/托盘图标）。",
    "_doc": "创建自绘消息弹窗的文档/布局数据（图标、标题、正文、按钮）。",
    "_button_width": "根据按钮文字测量统一按钮宽度。",
    "confirm": "显示确认对话框（确定/取消），返回用户是否确认。",
    "warning": "显示警告弹窗（带警告图标与确认按钮）。",
    "error": "显示错误弹窗（带错误图标与确认按钮）。",
    "info": "显示信息弹窗（带信息图标与确认按钮）。",
    "ask_text": "显示单行文本输入对话框，返回（文本, 是否确认）。",
    "MainWindow._drain_background_pending": "处理待应用的新背景动画：安全替换旧动画并释放资源。",
    "MainWindow._redeem_loaded": "兑换码异步加载完成回调：保存结果并刷新卡片显示。",
    "MainWindow._invalidate_integrity": "使完整性校验结果失效，可选同时删除已保存的校验标记。",
    "MainWindow._account_due": "判断指定区服实时账号数据是否超过刷新间隔（5 分钟节流）。",
    "MainWindow._quit_app": "真正退出应用：允许关闭主窗口、隐藏托盘并调用 `QApplication.quit()`。",
    "MainWindow._active_region": "返回当前活动的区服对象；状态未就绪或无法解析时返回 None。",
    "MainWindow._accent": "返回指定区服主题的主色与辅助色元组。",
    "MainWindow._card_rect": "计算指定区服卡片在设计坐标下的矩形区域。",
    "MainWindow._index": "把命中坐标/索引规范化为有效范围索引。",
    "MainWindow._redeem_rect": "计算兑换码胶囊按钮的矩形区域。",
    "MainWindow._tier_rects": "计算某区服 UHD/HD/SD 三个档位按钮的矩形区域列表。",
    "MainWindow._gacha_rect": "计算右上角抽卡档案按钮的矩形区域。",
    "MainWindow._settings_rect": "计算右上角设置按钮的矩形区域。",
    "MainWindow._toolbox_rect": "计算右上角工具箱按钮的矩形区域。",
    "MainWindow._pill_rect": "计算顶部状态胶囊/提示区域的矩形位置。",
    "MainWindow._tier_available": "判断指定区服的某画质档位是否可用/可点击。",
    "MainWindow._background_launcher": "定时探测并最小化官方启动器窗口，避免遮挡主界面。",
    "MainWindow._tick": "动画/定时器回调：推进动画时间、处理状态提示超时并触发重绘。",
    "MainWindow._flash": "在底部状态栏显示短暂提示（可标记错误色）并定时清除。",
    "MainWindow._integrity_state": "返回指定区服/档位的完整性校验显示状态与颜色。",
    "MainWindow._hit": "根据鼠标坐标返回命中的界面元素类型与索引（按钮、卡片、档位等）。",
    "MainWindow._confirm_tier_download": "确认对话框：提示缺失资源大小并询问是否开始档位补全下载。",
    "MainWindow._auto_sign_tick": "定时检查库街区自动签到条件，满足时后台签到并更新日志/提示。",
    "_tab_rects": "按账号数量计算顶部区服/UID 标签页的矩形区域（自适应宽度）。",
    "_gallery_chip_rects": "计算五星收获筛选按钮（全部/角色/武器）的矩形区域。",
    "_history_tab_rects": "计算出金记录筛选标签页的矩形区域。",
    "_action_rects": "计算底部操作按钮行的各按钮矩形区域。",
    "_text_width": "测量文本在指定字体下的像素宽度。",
    "GachaDialog._ordered_accounts": "按最近尝试/同步时间排序返回抽卡账号列表。",
    "GachaDialog._selected_account": "返回当前选中的抽卡账号；无则返回 None。",
    "GachaDialog._action_enabled": "判断当前是否可执行指定操作（忙碌/无选中账号时禁用）。",
    "GachaDialog._gallery_items": "按当前筛选返回待展示的五星角色/武器收获列表。",
    "GachaDialog._history_items": "按当前筛选返回按时间排序的五星出金记录。",
    "GachaDialog._maybe_auto_sync": "满足自动同步条件时弹窗确认并将新增记录同步到 WebDAV。",
    "GachaDialog._hit": "根据坐标返回命中的控件类型与索引（关闭/操作/筛选/标签/账号等）。",
    "GachaDialog.wheelEvent": "处理鼠标滚轮事件：翻页五星收获/出金记录列表。",
    "GachaDialog._tick": "动画/定时器回调：推进悬停过渡并触发重绘。",
    "_card_rect": "计算清理对话框卡片的矩形区域。",
    "_row_rect": "计算指定行/条目在设计坐标下的矩形区域。",
    "CleanupDialog.rescan": "重新扫描当前区服的可清理资源并刷新预估释放空间。",
    "CleanupDialog._plan": "返回当前选中的清理计划（区服/档位/释放空间）。",
    "CleanupDialog._removable": "判断指定条目/档位是否可清理。",
    "CleanupDialog._hit": "根据坐标返回命中的清理对话框控件。",
    "CleanupDialog._tick": "动画/定时器回调：推进过渡并触发重绘。",
    "PredownloadDialog._hit": "根据坐标返回命中的预下载窗口按钮（关闭/暂停/继续/主按钮）。",
    "PredownloadDialog._request_close": "请求关闭窗口：下载中先确认取消，再停止后台任务。",
    "PredownloadDialog._tick": "定时刷新下载速度、进度与重绘。",
    "_source_line": "生成更新窗口顶部来源/版本信息文本。",
    "GameUpdateDialog._hit": "根据坐标返回命中控件（关闭/主按钮等）。",
    "GameUpdateDialog._tick": "定时刷新更新进度与界面重绘。",
    "SettingsDialog._locked": "判断当前设置项是否因任务进行中而锁定。",
    "SettingsDialog.rescan": "重新扫描路径/档位信息并刷新界面。",
    "SettingsDialog._tick": "定时刷新设置窗口动画/状态。",
    "SettingsDialog._hit": "根据坐标返回命中的设置控件。",
    "SettingsDialog._browse": "打开文件夹选择对话框，选择客户端或启动器目录并回填。",
    "GlassComboBox._style_popup": "把下拉弹出层设置为无边框、透明背景的圆角样式。",
    "TowerReportPanel._muted": "创建弱化提示标签（次要说明文字）。",
    "TowerReportPanel._section": "创建深塔报告中的分区卡片（标题、徽章、副标题与内容容器）。",
    "TowerReportPanel._top_row": "创建带圆角与浅边框的报告行容器。",
    "TowerReportPanel._bar": "创建无文字样式化进度条并设置颜色/高度。",
    "TowerReportPanel._remaining": "把赛季结束毫秒时间格式化为剩余时间提示。",
    "ToolboxDialog._go_home": "返回工具箱卡片首页并恢复右上角关闭按钮。",
    "ToolboxDialog._card": "创建工具箱半透明圆角卡片及内部垂直布局。",
    "ToolboxDialog._section": "创建详情页的分区标题标签。",
    "ToolboxDialog._caption": "创建次要说明/状态文字标签。",
    "ToolboxDialog._run_task": "在线程中执行工具箱后台任务，期间禁用按钮并在失败时弹窗提示。",
    "ToolboxDialog._parent_method": "从主窗口获取指定方法（用于工具栏快捷入口调用主界面能力）。",
    "ToolboxDialog._invoke_parent": "调用主窗口对应方法执行启动/清理/校验等快捷操作。",
    "ToolboxDialog._fmt_duration": "把秒数格式化为中文时长文本（分钟/小时）。",
    "ToolboxDialog._selected_account": "返回库街区签到账号表中选中的账号。",
    "ToolboxDialog._web_login": "后台执行库街区官方网页验证码登录，保存登录态并更新账号表。",
    "ToolboxDialog._sign_all": "后台对全部库街区账号角色执行一键签到并写入日志。",
    "ToolboxDialog._selected_role": "返回角色数据页当前选中的（账号, 角色）。",
    "ToolboxDialog._maybe_notify_season": "深塔/海墟赛季临期时发送托盘提醒并按天去重保存。",
    "_field_rect": "计算 WebDAV 表单输入框矩形区域。",
    "_button_rect": "计算 WebDAV 表单按钮的矩形区域。",
    "WebDavForm._hit": "根据坐标返回命中的 WebDAV 表单控件。",
    "WebDavForm._current_settings": "从表单输入框收集并校验当前 WebDAV 设置。",
    "WebDavForm._action_done": "后台操作（测试/同步/恢复）完成回调：更新状态并刷新界面。",
    "WebDavForm._tick": "定时器回调：推进状态动画并触发重绘。",
    "post_json": "工具脚本：POST JSON 并解析响应（生成图标资源时拉取数据）。",
    "patch_launcher": "在启动器二进制中定位自动启动延迟指令并把秒数改为指定值（默认 1 秒），已修改则跳过。",
    "request": "调用 Gitee API（附带 access_token），支持 GET/POST/DELETE 并解析 JSON。",
    "multipart": "把表单字段与文件组装为 `multipart/form-data` 请求体与边界头。",
    "asset_paths": "返回需要上传的发布产物路径（Setup 与指定版本便携包）。",
    "_slim_pyside6": "按白名单删除 PySide6 非必需模块与翻译/头文件，只保留 Core/Gui/Widgets 与运行库。",
    "_slim_stdlib": "删除打包运行时中未使用的标准库模块与测试目录，减小包体。",
    "_write_configs": "写入启动器 pip 镜像与内置 Python 配置文件。",
    "slim": "执行整套包裁剪流程（PySide6、标准库、配置）并输出结果大小。",
    "run": "线程入口：执行绑定的函数并发出完成/失败信号。",
})

TOKEN_MAP = {
    "account": "账号", "accounts": "账号", "active": "当前", "action": "操作", "actions": "操作",
    "add": "添加", "alias": "别名", "all": "全部", "anim": "动画", "animation": "动画",
    "api": "接口", "app": "应用", "apply": "应用", "archive": "档案", "args": "参数",
    "arg": "参数", "asset": "资源", "assets": "资源", "auto": "自动", "backup": "备份",
    "bar": "进度条", "bg": "背景", "background": "背景", "badge": "徽章", "banner": "横幅",
    "bundle": "分包", "bundles": "分包", "btn": "按钮", "button": "按钮", "cache": "缓存",
    "cached": "缓存", "card": "卡片", "cards": "卡片", "channel": "渠道", "check": "检查",
    "clean": "清理", "cleanup": "清理", "client": "客户端", "clone": "复制", "close": "关闭",
    "code": "兑换码", "codes": "兑换码", "config": "配置", "content": "内容", "context": "上下文",
    "count": "数量", "countdown": "倒计时", "current": "当前", "data": "数据", "decide": "判定",
    "default": "默认", "defaults": "默认值", "dialog": "对话框", "dir": "目录", "dirs": "目录",
    "display": "显示", "download": "下载", "downloaded": "已下载", "elapsed": "已用时间",
    "emblem": "徽标", "entry": "条目", "enum": "枚举", "error": "错误", "est": "估算",
    "eta": "剩余时间", "event": "事件", "events": "事件", "exec": "执行", "exit": "退出",
    "export": "导出", "extract": "提取", "fetch": "拉取", "file": "文件", "files": "文件",
    "filter": "筛选", "flag": "标记", "flags": "标记", "fold": "折叠", "footer": "底部状态栏",
    "for": "按", "format": "格式", "frame": "帧", "frames": "帧", "from": "从", "fx": "动效",
    "gacha": "抽卡", "game": "游戏", "games": "游戏", "global": "国际服", "grid": "网格",
    "handle": "处理", "header": "顶部栏", "heat": "热力", "heatmap": "热力图", "height": "高度",
    "history": "历史", "home": "首页", "hot": "热门", "hover": "悬停", "icon": "图标",
    "icons": "图标", "id": "ID", "import": "导入", "in": "属于", "index": "索引", "info": "信息",
    "input": "输入", "install": "安装", "integrity": "完整性", "item": "项目", "items": "项目",
    "json": "JSON", "key": "键", "keys": "键", "known": "已知", "ladder": "梯度",
    "launch": "启动", "launcher": "启动器", "layer": "层", "legacy": "旧版", "leveldb": "LevelDB",
    "link": "链接", "links": "链接", "list": "列表", "load": "加载", "local": "本地",
    "lock": "互斥锁", "log": "日志", "logs": "日志", "manager": "管理器", "manifest": "清单",
    "media": "媒体", "message": "消息", "meta": "元信息", "metadata": "元数据", "method": "方法",
    "min": "最小化", "migrate": "迁移", "mode": "模式", "modules": "模块", "name": "名称",
    "names": "名称", "news": "资讯", "note": "说明", "number": "编号", "open": "打开",
    "optional": "可选", "option": "选项", "options": "选项", "output": "输出", "pack": "分包",
    "packs": "分包", "page": "页面", "pages": "页面", "panel": "面板", "param": "参数",
    "params": "参数", "parse": "解析", "path": "路径", "paths": "路径", "pending": "待处理",
    "pin": "置顶", "pill": "胶囊按钮", "plan": "计划", "plans": "计划", "play": "游玩",
    "playtime": "游玩时长", "poll": "轮询", "predownload": "预下载", "predicted": "预测",
    "preview": "预览", "primary": "主按钮", "process": "进程", "processes": "进程",
    "profile": "配置", "progress": "进度", "project": "项目", "protect": "保护",
    "pure": "纯净模式", "receipt": "回执", "record": "记录", "records": "记录",
    "redeem": "兑换码", "refresh": "刷新", "region": "区服", "regions": "区服",
    "release": "发布", "release_notes": "发布说明", "reload": "重新加载", "remove": "移除",
    "render": "渲染", "report": "报告", "reports": "报告", "request": "请求", "residue": "残留",
    "resolve": "解析", "restore": "恢复", "result": "结果", "role": "角色", "roles": "角色",
    "root": "根目录", "row": "行", "rows": "行", "run": "运行", "running": "运行中",
    "safe": "安全", "save": "保存", "saved": "已保存", "scan": "扫描", "scanner": "扫描器",
    "score": "评分", "section": "分区", "select": "选择", "selector": "选择器", "session": "会话",
    "set": "集合", "settings": "设置", "sign": "签到", "size": "占用空间", "sizes": "占用空间",
    "slot": "槽位", "snapshot": "快照", "sort": "排序", "source": "来源", "speed": "速度",
    "stamp": "时间戳", "start": "启动", "state": "状态", "stat": "指标", "stats": "统计",
    "status": "状态", "store": "存储", "strip": "条带", "style": "样式", "summary": "摘要",
    "sync": "同步", "tab": "标签页", "target": "目标", "targets": "目标", "text": "文本",
    "tier": "档位", "tiers": "档位", "time": "时间", "timer": "定时器", "title": "标题",
    "to": "到", "toast": "提示", "toolbox": "工具箱", "tooltip": "悬停提示", "tower": "深塔",
    "tray": "托盘", "try": "尝试", "update": "更新", "updates": "更新", "updater": "更新器",
    "upload": "上传", "url": "地址", "usable": "可用", "user": "用户", "version": "版本",
    "video": "视频", "web": "网页", "webdav": "WebDAV", "webview": "网页视图", "width": "宽度",
    "window": "窗口", "worker": "工作线程", "write": "写入", "ak": "AK", "cn": "国服",
    "china": "国服", "i18n": "多语言", "ui": "界面", "unconfigured": "未配置",
    "percent": "百分比", "pct": "百分比", "ctx": "上下文", "any": "任意", "with": "带",
    "by": "按", "of": "的", "on": "关于", "read": "读取", "try_read": "尝试读取",
    "menu": "菜单", "item": "条目", "bar_chart": "柱状图", "chart": "图表", "field": "字段",
    "rect": "矩形区域", "hit": "命中", "press": "按下", "move": "移动", "leave": "离开",
    "show": "显示", "hide": "隐藏", "drag": "拖动", "drop": "删除", "text": "文本",
    "dl": "下载", "dlg": "对话框", "btn": "按钮", "kv": "键值", "md5": "MD5", "sha": "SHA",
    "res": "资源", "src": "源", "dst": "目标", "tmp": "临时", "out": "输出", "err": "错误",
    "msg": "消息", "warn": "警告", "warnng": "警告", "log_dir": "日志目录",
    # 自动摘要常见词（避免中英文生硬拼接）
    "english": "英文", "chinese": "中文", "compare": "比较", "same": "相同", "alive": "存活",
    "closed": "已关闭", "close": "关闭", "harmless": "无害", "latest": "最新", "shared": "共享",
    "batch": "批次", "oauth": "OAuth", "doc": "文档", "docs": "文档", "can": "能否",
    "knows": "已记录", "remember": "记住", "fps": "帧率", "locked": "加锁", "standard": "标准",
    "pool": "卡池", "pools": "卡池", "response": "响应", "weapon": "武器", "weapons": "武器",
    "five": "五星", "star": "星", "owned": "已拥有", "characters": "角色", "done": "完成",
    "finished": "已完成", "total": "总", "bytes": "字节", "base": "基础", "small": "小",
    "task": "任务", "tasks": "任务", "work": "工作", "fail": "失败", "failed": "失败",
    "builtin": "内置", "geometry": "几何尺寸", "valid": "有效", "built": "已构建",
    "join": "联接", "managed": "受管", "commit": "提交", "diff": "差异", "step": "步骤",
    "steps": "步骤", "measure": "测量", "resource": "资源", "resources": "资源",
    "anything": "任意内容", "expires": "到期", "expiry": "到期", "utc": "UTC",
    "configured": "已配置", "edge": "Edge", "official": "官方", "limit": "上限",
    "paused": "已暂停", "token": "令牌", "tokens": "令牌", "windows": "Windows",
    "round": "圆角", "ok": "确定", "cancel": "取消", "value": "值", "activated": "已激活",
    "metric": "指标", "busy": "忙碌", "chip": "标签块", "pad": "内边距", "changed": "变更",
    "clients": "客户端", "and": "与", "new": "新", "dashboard": "面板", "table": "表格",
    "selected": "选中", "combo": "下拉框", "glyph": "字形", "md": "Markdown",
    "live": "实时", "newline": "换行", "offset": "偏移", "delta": "增量",
    "pct": "百分比", "ratio": "比例", "threshold": "阈值", "timeout": "超时",
    "retry": "重试", "queue": "队列", "worker": "工作线程", "signal": "信号",
    "slot": "槽位", "proxy": "代理", "cookie": "Cookie", "header": "请求头",
    "headers": "请求头", "payload": "载荷", "body": "正文", "chunk": "分块",
    "chunks": "分块", "range": "范围", "resume": "续传", "partial": "部分",
    "temp": "临时", "temporary": "临时", "archive": "归档", "extract": "解压",
    "detect": "检测", "upscaler": "超分", "upscalers": "超分", "season": "赛季",
    "abyss": "深塔海墟", "kuro": "库街区", "kujiequ": "库街区", "cdp": "CDP",
    "webview": "网页视图", "browser": "浏览器", "sms": "短信", "verify": "验证",
    "verification": "验证码", "qrcode": "二维码", "checkin": "签到", "signin": "签到",
    "playtime": "游玩时长", "whitelist": "白名单", "blacklist": "黑名单",
    "filename": "文件名", "filepath": "文件路径", "dirname": "目录名",
    "cd": "切换目录", "cwd": "工作目录", "argv": "命令行参数", "args": "参数",
    "blank": "空白", "empty": "空", "non": "非", "null": "空值", "none": "空值",
    "true": "真", "false": "假", "safe": "安全", "unsafe": "不安全",
    "fallback": "回退", "default": "默认", "override": "覆盖", "runtime": "运行时",
    "not": "非", "directory": "目录", "applied": "已应用", "if": "若",
    "tile": "卡片块", "websocket": "WebSocket", "socket": "Socket",
    "int": "整数", "float": "浮点数", "str": "字符串", "bool": "布尔值",
    "tag": "标签", "artwork": "立绘",
}

CLASS_MAP = {
    "ManagerOptions": "管理器选项", "ManagerStatus": "管理器状态", "RegionSnapshotInfo": "区服快照信息",
    "ActiveLinkBackup": "活动链接备份", "Manager": "管理器", "Region": "区服", "KillResult": "结束进程结果",
    "ResourceScanInfo": "资源扫描信息", "ResourceTierScanner": "资源档位扫描器", "AppSettings": "应用设置",
    "AppSettingsStore": "应用设置存储", "SettingsPathResolver": "设置路径解析器", "SettingsApplier": "设置应用器",
    "BattlePass": "先约电台", "AccountData": "账号数据", "AccountSnapshot": "账号快照", "LauncherSession": "启动器会话",
    "BackgroundFeedConfig": "背景配置", "BackgroundUpdateState": "背景更新状态", "BackgroundUpdateResult": "背景更新结果",
    "BackgroundAnimation": "背景动画", "GachaRecord": "抽卡记录", "GachaAccount": "抽卡账号", "GachaArchive": "抽卡档案",
    "GachaStore": "抽卡存储", "GachaLink": "抽卡链接", "SyncResult": "同步结果", "Insights": "统计洞察",
    "OfficialChannel": "官方渠道", "OfficialIndex": "官方索引", "UpdateInfo": "更新信息", "ResourcePlan": "资源计划",
    "DownloadResult": "下载结果", "TierReport": "档位报告", "RemovalPlan": "清理计划", "RemovalResult": "清理结果",
    "WebDavSettings": "WebDAV 设置", "WebDavSync": "WebDAV 同步", "WebDavResponse": "WebDAV 响应",
    "ToolboxSettings": "工具箱设置", "PlayTimeTracker": "游玩时长统计器", "PlayTimeStats": "游玩统计",
    "KuroStore": "库街区账号存储", "KujiequClient": "库街区数据中心客户端", "ToolboxDialog": "工具箱窗口",
    "TowerReportPanel": "深塔报告面板", "GlassComboBox": "玻璃风格下拉框", "FeatureCard": "功能卡片",
    "MainWindow": "主窗口", "GachaDialog": "抽卡档案对话框", "CleanupDialog": "清理对话框",
    "PredownloadDialog": "预下载对话框", "GameUpdateDialog": "游戏更新对话框", "SettingsDialog": "设置对话框",
    "WebDavForm": "WebDAV 对话框", "MessageDialog": "消息对话框", "Presentation": "界面展示状态",
    "RedeemEntry": "兑换码条目", "CodeRow": "兑换码记录", "GachaIcons": "抽卡图标集", "GlassComboBox": "下拉框",
}

EXACT_VERBS = {
    "main": "主入口：", "parse": "解析", "load": "加载", "save": "保存", "scan": "扫描",
    "apply": "应用", "repair": "修复", "clone": "复制", "decide": "判定", "refresh": "刷新",
    "prepare": "准备", "execute": "执行", "check": "检查", "fetch": "拉取", "format": "格式化",
    "render": "渲染", "draw": "绘制", "build": "构建", "create": "创建", "delete": "删除",
    "remove": "移除", "update": "更新", "sync": "同步", "run": "运行", "start": "启动",
    "stop": "停止", "close": "关闭", "open": "打开", "read": "读取", "write": "写入",
    "clear": "清空", "reset": "重置", "select": "选择", "copy": "复制", "merge": "合并",
    "sort": "排序", "compute": "计算", "analyze": "分析", "collect": "收集", "download": "下载",
    "upload": "上传", "protect": "加密保护", "unprotect": "解密还原", "launch": "启动",
    "terminate": "结束", "kill": "结束", "find": "查找", "resolve": "解析", "convert": "转换",
    "check": "检查", "normalize": "规范化", "encode": "编码", "decode": "解码", "encrypt": "加密",
    "decrypt": "解密", "release": "释放", "refresh": "刷新", "clone": "克隆", "emit": "发出",
    "fetch": "拉取", "flush": "刷新", "save": "保存", "test": "测试", "restore": "恢复",
    "backup": "备份", "export": "导出", "import": "导入", "install": "安装", "uninstall": "卸载",
    "create": "创建", "register": "登记", "unregister": "注销", "clean": "清理", "cleanup": "清理",
    "is": "判断是否", "has": "判断是否存在", "can": "判断能否", "get": "获取", "set": "设置",
    "list": "列出", "show": "显示", "hide": "隐藏", "enable": "启用", "disable": "禁用",
}

VERB_RULES = [
    ("_draw_", "绘制"), ("draw_", "绘制"), ("_render_", "渲染"), ("render_", "渲染"),
    ("_paint_", "绘制"), ("paint_", "绘制"), ("_build_", "构建"), ("build_", "构建"),
    ("_load_", "加载"), ("load_", "加载"), ("_save_", "保存"), ("save_", "保存"),
    ("_read_", "读取"), ("read_", "读取"), ("_write_", "写入"), ("write_", "写入"),
    ("_parse_", "解析"), ("parse_", "解析"), ("_format_", "格式化"), ("format_", "格式化"),
    ("_find_", "查找"), ("find_", "查找"), ("_scan_", "扫描"), ("scan_", "扫描"),
    ("_check_", "检查"), ("check_", "检查"), ("_validate_", "校验"), ("validate_", "校验"),
    ("_is_", "判断是否"), ("is_", "判断是否"), ("_has_", "判断是否存在"),
    ("has_", "判断是否存在"), ("_can_", "判断能否"), ("can_", "判断能否"),
    ("_refresh_", "刷新"), ("refresh_", "刷新"), ("_update_", "更新"), ("update_", "更新"),
    ("_sync_", "同步"), ("sync_", "同步"), ("_on_", "处理"), ("on_", "处理"),
    ("_handle_", "处理"), ("handle_", "处理"), ("_apply_", "应用"), ("apply_", "应用"),
    ("_reset_", "重置"), ("reset_", "重置"), ("_clear_", "清空"), ("clear_", "清空"),
    ("_select_", "选择"), ("select_", "选择"), ("_toggle_", "切换"), ("toggle_", "切换"),
    ("_start_", "启动"), ("start_", "启动"), ("_stop_", "停止"), ("stop_", "停止"),
    ("_kill_", "结束"), ("kill_", "结束"), ("_terminate_", "结束"), ("terminate_", "结束"),
    ("_launch_", "启动"), ("launch_", "启动"), ("_open_", "打开"), ("open_", "打开"),
    ("_close_", "关闭"), ("close_", "关闭"), ("_copy_", "复制"), ("copy_", "复制"),
    ("_verify_", "校验"), ("verify_", "校验"), ("_download_", "下载"), ("download_", "下载"),
    ("_install_", "安装"), ("install_", "安装"), ("_extract_", "提取"), ("extract_", "提取"),
    ("_collect_", "收集"), ("collect_", "收集"), ("_detect_", "检测"), ("detect_", "检测"),
    ("_resolve_", "解析"), ("resolve_", "解析"), ("_estimate_", "估算"), ("estimate_", "估算"),
    ("_compute_", "计算"), ("compute_", "计算"), ("_analyze_", "分析"), ("analyze_", "分析"),
    ("_count_", "统计"), ("count_", "统计"), ("_merge_", "合并"), ("merge_", "合并"),
    ("_append_", "追加"), ("append_", "追加"), ("_remove_", "移除"), ("remove_", "移除"),
    ("_delete_", "删除"), ("delete_", "删除"), ("_create_", "创建"), ("create_", "创建"),
    ("_ensure_", "确保"), ("ensure_", "确保"), ("_wait_", "等待"), ("wait_", "等待"),
    ("_poll_", "轮询"), ("poll_", "轮询"), ("_tick", "定时推进"), ("_run_", "执行"),
    ("run_", "执行"), ("_exec_", "执行"), ("exec_", "执行"), ("_emit_", "发出"), ("emit_", "发出"),
    ("_notify_", "通知"), ("notify_", "通知"), ("_flash", "显示状态提示"), ("flash_", "显示状态提示"),
    ("_show_", "显示"), ("show_", "显示"), ("_setup_", "初始化"), ("setup_", "初始化"),
    ("_init_", "初始化"), ("init_", "初始化"), ("_prepare_", "准备"), ("prepare_", "准备"),
    ("_clean_", "清理"), ("clean_", "清理"), ("_cleanup_", "清理"), ("cleanup_", "清理"),
    ("_restore_", "恢复"), ("restore_", "恢复"), ("_backup_", "备份"), ("backup_", "备份"),
    ("_export_", "导出"), ("export_", "导出"), ("_import_", "导入"), ("import_", "导入"),
    ("_fit_", "适配"), ("fit_", "适配"), ("_scale_", "缩放"), ("scale_", "缩放"),
    ("_mix_", "混合"), ("mix_", "混合"), ("_clamp_", "限制范围"), ("clamp_", "限制范围"),
    ("_atomic_", "原子化"), ("_normalize_", "规范化"), ("normalize_", "规范化"),
    ("_encode_", "编码"), ("encode_", "编码"), ("_decode_", "解码"), ("decode_", "解码"),
    ("_protect_", "加密保护"), ("protect_", "加密保护"), ("_unprotect_", "解密还原"),
    ("_sign_", "签到/签名"), ("_get_", "获取"), ("get_", "获取"), ("_set_", "设置"),
    ("set_", "设置"), ("_make_", "生成"), ("make_", "生成"), ("_to_", "转换为"),
    ("to_", "转换为"), ("_add_", "添加"), ("add_", "添加"), ("_fill_", "填充"),
    ("fill_", "填充"), ("_reload_", "重新加载"), ("reload_", "重新加载"),
    ("_save", "保存"), ("_open", "打开"), ("_close", "关闭"), ("_draw", "绘制"),
    ("_build", "构建"), ("_load", "加载"), ("_refresh", "刷新"),
]

SPECIAL = {
    "__init__": "初始化对象，保存参数并建立所需控件、状态或数据结构。",
    "__lt__": "按内部排序键比较两个表格项，支持表头点击排序。",
    "paintEvent": "处理 Qt 绘制事件，使用自绘代码渲染当前控件/窗口。",
    "mousePressEvent": "处理鼠标按下事件，按命中区域分发点击、拖动或选择操作。",
    "mouseReleaseEvent": "处理鼠标释放事件，完成点击动作或结束拖动。",
    "mouseMoveEvent": "处理鼠标移动事件，更新悬停状态、提示文字或拖动位置。",
    "leaveEvent": "处理鼠标离开事件，清除悬停状态与光标。",
    "keyPressEvent": "处理键盘按键事件，实现快捷键与键盘交互。",
    "showEvent": "处理窗口显示事件，恢复定时器并触发必要刷新。",
    "hideEvent": "处理窗口隐藏/最小化事件，暂停后台动画与轮询以节省资源。",
    "changeEvent": "处理窗口状态变化（如最小化/还原），同步动画与轮询状态。",
    "closeEvent": "处理关闭事件：拦截为隐藏到托盘、清理资源或真正退出。",
    "sizeHint": "返回列表项建议尺寸（用于统一设置下拉选项行高）。",
    "showPopup": "展开下拉列表前调整弹出层样式与宽度。",
    "set_data": "接收并保存新数据，触发界面更新或重绘。",
    "set_status": "更新卡片状态文字并刷新显示。",
    "has_report": "返回当前面板是否已展示有效报告。",
}


def _cjk(ch: str) -> bool:
    return "\u4e00" <= ch <= "\u9fff"


def _join(parts: list[str]) -> str:
    out = ""
    for part in parts:
        if not part:
            continue
        if out:
            a, b = out[-1], part[0]
            a_word = a.isascii() and a.isalnum()
            b_word = b.isascii() and b.isalnum()
            if (a_word and b_word) or (a_word and _cjk(b)) or (_cjk(a) and b_word):
                out += " "
        out += part
    return out


def _class_cn(name: str) -> str:
    if not name:
        return ""
    base = name.strip("_")
    if base in CLASS_MAP:
        return CLASS_MAP[base]
    parts = re.findall(r"[A-Z]+(?=[A-Z][a-z]|\d|$)|[A-Z]?[a-z]+|\d+", base)
    words = []
    for part in parts:
        low = part.lower()
        if low in TOKEN_MAP:
            words.append(TOKEN_MAP[low])
        else:
            words.append(part)
    text = _join(words)
    return text if text else base


def _translate(rest: str) -> str:
    tokens = [t for t in rest.strip("_").split("_") if t]
    trans: list[str] = []
    for tok in tokens:
        low = tok.lower()
        if low in TOKEN_MAP:
            trans.append(TOKEN_MAP[low])
        elif low.isdigit():
            trans.append(tok)
        elif low in ("exe", "dll", "com", "http", "https", "json", "url", "id", "ui", "api"):
            trans.append(low.upper() if low in ("http", "https", "json", "url", "id", "ui", "api") else low)
        else:
            trans.append(tok)
    return _join(trans)


def _combine(role: str, obj: str) -> str:
    if not obj:
        return role
    if not _cjk(obj[0]) and obj[0].isalnum():
        return role + " " + obj
    return role + obj


def _strings(node: ast.AST) -> list[str]:
    found: list[str] = []
    for sub in ast.walk(node):
        if isinstance(sub, ast.Constant) and isinstance(sub.value, str):
            s = sub.value.strip().replace("\n", " ")
            if len(s) >= 2 and any(_cjk(c) for c in s) and s not in found:
                if "{" in s and "}" in s and not any(_cjk(c) for c in s.replace("{}", "")):
                    continue
                found.append(s[:42])
        if len(found) >= 2:
            break
    return found


def _nested_names(node: ast.AST) -> list[str]:
    names: list[str] = []
    for sub in node.body:
        for child in ast.walk(sub):
            if isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef)) and child is not node:
                if child.name not in names:
                    names.append(child.name)
    return names[:6]


def _is_property(node: ast.AST) -> bool:
    for d in getattr(node, "decorator_list", []) or []:
        try:
            if ast.unparse(d) == "property":
                return True
        except Exception:
            pass
    return False


def _property_phrase(name: str, cls: str) -> str:
    base = name.strip("_")
    obj_cn = _class_cn(cls)
    if base.startswith(("is_", "has_", "can_", "was_")):
        head, _, tail = base.partition("_")
        label = _translate(tail) or obj_cn or base
        verb = {"is": "判断是否为", "has": "判断是否存在", "can": "判断能否", "was": "判断是否曾为"}[head]
        return "只读属性：{}{}。".format(verb, label)
    if base in ("done", "finished", "paused", "busy", "live", "valid", "configured", "closed", "activated"):
        return "只读属性：返回{}状态。".format(TOKEN_MAP.get(base, base))
    if base.endswith("_running"):
        prefix = base[:-len("_running")]
        label = _translate(prefix) or obj_cn
        if prefix == "any_process":
            return "只读属性：是否有任意受管进程正在运行。"
        return "只读属性：{}是否正在运行。".format(label)
    if base.endswith("_usable"):
        return "只读属性：{}是否可用。".format(_translate(base[:-len("_usable")]) or obj_cn)
    if base.endswith("_file"):
        return "只读属性：{}文件路径。".format(_translate(base[:-len("_file")]) or obj_cn)
    if base.endswith("_path") or base.endswith("_dir"):
        suffix = base.rsplit("_", 1)[0]
        return "只读属性：{}路径。".format(_translate(suffix) or obj_cn)
    if base.endswith("_link"):
        return "只读属性：{}路径。".format(_translate(base[:-len("_link")]) or obj_cn)
    if base.endswith("_count"):
        return "只读属性：{}数量。".format(_translate(base[:-len("_count")]) or obj_cn)
    phrase = _translate(base)
    return "只读属性：返回{}。".format(phrase or obj_cn or base)


def _synthesize(name: str, cls: str, doc: str, node: ast.AST) -> str:
    if cls and f"{cls}.{name}" in KEY_NOTES:
        return KEY_NOTES[f"{cls}.{name}"]
    if name in KEY_NOTES:
        return KEY_NOTES[name]
    if doc:
        first = " ".join(doc.strip().split())
        return first[:240]
    if _is_property(node):
        text = _property_phrase(name, cls)
    elif name in SPECIAL:
        text = SPECIAL[name]
    else:
        base = name.strip("_")
        low = base.lower()
        if low in SPECIAL:
            text = SPECIAL[low]
        else:
            role = ""
            rest = ""
            # 1) 前缀规则（带下划线）
            for prefix, verb in VERB_RULES:
                if base.startswith(prefix):
                    role = verb
                    rest = base[len(prefix):]
                    break
            # 2) 名称本身或首个下划线分段是动词
            if not role:
                first, sep, remainder = base.partition("_")
                if first.lower() in EXACT_VERBS:
                    role = EXACT_VERBS[first.lower()]
                    rest = remainder if sep else ""
                elif low in EXACT_VERBS:
                    role = EXACT_VERBS[low]
                    rest = ""
                elif low.startswith(("from_", "with_", "in_", "to_", "for_")):
                    role = EXACT_VERBS.get(low.split("_", 1)[0], "")
                    rest = base.split("_", 1)[1]
            if role:
                obj = _translate(rest)
                if name.startswith(("_on_", "on_")):
                    label = obj or "交互"
                    if not label.endswith(("按钮", "事件", "点击", "激活")):
                        label += "按钮"
                    text = "处理{}点击事件".format(label)
                elif role in ("判断是否", "判断是否存在", "判断能否"):
                    text = _combine(role, obj) if obj else role
                elif obj:
                    text = _combine(role, obj)
                    if role == "处理" and not obj.endswith(("操作", "逻辑", "事件")):
                        text += "相关操作"
                elif cls:
                    cls_cn = _class_cn(cls)
                    if role in ("解析", "加载", "保存", "应用", "克隆", "更新", "刷新", "重置", "清空", "扫描", "读取", "写入", "执行", "构建", "创建", "渲染", "释放"):
                        text = _combine(role, cls_cn)
                    else:
                        text = "{}：{}".format(cls_cn, role)
                else:
                    text = role
            else:
                obj = _translate(base)
                if base.endswith("_dir"):
                    text = "获取{}目录".format(_translate(base[:-4]) or _class_cn(cls))
                elif base.endswith("_path"):
                    text = "获取{}路径".format(_translate(base[:-5]) or _class_cn(cls))
                elif base.endswith("_file"):
                    text = "获取{}文件".format(_translate(base[:-5]) or _class_cn(cls))
                elif base.endswith("_url"):
                    text = "获取{}地址".format(_translate(base[:-4]) or _class_cn(cls))
                elif base.endswith("_name"):
                    text = "获取{}名称".format(_translate(base[:-5]) or _class_cn(cls))
                elif base.endswith("_id"):
                    text = "获取{} ID".format(_translate(base[:-3]) or _class_cn(cls))
                elif base.endswith("_count"):
                    text = "统计{}数量".format(_translate(base[:-6]) or _class_cn(cls))
                elif base.endswith("_size"):
                    text = "获取{}大小".format(_translate(base[:-5]) or _class_cn(cls))
                elif obj and _cjk(obj[0]):
                    text = "处理{}相关操作".format(obj)
                elif obj:
                    text = "处理 {} 相关操作".format(obj)
                else:
                    text = "执行 " + base
    extra: list[str] = []
    strings = _strings(node)
    if strings and name not in ("__init__",):
        extra.append("涉及文案/提示：“" + "”“".join(strings) + "”")
    nested = _nested_names(node)
    if nested:
        extra.append("内部回调：" + "、".join(nested))
    if extra:
        text += "（" + "；".join(extra) + "）。"
    elif not text.endswith("。"):
        text += "。"
    return text


def _signature(node: ast.FunctionDef | ast.AsyncFunctionDef) -> str:
    args = ast.unparse(node.args)
    deco = ""
    for d in node.decorator_list:
        try:
            dn = ast.unparse(d)
        except Exception:
            dn = ""
        if dn == "property":
            deco = "@property "
            break
    ret = (" -> " + ast.unparse(node.returns)) if node.returns else ""
    prefix = "async def " if isinstance(node, ast.AsyncFunctionDef) else "def "
    return "{}{}{}({}){}".format(deco, prefix, node.name, args, ret)


def _esc(text: str) -> str:
    text = " ".join(str(text).split())
    return text.replace("|", "&#124;")


def _func_rows(cls: str, methods: list[ast.FunctionDef | ast.AsyncFunctionDef],
               rel: str, sub_prefix: str = "") -> list[str]:
    rows = []
    for node in methods:
        if isinstance(node, ast.ClassDef):
            continue
        qual = (cls + "." if cls else "") + node.name
        sig = _signature(node)
        desc = _synthesize(node.name, cls, ast.get_docstring(node) or "", node)
        loc = f"{rel}:{node.lineno}"
        rows.append("| `{}` | `{}` | {} | {} |".format(
            _esc(qual), _esc(sig), loc, _esc(desc)))
    return rows


def module_section(rel: str, idx: int) -> str:
    path = ROOT / rel
    source = path.read_text(encoding="utf-8")
    tree = ast.parse(source)
    intro = MODULE_INTROS.get(rel, "（暂无模块说明）")
    out = [f"### {idx}. `{rel}`", "", intro, ""]
    classes = [n for n in tree.body if isinstance(n, ast.ClassDef)]
    funcs = [n for n in tree.body if isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef))]
    if classes:
        out.append("**主要类：**")
        out.append("")
        out.append("| 类 | 位置 | 说明 |")
        out.append("| --- | --- | --- |")
        for c in classes:
            bases = ", ".join(ast.unparse(b) for b in c.bases) if c.bases else ""
            doc = ast.get_docstring(c) or ""
            if doc:
                desc = " ".join(doc.split())[:160]
            else:
                desc = "类：" + _class_cn(c.name)
                if bases:
                    desc += "（基类：{}）".format(bases)
            if "dataclass" in bases and not doc:
                desc = "数据类：" + _class_cn(c.name)
            out.append("| `{}` | {}:{} | {} |".format(_esc(c.name), rel, c.lineno, _esc(desc)))
        out.append("")
    rows: list[str] = []
    if funcs:
        rows.extend(_func_rows("", funcs, rel))
    for c in classes:
        methods = [m for m in c.body if isinstance(m, (ast.FunctionDef, ast.AsyncFunctionDef))]
        if methods:
            rows.extend(_func_rows(c.name, methods, rel))
    if rows:
        out.append("**函数 / 方法：**")
        out.append("")
        out.append("| 名称 | 签名 | 位置 | 定义与用途 |")
        out.append("| --- | --- | --- | --- |")
        out.extend(rows)
        out.append("")
    else:
        out.append("本模块无函数定义。")
        out.append("")
    return "\n".join(out)


def tests_section() -> str:
    out = ["## 7. 测试清单", "", "测试位于 `tests/`，使用 `pytest` 运行；以下为各测试文件覆盖的测试函数（函数名即测试主题）。", ""]
    for path in sorted((ROOT / "tests").glob("test_*.py")):
        tree = ast.parse(path.read_text(encoding="utf-8"))
        names = [n.name for n in tree.body if isinstance(n, (ast.FunctionDef, ast.AsyncFunctionDef)) and n.name.startswith("test_")]
        if not names:
            continue
        out.append("### `{}`（{} 项）".format(path.name, len(names)))
        out.append("")
        out.extend("- `{}`".format(n) for n in names)
        out.append("")
    return "\n".join(out)


HEADER = """# WuWa Switch 开发手册

> 适用版本：**v{version}**（以仓库根 `VERSION` 为准）
> 生成时间：{stamp}
> 范围：`main.py`、`wuwa_switch/` 全部模块、`tools/` 全部脚本的**每个函数与方法**（含私有函数）；测试函数见第 8 节清单。
> 本手册第 7 节由 `tools/gen_dev_manual.py` 通过 AST 自动提取签名、行号与用途摘要；模块职责、架构、约定等章节为人工维护说明。

---

## 目录

1. [项目概览](#1-项目概览)
2. [目录结构](#2-目录结构)
3. [架构与关键流程](#3-架构与关键流程)
4. [本地数据与配置文件](#4-本地数据与配置文件)
5. [开发、测试与发布](#5-开发测试与发布)
6. [编码与界面约定](#6-编码与界面约定)
7. [模块与函数参考](#7-模块与函数参考)
8. [测试清单](#8-测试清单)

---

## 1. 项目概览

WuWa Switch（鸣潮 · 双服切换台）是一个 Windows 本地工具，用于管理《鸣潮》**国服 / 国际服**两个客户端目录：

- 通过受管目录 + 目录联接（junction）在两个客户端快照之间切换当前生效目录；
- 直接以 `-krqlv=<UHD|HD|SD>` 启动游戏主程序，或启动对应区服的官方启动器；
- 展示游戏版本、画质资源完整性、占用空间、实时账号状态、官方动态背景、兑换码等；
- 提供资源清理、档位补全下载、官方预下载与增量应用、抽卡档案、WebDAV 云同步；
- 内置独立「工具箱」窗口：启动器增强（DX11 / 自定义参数 / 窗口行为）、下载并发与限速、游玩统计、库街区网页验证码登录与签到、角色数据、深塔海墟数据、活动资讯、DLSS/XeSS 检测等。

| 项目 | 说明 |
| --- | --- |
| 语言 / 运行时 | Python 3.12.10（打包内置精简运行时） |
| UI | PySide6 6.12.1（大量界面使用 `QPainter` 按 1280×760 设计坐标自绘） |
| 依赖 | `PySide6`、`psutil`（见 `requirements.txt`） |
| 打包 | PyAppify（启动器 `WuWa-Switch.exe` + `pyappify.yml` + 应用目录） |
| 更新源 | Gitee 仓库标签 `v<版本>`（`https://gitee.com/silence95/WuWa-Switch.git`），GitHub 镜像 `https://github.com/silencezcp/wuwa-switch.git` |
| 默认安装目录 | `E:\\WuWa Switch`（可用环境变量 `WUWA_SWITCH_HOME` 覆盖应用数据根目录） |

---

## 2. 目录结构

```text
WuWa-Switch/
├─ main.py                    # 统一入口：GUI / CLI / --selftest / --ui-preview
├─ VERSION                    # 版本号（发布脚本与 pyappify 更新源均据此）
├─ pyappify.yml               # PyAppify 应用配置（入口、依赖、更新源）
├─ requirements.txt           # Python 依赖
├─ build.ps1                  # 测试→版本→提交/打标/推送→PyAppify 打包→精简→部署→发布
├─ wuwa_switch/
│  ├─ region.py / native.py / process.py      # 基础：区服、Win32、进程
│  ├─ settings.py / core.py                   # 设置/档位扫描、双服目录管理与启动
│  ├─ account.py / background.py              # 实时账号状态、官方动态背景
│  ├─ gacha_data.py / gacha_icons.py          # 抽卡档案数据与图标
│  ├─ gameupdate.py / predownload.py          # 官方版本检查、预下载下载器
│  ├─ incremental_apply.py / integrity.py     # 预下载增量应用、完整性校验
│  ├─ tier_cleanup.py / tier_download.py      # 档位清理、档位补全下载
│  ├─ redeem.py / webdav.py                   # 兑换码、WebDAV 云同步
│  ├─ toolbox.py                              # 工具箱后端（全部扩展功能）
│  ├─ cli.py                                  # 命令行子命令
│  └─ ui/                                     # 自绘界面与对话框（见模块章节）
├─ tools/                     # 打包、图标/背景生成、启动器补丁、发布脚本
├─ assets/                    # 图标、背景帧包、抽卡图标包
├─ tests/                     # pytest 自动化测试（约百项）
├─ 开发手册.md                # 本文件
├─ README.md                  # 使用说明
└─ CLI使用说明.md             # 命令行用法
```

---

## 3. 架构与关键流程

### 3.1 启动链路

```text
WuWa-Switch.exe（PyAppify 启动器，同目录需有 pyappify.yml）
  └─ 拉起打包内置 pythonw.exe 运行 data/apps/WuWa-Switch/working/main.py
       └─ main.main()
            ├─ --selftest → main.selftest()（验证 PySide6/psutil/目录扫描）
            ├─ 命令行子命令 → wuwa_switch.cli.main()
            └─ 默认 → wuwa_switch.ui.app.run_gui()
                 └─ 创建 QApplication / 加载样式与字体 / 创建 MainWindow(initial_sizes=True)
                      └─ QTimer(60ms) → MainWindow._refresh(include_sizes=True)
                           └─ Manager._inspect → 后台线程读取双服状态/进程/版本/大小
```

- PyAppify 启动器自动启动前等待被 `tools/patch_launcher.py` 由 10 秒改为 1 秒。
- 启动器配置 `data/apps/WuWa-Switch/app.json` 保存 `auto_start`、`update_method`、`current_profile` 等；`WuWa-Switch.exe` 必须与 `pyappify.yml` 同目录部署。

### 3.2 双服目录管理（`core.Manager`）

- `settings.json` 记录两服客户端目录与启动器目录；`ManagerOptions.defaults()` 读取设置并生成 `ManagerOptions`。
- 每个区服在应用数据目录（默认 `E:\\WuWa Switch`）下有受管快照目录；`active` 是一个指向当前区服的 junction。
- `Manager.inspect()` 是只读快照：进程状态、活动链接解析、区服可用性、游戏版本/画质档位、启动器版本；传入 `include_sizes=True` 时递归统计每个客户端目录 `game_bytes/game_files`。
- `Manager.switch_to()` 在互斥锁（`native.ManagerLock`）和「无游戏/启动器进程」检查下原子替换 junction，并写入 `state.json`。
- `migrate()` 首次整理为双服布局；`repair_to()` / `restore_legacy()` 修复或还原传统单目录。
- 启动：`launch_game_direct()` 读取 `ToolboxSettings` 生成参数（默认 `-krqlv=<tier>`，可加 `-dx11` 与自定义参数、可指定自定义启动 exe）；`launch_official()` 先切换区服再启动官方启动器。
- 关键约束：`main_window._preserve_status_sizes()` 保证非全量刷新（启动、下载完成、轮询等）时不会把已统计的 `game_bytes` 覆盖为 0，避免「占用空间」显示 `--`。

### 3.3 UI 与线程模型

- `ui/painter.py` 定义 1280×760 设计坐标、配色、字体缓存，以及 `_fill_round/_stroke_round/_glow/_text` 等自绘工具；主窗口、抽卡、清理、预下载、更新、设置、WebDAV、工具箱页面均大量使用自绘。
- `MainWindow` 使用 `QTimer`：
  - 33ms 动画/重绘定时（最小化或隐藏到托盘时由 `_sync_anim_timer()` 暂停）；
  - 2s 状态轮询 `_refresh(include_sizes=False)`；
  - 5s 游玩时长检测、60s 自动签到检查、350ms 启动器窗口最小化探测等。
- 后台任务约定：
  - 主窗口通过 `_run_bg(fn, done, fail)` 在守护线程执行阻塞操作，回调在主线程更新状态；
  - 对话框通过 `QThread` 子类 `_Worker`（`run/done/failed` 信号）或 `_Task`（工具箱）执行；
  - 耗时刷新使用 `_refreshing` 防止并发；刷新进行中请求「带占用空间刷新」会置 `_refresh_sizes_pending`，当前刷新结束后补跑。
- 全局弹窗只使用错误、警告与危险操作确认（`ui/message_dialog.py`）；成功提示走底部状态栏/日志。

### 3.4 资源下载、校验与清理

- `gameupdate.check()` 拉取官方渠道索引与分包信息，判断本地正式版本/预下载版本，生成 `UpdateInfo`。
- `predownload.build_plans()` 解析官方完整清单并生成预下载/安装计划（`ResourcePlan`/`DownloadItem`），只允许受管安全路径；`execute_plan()` 多线程下载，支持 Range 续传（`.temp` 前缀补算 MD5）、并发数、限速、暂停/继续、重试。
- `tier_download.plan_tier_download()` 复用预下载能力按档位补齐缺失文件。
- `incremental_apply.apply()` 把已下载的分包/补丁应用到游戏目录，处理复制/硬链接/打补丁、删除旧文件、登记分包与版本、清理下载缓存。
- `integrity.check_tier()` 按官方清单校验各档位文件 MD5（后台线程），结果按目录/版本指纹缓存到标记文件；`tier_cleanup.plan_for()/execute()` 删除 UHD/HD/SD 资源，保护共享数据与范围外路径。

### 3.5 抽卡档案

- `gacha_data.GachaStore` 读写 `gacha/gacha-data.json`（原子写入 + `backups/` 最近 15 份备份）。
- 同步入口 `sync_from_url()`：解析链接 → 逐个请求 13 个卡池 → 合并去重 → 保存；单池错误以「区服 · 卡池名」警告记录，链接失效抛 `GachaLinkExpired`（含区服与脱敏 UID）。
- `sync_latest_from_logs()`：解密并扫描国服/国际服游戏日志中的抽卡链接，每个区服取最新链接依次尝试；失败信息明确区分国服/国际服或两者均失效。
- 链接有效期预估：`extract_log_links()` 从日志 URL 前的时间戳解析链接生成时间，`link_expiry_state()` 按约 30 分钟估算「预计 HH:MM 失效 / 已失效」；旧档案回退用 `last_sync_at`。
- 统计 `compute_insights()`：每池独立垫抽、五星出金、UP/歪判定、欧皇评级、卡池分布等；`ui/gacha_dialog.py` 只负责展示与操作。
- 导入导出：支持本工具 `ARCHIVE_SCHEMA` / `BUNDLE_SCHEMA`、原生格式 `{uid, region, "1": [...]}`、WaveTools `{info: {uid}, list: [...]}`；`export_account()` 的单账号原生导出包含 `region` 元数据，导入时会识别并跳过该键。

### 3.6 工具箱

- `ToolboxSettings` 持久化到 `toolbox.json`：DX11、自定义启动参数、最小化行为、通知开关、下载并发/限速、库街区自动签到等。
- 游玩统计：`PlayTimeTracker` 每 5 秒检测游戏进程并写 `playtime.json`；`analyze_sessions()` 生成今日/7 天/累计、柱状图与 7×24 热力图数据。
- 库街区：`kuro_web_login()` 用 Edge/Chrome `--app` 打开官方网页，本地 CDP（`_CdpWebSocket`）拦截 `/user/sdkLogin` 短信验证码请求并换取 App（android）登录态；`KuroStore` 存 `kuro-accounts.json`（不存手机号/验证码/密码）。`KujiequClient` 访问数据中心（角色、深塔、海墟、全息、探索），`kuro_sign_account()` 签到。
- 活动资讯：`fetch_official_events()` 读取官方活动/资讯/公告；角色/武器图标复用 `gacha_icons.get_icons()`。
- 网络规范：所有接口请求带 Android/网页相应请求头与来源（`source`、`devCode`、`did`、`token`、`B-At` 等），并做风控/失效提示。

### 3.7 WebDAV 云同步

- `WebDavSettings` 存于 `gacha/webdav-settings.json`，密码用 DPAPI + XOR 混淆保护。
- `WebDavSync.sync()` 先拉取远端 manifest 与各 UID 记录，按 `merge()` 合并后上传；`restore()` 从远端拉回并合并本地；测试连接 `test()`。
- 抽卡新增记录达到设置阈值时可触发自动同步（`ui/gacha_dialog._maybe_auto_sync`，弹窗标题区分区服）。

---

## 4. 本地数据与配置文件

应用数据根目录为 `E:\\WuWa Switch`（或环境变量 `WUWA_SWITCH_HOME`）：

| 路径 | 用途 |
| --- | --- |
| `data/userdata/settings.json` | 区服客户端/启动器目录、画质档位等设置（`settings.AppSettingsStore`） |
| `data/userdata/state.json` | 当前活动区服键（cn/global），仅作信息记录，实际以磁盘联接校验为准 |
| `data/userdata/account-cache.json` | 实时账号状态缓存（`account.load_cached_snapshot/save_cached_snapshot`） |
| `data/userdata/redeem-codes.json` | 兑换码缓存（`redeem.load_cached/load_or_fetch`） |
| `data/userdata/kuro-accounts.json` | 库街区账号（登录态、角色列表、来源 android/h5） |
| `data/userdata/toolbox.json` | 工具箱设置（`ToolboxSettings`） |
| `data/userdata/playtime.json` | 游玩时长会话记录（`PlayTimeTracker`） |
| `data/userdata/tower-history.json` | 深塔/海墟往期赛季快照（`save_tower_history`） |
| `logs/manager.log` | 主程序管理日志（超过 2MB 自动滚动为 `manager.log.1`） |
| `gacha/gacha-data.json` | 抽卡档案（账号、记录、同步时间、链接生成时间、最近错误等） |
| `gacha/backups/` | 抽卡档案自动备份（最多保留 15 份） |
| `gacha/webdav-settings.json` | WebDAV 配置（密码加密/混淆保存） |
| `bg/` | 官方背景视频状态、缓存帧包 `current.bin` 等 |
| `data/apps/WuWa-Switch/` | PyAppify 应用目录（`working/` 为 Python 源码与运行时，`app.json` 为启动器配置） |

**旧版数据迁移**：v1.1.38 起用户数据 JSON 统一收拢到 `data/userdata/`。`settings.data_file()` 在首次读取时自动把旧版根目录同名 JSON 原子迁移（`os.replace`，跨卷回退为复制）到该目录；若新路径已存在则不覆盖、也不删除旧文件，确保从旧版升级及后续版本更新均不丢失数据。

写入约定：JSON 配置尽量采用临时文件 + `os.replace` 原子写入；损坏的抽卡档案不覆盖原件，提示从 `backups/` 恢复。

---

## 5. 开发、测试与发布

### 5.1 环境

- Python 3.12.10：`C:\\Users\\silence\\AppData\\Local\\Programs\\Python\\Python312`
- 仓库虚拟环境：`.venv/Scripts/python.exe`（已安装 `requirements.txt`、pytest 等开发依赖）
- 运行界面：`.venv/Scripts/python.exe main.py`
- 命令行：`.venv/Scripts/python.exe main.py status`（其他命令见 `CLI使用说明.md`）
- 自检：`.venv/Scripts/python.exe main.py --selftest`
- 测试：`.venv/Scripts/python.exe -m pytest -q`
- 截图调试：`.venv/Scripts/python.exe main.py --ui-preview shot.png`

### 5.2 发布流程（`build.ps1`）

1. 计算源码哈希（`wuwa_switch/**/*.py`、`main.py`、`requirements.txt`、`pyappify.yml`、`tools/slim_package.py`、`tools/patch_launcher.py`、关键 assets 等）；
2. 若源码变化且未指定 `-NoBump`：`tools/bump_version.py` 补丁号 +0.0.1；
3. 运行 `pytest -q`（`-SkipTests` 可跳过）；
4. 提交并打标签 `v<版本>`，推送到 Gitee；
5. `pyappify-builder -c setup -p release` 生成 `dist/pyappify`；
6. 复制启动器为 `WuWa-Switch.exe`、`rcedit` 写入图标、复制 `pyappify.yml`、执行 `tools/patch_launcher.py` 将自动启动延迟 10s→1s；
7. `tools/slim_package.py` 精简运行时（可能被 safe-delete 批量守卫拦截，此时手动用 Bash 运行并用内置 Python 跑 `main.py --selftest` 后继续）；
8. `tools/make_setup_exe.py` 生成 `dist/WuWa-Switch-Setup.exe`；用 Python `zipfile` 将 `dist/pyappify` 内容放到便携包根目录，生成 `dist/WuWa-Switch-<版本>-portable.zip`；
9. 部署到 `E:\\WuWa Switch`（复制启动器与 `pyappify.yml`，robocopy `data/`，保留 `app.json` 的 `auto_start/update_method/current_profile`）；
10. `tools/publish_release.py` 上传两个产物到 Gitee Release（配额 1GB，超限时清理最旧 Release 附件后再试）。

约定：每次代码修改提交后自动推送 Gitee（`.git/hooks/post-commit` 执行 `git push origin HEAD` + `publish_release.py --if-ready`）；Git 身份 `silence95 <2446522180@qq.com>`；`GITEE_TOKEN` 只存在用户环境变量/注册表，不写入仓库或日志；GitHub 推送需临时凭据并绕过系统代理（`env -u HTTP_PROXY ...`）。

---

## 6. 编码与界面约定

- **语言与提示**：界面与用户可见文案使用简体中文；异常信息描述原因与下一步操作。
- **弹窗**：只保留错误、警告与危险操作确认；成功/完成改用主窗口底部状态提示或日志。
- **UI 尺寸**：主窗口与工具箱窗口均为 1280×760 设计尺寸；主窗口卡片、对话框使用 `QPainter` 按固定设计坐标自绘；工具箱为半透明卡片式布局（首页卡片网格 + 详情页 + 左上返回，详情页隐藏右上关闭按钮）。
- **下拉框**：工具箱统一使用 `GlassComboBox`（大行高、深色圆角弹层、清晰悬停/选中态）。
- **颜色/绘制**：使用 `ui/painter.py` 的常量与辅助函数（`_font/_col/_rect/_grad/_fill_round/_stroke_round/_glow/_text` 等），避免散落硬编码；透明度与圆角保持统一。
- **性能**：后台动画/轮询在窗口最小化或隐藏到托盘时暂停；占用空间扫描只在首次、清理后、F5、设置变更或显式 `_refresh(True)` 时执行；点击卡片不再触发实时账号刷新，实时账号每区 5 分钟节流。
- **网络/下载**：下载文件先写 `.temp` 并支持 Range 续传与 MD5 校验；并发/限速由 `ToolboxSettings` 与 `RateLimiter`/`DownloadControl` 控制；库街区/官方接口失败提示需区分区服。
- **数据安全**：不保存抽卡链接/令牌/密码明文到抽卡档案；库街区 token 仅存本机 `kuro-accounts.json`；WebDAV 密码加密保存；删除/清理只允许受管目录内路径并校验链接/白名单。
- **导入导出**：单一账号原生导出 `{"uid", "region", "1": [...]}`；导入时必须跳过 `uid`/`region` 等元数据键，兼容旧版无 `region` 文件。

---

## 7. 模块与函数参考

以下按模块列出**全部函数与方法**（包括私有方法；`@property` 标注在签名中）。签名为源码定义，位置为 `文件:行号`；「定义与用途」优先使用源码 docstring，否则依据函数名、文案与内部回调自动归纳（关键函数有人工补充）。

"""


def build() -> str:
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip() if (ROOT / "VERSION").exists() else "未知"
    stamp = dt.datetime.now().strftime("%Y-%m-%d %H:%M")
    parts = [HEADER.replace("{version}", version).replace("{stamp}", stamp)]
    idx = 1
    for rel in MODULE_ORDER:
        if not (ROOT / rel).exists():
            continue
        parts.append(module_section(rel, idx))
        idx += 1
    parts.append(tests_section().replace("## 7. 测试清单", "## 8. 测试清单"))
    return "\n".join(parts).rstrip() + "\n"


if __name__ == "__main__":
    OUT.write_text(build(), encoding="utf-8", newline="")
    print("wrote", OUT)
