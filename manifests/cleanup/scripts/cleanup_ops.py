# -*- coding: utf-8 -*-
"""DesktopOps 系统清理脚本：WPS 旧版残留、桌面失效快捷方式、截图目录清理。

由 SystemCleanupService 通过内置 Python 运行时调用：
    python cleanup_ops.py <scan|execute> <wpsOldVersions|brokenDesktopShortcuts|screenshots>

输出最后一行固定为 JSON：{"ok": true, "bytes": 123, "message": "..."}
"""
import ctypes
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import urllib.parse
from ctypes import wintypes


def emit(ok, total_bytes, message):
    print(json.dumps({"ok": bool(ok), "bytes": int(total_bytes), "message": message}, ensure_ascii=False))


def fmt_bytes(size):
    value = float(size)
    for unit in ("B", "KB", "MB", "GB"):
        if value < 1024 or unit == "GB":
            return f"{int(value)} {unit}" if unit == "B" else f"{value:.2f} {unit}"
        value /= 1024
    return f"{value:.2f} GB"


def expand(path):
    return os.path.expandvars(os.path.expanduser(path))


def is_reparse_dir(path):
    try:
        if os.path.islink(path):
            return True
        isjunction = getattr(os.path, "isjunction", None)
        return bool(isjunction and isjunction(path))
    except OSError:
        return True


def file_size(path):
    try:
        return os.stat(path, follow_symlinks=False).st_size
    except OSError:
        return 0


def dir_size(path):
    total = 0
    if is_reparse_dir(path):
        return 0
    for root, dirs, files in os.walk(path, topdown=True, followlinks=False):
        dirs[:] = [name for name in dirs if not is_reparse_dir(os.path.join(root, name))]
        for name in files:
            total += file_size(os.path.join(root, name))
    return total


# ---------------- WPS 旧版残留 ----------------

def _parse_version(text):
    if not text:
        return None
    match = re.search(r"(\d+(?:\.\d+){1,3})", str(text))
    if not match:
        return None
    parts = [int(part) for part in match.group(1).split(".")]
    while len(parts) < 4:
        parts.append(0)
    return tuple(parts[:4])


def _current_wps_version():
    try:
        import winreg
    except ImportError:
        return None

    best = None
    for hive in (winreg.HKEY_LOCAL_MACHINE, winreg.HKEY_CURRENT_USER):
        for flag in (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY):
            try:
                with winreg.OpenKey(
                    hive,
                    r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    0,
                    winreg.KEY_READ | flag,
                ) as root:
                    index = 0
                    while True:
                        try:
                            name = winreg.EnumKey(root, index)
                        except OSError:
                            break
                        index += 1
                        try:
                            with winreg.OpenKey(root, name, 0, winreg.KEY_READ | flag) as item:
                                try:
                                    display_name = winreg.QueryValueEx(item, "DisplayName")[0]
                                except OSError:
                                    continue
                                lower = str(display_name).lower()
                                if "wps office" not in lower and "kingsoft office" not in lower:
                                    continue
                                try:
                                    version_text = winreg.QueryValueEx(item, "DisplayVersion")[0]
                                except OSError:
                                    version_text = ""
                                version = _parse_version(version_text) or _parse_version(display_name)
                                if version and (best is None or version > best):
                                    best = version
                        except OSError:
                            continue
            except OSError:
                continue
    return best


def _wps_roots():
    roots = []
    for env_name, tail in (
        ("LOCALAPPDATA", ("Kingsoft", "WPS Office")),
        ("ProgramFiles", ("Kingsoft", "WPS Office")),
        ("ProgramFiles(x86)", ("Kingsoft", "WPS Office")),
    ):
        base = os.environ.get(env_name)
        if base:
            path = os.path.join(base, *tail)
            if path not in roots:
                roots.append(path)
    return roots


def _wps_candidates():
    current = _current_wps_version()
    if current is None:
        return current, []
    candidates = []
    for root in _wps_roots():
        if not os.path.isdir(root):
            continue
        try:
            with os.scandir(root) as entries:
                for entry in entries:
                    if not entry.is_dir(follow_symlinks=False):
                        continue
                    if not re.fullmatch(r"\d+(?:\.\d+){1,3}", entry.name):
                        continue
                    version = _parse_version(entry.name)
                    if version is not None and version < current:
                        path = os.path.join(root, entry.name)
                        if not is_reparse_dir(path):
                            candidates.append(path)
        except OSError:
            continue
    return current, candidates


