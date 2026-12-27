# Changelog

## v1.1.0 (2026-12-27)

- Rewrite WuWa Switch in Python (PySide6) and keep the same data layout under `E:\WuWa Switch` (`settings.json`, `state.json`, `logs\manager.log`).
- Migrate dual-server switching, first-time migration, link repair, restore, direct game launch, official launcher start/stop and close-game actions.
- Package and publish with PyAppify; the client checks the Gitee repository tags and updates automatically, and can switch to older versions from the launcher.
