---
paths:
  - "src/TiaMcp/**"
  - "stubs/**"
---
# Kod Openness

- Składowe API Siemensa sprawdzaj w prawdziwej DLL (refleksja) albo w dokumentacji V20. Składowe atrapy pisane z pamięci już raz okazały się błędne, a build z atrapą tego nie wykrywa.
- Po zmianie w `stubs/` trzeba uruchomić na komputerze z TIA `powershell -ExecutionPolicy Bypass -File scripts\audit-stub.ps1`. Bez TIA skrypt kończy się komunikatem SKIPPED i niczego nie potwierdza; napisz wtedy, że audyt czeka na uruchomienie u Bartka.
- Nowe narzędzie MCP dopisz też do listy `expected` w `scripts/smoke_test.py` i do tabeli w README. Narzędzi `sim_*` nie dopisuj do `expected`, bo build bez PLCSIM Advanced ich nie zawiera.
- Narzędzie, które coś zmienia, musi respektować `--read-only`, a przed zapisem w projekcie zrobić kopię (`EnsureBackup`).