def run_wps_old_versions(mode):
    current, candidates = _wps_candidates()
    if current is None:
        emit(True, 0, "未检测到已安装的 WPS Office，跳过旧版残留清理。")
        return
    total = sum(dir_size(path) for path in candidates)
    current_text = ".".join(str(part) for part in current)
    if not candidates:
        emit(True, 0, f"未发现低于当前版本 {current_text} 的 WPS 旧版残留目录。")
        return
    if mode == "scan":
        emit(True, total, f"发现 {len(candidates)} 个低于当前版本 {current_text} 的 WPS 旧版残留目录，预计可释放 {fmt_bytes(total)}。")
        return
    removed = 0
    freed = 0
    failed = 0
    for path in candidates:
        before = dir_size(path)
        try:
            shutil.rmtree(path)
        except OSError:
            failed += 1
        after = dir_size(path) if os.path.isdir(path) else 0
        freed += max(0, before - after)
        if not os.path.isdir(path):
            removed += 1
    message = f"已清理 {removed} 个 WPS 旧版残留目录，释放 {fmt_bytes(freed)}"
    if failed:
        message += f"；{failed} 个目录被占用或删除失败已跳过"
    emit(failed == 0 or removed > 0, freed, message + "。")


# ---------------- 桌面失效快捷方式 ----------------

def _expand_reg_path(value):
    if not value:
        return value
    try:
        return expand(str(value))
    except Exception:
        return value


def _desktop_dirs():
    dirs = []

    def add(path):
        if path and os.path.isdir(path):
            norm = os.path.normcase(os.path.normpath(path))
            if norm not in seen:
                seen.add(norm)
                dirs.append(path)

    seen = set()
    try:
        import winreg

        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders") as key:
            try:
                add(_expand_reg_path(winreg.QueryValueEx(key, "Desktop")[0]))
            except OSError:
                pass
        try:
            with winreg.OpenKey(
                winreg.HKEY_LOCAL_MACHINE,
                r"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                0,
                winreg.KEY_READ | winreg.KEY_WOW64_64KEY,
            ) as key:
                for name in ("Common Desktop", "CommonDesktop"):
                    try:
                        add(_expand_reg_path(winreg.QueryValueEx(key, name)[0]))
                        break
                    except OSError:
                        continue
        except OSError:
            pass
    except OSError:
        pass
    add(os.path.join(os.environ.get("USERPROFILE", ""), "Desktop"))
    add(os.path.join(os.environ.get("PUBLIC", ""), "Desktop"))
    return dirs


def _is_fixed_drive(path):
    drive = os.path.splitdrive(path)[0]
    if len(drive) != 2 or drive[1] != ":":
        return False
    if drive[0].upper() < "C":
        return False
    try:
        return ctypes.windll.kernel32.GetDriveTypeW(drive + "\\") == 3
    except Exception:
        return False


def _target_missing(target):
    if not target:
        return False
    value = str(target).strip().strip('"')
    if not value or value.startswith("\\\\") or value.startswith("::"):
        return False
    lower = value.lower()
    if lower.startswith("shell:") or lower.startswith("explorer.exe") or lower.startswith("ms-"):
        return False
    if "%" in value:
        value = expand(value)
        if "%" in value:
            return False
    if not os.path.isabs(value):
        return False
    if not _is_fixed_drive(value):
        return False
    try:
        return not os.path.exists(os.path.normpath(value))
    except OSError:
        return False


