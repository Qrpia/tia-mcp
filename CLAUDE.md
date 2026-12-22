# tia-mcp

Prywatny serwer MCP Bartka do TIA Portal V20. W tym folderze powstają dwie rzeczy: kod serwera (C#) i, przez narzędzia `mcp__tia__*`, kod PLC w projekcie TIA. Z Bartkiem rozmawiaj po polsku.

## Sprawdzenie zmian w serwerze

Na Windows z TIA (prawdziwe DLL-e Openness):

- Build: `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`. Kod wyjścia 3 znaczy, że build się udał, ale działający serwer blokuje `TiaMcp.exe`. Trzeba zamknąć sesje używające `tia` i uruchomić skrypt jeszcze raz.
- Test protokołu: `python scripts\smoke_test.py artifacts\TiaMcp\TiaMcp.exe`

Na Linuksie i w chmurze (atrapa API, bez narzędzi `sim_*`):

- Raz: `sudo apt-get update && sudo apt-get install -y dotnet-sdk-8.0 mono-devel`
- `dotnet build src/TiaMcp/TiaMcp.csproj -c Release -o /tmp/tiamcp && python3 scripts/smoke_test.py /tmp/tiamcp/TiaMcp.exe`

Build z atrapą nie dowodzi, że kod działa z TIA. W podsumowaniu napisz osobno, co sprawdziłeś na atrapie, a co na prawdziwym TIA.

## Decyzje, których nie widać w kodzie

- Projekt maszyny należy do Bartka: kroki sekwencji, stany, interfejsy bloków, reakcje na Stop i E-stop. Najpierw ustal to z nim w rozmowie, potem pisz i importuj. Gotowy szkic zrobiony bez pytania był już raz do wyrzucenia.
- Teksty, klasa i priorytet `Program_Alarm` nie mogą zginąć. V20 nie eksportuje ich ani w SCL, ani w XML bloku, dlatego serwer odmawia takich importów. Odmowa jest celowa: nie obchodź jej, tylko powiedz Bartkowi, którego bloku dotyczy.
- Serwer nie łączy się z prawdziwym sterownikiem. Download idzie wyłącznie do PLCSIM Advanced.
- Do testów zapisu służy `Projekt_Test`. Inny projekt zmieniaj tylko, gdy Bartek go wskaże.
- Po imporcie zostaw projekt niezapisany, żeby Bartek mógł obejrzeć bloki i odrzucić zmiany. `tia_save_project` wywołuj, gdy o to poprosi.
