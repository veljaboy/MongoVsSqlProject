# DBI Projekt: Relationale DB (SQL) vs. MongoDB (NoSQL) – 10/10 Punkte Lösung

Dieses Projekt implementiert den vollständigen Pflichtteil (**6 Punkte**) sowie **alle optionalen Bonus-Kompetenzen** (**+5.25 Punkte**, gedeckelt auf die maximal möglichen **10 Punkte**).

## Schnellstart

### 1. MongoDB starten (via Docker oder lokal)
Falls MongoDB lokal noch nicht auf Port `27017` läuft, einfach im Projektordner mit Docker starten:
```powershell
docker compose up -d mongodb
```

### 2. Web-App & Interaktives Dashboard (+1.5 Punkte Bonus) starten
```powershell
C:\Users\presi\.dotnet\dotnet.exe run --urls "http://localhost:5000"
```
Danach im Browser **`http://localhost:5000`** öffnen. Dort stehen bereit:
- **Tab 1:** Teststeuerung & Laufzeitvergleich (100 / 1.000 / 100.000) inkl. der Konsolen-Tabelle (wie `Beispielprint_Laufzeitvergleich(1).png`) und allen Bonus-Varianten (Index, Referencing, `$unwind`, `$jsonSchema`, Cloud/Atlas).
- **Tab 2:** Live-CRUD-Buttons (`INSERT`, `READ/Filter`, `UPDATE`, `DELETE`) direkt auf der `students_embedded` MongoDB-Collection.
- **Tab 3:** Live-Auswertung der `$unwind`-Aggregation vs. SQL-Join sowie die 4 `$jsonSchema`-Negativ-Tests.

### 3. CLI-Benchmark direkt im Terminal ausführen
```powershell
C:\Users\presi\.dotnet\dotnet.exe run -- --cli-benchmark
```

### 4. Automatisierte Unit-Tests ausführen (Schritt 3 - Option A)
```powershell
C:\Users\presi\.dotnet\dotnet.exe test ..\MongoVsSqlProject.Tests\MongoVsSqlProject.Tests.csproj
```

### 5. K6 Lasttest ausführen (Schritt 3 - Option B für Extrapunkte)
Während der Webserver auf `http://localhost:5000` läuft:
```powershell
k6 run k6-benchmark.js
```