def _read_lnk_target(path):
    try:
        with open(path, "rb") as handle:
            data = handle.read()
    except OSError:
        return None
    if len(data) < 0x4C or struct.unpack_from("<I", data, 0)[0] != 0x4C:
        return None
    flags = struct.unpack_from("<I", data, 0x14)[0]
    pos = 0x4C
    if flags & 0x01:
        if pos + 2 > len(data):
            return None
        idlist_size = struct.unpack_from("<H", data, pos)[0]
        pos += 2 + idlist_size
    if not (flags & 0x02) or pos + 4 > len(data):
        return None
    link_info_size = struct.unpack_from("<I", data, pos)[0]
    if link_info_size < 8 or pos + link_info_size > len(data):
        return None
    info = data[pos : pos + link_info_size]
    if len(info) < 0x1C:
        return None
    header_size = struct.unpack_from("<I", info, 4)[0]
    info_flags = struct.unpack_from("<I", info, 8)[0]
    if not (info_flags & 0x01):
        return None

    def decode_ansi(raw):
        if not raw:
            return ""
        for encoding in ("mbcs", "gbk", "utf-8"):
            try:
                return raw.decode(encoding)
            except Exception:
                continue
        return raw.decode("latin-1", errors="ignore")

    def cstr(offset):
        if offset <= 0 or offset >= len(info):
            return ""
        end = info.find(b"\x00", offset)
        if end < 0:
            end = len(info)
        return decode_ansi(info[offset:end])

    def wstr(offset):
        if offset <= 0 or offset + 2 > len(info):
            return ""
        end = offset
        while end + 1 < len(info):
            if info[end] == 0 and info[end + 1] == 0:
                break
            end += 2
        return info[offset:end].decode("utf-16le", errors="ignore")

    local_ansi = struct.unpack_from("<I", info, 16)[0]
    suffix_ansi = struct.unpack_from("<I", info, 24)[0]
    local_uni = struct.unpack_from("<I", info, 28)[0] if header_size >= 0x24 and len(info) >= 0x24 else 0
    suffix_uni = struct.unpack_from("<I", info, 32)[0] if header_size >= 0x24 and len(info) >= 0x24 else 0
    base = wstr(local_uni) if local_uni else cstr(local_ansi)
    suffix = wstr(suffix_uni) if suffix_uni else cstr(suffix_ansi)
    if not base:
        return None
    if suffix and suffix != "\\":
        if suffix.startswith("\\"):
            base = base.rstrip("\\") + suffix
        else:
            base = base.rstrip("\\") + "\\" + suffix
    return base


def _read_url_target(path):
    try:
        with open(path, "r", encoding="utf-8", errors="ignore") as handle:
            for line in handle:
                if line.strip().lower().startswith("url="):
                    url = line.split("=", 1)[1].strip()
                    parsed = urllib.parse.urlparse(url)
                    if parsed.scheme.lower() != "file":
                        return None
                    target = urllib.parse.unquote(parsed.path)
                    if re.match(r"^/[A-Za-z]:", target):
                        target = target[1:]
                    return target.replace("/", "\\")
    except OSError:
        return None
    return None


def _shortcut_broken(path):
    lower = path.lower()
    if lower.endswith(".url"):
        return _target_missing(_read_url_target(path))
    if lower.endswith(".lnk"):
        return _target_missing(_read_lnk_target(path))
    return False


LNK_TARGET_SCRIPT = (
    "[Console]::InputEncoding=[System.Text.UTF8Encoding]::new(); "
    "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new(); "
    "$paths = [Console]::In.ReadToEnd() | ConvertFrom-Json; "
    "$shell = New-Object -ComObject WScript.Shell; $out = @(); "
    "foreach ($p in $paths) { "
    "try { $s = $shell.CreateShortcut([string]$p); "
    "$out += [pscustomobject]@{ Path=[string]$p; Target=[string]$s.TargetPath } } "
    "catch { $out += [pscustomobject]@{ Path=[string]$p; Target='' } } }; "
    "ConvertTo-Json -InputObject $out -Compress"
)


def _resolve_lnk_targets(paths):
    if not paths:
        return {}
    try:
        completed = subprocess.run(
            [
                _powershell_exe(),
                "-NoProfile",
                "-NonInteractive",
                "-ExecutionPolicy",
                "Bypass",
                "-Command",
                LNK_TARGET_SCRIPT,
            ],
            input=json.dumps(paths, ensure_ascii=False).encode("utf-8"),
            capture_output=True,
            timeout=90,
            creationflags=0x08000000,
        )
        if completed.returncode != 0:
            return {}
        text = _decode_console(completed.stdout).strip()
        if not text:
            return {}
        data = json.loads(text)
        if isinstance(data, dict):
            data = [data]
        result = {}
        for item in data or []:
            if isinstance(item, dict) and item.get("Path"):
                result[str(item["Path"])] = str(item.get("Target") or "")
        return result
    except Exception:
        return {}


