# Lluna — notes for Claude

Typed superset of Lua 5.5; compiler in C#; types erased to plain Lua 5.5 with the same line numbers.
Design (approved): `docs/plans/Lluna-TypeSystem.md`. Grammar: `docs/Grammar.md`. Diagnostics: `docs/Diagnostics.md`.
Main consumer: the Unity game "Populous: New Beginning" (github.com/NightTerror1721/Populous-New-Beginning) as UPM package.

- Layout: `src/Lluna` = compiler library **and** Unity package (`package.json`, `Lluna.asmdef`, committed `.meta` files).
  Every new file/folder there needs a `.meta` with a fresh GUID (test `PackageTests` enforces it). Never put
  `.csproj`/build output inside `src/Lluna`; the .NET build is `build/Lluna.csproj`.
- C# 9 (Unity 6.3), netstandard 2.1 API, `#nullable enable`, no reflection, no `System.Linq` in hot paths, no engine refs.
  Warnings are errors.
- Bump `LlunaInfo.Version` and `package.json` together; tag `vX.Y.Z` on release (the game pins the tag).
- Diagnostic codes are stable: never renumber or reuse; add to `docs/Diagnostics.md` in the same PR.
- Tests: `dotnet test Lluna.sln -c Release` (.NET 8). Golden files in `tests/golden/` (L1+).
- Docs and code in English. Talk to Marc in Spanish. Keep messages short (token budget rule).
- Plan tasks L0–L7 (§8). Mark progress in the plan's revision log when a task's PR merges.
