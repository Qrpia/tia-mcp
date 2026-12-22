# tia-mcp

Prywatny serwer MCP (stdio) dla **Siemens TIA Portal V20** (Openness). Dzięki niemu Claude Code może czytać i poprawiać kod PLC (SCL, S7-1500) w projekcie TIA. Serwer pracuje **offline na projekcie** i nie łączy się z prawdziwym sterownikiem. Jedyny wyjątek to **S7-PLCSIM Advanced**: serwer może wgrać program do symulatora, sterować nim i uruchamiać testy PLC (narzędzia `sim_*`).

> Status: wersja 0.1. Odczyt, `import_scl`, `compile` i katalog sprzętu sprawdzone na prawdziwym TIA Portal V20 (2026-12-14). Pełny cykl z PLCSIM Advanced jeszcze nie.

## Wymagania

- Windows 10/11 x64
- TIA Portal V20 (STEP 7 Professional) z opcją **TIA Openness**
- Twój użytkownik Windows w lokalnej grupie **„Siemens TIA Openness”** (po dodaniu trzeba się wylogować i zalogować)
- .NET Framework 4.8 (jest w Windows 10/11) oraz **.NET SDK 8+** do budowania: `winget install Microsoft.DotNet.SDK.8`
- Claude Code (`claude`)

`Siemens.Engineering*.dll` **nie są** w repo ani w katalogu wynikowym. Przy budowaniu są brane z instalacji TIA, a przy uruchomieniu ładowane przez `AssemblyResolve` z:

1. `%TiaPublicApiDir%` (folder z DLL-ami),
2. `%TiaPortalLocation%\PublicAPI\V20[\net48]`,
3. rejestru `HKLM\SOFTWARE\Siemens\Automation\Openness\20.*\PublicAPI\*`,
4. rejestru z katalogiem instalacji TIA Portal V20,
5. `C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20[\net48]`.

Folder jest przyjmowany tylko wtedy, gdy jego `Siemens.Engineering.dll` ma **tę samą wersję zestawu, z którą serwer był budowany** (V20). TIA instaluje też starsze API (`PublicAPI\V17`, `V18`, `V19`) i rejestr je wszystkie wymienia; serwer je pomija. `tia_status` pokazuje, które foldery sprawdził i z którego ładuje.

## Instalacja

```powershell
git clone https://github.com/Qrpia/tia-mcp.git
cd tia-mcp

# 1. sprawdź środowisko (niczego nie zmienia)
powershell -ExecutionPolicy Bypass -File scripts\check-env.ps1

# 2. zbuduj (Release x64, wynik w artifacts\TiaMcp)
powershell -ExecutionPolicy Bypass -File scripts\build.ps1

# 3. zarejestruj w Claude Code (dla wszystkich Twoich projektów)
claude mcp add tia --scope user -- "C:\sciezka\do\tia-mcp\artifacts\TiaMcp\TiaMcp.exe"
# wariant tylko do odczytu:
claude mcp add tia-ro --scope user -- "C:\sciezka\do\tia-mcp\artifacts\TiaMcp\TiaMcp.exe" --read-only
```

Jeśli TIA jest zainstalowane w innym miejscu: `scripts\build.ps1 -TiaPublicApiDir "D:\...\PublicAPI\V20"` albo ustaw zmienną `TiaPortalLocation`.

### Jak sprawdzić, czy działa

1. `claude mcp list` powinno pokazać `tia: ... - ✓ Connected`.
2. W Claude Code wpisz `/mcp` i zobacz serwer `tia` oraz jego narzędzia.
3. Uruchom TIA Portal, otwórz **kopię** projektu i poproś Claude'a: *„podłącz się do TIA i pokaż listę bloków”*. Przy pierwszym podłączeniu TIA Portal pokaże okno z prośbą o dostęp Openness. Potwierdź je w TIA.

Otwieranie projektu i kompilacja mogą trwać ponad minutę. Claude Code domyślnie na to czeka, więc nie ustawiaj `MCP_TOOL_TIMEOUT` na małą wartość.

Test protokołu bez Claude'a (Python):