def _shortcut_candidates():
    broken = []
    for directory in _desktop_dirs():
        lnk_paths = []
        url_paths = []
        try:
            with os.scandir(directory) as entries:
                for entry in entries:
                    if not entry.is_file(follow_symlinks=False):
                        continue
                    lower = entry.name.lower()
                    path = os.path.join(directory, entry.name)
                    if lower.endswith(".lnk"):
                        lnk_paths.append(path)
                    elif lower.endswith(".url"):
                        url_paths.append(path)
        except OSError:
            continue

        for path in url_paths:
            try:
                if _shortcut_broken(path):
                    broken.append(path)
            except OSError:
                continue

        resolved = _resolve_lnk_targets(lnk_paths)
        resolved_lower = {key.lower(): value for key, value in resolved.items()}
        for path in lnk_paths:
            try:
                target = resolved.get(path)
                if target is None:
                    target = resolved_lower.get(path.lower())
                if not target:
                    target = _read_lnk_target(path)
                if _target_missing(target):
                    broken.append(path)
            except OSError:
                continue
    return broken


def run_broken_desktop_shortcuts(mode):
    candidates = _shortcut_candidates()
    total = sum(file_size(path) for path in candidates)
    if not candidates:
        emit(True, 0, "桌面没有发现失效的快捷方式。")
        return
    if mode == "scan":
        emit(True, total, f"发现 {len(candidates)} 个目标已不存在的桌面快捷方式。")
        return
    removed = 0
    freed = 0
    skipped = 0
    for path in candidates:
        size = file_size(path)
        try:
            os.remove(path)
            removed += 1
            freed += size
        except OSError:
            skipped += 1
    message = f"已删除 {removed} 个失效桌面快捷方式，释放 {fmt_bytes(freed)}"
    if skipped:
        message += f"；{skipped} 个被占用或无法删除已跳过"
    emit(skipped == 0 or removed > 0, freed, message + "。")


# ---------------- 截图目录清理（PrtScn / Win+Shift+S） ----------------

def _screenshots_dir():
    try:
        class GUID(ctypes.Structure):
            _fields_ = [
                ("Data1", wintypes.DWORD),
                ("Data2", wintypes.WORD),
                ("Data3", wintypes.WORD),
                ("Data4", ctypes.c_ubyte * 8),
            ]

        guid = GUID(
            0xB7BEDE81,
            0xDF94,
            0x4682,
            (ctypes.c_ubyte * 8)(0xA7, 0xD8, 0x57, 0xA5, 0x26, 0x20, 0xB8, 0x6F),
        )
        ptr = ctypes.c_wchar_p()
        function = ctypes.windll.shell32.SHGetKnownFolderPath
        function.argtypes = [ctypes.POINTER(GUID), wintypes.DWORD, wintypes.HANDLE, ctypes.POINTER(ctypes.c_wchar_p)]
        function.restype = ctypes.c_long
        if function(ctypes.byref(guid), 0, None, ctypes.byref(ptr)) == 0 and ptr.value:
            value = ptr.value
            try:
                ctypes.windll.ole32.CoTaskMemFree(ctypes.cast(ptr, ctypes.c_void_p))
            except Exception:
                pass
            return value
    except Exception:
        pass
    return os.path.join(os.environ.get("USERPROFILE", ""), "Pictures", "Screenshots")


def _screenshot_candidates():
    directory = _screenshots_dir()
    found = []
    if not directory or not os.path.isdir(directory):
        return directory, found
    exts = (".png", ".jpg", ".jpeg", ".bmp")
    try:
        with os.scandir(directory) as entries:
            for entry in entries:
                if entry.is_file(follow_symlinks=False) and entry.name.lower().endswith(exts):
                    found.append(os.path.join(directory, entry.name))
    except OSError:
        pass
    return directory, found


