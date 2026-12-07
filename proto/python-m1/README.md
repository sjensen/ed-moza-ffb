# proto/python-m1 — Reference M1 Parsers (DEPRECATED for production)

**Status: REFERENCE / PROTOTYPE ONLY — NOT the production implementation.**

These three modules were produced by the early M1 kanban cards (T1/T2/T3) **before** the
architecture's tech-stack decision was locked. They are preserved here for:
- their **logic and test fixtures** (event names, Flags-bit semantics, config-validation rules),
- reference when reimplementing the same behavior in the production stack.

**They are NOT part of the shipped bridge.** The SDD (`docs/SDD-ED-MOZA-FFB-Bridge.md`, §2)
mandates **C#/.NET + EliteAPI** as the production host and P/Invoke onto `MOZA_SDK.dll`.
The production equivalent of this logic must be written in C# to stay consistent with the
architecture. Do not extend these Python modules; mirror their behavior into the C# host.

## Contents

- `edjournal/`  — T1: journal tail + event parser (16 .py, fixtures, pytest)
- `edmoza_status/` — T2: Status.json Flags diff + state transitions (pytest)
- `config/`    — T3: config schema + validation (fixtures)

Each subfolder kept its own README so the reference behavior stays self-documented.

## Why it's here

Recovered from isolated kanban scratch workspaces on 2026-09-22 to prevent loss and put all
work under git. Retained as a language-agnostic reference only.