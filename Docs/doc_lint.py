#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
通用文档门禁检查脚本（纯标准库）。
用法：在仓库根目录执行
    python Docs/doc_lint.py

检查项：
  1. 核心入口文件存在性（AGENTS.md、CLAUDE.md、Docs/ROUTER.md）
  2. 所有 .md 文件内反引号引用的文档路径均存在，且不使用 '..' 上级相对路径
"""

import io
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REQUIRED_FILES = (
    "AGENTS.md",
    "CLAUDE.md",
    "Docs/ROUTER.md",
)

MD_REF_PATTERN = re.compile(r"`([^`\r\n]*?\.md)`")
SKIP_PREFIXES = ("C:", "D:", "E:", "http://", "https://")
SKIP_EXACT = {"AGENTS.md", "@AGENTS.md", "CLAUDE.md", "README.md", ".md"}
SKIP_DIRS = {".git", "node_modules", "dist", "runs", ".tmp", "__pycache__", "bin", "obj", ".vs"}


def main() -> int:
    errors = 0

    for rel in REQUIRED_FILES:
        if not os.path.exists(os.path.join(ROOT, rel)):
            print(f"MISSING_CORE  {rel}")
            errors += 1

    for dirpath, dirnames, files in os.walk(ROOT):
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
        for fn in sorted(files):
            if not fn.endswith(".md"):
                continue
            full_path = os.path.join(dirpath, fn)
            rel_file = os.path.relpath(full_path, ROOT).replace("\\", "/")
            text = io.open(full_path, encoding="utf-8").read()
            for raw_ref in MD_REF_PATTERN.findall(text):
                ref = raw_ref.strip()
                if not ref or ref in SKIP_EXACT or ref.startswith(SKIP_PREFIXES):
                    continue
                if any(ch in ref for ch in ("*", "<", ">", "{", "}", "xxx")):
                    continue
                norm = ref.replace("\\", "/")
                if norm.startswith(".."):
                    print(f"PARENT        {rel_file} -> {raw_ref}")
                    errors += 1
                elif "/" not in norm:
                    print(f"BARE          {rel_file} -> {raw_ref}")
                    errors += 1
                elif not os.path.exists(os.path.join(ROOT, norm)):
                    print(f"MISSING       {rel_file} -> {raw_ref}")
                    errors += 1

    print(f"broken: {errors}")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