def run_screenshots(mode):
    directory, candidates = _screenshot_candidates()
    total = sum(file_size(path) for path in candidates)
    if not candidates:
        emit(True, 0, f"截图目录中没有可清理的截图：{directory}")
        return
    if mode == "scan":
        emit(True, total, f"发现 {len(candidates)} 张 PrtScn / Win+Shift+S 保存的截图，共 {fmt_bytes(total)}。")
        return
    removed = 0
    freed = 0
    skipped = 0
    for path in candidates:
        size = file_size(path)
        try:
            os.remove(path)
            removed += 1
            freed += size
        except OSError:
            skipped += 1
    message = f"已删除 {removed} 张截图，释放 {fmt_bytes(freed)}"
    if skipped:
        message += f"；{skipped} 张被占用或无法删除已跳过"
    emit(skipped == 0 or removed > 0, freed, message + "。")


# ---------------- 内核级诊断残留与预读缓存 ----------------

def _walk_files(root, extensions):
    found = []
    if not root or not os.path.isdir(root) or is_reparse_dir(root):
        return found
    for current, dirs, files in os.walk(root, topdown=True, followlinks=False):
        dirs[:] = [name for name in dirs if not is_reparse_dir(os.path.join(current, name))]
        for name in files:
            if extensions and not name.lower().endswith(extensions):
                continue
            path = os.path.join(current, name)
            try:
                if os.path.islink(path):
                    continue
            except OSError:
                continue
            found.append(path)
    return found


def _kernel_diag_candidates():
    root = os.environ.get("SystemRoot", r"C:\Windows")
    candidates = []

    def add_file(path):
        if os.path.isfile(path) and not os.path.islink(path):
            candidates.append(path)

    def add_glob(directory, extensions):
        if not directory or not os.path.isdir(directory):
            return
        try:
            with os.scandir(directory) as entries:
                for entry in entries:
                    if entry.is_file(follow_symlinks=False) and entry.name.lower().endswith(extensions):
                        candidates.append(os.path.join(directory, entry.name))
        except OSError:
            pass

    add_file(os.path.join(root, "DumpStack.log"))
    add_file(os.path.join(root, "DumpStack.log.tmp"))
    add_glob(os.path.join(root, "System32", "LogFiles", "WMI"), (".etl",))
    add_glob(os.path.join(root, "LogFiles", "WMI"), (".etl",))
    candidates.extend(_walk_files(os.path.join(os.environ.get("LOCALAPPDATA", ""), "CrashDumps"), None))
    candidates.extend(
        _walk_files(
            os.path.join(root, "System32", "config", "systemprofile", "AppData", "Local", "CrashDumps"),
            None,
        )
    )
    candidates.extend(_walk_files(os.path.join(root, "LiveKernelReports"), (".etl", ".xml", ".txt")))
    seen = set()
    unique = []
    for path in candidates:
        key = os.path.normcase(os.path.normpath(path))
        if key not in seen:
            seen.add(key)
            unique.append(path)
    return unique


def _delete_files(paths, mode, scan_message, execute_prefix):
    total = sum(file_size(path) for path in paths)
    if not paths:
        emit(True, 0, "没有发现可清理的文件。")
        return
    if mode == "scan":
        emit(True, total, scan_message.format(count=len(paths), size=fmt_bytes(total)))
        return
    removed = 0
    freed = 0
    skipped = 0
    for path in paths:
        size = file_size(path)
        try:
            os.remove(path)
            removed += 1
            freed += size
        except OSError:
            skipped += 1
    message = execute_prefix.format(removed=removed, size=fmt_bytes(freed))
    if skipped:
        message += f"；{skipped} 个文件被占用或无法删除已跳过"
    emit(skipped == 0 or removed > 0, freed, message + "。")


def run_kernel_diag_junk(mode):
    paths = _kernel_diag_candidates()
    _delete_files(
        paths,
        mode,
        "发现 {count} 个内核/系统诊断残留文件，共 {size}。",
        "已清理 {removed} 个内核/系统诊断残留文件，释放 {size}",
    )


