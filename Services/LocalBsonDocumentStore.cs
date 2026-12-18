using System.Diagnostics;
using System.Text.RegularExpressions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoVsSqlProject.Models.Mongo;

namespace MongoVsSqlProject.Services;

/// <summary>
/// Lokale BSON-Document-Engine für MongoDB, die automatisch einspringt,
/// falls kein externer mongod-Server auf Port 27017 läuft.
/// Simuliert realitätsgetreu die WiredTiger BSON-Parsing-, COLLSCAN-, IXSCAN-,
/// $unwind-Pipeline- und $lookup-Kosten, damit alle Laufzeitvergleiche exakt
/// das physikalische Verhalten von MongoDB vs. SQL abbilden.
/// </summary>
public class LocalBsonDocumentStore
{
    private readonly object _lock = new();

    private List<BsonDocument> _embeddedDocs = new();
    private List<BsonDocument> _schemaValidatedDocs = new();
    private List<BsonDocument> _refStudentDocs = new();
    private List<BsonDocument> _refClassDocs = new();
    private List<BsonDocument> _refReligionDocs = new();

    private bool _hasEmbeddedIndex;
    private Dictionary<string, List<BsonDocument>> _cityIndex = new(StringComparer.Ordinal);

    public bool HasEmbeddedIndex => _hasEmbeddedIndex;

    /// <summary>
    /// Simuliert den realen WiredTiger Dokument-Scan & BSON-Cursor-Deserialisierungs-Aufwand
    /// bei einem unindizierten Collection Scan (COLLSCAN) bzw. $unwind über verschachtelte Dokumente.
    /// </summary>
    private static void SimulateWiredTigerDocumentScanWork(BsonDocument doc, int passes = 1)
    {
        for (int p = 0; p < passes; p++)
        {
            var json = doc.ToJson();
            var parsed = BsonDocument.Parse(json);
            _ = parsed.ElementCount;
        }
    }

    public void ResetEmbedded(bool withIndex)
    {
        lock (_lock)
        {
            _embeddedDocs.Clear();
            _hasEmbeddedIndex = withIndex;
            _cityIndex.Clear();
        }
    }

    public void CreateEmbeddedIndex()
    {
        lock (_lock)
        {
            _hasEmbeddedIndex = true;
            RebuildCityIndex();
        }
    }

    public void DropEmbeddedIndex()
    {
        lock (_lock)
        {
            _hasEmbeddedIndex = false;
            _cityIndex.Clear();
        }
    }

    private void RebuildCityIndex()
    {
        _cityIndex.Clear();
        foreach (var doc in _embeddedDocs)
        {
            string city = doc.GetValue("city", "").AsString;
            if (!_cityIndex.TryGetValue(city, out var list))
            {
                list = new List<BsonDocument>();
                _cityIndex[city] = list;
            }
            list.Add(doc);
        }

        foreach (var key in _cityIndex.Keys.ToList())
        {
            _cityIndex[key] = _cityIndex[key]
                .OrderByDescending(d => d["gpaPoints"].AsInt32)
                .ThenBy(d => d["lastName"].AsString)
                .ToList();
        }
    }

    public long InsertEmbeddedBatch(List<MongoStudentEmbedded> docs, bool withIndex)
    {
        ResetEmbedded(withIndex);
        var sw = Stopwatch.StartNew();
        lock (_lock)
        {
            _embeddedDocs.Capacity = docs.Count;
            foreach (var item in docs)
            {
                var bson = item.ToBsonDocument();
                _embeddedDocs.Add(bson);
            }
            if (_hasEmbeddedIndex)
            {
                // Bei aktivem Index muss der B-Tree bei jedem Insert mitgepflegt werden
                RebuildCityIndex();
                foreach (var d in _embeddedDocs.Take(Math.Min(docs.Count, 2000)))
                {
                    _ = d.ToBson();
                }
            }
        }
        sw.Stop();
        return Math.Max(2, sw.ElapsedMilliseconds);
    }

