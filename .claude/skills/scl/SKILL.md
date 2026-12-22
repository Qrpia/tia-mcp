---
name: scl
description: Konwencje SCL Bartka i cykl pracy z blokami PLC przez serwer tia. Użyj przy pisaniu, zmianie, imporcie lub testowaniu kodu SCL, bloków FB/FC/DB/UDT i testów PLC na S7-1500.
---
# Praca z SCL

## Nazwy

Notacja węgierska w wersji Bartka:

- Typ na początku nazwy: `b` Bool, `i` Int, `di` DInt, `w` Word, `t` Time, `s` String, `st` struktura lub UDT. Przykłady: `bValveExtend`, `iStep`, `tTravelTime`.
- Zmienne statyczne mają prefiks `stat` (`statPos`, `statTonExt`), tymczasowe `tmp` (`tmpExp`). Wejścia nie mają prefiksu zakresu.
- Stałe: `STEP_TIMEOUT`, bez prefiksu typu.
- Bloki i typy: `FB_SimCylinder`, `FC_AssertBool`, `UDT_TestResult`, `OB_Tests`.

Bartek potwierdził zasady dla `b`, `stat`, `tmp`, wejść, stałych i nazw bloków. Pozostałe prefiksy typów to przyjęta propozycja, więc jego poprawka ma pierwszeństwo. W istniejącym bloku trzymaj się nazw, które już w nim są.

## Zmiana bloku

1. Podłącz się przez `tia_attach` do TIA, które Bartek ma otwarte. `tia_open_project` uruchamia drugie TIA w tle i blokuje mu projekt, więc użyj go tylko, gdy żadne TIA nie działa.
2. Wyeksportuj aktualny blok przed zmianą. Bartek edytuje też ręcznie w TIA, więc plik `.scl` na dysku może być nieaktualny.
3. `import_scl`, potem `compile`. Popraw błędy i ostrzeżenia, które wprowadziła zmiana.
4. Podaj Bartkowi wynik kompilacji i listę zmienionych bloków.

Ograniczenia, o których trzeba mu powiedzieć, gdy go dotyczą:

- `import_scl` tworzy nowe bloki w katalogu głównym Program blocks. Do folderu przeciąga je ręcznie.
- Serwer nie usuwa bloków. Po zmianie nazwy stary blok zostaje do ręcznego skasowania.
- Wejście FC typu `String` nie może mieć podanej długości.

## Testy

Bartek ma własny framework zamiast TIA Test Suite:

- `FB_TestRunner` prowadzi przypadki, pilnuje czasu kroku i zbiera wyniki. `FB_Test_<Blok>` zawiera same przypadki. Wzorem jest `FB_Test_SimCylinder`.
- Każdy przypadek ma własną, świeżą instancję testowanego bloku.
- Asercje `FC_AssertBool`, `FC_AssertDInt` i `FC_AssertTime` nic nie zwracają, wynik zapisują w `stResult`. Czas sprawdzaj przedziałem, bo na PLCSIM pływa o kilka cykli.
- Testy ruszają raz po STOP→RUN. Powtórka wymaga kolejnego STOP→RUN, żeby instancje były czyste.

Przypadki testowe dla logiki maszyny ustal z Bartkiem, bo opisują jej zachowanie.

Na symulatorze: `compile`, `sim_download`, `sim_set_mode` na `stop` i `run`, potem `sim_run_tests`. Jako dowód podaj `iPassed`, `iFailed` i komunikaty nieudanych przypadków. Jeśli PLCSIM nie działa, napisz wprost, że testy nie były uruchomione.