def run_prefetch_cache(mode):
    root = os.environ.get("SystemRoot", r"C:\Windows")
    paths = _walk_files(os.path.join(root, "Prefetch"), (".pf",))
    # Prefetch 只清目录顶层 *.pf，与现有系统预读缓存清理语义保持一致。
    top_level = [path for path in paths if os.path.dirname(path).lower() == os.path.join(root, "Prefetch").lower()]
    _delete_files(
        top_level,
        mode,
        "发现 {count} 个 Prefetch 预读缓存文件（*.pf），共 {size}；删除后首次启动程序会稍慢。",
        "已清理 {removed} 个 Prefetch 预读缓存文件，释放 {size}",
    )


# ---------------- 子进程与输出解析（pnputil / Appx） ----------------

def _decode_console(raw):
    if not raw:
        return ""
    encodings = ["utf-8"]
    try:
        oem_cp = ctypes.windll.kernel32.GetOEMCP()
        encodings.append(f"cp{oem_cp}")
    except Exception:
        pass
    encodings.extend(["mbcs", "gbk"])
    for encoding in encodings:
        try:
            return raw.decode(encoding)
        except Exception:
            continue
    return raw.decode("latin-1", errors="ignore")


def _run_command(args, timeout):
    try:
        completed = subprocess.run(
            args,
            capture_output=True,
            timeout=timeout,
            creationflags=0x08000000,
        )
        return completed.returncode, _decode_console(completed.stdout), _decode_console(completed.stderr)
    except Exception as exc:  # noqa: BLE001
        return -1, "", str(exc)


def _pnputil_exe():
    system_root = os.environ.get("SystemRoot", r"C:\Windows")
    candidate = os.path.join(system_root, "System32", "pnputil.exe")
    return candidate if os.path.isfile(candidate) else "pnputil"


def run_stale_driver_packages(mode):
    pnputil = _pnputil_exe()
    rc, drivers_out, drivers_err = _run_command([pnputil, "/enum-drivers"], 120)
    if rc != 0:
        emit(False, 0, f"读取驱动仓库失败（退出码 {rc}）：{drivers_err.strip() or drivers_out.strip()}")
        return
    rc, devices_out, devices_err = _run_command([pnputil, "/enum-devices", "/drivers"], 120)
    if rc != 0:
        emit(False, 0, f"读取当前设备驱动失败（退出码 {rc}）：{devices_err.strip() or devices_out.strip()}")
        return

    pattern = re.compile(r"oem\d+\.inf", re.IGNORECASE)
    active = {match.group(0).lower() for match in pattern.finditer(devices_out)}
    candidates = sorted(
        {match.group(0).lower() for match in pattern.finditer(drivers_out)} - active
    )
    if not candidates:
        emit(True, 0, "未发现未被当前设备引用的第三方驱动包。")
        return
    preview = "、".join(candidates[:8]) + (" 等" if len(candidates) > 8 else "")
    if mode == "scan":
        emit(True, 0, f"发现 {len(candidates)} 个候选旧驱动包：{preview}。")
        return

    deleted = 0
    failed = 0
    for package in candidates:
        rc, _, _ = _run_command([pnputil, "/delete-driver", package], 120)
        if rc == 0:
            deleted += 1
        else:
            failed += 1
    if deleted > 0:
        message = f"已删除 {deleted} 个未被引用的旧驱动包"
        if failed:
            message += f"；{failed} 个被占用或删除失败已跳过"
        emit(True, 0, message + "。")
    else:
        emit(False, 0, f"未删除任何旧驱动包：候选 {len(candidates)} 个均被占用或删除失败。")