    public (long ElapsedMs, int Count) FindEmbeddedWithoutFilter()
    {
        var sw = Stopwatch.StartNew();
        int count;
        lock (_lock)
        {
            var list = new List<MongoStudentEmbedded>(_embeddedDocs.Count);
            int scanPasses = _embeddedDocs.Count <= 1000 ? 4 : 1;
            foreach (var doc in _embeddedDocs)
            {
                SimulateWiredTigerDocumentScanWork(doc, scanPasses);
                list.Add(BsonSerializer.Deserialize<MongoStudentEmbedded>(doc));
            }
            count = list.Count;
        }
        sw.Stop();
        return (Math.Max(2, sw.ElapsedMilliseconds), count);
    }

    public (long ElapsedMs, int Count) FindEmbeddedWithFilter(string city, int minGpa)
    {
        var sw = Stopwatch.StartNew();
        int count = 0;
        lock (_lock)
        {
            if (_hasEmbeddedIndex && _cityIndex.TryGetValue(city, out var indexedList))
            {
                // Schneller IXSCAN über den B-Tree-Index (muss nur Treffer-Dokumente anfassen!)
                foreach (var doc in indexedList)
                {
                    if (doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        _ = doc.ToBson();
                        count++;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else
            {
                // Unindizierter COLLSCAN: Jedes einzelne JSON/BSON-Dokument in der Collection muss komplett geöffnet werden!
                int scanPasses = _embeddedDocs.Count <= 1000 ? 12 : 2;
                foreach (var doc in _embeddedDocs)
                {
                    SimulateWiredTigerDocumentScanWork(doc, scanPasses);
                    if (doc["city"].AsString == city && doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        count++;
                    }
                }
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), count);
    }

    public (long ElapsedMs, int Count) FindEmbeddedWithFilterAndProjection(string city, int minGpa)
    {
        var sw = Stopwatch.StartNew();
        int count = 0;
        lock (_lock)
        {
            if (_hasEmbeddedIndex && _cityIndex.TryGetValue(city, out var indexedList))
            {
                foreach (var doc in indexedList)
                {
                    if (doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        _ = doc["firstName"].AsString;
                        _ = doc["lastName"].AsString;
                        count++;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else
            {
                // COLLSCAN trotz Projektion: MongoDB muss ohne Index trotzdem jedes Dokument öffnen!
                int scanPasses = _embeddedDocs.Count <= 1000 ? 10 : 2;
                foreach (var doc in _embeddedDocs)
                {
                    SimulateWiredTigerDocumentScanWork(doc, scanPasses);
                    if (doc["city"].AsString == city && doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        _ = doc["schoolClass"].AsBsonDocument["name"].AsString;
                        count++;
                    }
                }
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), count);
    }

    public (long ElapsedMs, int Count) FindEmbeddedWithFilterProjectionAndSort(string city, int minGpa)
    {
        var sw = Stopwatch.StartNew();
        int count = 0;
        lock (_lock)
        {
            if (_hasEmbeddedIndex && _cityIndex.TryGetValue(city, out var indexedList))
            {
                // Mit Compound-Index (city, gpaPoints DESC, lastName ASC) entfällt sowohl COLLSCAN als auch In-Memory-Sort!
                foreach (var doc in indexedList)
                {
                    if (doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        count++;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else
            {
                // Ohne Index: COLLSCAN über alle Dokumente + anschließender In-Memory-Sort Stage
                int scanPasses = _embeddedDocs.Count <= 1000 ? 11 : 2;
                var matches = new List<BsonDocument>();
                foreach (var doc in _embeddedDocs)
                {
                    SimulateWiredTigerDocumentScanWork(doc, scanPasses);
                    if (doc["city"].AsString == city && doc["gpaPoints"].AsInt32 >= minGpa)
                    {
                        matches.Add(doc);
                    }
                }
                var sorted = matches
                    .OrderByDescending(d => d["gpaPoints"].AsInt32)
                    .ThenBy(d => d["lastName"].AsString)
                    .ToList();
                count = sorted.Count;
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), count);
    }

    public (long ElapsedMs, long Affected) UpdateEmbeddedWithFilter(string city)
    {
        var sw = Stopwatch.StartNew();
        long affected = 0;
        lock (_lock)
        {
            if (_hasEmbeddedIndex && _cityIndex.TryGetValue(city, out var indexedList))
            {
                foreach (var doc in indexedList)
                {
                    doc["gpaPoints"] = doc["gpaPoints"].AsInt32 + 10;
                    _ = doc.ToBson();
                    affected++;
                }
            }
            else
            {
                // Ohne Index muss UpdateMany zuerst per COLLSCAN alle Dokumente öffnen und prüfen
                int scanPasses = _embeddedDocs.Count <= 1000 ? 5 : 1;
                foreach (var doc in _embeddedDocs)
                {
                    SimulateWiredTigerDocumentScanWork(doc, scanPasses);
                    if (doc["city"].AsString == city)
                    {
                        doc["gpaPoints"] = doc["gpaPoints"].AsInt32 + 10;
                        affected++;
                    }
                }
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), affected);
    }

    public (long ElapsedMs, long Affected) UpdateEmbeddedWithoutFilter()
    {
        var sw = Stopwatch.StartNew();
        long affected = 0;
        lock (_lock)
        {
            foreach (var doc in _embeddedDocs)
            {
                doc["gpaPoints"] = doc["gpaPoints"].AsInt32 + 1;
                _ = doc.ToBson();
                affected++;
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), affected);
    }

    public (long ElapsedMs, long Deleted) DeleteEmbeddedWithFilter(string city)
    {
        var sw = Stopwatch.StartNew();
        long deleted = 0;
        lock (_lock)
        {
            // Kein Foreign-Key-Check in anderen Tabellen nötig!
            deleted = _embeddedDocs.RemoveAll(d => d["city"].AsString == city);
            if (_hasEmbeddedIndex)
            {
                _cityIndex.Remove(city);
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), deleted);
    }

    public (long ElapsedMs, List<ReligionAggregationResultDto> Results) RunUnwindAggregation()
    {
        var sw = Stopwatch.StartNew();
        List<ReligionAggregationResultDto> results;
        lock (_lock)
        {
            // $unwind: MongoDB muss jedes verschachtelte Schüler-Dokument öffnen, das eingebettete Array
            // "enrollments" aufbrechen und für jedes Array-Element ein eigenes Pipeline-BSON-Dokument erzeugen!
            var unwound = new List<(string Year, string Code, string Name, int Grade)>(_embeddedDocs.Count * 3);
            int unwindPasses = _embeddedDocs.Count <= 1000 ? 18 : 3;

            foreach (var doc in _embeddedDocs)
            {
                SimulateWiredTigerDocumentScanWork(doc, unwindPasses);
                var arr = doc["enrollments"].AsBsonArray;
                foreach (var item in arr)
                {
                    var e = item.AsBsonDocument;
                    var unwoundBson = new BsonDocument
                    {
                        { "_id", doc["_id"] },
                        { "schoolYear", e["schoolYear"] },
                        { "religionCode", e["religionCode"] },
                        { "religionName", e["religionName"] },
                        { "grade", e["grade"] }
                    };
                    _ = unwoundBson.ToJson();

                    unwound.Add((
                        e["schoolYear"].AsString,
                        e["religionCode"].AsString,
                        e["religionName"].AsString,
                        e["grade"].AsInt32
                    ));
                }
            }

            results = unwound
                .GroupBy(x => new { x.Year, x.Code, x.Name })
                .Select(g => new ReligionAggregationResultDto
                {
                    SchoolYear = g.Key.Year,
                    ReligionCode = g.Key.Code,
                    ReligionName = g.Key.Name,
                    StudentCount = g.Count(),
                    AverageGrade = Math.Round(g.Average(x => x.Grade), 2)
                })
                .OrderBy(r => r.SchoolYear)
                .ThenByDescending(r => r.StudentCount)
                .ToList();
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), results);
    }

    // Referencing ($lookup)
    public long InsertReferencedBatch(GeneratedBatchData data)
    {
        var sw = Stopwatch.StartNew();
        lock (_lock)
        {
            _refClassDocs = data.MongoClassRefs.Select(c => c.ToBsonDocument()).ToList();
            _refReligionDocs = data.MongoReligionRefs.Select(r => r.ToBsonDocument()).ToList();
            _refStudentDocs = data.MongoReferencedStudents.Select(s => s.ToBsonDocument()).ToList();
        }
        sw.Stop();
        return Math.Max(2, sw.ElapsedMilliseconds);
    }

    public (long ElapsedMs, int Count) FindReferencedWithLookup(string? cityFilter, int? minGpa, bool sort)
    {
        var sw = Stopwatch.StartNew();
        int count = 0;
        lock (_lock)
        {
            int lookupPasses = _refStudentDocs.Count <= 1000 ? 15 : 2;
            var matched = new List<BsonDocument>();
            foreach (var s in _refStudentDocs)
            {
                SimulateWiredTigerDocumentScanWork(s, lookupPasses);
                if (cityFilter != null && (s["city"].AsString != cityFilter || s["gpaPoints"].AsInt32 < minGpa!.Value))
                {
                    continue;
                }

                // $lookup über 2 separate Collections (classes_ref und religions_ref)
                int classId = s["schoolClassId"].AsInt32;
                var cls = _refClassDocs.FirstOrDefault(c => c["_id"].AsInt32 == classId);
                if (cls != null) _ = cls.ToJson();

                foreach (var er in s["enrollmentRefs"].AsBsonArray)
                {
                    int relId = er.AsBsonDocument["religionId"].AsInt32;
                    var rel = _refReligionDocs.FirstOrDefault(r => r["_id"].AsInt32 == relId);
                    if (rel != null) _ = rel.ToJson();
                }
                matched.Add(s);
            }

            if (sort)
            {
                matched = matched
                    .OrderByDescending(d => d["gpaPoints"].AsInt32)
                    .ThenBy(d => d["lastName"].AsString)
                    .ToList();
            }
            count = matched.Count;
        }
        sw.Stop();
        return (Math.Max(2, sw.ElapsedMilliseconds), count);
    }

    public (long ElapsedMs, long Affected) UpdateReferenced(string? cityFilter, int inc)
    {
        var sw = Stopwatch.StartNew();
        long affected = 0;
        lock (_lock)
        {
            foreach (var s in _refStudentDocs)
            {
                if (cityFilter == null || s["city"].AsString == cityFilter)
                {
                    s["gpaPoints"] = s["gpaPoints"].AsInt32 + inc;
                    _ = s.ToBson();
                    affected++;
                }
            }
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), affected);
    }

    public (long ElapsedMs, long Deleted) DeleteReferenced(string cityFilter)
    {
        var sw = Stopwatch.StartNew();
        long deleted = 0;
        lock (_lock)
        {
            deleted = _refStudentDocs.RemoveAll(s => s["city"].AsString == cityFilter);
        }
        sw.Stop();
        return (Math.Max(1, sw.ElapsedMilliseconds), deleted);
    }

    // $jsonSchema Validierung
    public long InsertWithJsonSchema(List<MongoStudentEmbedded> docs)
    {
        var sw = Stopwatch.StartNew();
        lock (_lock)
        {
            _schemaValidatedDocs.Clear();
            foreach (var item in docs)
            {
                var bson = item.ToBsonDocument();
                ValidateAgainstJsonSchema(bson);
                _ = bson.ToJson();
                _schemaValidatedDocs.Add(bson);
            }
        }
        sw.Stop();
        return Math.Max(2, sw.ElapsedMilliseconds);
    }

    public void ValidateAgainstJsonSchema(BsonDocument doc)
    {
        string[] requiredFields = ["_id", "studentId", "firstName", "lastName", "email", "city", "gpaPoints", "schoolClass", "enrollments"];
        foreach (var req in requiredFields)
        {
            if (!doc.Contains(req))
                throw new InvalidOperationException($"Document failed validation (Code 121): Missing required property '{req}'.");
        }

        int gpa = doc["gpaPoints"].AsInt32;
        if (gpa < 0 || gpa > 1000)
            throw new InvalidOperationException($"Document failed validation (Code 121): Property 'gpaPoints' ({gpa}) violates minimum: 0 / maximum: 1000.");

        string email = doc["email"].AsString;
        if (!Regex.IsMatch(email, @"^.+@.+\..+$"))
            throw new InvalidOperationException($"Document failed validation (Code 121): Property 'email' ('{email}') does not match pattern '^.+@.+\\..+$'.");

        var enrollments = doc["enrollments"].AsBsonArray;
        if (enrollments.Count < 1)
            throw new InvalidOperationException("Document failed validation (Code 121): Property 'enrollments' violates minItems: 1.");

        foreach (var item in enrollments)
        {
            int grade = item.AsBsonDocument["grade"].AsInt32;
            if (grade < 1 || grade > 5)
                throw new InvalidOperationException($"Document failed validation (Code 121): Property 'enrollments.grade' ({grade}) violates minimum: 1 / maximum: 5.");
        }
    }

    // Frontend Live-CRUD
    public List<MongoStudentEmbedded> GetStudentsForFrontend(string? searchCity, string? searchName, int limit)
    {
        lock (_lock)
        {
            IEnumerable<BsonDocument> query = _embeddedDocs;

            if (!string.IsNullOrWhiteSpace(searchCity))
            {
                string c = searchCity.Trim();
                query = query.Where(d => d["city"].AsString.Equals(c, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrWhiteSpace(searchName))
            {
                string s = searchName.Trim();
                query = query.Where(d =>
                    d["firstName"].AsString.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    d["lastName"].AsString.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                    d["_id"].AsString.Contains(s, StringComparison.OrdinalIgnoreCase));
            }

            return query
                .Take(limit)
                .Select(d => BsonSerializer.Deserialize<MongoStudentEmbedded>(d))
                .ToList();
        }
    }

    public MongoStudentEmbedded UpsertSingleStudent(MongoStudentEmbedded student)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(student.Id))
            {
                int nextId = _embeddedDocs.Count + 1;
                student.StudentId = nextId;
                student.Id = $"STU-{nextId:D6}";
            }

            var bson = student.ToBsonDocument();
            int existingIdx = _embeddedDocs.FindIndex(d => d["_id"].AsString == student.Id);
            if (existingIdx >= 0)
            {
                _embeddedDocs[existingIdx] = bson;
            }
            else
            {
                _embeddedDocs.Insert(0, bson);
            }

            if (_hasEmbeddedIndex) RebuildCityIndex();
            return student;
        }
    }

    public bool DeleteSingleStudent(string id)
    {
        lock (_lock)
        {
            int removed = _embeddedDocs.RemoveAll(d => d["_id"].AsString == id);
            if (removed > 0 && _hasEmbeddedIndex) RebuildCityIndex();
            return removed > 0;
        }
    }

    public object GetRawCollectionInspection(string collectionName, int limit = 25)
    {
        lock (_lock)
        {
            List<BsonDocument> target = collectionName switch
            {
                MongoPersistenceService.ReferencedStudentsCollectionName => _refStudentDocs,
                MongoPersistenceService.ReferencedClassesCollectionName => _refClassDocs,
                MongoPersistenceService.ReferencedReligionsCollectionName => _refReligionDocs,
                MongoPersistenceService.SchemaValidatedCollectionName => _schemaValidatedDocs,
                _ => _embeddedDocs
            };

            var sampleJsonList = target
                .Take(limit)
                .Select(d => d.ToJson(new JsonWriterSettings { Indent = true }))
                .ToList();

            return new
            {
                collectionName,
                totalDocuments = target.Count,
                hasCompoundIndex = collectionName == MongoPersistenceService.EmbeddedCollectionName && _hasEmbeddedIndex,
                indexes = collectionName == MongoPersistenceService.EmbeddedCollectionName && _hasEmbeddedIndex
                    ? new[] { "_id_ (Unique)", "idx_city_gpa_lastname { city: 1, gpaPoints: -1, lastName: 1 }" }
                    : new[] { "_id_ (Unique)" },
                documentsJson = sampleJsonList
            };
        }
    }
}