```powershell
python scripts\smoke_test.py artifacts\TiaMcp\TiaMcp.exe                       # sam protokół
python scripts\smoke_test.py artifacts\TiaMcp\TiaMcp.exe --attach --block Main  # z działającym TIA
```

## Narzędzia

| Narzędzie | Co robi |
|---|---|
| `tia_attach(process_id?)` | Podłącza się do uruchomionego TIA Portal (`TiaPortal.GetProcesses()` → `Attach()`), zwraca otwarty projekt |
| `tia_open_project(path, with_ui?)` | Otwiera projekt `.ap20`; jeśli TIA nie jest podłączone, uruchamia je w tle |
| `tia_status` | Stan połączenia, projekt, tryb zapisu, ścieżka kopii zapasowej, skąd załadowano Openness |
| `list_plcs` | Lista sterowników (PlcSoftware przez SoftwareContainer) |
| `list_blocks(plc?)` | Drzewo bloków z folderami: nazwa, typ OB/FB/FC/DB, numer, język |
| `export_block_scl(block, plc?, with_dependencies?)` | Źródło SCL bloku (`GenerateSource`). Blok podajesz jako nazwę, ścieżkę `Folder/Blok` albo `FB10` |
| `import_scl(scl_text, plc?, allow_unverified?)` | Import źródła (`CreateFromFile` → `GenerateBlocksFromSource`), zwraca wygenerowane bloki albo błędy. Odmawia, gdy zastąpiłby blok z `Program_Alarm` |
| `compile(plc?, include_info?)` | Kompilacja offline (`ICompilable`), błędy i ostrzeżenia ze ścieżką |
| `export_block_xml(block, plc?, path?)` | Eksport bloku jako SimaticML XML (`PlcBlock.Export`, `ExportOptions.None`), tylko odczyt. Z `path` zapisuje do pliku i zwraca krótkie podsumowanie. **Na V20 XML nie zawiera tekstów Program_Alarm** (sprawdzone 2026-12-14) |
| `import_block_xml(xml_text \| xml_path, plc?, group?, overwrite?, allow_unverified?)` | Import jednego bloku z XML (`PlcBlockComposition.Import`). `overwrite=false` odmawia nadpisania. **Odmawia zastąpienia istniejącego bloku z `Program_Alarm`** (tak samo jak `import_scl`), bo import XML też czyści teksty alarmów. Nowe bloki tworzy bez ograniczeń. Nie kompiluje |
| `list_tag_tables(plc?)` | Tabele tagów z liczbą tagów i stałych |
| `export_tag_table(table, plc?)` | Tabela tagów: nazwa, typ, adres, komentarz (oraz stałe) |
| `list_hardware(device?)` | Drzewo sprzętu: urządzenia, rack, CPU, moduły, interfejsy z pozycją, numerem MLFB, FW, adresami I/O, IP i nazwą PROFINET. Każda linia kończy się ścieżką elementu |
| `get_hw_attributes(path, target?, index?)` | Wszystkie atrybuty Openness elementu, węzła sieciowego (`target=node`) albo zakresu adresów (`target=address`) |
| `build_type_identifier(order_number, firmware?)` | Składa `TypeIdentifier` z MLFB i firmware: `6ES7512-1DK01-0AB0` + `V2.9` → `OrderNumber:6ES7 512-1DK01-0AB0/V2.9`. Sprawdza tylko format |
| `search_hw_catalog(filter)` | Szukanie w katalogu sprzętu TIA V20 (`TiaPortal.HardwareCatalog.Find`) po MLFB lub nazwie, zwraca dokładne `TypeIdentifier` |
| `set_hw_attribute(path, attribute, value, target?, index?)` | Zmiana atrybutu, np. IP (`node`, `Address`), maska (`SubnetMask`), nazwa PROFINET (`PnDeviceName`), adres startowy I/O (`address`, `StartAddress`), parametry modułu |
| `plug_module(parent_path, type_identifier, name, position)` | Włożenie nowego modułu do slotu (`CanPlugNew` → `PlugNew`) |
| `delete_hw_item(path, confirm_name)` | Usunięcie modułu albo całego urządzenia; `confirm_name` musi powtórzyć nazwę |
| `create_device(type_identifier, name, device_name)` | Nowe urządzenie z katalogu (`Devices.CreateWithItem`) |
| `tia_save_project` | Zapis projektu (`Project.Save`) |

