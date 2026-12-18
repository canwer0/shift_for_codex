---
name: shift-panel
description: Open the Shift profile and usage window when the user explicitly asks to show Shift or its Codex profile selector on Windows.
---

Use PowerShell to resolve the absolute path to `../../bin/Shift.exe` relative to this SKILL.md directory. Launch that installed executable using Start-Process with no arguments to show the panel. Do not read auth files, passwords, or one-time codes. The user signs in inside the official app. Report whether the launch succeeded.
