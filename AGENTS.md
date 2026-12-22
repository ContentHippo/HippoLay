# HippoLay agent instructions
Read PROJECT.md and PROGRESS.md before editing; consult CHANGELOG.md for release history. Inspect git status and current branch; preserve existing user changes. Treat source and Git history as authoritative when notes disagree.
- Keep responses concise. Search targeted paths first; limit command output and avoid repeated scans or tests. Escalate reasoning only when complexity warrants it.
- Make focused changes; preserve Windows and Linux target separation, existing settings and backward compatibility. Keep UI readable at different DPI and window sizes.
- Never inject into games, bypass anti-cheat, or claim universal compatibility.
- Run relevant source checks and builds; for installer/updater changes run upgrade checks on Windows. Report actual results and untested behavior.
- Before handing off, update PROGRESS.md with changed files, decisions, test results, blockers and next action. Update CHANGELOG.md for user-facing changes; update PROJECT.md only when architecture changes.
- Do not bump versions, publish releases, push or merge unless requested. Never add release trigger markers to ordinary commits. Do not commit secrets, personal data or local machine paths.
- Keep handoff notes short and factual; do not store entire chat transcripts.
