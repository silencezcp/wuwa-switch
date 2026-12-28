import importlib.util
import pathlib

import pytest

ROOT = pathlib.Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("patch_launcher", ROOT / "tools" / "patch_launcher.py")
patch_launcher = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(patch_launcher)


def _fake_launcher(tmp_path: pathlib.Path) -> pathlib.Path:
    data = bytearray(64)
    data[16:32] = bytes.fromhex("488d742460ba0a0000004889f14531c0")
    path = tmp_path / "launcher.exe"
    path.write_bytes(bytes(data))
    return path


def test_patch_launcher_sets_delay_and_is_idempotent(tmp_path):
    path = _fake_launcher(tmp_path)
    assert patch_launcher.patch_launcher(str(path), 1) is True
    assert path.read_bytes()[22:26] == (1).to_bytes(4, "little")
    assert patch_launcher.patch_launcher(str(path), 1) is False


def test_patch_launcher_rejects_unknown_binary(tmp_path):
    path = tmp_path / "unknown.exe"
    path.write_bytes(b"\x00" * 64)
    with pytest.raises(RuntimeError):
        patch_launcher.patch_launcher(str(path), 1)
