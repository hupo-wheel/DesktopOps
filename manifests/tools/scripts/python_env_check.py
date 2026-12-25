"""DesktopOps 内置 Python 运行时自检脚本（只读，不修改系统）。"""

import json
import platform
import sys


def main() -> int:
    info = {
        "python": sys.version.split()[0],
        "implementation": platform.python_implementation(),
        "machine": platform.machine(),
        "platform": platform.platform(),
        "stdout_encoding": sys.stdout.encoding,
        "executable": sys.executable,
    }
    print("DesktopOps embedded Python check: OK")
    print(json.dumps(info, ensure_ascii=True, sort_keys=True))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
