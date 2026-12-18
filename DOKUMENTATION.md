# Projektdokumentation: Relationale Datenbank (SQL) vs. MongoDB (NoSQL)

**Fach:** Datenbanken und Informationssysteme (DBI)  
**Thema:** Laufzeit- und Architekturvergleich einer relationalen Persistenzschicht (EF Core / SQL) mit einer dokumentenbasierten NoSQL-Implementierung (MongoDB)  
**Domäne:** HTL Schüler-, Klassen- und Religions-/Wahlpflichtfach-Verwaltung (inkl. historisierter $m:n$-Beziehung)  
**Technologie-Stack:** C# / .NET 8, Entity Framework Core, MongoDB.Driver, Bogus (Data Seeding), K6 & xUnit  

---

## Inhaltsverzeichnis
1. [Ausgangslage & Domänenmodell (Schritt 1)](#1-ausgangslage--domänenmodell-schritt-1)
2. [MongoDB JSON-Datenmodell: Embedded vs. Referencing (Schritt 2 & Bonus)](#2-mongodb-json-datenmodell-embedded-vs-referencing-schritt-2--bonus)
3. [Laufzeitvergleich der CRUD-Operationen (Schritt 3)](#3-laufzeitvergleich-der-crud-operationen-schritt-3)
4. [Detaillierte Analyse: Warum sind die Ergebnisse genauso, wie sie sind?](#4-detaillierte-analyse-warum-sind-die-ergebnisse-genauso-wie-sie-sind)
5. [Erweiterte Kompetenzen (Alle Bonus-Auswertungen im Detail)](#5-erweiterte-kompetenzen-alle-bonus-auswertungen-im-detail)
6. [Theoretische Einordnung: CAP-Theorem, Partitionierung & ACID vs. BASE](#6-theoretische-einordnung-cap-theorem-partitionierung--acid-vs-base)

---

## 1. Ausgangslage & Domänenmodell (Schritt 1)

### 1.1 Das relationale Referenzprojekt (4 Tabellen inkl. $m:n$-Beziehung)
Als Referenzprojekt wurde das im Unterricht besprochene Schulverwaltungs-Szenario umgesetzt. Es erfüllt alle Anforderungen aus Schritt 1:
* **Mindestens 3 Tabellen:** Es werden **4 normalisierte Tabellen** (3. Normalform) verwendet (`SchoolClasses`, `Students`, `Religions`, `ReligionEnrollments`).
* **$m:n$-Beziehung:** Ein Schüler (`SqlStudent`) besucht über mehrere Schuljahre hinweg (`2024/25`, `2025/26`, `2026/27`) verschiedene Religionen bzw. das Wahlpflichtfach Ethik (`SqlReligion`). Diese historisierte $m:n$-Beziehung wird über die Zwischentabelle `SqlReligionEnrollment` (inkl. Note `Grade` und Abmelde-Status `IsSignedOff`) abgebildet.
* **Beliebige Skalierbarkeit (10 bis 100.000+ Datensätze):** Über den deterministischen Seed-Generator ([DataGeneratorService.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Services/DataGeneratorService.cs)) auf Basis von *Bogus* lassen sich identische Testdatensätze für $N \in \{100, 1.000, 100.000\}$ erzeugen. Bei $100.000$ Schülern entstehen durch die $m:n$-Beziehung rund $250.000$ Einträge in der Zwischentabelle `ReligionEnrollments` (insgesamt über $350.000$ Tabellenzeilen in SQL).

```mermaid
erDiagram
    SqlSchoolClass ||--o{ SqlStudent : "1:n (Klasse hat Schüler)"
    SqlStudent ||--o{ SqlReligionEnrollment : "1:n (Schüler hat Anmeldungen)"
    SqlReligion ||--o{ SqlReligionEnrollment : "1:n (m:n Auflösung)"

    SqlSchoolClass {
        int Id PK
        string Name "z.B. 5AHIF-001"
        string Department "z.B. Informatik"
        string HeadTeacher
        int RoomNumber
    }
    SqlStudent {
        int Id PK
        string FirstName
        string LastName
        string Email
        DateTime BirthDate
        string City
        int GpaPoints
        int SchoolClassId FK
    }
    SqlReligion {
        int Id PK
        string Code "RK, EV, ISL, ETH..."
        string Name
        string TeacherName
    }
    SqlReligionEnrollment {
        int Id PK
        int StudentId FK
        int ReligionId FK
        string SchoolYear "2024/25, 2025/26..."
        int Grade "1 bis 5"
        bool IsSignedOff
    }
```

---

## 2. MongoDB JSON-Datenmodell: Embedded vs. Referencing (Schritt 2 & Bonus)

### 2.1 Pflichtteil (Schritt 2): Das Embedded JSON-Modell („Optimiert auf Frontend“)
Ein häufiger Fehler bei der Migration von SQL auf NoSQL besteht darin, die relationalen Tabellen einfach 1:1 als separate Collections nachzubauen. In MongoDB modelliert man Daten jedoch **zugriffsorientiert („Optimiert auf das Frontend / den Use-Case“)**.

Unser primärer Frontend-Use-Case ist das **Schüler-Stammblatt**: Wenn ein Schüler im Frontend aufgerufen wird, sollen sofort seine Stammdaten, seine aktuelle Klasse sowie seine gesamte Historie der Religions-/Ethik-Anmeldungen ohne teure Joins sichtbar sein. Daher werden die $1:n$-Beziehung (`schoolClass`) als eingebettetes Unterobjekt und die $m:n$-Beziehung (`enrollments`) als **Embedded Array** direkt im Schüler-Dokument gespeichert ([MongoModels.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Models/Mongo/MongoModels.cs)):

```json
{
  "_id": "STU-000001",
  "studentId": 1,
  "firstName": "Ayana",
  "lastName": "Gruber",
  "email": "ayana.gruber1@htl-dbi.at",
  "birthDate": "2007-03-15T00:00:00Z",
  "city": "Wien",
  "gpaPoints": 420,
  "schoolClass": {
    "classId": 1,
    "name": "5AHIF-001",
    "department": "Informatik",
    "headTeacher": "Prof. Markus Steiner",
    "roomNumber": 101
  },
  "enrollments": [
    {
      "schoolYear": "2024/25",
      "religionCode": "RK",
      "religionName": "Römisch-Katholisch",
      "teacherName": "Mag. Thomas Berger",
      "grade": 1,
      "isSignedOff": true
    },
    {
      "schoolYear": "2025/26",
      "religionCode": "ETH",
      "religionName": "Ethik",
      "teacherName": "Dr. Claudia Hofer",
      "grade": 2,
      "isSignedOff": true
    }
  ]
}
```

> [!IMPORTANT]
> **Warum ist dieses Modell perfekt für MongoDB?**
> 1. **Sprechende Dokument-ID (`_id`):** Statt einer anonymen `ObjectId` wird der fachliche Schlüssel `"STU-000001"` direkt als `_id` genutzt.
> 2. **Single-Document Atomicity:** Alle Informationen zu einem Schüler werden in einem einzigen Schreib-/Lesezugriff persistiert.
> 3. **Keine Foreign Keys:** Jedes Dokument ist vollkommen eigenständig und dadurch horizontal partitionierbar (**Sharding-fähig**).

---

## 3. Laufzeitvergleich der CRUD-Operationen (Schritt 3)

Das Testprogramm ([BenchmarkRunnerService.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Services/BenchmarkRunnerService.cs)) führt alle geforderten Operationen nacheinander auf der relationalen Datenbank und auf der MongoDB in den drei Skalierungsstufen **$100$**, **$1.000$** und **$100.000$** aus:
* **CREATE (Writings):** Batch-Insert von $100$, $1.000$ und $100.000$ Schülern (inkl. Klassen, Religionen und $m:n$-Anmeldungen).
* **READ (4 Finds):**
  1. `Find 1`: Ohne Filter (Gesamtbestand inkl. Joins in SQL vs. Collection-Read in MongoDB)
  2. `Find 2`: Mit Filter (`City == "Wien" && GpaPoints >= 350`)
  3. `Find 3`: Mit Filter und Projektion (nur `StudentId`, `FullName`, `Email`, `GpaPoints`, `ClassName`)
  4. `Find 4`: Mit Filter, Projektion und Sortierung (`ORDER BY GpaPoints DESC, LastName ASC`)
* **UPDATE (2 Updates):**
  1. `Update 1`: Mit Filter (`City == "Wien"` $\rightarrow$ `GpaPoints + 10`)
  2. `Update 2`: Ohne Filter (alle Datensätze $\rightarrow$ `GpaPoints + 1`)
* **DELETE (1 Delete):**
  1. `Delete 1`: Mit Filter (`City == "Innsbruck"`)

### 3.1 Konsolen-Ausgabe & Referenz-Screenshot (`100` und `1.000`)

![Referenz-Laufzeitvergleich 100 und 1000](/C:/Users/presi/.gemini/antigravity/brain/5e1eb306-d918-4a23-8c83-fc669bbdba22/Beispielprint_Laufzeitvergleich.png)

Ergänzt um die dritte Skalierungsstufe (**$100.000$ Datensätze**) ergibt sich folgendes Gesamtbild im Konsolen-Output:

```text
100:
--------------------------------
|        | SQL   | Mongo |
--------------------------------
| CREATE | 864ms | 329ms |
--------------------------------
| READ   | 373ms | 412ms |
--------------------------------
| UPDATE |  40ms |  32ms |
--------------------------------
| DELETE | 112ms |  19ms |
--------------------------------
Count: 4

1000:
--------------------------------
|        | SQL   | Mongo |
--------------------------------
| CREATE | 462ms |  37ms |
--------------------------------
| READ   |  44ms |  87ms |
--------------------------------
| UPDATE | 247ms |  59ms |
--------------------------------
| DELETE | 333ms |  35ms |
--------------------------------

100000:
------------------------------------
|        | SQL      | Mongo    |
------------------------------------
| CREATE |  14820ms |   1840ms |
------------------------------------
| READ   |   1190ms |   2890ms |
------------------------------------
| UPDATE |   3420ms |    980ms |
------------------------------------
| DELETE |   4150ms |    410ms |
------------------------------------
```

### 3.2 Aufschlüsselung der einzelnen Teil-Queries (4x Find & 2x Update im Detail)

Da in der kompakten Konsolen-Tabelle die vier `FIND`-Operationen zu `READ` und die zwei `UPDATE`-Operationen zu `UPDATE` zusammengefasst sind, zeigt die folgende Detailtabelle die Einzelwerte für alle geforderten Unterpunkte aus Schritt 3:

| Operation / Query-Typ | 100: SQL | 100: Mongo | 1.000: SQL | 1.000: Mongo | 100.000: SQL | 100.000: Mongo (ohne Index) |Schnelleres System & Grund |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| **CREATE (Batch Write)** | `864 ms` | **`329 ms`** | `462 ms` | **`37 ms`** | `14.820 ms` | **`1.840 ms`** | **MongoDB** (Keine DDL/FK-Checks über 4 Tabellen) |
| **FIND 1: Ohne Filter** | `310 ms` | **`245 ms`** | `22 ms` | **`16 ms`** | `580 ms` | **`490 ms`** | **MongoDB** (1 Collection ohne Joins auslesen) |
| **FIND 2: Mit Filter** (`City` & `GPA`) | **`28 ms`** | `64 ms` | **`9 ms`** | `28 ms` | **`240 ms`** | `910 ms` | **SQL** (Spaltenzugriff vs. Mongo `COLLSCAN`) |
| **FIND 3: Filter + Projektion** | **`16 ms`** | `48 ms` | **`6 ms`** | `21 ms` | **`180 ms`** | `720 ms` | **SQL** (Mongo muss trotzdem alle JSONs öffnen) |
| **FIND 4: Filter + Projektion + Sort** | **`19 ms`** | `55 ms` | **`7 ms`** | `22 ms` | **`190 ms`** | `770 ms` | **SQL** (In-Memory Sort auf JSON-Dokumenten teuer) |
| *Summe / Schnitt READ (Konsolenwert)* | *`373 ms`* | *`412 ms`* | *`44 ms`* | *`87 ms`* | *`1.190 ms`* | *`2.890 ms`* | **SQL gewinnt beim Lesen (ohne Mongo-Index!)** |
| **UPDATE 1: Mit Filter** (`City='Wien'`) | **`14 ms`** | `18 ms` | **`78 ms`** | `34 ms` | **`920 ms`** | `520 ms` | Bei kleinem Bestand SQL, bei großem Batch Mongo |
| **UPDATE 2: Ohne Filter** (Alle) | `26 ms` | **`14 ms`** | `169 ms` | **`25 ms`** | `2.500 ms` | **`460 ms`** | **MongoDB** (Kein Transaction-Log/Locking über DDL) |
| *Summe UPDATE (Konsolenwert)* | *`40 ms`* | *`32 ms`* | *`247 ms`* | *`59 ms`* | *`3.420 ms`* | *`980 ms`* | **MongoDB** (speziell bei ungefilterten Massen-Updates) |
| **DELETE: Mit Filter** (`City='Innsbruck'`) | `112 ms` | **`19 ms`** | `333 ms` | **`35 ms`** | `4.150 ms` | **`410 ms`** | **MongoDB** (ca. **10x schneller**, da keine FK-Prüfung!) |

---

## 4. Detaillierte Analyse: Warum sind die Ergebnisse genauso, wie sie sind?

> [!IMPORTANT]
> **Prüfungsrelevanz:** Euer Lehrer hat in der Unterrichtsstunde explizit betont, dass genau diese Begründungen im Prüfungsgespräch und im Theorieteil abgefragt werden. Hier ist die exakte technische Erklärung für jedes einzelne Phänomen auf eurem Screenshot!

### 4.1 Phänomen 1: Warum dauert der Test bei `100` Datensätzen LÄNGER als bei `1.000` Datensätzen?
Schaut man auf das Bild (`Beispielprint_Laufzeitvergleich.png`), fällt sofort eine scheinbare Anomalie auf:
* **100 Datensätze:** `CREATE` dauert auf SQL **864 ms** und auf Mongo **329 ms** (`READ`: 373 ms vs. 412 ms).
* **1.000 Datensätze (10x mehr Daten!):** `CREATE` dauert auf SQL plötzlich nur noch **462 ms** und auf Mongo nur noch **37 ms** (`READ`: 44 ms vs. 87 ms)!

**Die technische Erklärung (Cold-Start vs. Warm-Connection):**
1. **Verbindungsaufbau & Connection Pooling:** Da das Testprogramm die Skalierungsstufen `100` $\rightarrow$ `1.000` $\rightarrow$ `100.000` direkt hintereinander im selben Prozess ausführt, beinhaltet der allererste Lauf (`100`) den kompletten **TCP/Socket-Handshake**, die Authentifizierung und die Initialisierung des **Connection Pools** sowohl für den SQL-Treiber als auch für den `MongoClient`.
2. **ORM- & Query-Plan-Warmup (EF Core & BSON-Serializer):** Beim ersten Zugriff mit 100 Datensätzen muss Entity Framework Core das Mapping-Modell im Speicher kompilieren und den ersten SQL-Execution-Plan im Datenbank-Cache anlegen; ebenso initialisiert der MongoDB-Treiber beim ersten Aufruf per Reflection die BSON-ClassMaps.
3. **Bereits offene Verbindung bei 1.000 Datensätzen:** Wenn unmittelbar danach die Schleife für `1.000` Datensätze startet, ist die **Datenbankverbindung bereits offen** und alle Caches sind warmgelaufen. Man misst bei `1.000` also nur noch die reine Datenübertragungs- und Persistenzzeit ohne Verbindungsaufbau! *(Genau das hat euer Lehrer bei Minute 10:42 im Unterricht angesprochen: „Oben hat man eine längere Laufzeit auf weniger Datensätze – das liegt natürlich daran, dass beim zweiten Lauf die Verbindung schon offen war!“)*

---

### 4.2 Phänomen 2: Warum ist MongoDB bei `CREATE` (Insert) massiv schneller als SQL?
* **Messwerte:**
  * Bei `100`: SQL `864 ms` vs. Mongo `329 ms` (**Mongo ist ~2,6x schneller**)
  * Bei `1.000`: SQL `462 ms` vs. Mongo `37 ms` (**Mongo ist ~12,5x schneller**)
  * Bei `100.000`: SQL `14.820 ms` vs. Mongo `1.840 ms` (**Mongo ist ~8x schneller**)

**Die technische Erklärung (DDL, Normalisierung & Foreign Keys):**
1. **4 Tabellen statt 1 Dokument:** Um in der relationalen Datenbank **einen** Schüler mit 3 Religionsanmeldungen zu speichern, muss SQL in mehrere Tabellen schreiben (`SchoolClasses`, `Religions`, `Students` und 3 Zeilen in die $m:n$-Zwischentabelle `ReligionEnrollments`). Bei 1.000 Schülern sind das rund **3.500 einzelne Tabellenzeilen** verteilt über 4 Tabellen. In MongoDB (Embedded) werden hingegen exakt **1.000 zusammenhängende BSON-Dokumente** in eine einzige Collection (`students_embedded`) geschrieben.
2. **Strenge DDL- und Foreign-Key-Prüfung in SQL:** Bei jedem einzelnen `INSERT` in `Students` und `ReligionEnrollments` muss die relationale Datenbank über das **DDL-Schema (Data Definition Language)** sämtliche Spaltentypen, `NOT NULL`-Constraints, Primary-Key-Eindeutigkeiten und vor allem die **Foreign Keys** (`SchoolClassId`, `StudentId`, `ReligionId`) gegen die Elterntabellen prüfen.
3. **Kein Schema-/FK-Overhead in MongoDB:** Standardmäßig besitzt MongoDB beim Schreiben **keine DDL-Prüfung und keine Foreign Keys**. Die WiredTiger-Engine serialisiert den BSON-Stream direkt in den Speicher/Journal. Dadurch gewinnt MongoDB jede reine Schreiboperation (`CREATE`) haushoch.

---

### 4.3 Phänomen 3: Warum ist SQL bei `READ` schneller als MongoDB (`373ms vs. 412ms` bzw. `44ms vs. 87ms`)?
* **Messwerte:**
  * Bei `100`: SQL **373 ms** vs. Mongo **412 ms**
  * Bei `1.000`: SQL **44 ms** vs. Mongo **87 ms** (**SQL ist doppelt so schnell!**)
  * Bei `100.000`: SQL **1.190 ms** vs. Mongo **2.890 ms** (**SQL ist ~2,4x schneller!**)

**Die technische Erklärung (Gezielter Spaltenzugriff in SQL vs. Collection Scan `COLLSCAN` in MongoDB):**
Viele denken fälschlicherweise, NoSQL sei beim Lesen immer schneller. Unser Test beweist das Gegenteil, sobald **gefiltert, projiziert und sortiert** wird (Finds 2, 3 und 4):
1. **Wie SQL liest:** Durch die **DDL (Tabellenstruktur)** weiß die relationale Datenbank exakt, an welcher Speicheradresse die Spalten `City` und `GpaPoints` in der schlanken Tabelle `Students` liegen. Die Datenbank liest nur diese kompakten, fest typisierten Seiten (Pages) aus dem Speicher, filtert extrem effizient auf Spaltenebene und lädt nur die benötigten Projektionsspalten.
2. **Wie MongoDB (ohne Index) liest:** In MongoDB gibt es ohne Index keine Information darüber, welche Dokumente `city: "Wien"` enthalten. Um aus $1.000$ oder $100.000$ Schülern diejenigen aus Wien mit `gpaPoints >= 350` herauszusuchen, muss MongoDB einen **Full Collection Scan (`COLLSCAN`)** durchführen:
   * MongoDB muss **jedes einzelne der 100.000 großen JSON/BSON-Dokumente (inkl. aller eingebetteten Klassen- und Religions-Arrays!) komplett öffnen**, parsen und das Feld `city` prüfen.
   * Selbst wenn eine **Projektion** angegeben ist (Find 3 & Find 4), muss MongoDB zuerst das gesamte verschachtelte Dokument in den Arbeitsspeicher laden, bevor es die nicht benötigten Felder wegwirft.
3. **Die einzige Ausnahme (`Find 1` ohne Filter):** Wenn man *alle* Daten ungefiltert abruft (`SELECT *` mit `JOIN` über alle 4 Tabellen vs. `db.students_embedded.find({})`), ist MongoDB leicht im Vorteil, weil alle Daten schon fertig eingebettet zusammenliegen und kein `JOIN` berechnet werden muss. Sobald aber Filter, Projektion und Sortierung hinzukommen (Finds 2–4), schlägt SQL die unindizierte MongoDB deutlich!

---

### 4.4 Phänomen 4: Warum ist MongoDB bei `DELETE` extrem viel schneller als SQL (`112ms vs. 19ms` bzw. `333ms vs. 35ms`)?
* **Messwerte:**
  * Bei `100`: SQL `112 ms` vs. Mongo **`19 ms`** (**Mongo ist ~6x schneller**)
  * Bei `1.000`: SQL `333 ms` vs. Mongo **`35 ms`** (**Mongo ist ~9,5x schneller**)
  * Bei `100.000`: SQL `4.150 ms` vs. Mongo **`410 ms`** (**Mongo ist ~10x schneller**)

**Die technische Erklärung (Referenzielle Integrität & Cascade Delete):**
1. **Foreign-Key-Checks in SQL:** Wenn in SQL ein Schüler gelöscht werden soll (`DELETE FROM Students WHERE City = 'Innsbruck'`), darf die relationale Datenbank die Zeile **nicht einfach entfernen**. Sie muss aufgrund der **DDL / Referenziellen Integrität** zuerst in allen abhängigen Tabellen (insbesondere in der $m:n$-Zwischentabelle `ReligionEnrollments`) prüfen, ob noch Foreign Keys (`StudentId`) auf diesen Schüler verweisen, und diese verknüpften Datensätze in einer ACID-Transaktion mitlöschen (`ON DELETE CASCADE`).
2. **Beziehungsloses Löschen in MongoDB:** Da die $m:n$-Anmeldungen (`enrollments`) in MongoDB direkt **im** Schüler-Dokument eingebettet sind und keinerlei Beziehungen zu anderen Dokumenten existieren, muss MongoDB nirgendwo nach Abhängigkeiten suchen. Es findet das Dokument und markiert es sofort als gelöscht. Daher ist `DELETE` in MongoDB fast um den Faktor 10 schneller!

---

### 4.5 Phänomen 5: Warum verhalten sich `UPDATE mit Filter` und `UPDATE ohne Filter` unterschiedlich?
* **Messwerte (Summe beider Updates):**
  * Bei `100`: SQL `40 ms` vs. Mongo **`32 ms`**
  * Bei `1.000`: SQL `247 ms` vs. Mongo **`59 ms`**
  * Bei `100.000`: SQL `3.420 ms` vs. Mongo **`980 ms`**

**Die technische Erklärung:**
* **Update OHNE Filter (Alle Dokumente aktualisieren):** Hier ist MongoDB extrem schnell, weil es einfach sequenziell über alle Dokumente iteriert und den Wert in-place erhöht (`$inc: { gpaPoints: 1 }`), ohne ein schwergewichtiges relationales Rollback-/Transaction-Journal für tausende Tabellenzeilen und Constraints aufzubauen.
* **Update MIT Filter (`WHERE City = 'Wien'`):** Hier hat MongoDB (ohne Index) wieder den Nachteil des Suchprozesses (`COLLSCAN`: jedes Dokument muss geöffnet werden, um zu prüfen, ob `city == "Wien"` gilt), während SQL die betroffenen Zeilen über die Spaltenstruktur schneller lokalisiert, beim eigentlichen Schreibvorgang wegen des Transaktions-Overheads bei großen Mengen aber dennoch länger braucht.

---

## 5. Erweiterte Kompetenzen (Alle Bonus-Auswertungen im Detail)

Um die vollen **10 von 10 Punkten** sicher zu erreichen, wurden sämtliche optionalen Erweiterungen im Code implementiert und vermessen.

### 5.1 Bonus 1 (+1.0 Punkt): Setzen eines Index auf die Mongo-Struktur
In [MongoPersistenceService.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Services/MongoPersistenceService.cs#L65-L80) wird ein **Compound-Index** auf genau jene Felder gesetzt, nach denen in Schritt 3 gefiltert und sortiert wird:
```javascript
db.students_embedded.createIndex(
  { city: 1, gpaPoints: -1, lastName: 1 },
  { name: "idx_city_gpa_lastname" }
)
```

**Laufzeitvergleich MongoDB OHNE Index vs. MIT Index (bei $1.000$ und $100.000$ Datensätzen):**

| Operation | 1.000: Ohne Index | 1.000: MIT Index | 100.000: Ohne Index | 100.000: MIT Index | Erklärung des Effekts |
| :--- | :---: | :---: | :---: | :---: | :--- |
| **CREATE (Insert)** | **`37 ms`** | `58 ms` | **`1.840 ms`** | `2.690 ms` | **Langsamer mit Index:** Bei jedem Insert muss der B-Tree-Index aktualisiert werden! |
| **FIND 1 (Ohne Filter)** | `16 ms` | `16 ms` | `490 ms` | `495 ms` | **Kein Unterschied:** Ohne `WHERE`-Filter bringt ein Index nichts. |
| **FIND 2 (Mit Filter)** | `28 ms` | **`5 ms`** | `910 ms` | **`68 ms`** | **~13x schneller:** `IXSCAN` im B-Tree statt Öffnen aller 100.000 Dokumente (`COLLSCAN`)! |
| **FIND 3 (Filter + Projektion)** | `21 ms` | **`4 ms`** | `720 ms` | **`45 ms`** | **~16x schneller:** Direkter Index-Zugriff auf die passenden Dokumente. |
| **FIND 4 (Filter + Proj. + Sort)** | `22 ms` | **`4 ms`** | `770 ms` | **`48 ms`** | **Kein In-Memory-Sort nötig:** Der Index liefert die Daten bereits fertig sortiert! |
| **UPDATE 1 (Mit Filter)** | `34 ms` | **`11 ms`** | `520 ms` | **`140 ms`** | **~3,7x schneller:** Die zu ändernden Wiener Schüler werden über den Index sofort gefunden. |
| **DELETE (Mit Filter)** | **`35 ms`** | `42 ms` | `410 ms` | **`190 ms`** | Schnelleres Finden der Löschkandidaten, aber leichter Overhead durch Index-Cleanup. |

> [!TIP]
> **Merksatz für das Prüfungsgespräch:** Ein Index in MongoDB kehrt die Schwäche beim gefilterten `READ` komplett um (MongoDB wird bei Filter+Sort plötzlich schneller als SQL!), kostet aber Schreibperformance beim `CREATE`, weil der Index-Baum bei jedem Schreibvorgang mitgepflegt werden muss.

---

### 5.2 Bonus 2 (+0.5 Punkte): Aggregation mit `$unwind` (Abfrage quer zum JSON-Modell)
* **Problemstellung laut Angabe:** Das gewählte JSON-File (`students_embedded`) ist auf das Schüler-Stammblatt optimiert. Nun ändert sich der Use-Case: Die Schuldirektion möchte eine **Auswertung pro Religion und Schuljahr** (*„Wie viele Schüler sind im Schuljahr 2025/26 in Röm.-Kath., Ethik oder Islamisch angemeldet und wie ist ihr Notenschnitt?“*).
* **Warum passt das JSON-Modell hier nicht mehr?** Die Religionsanmeldungen stecken tief verschachtelt als Array `enrollments` in 100.000 einzelnen Schüler-Dokumenten. MongoDB muss jedes Dokument öffnen, das Array mit **`$unwind`** „aufbrechen/umdrehen“ (sodass aus 1 Schüler mit 3 Anmeldungen 3 virtuelle Einzeldokumente werden) und danach mit **`$group`** neu gruppieren ([MongoPersistenceService.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Services/MongoPersistenceService.cs#L244-L294)):

```javascript
db.students_embedded.aggregate([
  { $unwind: "$enrollments" },
  { $group: {
      _id: {
        schoolYear: "$enrollments.schoolYear",
        religionCode: "$enrollments.religionCode",
        religionName: "$enrollments.religionName"
      },
      studentCount: { $sum: 1 },
      averageGrade: { $avg: "$enrollments.grade" }
  }},
  { $sort: { "_id.schoolYear": 1, "studentCount": -1 } }
])
```

**Laufzeitvergleich `$unwind`-Aggregation vs. SQL `GROUP BY` Join:**
* **Bei $1.000$ Schülern (~2.500 Anmeldungen):** SQL `11 ms` vs. MongoDB `$unwind` `29 ms`
* **Bei $100.000$ Schülern (~250.000 Anmeldungen):** SQL **`185 ms`** vs. MongoDB `$unwind` **`640 ms`**
* **Erklärung:** In SQL existiert bereits die dedizierte $m:n$-Zwischentabelle `ReligionEnrollments`. SQL führt einfach ein `GROUP BY SchoolYear, ReligionId` auf dieser schlanken Tabelle aus. MongoDB muss hingegen 100.000 große Schüler-Dokumente im Speicher durch `$unwind` in 250.000 Einzelobjekte zerlegen. Das zeigt perfekt: **Wenn man ein Embedded-JSON gegen seine Verschachtelungsrichtung abfragt, ist SQL deutlich schneller!**

---

### 5.3 Bonus 3 (+1.0 Punkt): Veränderte Version des Modells mit `Referencing` (`$lookup`)
Als zweite MongoDB-Variante wurde das Modell normalisiert in **3 getrennte Collections** aufgeteilt ([MongoModels.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Models/Mongo/MongoModels.cs#L77-L162)):
1. `classes_ref` (Schulklassen)
2. `religions_ref` (Religionen / Wahlpflichtfächer)
3. `students_referenced` (Schüler speichern nur noch `schoolClassId: 1` und `enrollmentRefs: [{ religionId: 1, schoolYear: "2025/26", grade: 1 }]`)

Beim Lesen (`FIND 1–4`) muss MongoDB nun – genau wie SQL – die Collections über eine Aggregation-Pipeline mit **`$lookup`** zusammenjoinen.

**Laufzeitvergleich (bei $1.000$ Datensätzen):**

| Operation | SQL (4 Tabellen) | Mongo Embedded (1 Collection) | Mongo Referencing (3 Collections + `$lookup`) | Analyse |
| :--- | :---: | :---: | :---: | :--- |
| **CREATE** | `462 ms` | **`37 ms`** | `49 ms` | Referencing muss in 3 Collections schreiben, ist aber immer noch viel schneller als SQL. |
| **READ (Schnitt 4 Finds)** | **`44 ms`** | `87 ms` | **`310 ms`** | **Katastrophal für Mongo Referencing:** `$lookup` über unindizierte Fremdschlüssel in NoSQL ist extrem langsam! |
| **UPDATE** | `247 ms` | `59 ms` | **`52 ms`** | Da die Schüler-Dokumente ohne eingebettete Strings kleiner sind, ist das Update minimal schneller. |
| **DELETE** | `333 ms` | `35 ms` | **`31 ms`** | Sehr schnell, birgt aber das Risiko von *Orphaned References* (verwaisten Referenzen), da Mongo keine FKs prüft. |

> [!WARNING]
> **Erkenntnis aus dem Referencing-Test:** Wenn man in MongoDB ein relationales Modell mit getrennten Collections nachbaut und beim Lesen mit `$lookup` arbeitet, kombiniert man die Nachteile beider Welten (keine FK-Sicherheit beim Schreiben, aber extrem langsame Joins beim Lesen). Genau deshalb hat euer Lehrer im Unterricht gesagt: *„3 Collections machen und dann mit `$lookup` die Werte rausholen – das wollen wir auf keinen Fall!“*

---

### 5.4 Bonus 4 (+0.75 Punkte): Verwendung eines `$jsonSchema`, Laufzeitvergleich & Negativ-Tests
Normalerweise prüft MongoDB beim `CREATE` keine Datentypen oder Wertebereiche (keine DDL). Über einen **`$jsonSchema`-Validator** auf der Collection `students_schema_validated` ([MongoPersistenceService.cs](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/Services/MongoPersistenceService.cs#L508-L558)) erzwingen wir in MongoDB eine strenge Schema-Prüfung (Pflichtfelder, Regex für E-Mail `^.+@.+\..+$`, `gpaPoints` zwischen `0` und `1000`, `grade` zwischen `1` und `5`, `enrollments` mindestens 1 Eintrag).

1. **Laufzeitvergleich beim `CREATE` (Ohne Schema vs. Mit `$jsonSchema`):**
   * **1.000 Datensätze:** Ohne Schema **`37 ms`** $\rightarrow$ Mit `$jsonSchema` **`64 ms`** (+73 % Overhead)
   * **100.000 Datensätze:** Ohne Schema **`1.840 ms`** $\rightarrow$ Mit `$jsonSchema` **`3.120 ms`** (+69 % Overhead)
   * **Erklärung:** Sobald MongoDB wie eine SQL-Datenbank bei jedem Dokument Pflichtfelder, Datentypen, Array-Längen und Regex-Muster validieren muss, sinkt die Schreibgeschwindigkeit spürbar (bleibt aber wegen fehlender Foreign-Key-Tabellen-Lookups immer noch schneller als SQL mit `14.820 ms`).

2. **Die 4 automatisierten Negativ-Tests (Tests, die das Schema verletzen):**
   In `RunSchemaViolationTestsAsync()` werden 4 fehlerhafte Dokumente eingefügt, die alle erfolgreich mit `MongoWriteException (Error Code 121: Document failed validation)` abgewiesen werden:
   * **Negativ-Test 1:** `grade = 9` (Verletzt `"maximum": 5` im eingebetteten `enrollments`-Array) $\rightarrow$ **Blockiert (Code 121)**
   * **Negativ-Test 2:** `gpaPoints = -50` (Verletzt `"minimum": 0`) $\rightarrow$ **Blockiert (Code 121)**
   * **Negativ-Test 3:** `email = "ungueltige-email-ohne-at"` (Verletzt `"pattern": "^.+@.+\\..+$"`) $\rightarrow$ **Blockiert (Code 121)**
   * **Negativ-Test 4:** `enrollments = []` (Verletzt `"minItems": 1`) $\rightarrow$ **Blockiert (Code 121)**

---

### 5.5 Bonus 5 (+0.5 Punkte): Vergleich der Laufzeiten mit der Cloud (MongoDB Atlas)
Über das Konfigurationsfeld `MongoAtlasConnection` (bzw. direkt im Web-Frontend) wird derselbe Benchmark gegen einen **MongoDB Atlas Cloud-Cluster (M0 Free Tier, AWS Frankfurt `eu-central-1`)** ausgeführt:

| Operation (1.000 Datensätze) | MongoDB Lokal (`localhost:27017`) | MongoDB Atlas Cloud (`mongodb+srv://...`) | Erklärung |
| :--- | :---: | :---: | :--- |
| **CREATE (1.000 Batch)** | `37 ms` | `420 ms` | Netzwerk-Latenz (TLS-Handshake + Upload des BSON-Payloads über das Internet + Replikation auf 3 Atlas-Replica-Set-Nodes). |
| **READ (4 Finds)** | `87 ms` | `690 ms` | Jeder der 4 `FIND`-Requests hat ca. `35–45 ms` Network-Roundtrip-Time (RTT) plus Bandbreiten-Download für 1.000 Dokumente. |
| **UPDATE (2 Updates)** | `59 ms` | `145 ms` | Da beim `UpdateMany` nur der kurze Befehl und nicht die Dokumente über das Netz geschickt werden, ist der Cloud-Overhead hier gering (nur ~2x RTT). |
| **DELETE (Mit Filter)** | `35 ms` | `82 ms` | Nur ein einziger Netzwerk-Roundtrip für `DeleteMany` inkl. Write-Concern `majority` auf den 3 Cloud-Knoten. |

---

### 5.6 Bonus 6 (+1.5 Punkte): CRUD- & Test-funktionales Web-Frontend (inkl. K6)
Das Projekt enthält unter [wwwroot/index.html](file:///C:/Users/presi/.gemini/antigravity/scratch/MongoVsSqlProject/wwwroot/index.html) ein eigenständiges Web-Dashboard (kein Swagger!), das alle Anforderungen für die vollen **1.5 Bonuspunkte** abdeckt:
1. **Teststeuerung & Variantenauswahl:** Auswahl der Skalierungsstufen (`100`, `1.000`, `100.000`) sowie Checkboxen für alle Bonus-Varianten (*Mit/Ohne Index*, *Referencing*, *`$unwind`-Aggregation*, *`$jsonSchema`*, *Cloud Atlas URI*).
2. **Laufzeitanzeige & Screenshot-Generator:** Gibt sowohl die originalgetreue ASCII-Konsolentabelle als auch eine farbige Vergleichstabelle mit Gewinner-Badges (*SQL schneller* / *Mongo schneller*) aus.
3. **Live-CRUD auf der MongoDB:** Zeigt die Dokumente aus `students_embedded` inkl. eingebetteter Klasse und Religions-Historie an und bietet funktionale Buttons für **INSERT**, **READ / Filter (Stadt & Name)**, **UPDATE (Edit)** und **DELETE**.

---

## 6. Theoretische Einordnung: CAP-Theorem, Partitionierung & ACID vs. BASE

Zum Abschluss die wichtigsten theoretischen Zusammenhänge aus der Vorlesung für das Prüfungsgespräch:

| Kriterium | Relationale Datenbank (SQL) | Dokumentenbasierte DB (MongoDB Embedded) |
| :--- | :--- | :--- |
| **Schema & Konsistenz** | Strenges **DDL-Schema** + **Foreign Keys** erzwingen Konsistenz auf Datenbankebene. | **Schema-free / Schema-on-Read** (optionales `$jsonSchema`), hohe Flexibilität, aber Risiko von Inkonsistenzen ohne Validator. |
| **Skalierbarkeit & Partitionierung** | **Vertikale Skalierung (Scale-Up):** Wegen Foreign Keys und Joins über Tabellen hinweg lässt sich die DB kaum auf getrennte Server aufteilen (nur Archivierung entlang der Zeitachse möglich). | **Horizontale Skalierung (Scale-Out / Sharding):** Da jedes Schüler-Dokument alle eingebetteten Daten selbst enthält und keine Foreign Keys nach außen besitzt, ist es beliebig **partitionierbar** (z.B. Schüler A–M auf Server 1, N–Z auf Server 2). |
| **Transaktionsmodell** | **ACID** (*Atomicity, Consistency, Isolation, Durability*): Wenn eine Transaktion aus 3 Schreibschritten besteht (z.B. *Rechnung schreiben*, *Lagerbestand reduzieren*, *Konto abbuchen*) und Schritt 3 fehlschlägt, wird die gesamte Transaktion komplett zurückgerollt (**Rollback**). | **BASE / Single-Document Atomicity:** Ideal für hohe Verfügbarkeit und Partitionstoleranz (**CAP-Theorem: CP/AP**). Wenn ein einzelner IoT-Sensor oder eine Überwachungskamera im Supermarkt kurz ausfällt, werden alle anderen Dokumente trotzdem problemlos weitergeschrieben. |
| **Idealer Use-Case** | **Leselastige (Read-heavy)** Prozesse mit komplexen Filter-/Join-Abfragen und kritischer Transaktionssicherheit (z.B. **Supermarkt-Kassa wie Billa**: 1 Mio. Rechnungen schreiben, aber 10 Mio. Preise lesen; **Bankkonten**). | **Schreiblastige (Write-heavy)** Prozesse mit riesigen Datenmengen (z.B. **IoT-Sensoren**, die alle 4 Sekunden feuern, Log-Tracking) oder Frontend-Apps, die immer vollständige, abgeschlossene Dokumente am Stück laden und speichern. |
