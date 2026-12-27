# Changelog

## v1.1.1 (2026-12-27)

- Clean up unused content and slim the package: dropped old C# build artifacts, old preview screenshots and unused background/gacha assets from git history, and pruned unused Qt modules and stdlib components from the bundled Python.
- Python dependency installation now uses the launcher's built-in PyPI mirror automatically (Aliyun by default, switchable in Launcher Settings → Pip Mirror); the bundled Python also gets a `pip.ini` so direct `pip` calls use the mirror too.

## v1.1.0 (2026-12-27)

- Rewrite WuWa Switch in Python (PySide6) and keep the same data layout under `E:\WuWa Switch` (`settings.json`, `state.json`, `logs\manager.log`).
- Migrate dual-server switching, first-time migration, link repair, restore, direct game launch, official launcher start/stop and close-game actions.
- Package and publish with PyAppify; the client checks the Gitee repository tags and updates automatically, and can switch to older versions from the launcher.