Parametr `plc` można pominąć, gdy projekt ma jeden sterownik.

### Symulacja (S7-PLCSIM Advanced)

| Narzędzie | Co robi |
|---|---|
| `sim_list_instances` | Instancje PLCSIM Advanced: stan (Off/Stop/Run), typ CPU, IP, interfejs (PLCSIM/TCPIP), licencja |
| `sim_power(instance, on?, create?, cpu_type?)` | Włącza/wyłącza instancję; `create=true` rejestruje nową. `cpu_type` musi pasować do rodziny CPU w projekcie (`ET200SP_Unspecified` dla ET 200SP, `CPU1500_Unspecified` dla S7-1500, `CPU1500_SW_OC_Unspecified` dla Open Controllera), inaczej TIA odrzuci download jako „not compatible”. Dla istniejącej instancji zmienia typ, gdy jest wyłączona |
| `sim_set_mode(instance, mode)` | `run` albo `stop` |
| `sim_memory_reset(instance)` | MRES instancji |
| `sim_download(instance, plc?, hardware?, start?)` | Download programu (i domyślnie sprzętu) z otwartego projektu **wyłącznie przez interfejs PG/PC „PLCSIM”** (Softbus), więc nie dosięgnie prawdziwego PLC. Odpowiada na okna downloadu jak dla symulatora (STOP, reinicjalizacja DB, nadpisanie danych systemowych, start po downloadzie) i wypisuje każdą odpowiedź. Odmawia, gdy inna włączona instancja ma IP tego PLC albo gdy rodzina CPU instancji nie pasuje do PLC w projekcie (wtedy podaje, jak to naprawić) |
| `sim_list_tags(instance, filter?, max?)` | Nazwy tagów widocznych w symulatorze (tagi PLC, I/Q/M, elementy DB) |
| `sim_read_tags(instance, tags[])` | Odczyt wartości; struktura, tablica albo cały DB zwraca wszystkie elementy (do 500) |
| `sim_write_tag(instance, tag, value)` | Zapis jednej wartości elementarnej (`TRUE`, `42`, `3.14`, `16#00FF`) |
| `sim_run_tests(instance, runner?, timeout_s?)` | Testy PLC z `FB_TestRunner`: zbocze na `bRunTests`, czeka na koniec, zwraca `iPassed`, `iFailed`, `bAllPassed` i całe `statResults` |

Typowy cykl: `import_scl` → `compile` → `sim_download` → `sim_run_tests`. Nazwy tagów: `"DB_Test".rValue` albo `DB_Test.rValue`. Elementy DB są widoczne, jeśli mają zaznaczone „Dostępne z HMI/OPC UA”.

## Zasady

- **`--read-only`** blokuje `import_scl`, `import_block_xml`, wszystkie zmiany sprzętu, `tia_save_project` oraz to, co zmienia symulator: `sim_download`, `sim_write_tag`, `sim_memory_reset`, `sim_run_tests`. Domyślnie zapis jest włączony.
- **Kopia przed pierwszym zapisem** w sesji: archiwum `.zap20` (`Project.Archive`) w folderze `tia-mcp-backups` obok folderu projektu. Gdy archiwum się nie uda, robiona jest kopia folderu projektu. Gdy i to się nie uda, zapis jest odrzucany. Ścieżka kopii jest zwracana w wyniku narzędzia. Inny folder ustawisz przez `--backup-dir`.
- **Ochrona tekstów Program_Alarm.** Teksty alarmów nie są częścią źródła SCL ani XML bloku (V20, sprawdzone na żywym TIA 2026-12-14: po `import_block_xml(overwrite=true)` tekst alarmu był pusty). Dlatego `import_scl` i `import_block_xml` najpierw sprawdzają blok, który miałby zostać zastąpiony, oraz FB użyte w nim jako multiinstancje (i FB instancji DB). Jeśli któryś używa `Program_Alarm`, import jest **odrzucany** i nic się nie zmienia. Taki blok zmieniasz ręcznie w TIA Portal. Jeśli bloku nie da się sprawdzić (np. wywołuje FB w LAD/FBD), import też jest odrzucany, chyba że wprost na to pozwolisz (`allow_unverified=true`). Badamy zachowanie tekstów przez `PlcAlarmTextProvider` (eksport/import XLSX).
- `import_scl` **nie zapisuje** projektu. Zmiany zapisujesz przez `tia_save_project` albo w TIA.
- **stdout** to wyłącznie protokół MCP. Logi idą do stderr i do pliku `%LOCALAPPDATA%\tia-mcp\logs\tia-mcp-RRRRMMDD.log` (zmienisz przez `--log-file`).
- Każdy wyjątek Openness wraca jako czytelny błąd narzędzia. Serwer się nie wywraca, a po zamknięciu TIA wystarczy ponownie `tia_attach`.
- Brak downloadu na prawdziwy PLC i funkcji online. Download jest możliwy tylko do PLCSIM Advanced (interfejs „PLCSIM”).

