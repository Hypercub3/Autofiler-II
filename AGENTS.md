# Workspace Documentation Rules

Whenever you make meaningful changes to this repository (features, bug fixes, UI/UX updates, architecture or file-structure changes, configuration/CLI options, dependencies, or test suites), automatically keep the root documentation up to date as part of the same task:

## 1. Update `CHANGELOG.md`
- Add concise, user-facing bullet points under `## [Unreleased]` in the appropriate [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) subsection (`Added`, `Changed`, `Deprecated`, `Removed`, `Fixed`, or `Security`).
- Create any needed subsection under `## [Unreleased]` if it is not already present.
- When cutting a versioned release, move items from `## [Unreleased]` under a new `## [X.Y.Z] - YYYY-MM-DD` heading and leave a clean `## [Unreleased]` section at the top.

## 2. Update `README.md`
- Update `README.md` whenever changes affect:
  - Features or user-facing workflows
  - Requirements, dependencies, build/run commands, or CLI flags
  - Project/directory structure
  - Storage paths, security model, or test instructions
- Keep `README.md` accurate and concise—reflect what is actually implemented in the codebase.

## Exceptions
- Skip updating `CHANGELOG.md` and `README.md` for purely cosmetic edits (e.g., typo fixes in comments, whitespace-only changes) or when the user explicitly asks not to update documentation.