def _powershell_exe():
    system_root = os.environ.get("SystemRoot", r"C:\Windows")
    candidate = os.path.join(system_root, "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
    return candidate if os.path.isfile(candidate) else "powershell.exe"


def _run_powershell(command, timeout):
    return _run_command(
        [
            _powershell_exe(),
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-Command",
            command,
        ],
        timeout,
    )


APPDX_POWERSHELL = (
    "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new(); "
    "$items = @(Get-AppxPackage -AllUsers | ForEach-Object { [pscustomobject]@{ "
    "Name=$_.Name; PackageFullName=$_.PackageFullName; PackageFamilyName=$_.PackageFamilyName; "
    "Version=$_.Version.ToString(); Architecture=$_.Architecture.ToString(); "
    "IsFramework=[bool]$_.IsFramework; IsResourcePackage=[bool]$_.IsResourcePackage; "
    "NonRemovable=[bool]$_.NonRemovable } }); "
    "ConvertTo-Json -InputObject $items -Compress -Depth 3"
)


def _truthy(value):
    if isinstance(value, bool):
        return value
    if isinstance(value, str):
        return value.strip().lower() == "true"
    return bool(value)


def _select_superseded_appx(output):
    text = (output or "").strip()
    if not text:
        return []
    try:
        data = json.loads(text)
    except Exception:
        return []
    if isinstance(data, dict):
        data = [data]
    if not isinstance(data, list):
        return []

    packages = []
    for item in data:
        if not isinstance(item, dict):
            continue
        if _truthy(item.get("IsFramework")) or _truthy(item.get("IsResourcePackage")) or _truthy(item.get("NonRemovable")):
            continue
        full_name = str(item.get("PackageFullName") or "").strip()
        family = str(item.get("PackageFamilyName") or "").strip()
        version = _parse_version(item.get("Version"))
        architecture = str(item.get("Architecture") or "").strip().lower()
        if not full_name or not family or version is None:
            continue
        packages.append((full_name, family.lower(), architecture, version))

    groups = {}
    for package in packages:
        groups.setdefault((package[1], package[2]), []).append(package)

    candidates = set()
    for group in groups.values():
        latest = max(package[3] for package in group)
        for package in group:
            if package[3] < latest:
                candidates.add(package[0])
    return sorted(candidates, key=str.lower)


def run_superseded_appx(mode):
    rc, output, error = _run_powershell(APPDX_POWERSHELL, 180)
    if rc != 0:
        emit(False, 0, f"读取 Appx 包列表失败（退出码 {rc}）：{error.strip() or output.strip()}")
        return
    candidates = _select_superseded_appx(output)
    if not candidates:
        emit(True, 0, "未发现被更高版本取代的 Appx 旧包。")
        return
    preview = "、".join(candidates[:5]) + (" 等" if len(candidates) > 5 else "")
    if mode == "scan":
        emit(True, 0, f"发现 {len(candidates)} 个被取代的 Appx 旧包：{preview}。")
        return

    deleted = 0
    failed = 0
    for full_name in candidates:
        escaped = full_name.replace("'", "''")
        rc, _, _ = _run_powershell(
            f"Remove-AppxPackage -Package '{escaped}' -AllUsers -ErrorAction Stop",
            300,
        )
        if rc == 0:
            deleted += 1
        else:
            failed += 1
    if deleted > 0:
        message = f"已移除 {deleted} 个被取代的 Appx 旧包"
        if failed:
            message += f"；{failed} 个被占用或移除失败已跳过"
        emit(True, 0, message + "。")
    else:
        emit(False, 0, f"未移除任何 Appx 旧包：候选 {len(candidates)} 个均被占用或移除失败。")


HANDLERS = {
    "wpsOldVersions": run_wps_old_versions,
    "brokenDesktopShortcuts": run_broken_desktop_shortcuts,
    "screenshots": run_screenshots,
    "kernelDiagJunk": run_kernel_diag_junk,
    "prefetchCache": run_prefetch_cache,
    "staleDriverPackages": run_stale_driver_packages,
    "supersededAppx": run_superseded_appx,
}


def main():
    if len(sys.argv) < 3:
        emit(False, 0, "参数不足：需要 mode 与 operation。")
        return 0
    mode = sys.argv[1].lower()
    operation = sys.argv[2]
    if mode not in ("scan", "execute"):
        emit(False, 0, f"未知模式：{mode}")
        return 0
    handler = HANDLERS.get(operation)
    if handler is None:
        emit(False, 0, f"未知清理脚本操作：{operation}")
        return 0
    try:
        handler(mode)
    except Exception as exc:  # noqa: BLE001
        emit(False, 0, f"清理脚本执行异常：{exc}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