## Claude Code w tym repo

Te pliki działają, gdy uruchomisz `claude` w folderze repo:

- `CLAUDE.md`: komendy sprawdzające i decyzje, których nie widać w kodzie.
- `.claude/skills/scl`: Twoje nazewnictwo SCL, cykl zmiany bloku i framework testów. Claude wczytuje go przy pracy z kodem PLC, możesz też wpisać `/scl`.
- `.claude/rules/openness.md`: zasady dla kodu C#, wczytywane tylko przy pracy w `src/TiaMcp` i `stubs`.
- `.claude/settings.json`: odczyt i kompilacja bez pytania; pytanie przed zapisem projektu i każdą zmianą sprzętu. Reguły zakładają, że serwer jest zarejestrowany pod nazwą `tia`.
- `.claude/hooks/ask-alarm-override.ps1`: pytanie przed importem, który wyłącza ochronę `Program_Alarm`.

Własne wyjątki wpisuj do `CLAUDE.local.md` i `.claude/settings.local.json` (są w `.gitignore`).

## Budowa

- Jeden proces **.NET Framework 4.8 x64** z oficjalnym SDK [`ModelContextProtocol`](https://www.nuget.org/packages/ModelContextProtocol) 2.4.1 (ma wersję `netstandard2.0`, więc działa w net48). To prostsze niż ręczny JSON-RPC albo dwa procesy.
- Wszystkie wywołania Openness idą przez jeden dedykowany wątek STA (`OpennessThread`), po kolei.
- `stubs/Siemens.Engineering` to atrapa API (same deklaracje, bez kodu Siemensa) tylko do kompilacji na maszynie bez TIA. `build.ps1` jej nie używa: bez prawdziwych DLL-i build kończy się błędem.
- **Atrapa musi zgadzać się z prawdziwym API.** Po każdej zmianie atrapy uruchom na komputerze z TIA V20:
  `powershell -ExecutionPolicy Bypass -File scripts\audit-stub.ps1`. Narzędzie `tools/StubAudit` ładuje prawdziwy `Siemens.Engineering.dll` i sprawdza, że każdy typ i każda składowa atrapy istnieje tam z tą samą przestrzenią nazw, nazwą i sygnaturą. Bez TIA skrypt kończy się komunikatem SKIPPED.

```
src/TiaMcp/
  Program.cs                    host MCP, stdio, logowanie
  Infrastructure/               opcje, logi, AssemblyResolve, wątek Openness
  Tia/                          sesja TIA, wyszukiwanie PLC, bloki, tagi, kompilacja
  Tools/TiaTools.cs             definicje narzędzi MCP
tests/alarm_roundtrip/          plan testu tekstów Program_Alarm na prawdziwym TIA
scripts/                        check-env.ps1, build.ps1, smoke_test.py, audit-stub.ps1
tools/StubAudit/                porównanie atrapy z prawdziwym Siemens.Engineering.dll
```

Punkt odniesienia: [Czarnak/tia-portal-mcp](https://github.com/Czarnak/tia-portal-mcp) (MIT, V21). Kod tutaj jest napisany od nowa i dużo prostszy.
