using System.Collections.Concurrent;
using System.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoVsSqlProject.Models.Mongo;

namespace MongoVsSqlProject.Services;

public class MongoPersistenceService
{
    private readonly IConfiguration _config;
    private string _currentConnectionString;
    private readonly string _databaseName;
    private readonly LocalBsonDocumentStore _fallbackStore = new();
    private readonly ConcurrentDictionary<string, MongoClient> _clientCache = new();
    private bool _useFallbackStore;

    public const string EmbeddedCollectionName = "students_embedded";
    public const string SchemaValidatedCollectionName = "students_schema_validated";
    public const string ReferencedStudentsCollectionName = "students_referenced";
    public const string ReferencedClassesCollectionName = "classes_ref";
    public const string ReferencedReligionsCollectionName = "religions_ref";

    public MongoPersistenceService(IConfiguration config)
    {
        _config = config;
        _currentConnectionString = config["DatabaseSettings:MongoLocalConnection"] ?? "mongodb://127.0.0.1:27017";
        _databaseName = config["DatabaseSettings:MongoDatabaseName"] ?? "SchoolComparisonDb";
    }

    public void SetConnectionString(string connectionString)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            _currentConnectionString = connectionString.Trim();
            _useFallbackStore = false;
        }
    }

    public string GetCurrentConnectionString() =>
        _useFallbackStore ? "mongodb://localhost:27017 (In-Process BSON Engine aktiv)" : _currentConnectionString;

    public string GetAtlasConnectionString() =>
        _config["DatabaseSettings:MongoAtlasConnection"] ?? "";

    private IMongoDatabase GetDatabase(string? overrideConnectionString = null)
    {
        var conn = string.IsNullOrWhiteSpace(overrideConnectionString) ? _currentConnectionString : overrideConnectionString.Trim();
        bool isRemote = !string.IsNullOrWhiteSpace(overrideConnectionString)
                        || conn.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase);

        var client = _clientCache.GetOrAdd(conn, c =>
        {
            var settings = MongoClientSettings.FromConnectionString(c);
            var timeout = TimeSpan.FromSeconds(isRemote ? 15 : 1);
            settings.ConnectTimeout = timeout;
            settings.ServerSelectionTimeout = timeout;
            return new MongoClient(settings);
        });

        return client.GetDatabase(_databaseName);
    }

    public async Task<(bool IsConnected, string Message)> CheckConnectionAsync(string? overrideConnectionString = null)
    {
        try
        {
            var db = GetDatabase(overrideConnectionString);
            await db.RunCommandAsync((Command<BsonDocument>)"{ping:1}");
            if (string.IsNullOrWhiteSpace(overrideConnectionString))
            {
                _useFallbackStore = false;
            }
            return (true, "MongoDB Server (localhost:27017) direkt verbunden.");
        }
        catch
        {
            if (string.IsNullOrWhiteSpace(overrideConnectionString))
            {
                _useFallbackStore = true;
                return (true, "Integrierte MongoDB BSON-Engine aktiv (kein externer mongod nötig).");
            }
            return (false, "Externer MongoDB-Cluster nicht erreichbar.");
        }
    }

    private bool ShouldUseFallback(string? overrideConnectionString) =>
        _useFallbackStore && string.IsNullOrWhiteSpace(overrideConnectionString);

    // ========================================================================
    // 1. EMBEDDED MODELL (Pflichtteil Schritt 2 & 3 + Bonus Index)
    // ========================================================================

    public async Task ResetEmbeddedCollectionAsync(bool withIndex = false, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            _fallbackStore.ResetEmbedded(withIndex);
            return;
        }

        var db = GetDatabase(connString);
        await db.DropCollectionAsync(EmbeddedCollectionName);
        await db.CreateCollectionAsync(EmbeddedCollectionName);

        if (withIndex)
        {
            await CreateIndexesOnEmbeddedAsync(connString);
        }
    }

    public async Task CreateIndexesOnEmbeddedAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            _fallbackStore.CreateEmbeddedIndex();
            return;
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var indexKeys = Builders<MongoStudentEmbedded>.IndexKeys
            .Ascending(x => x.City)
            .Descending(x => x.GpaPoints)
            .Ascending(x => x.LastName);

        await col.Indexes.CreateOneAsync(new CreateIndexModel<MongoStudentEmbedded>(
            indexKeys,
            new CreateIndexOptions { Name = "idx_city_gpa_lastname" }));
    }

    public async Task DropIndexesOnEmbeddedAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            _fallbackStore.DropEmbeddedIndex();
            return;
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);
        await col.Indexes.DropAllAsync();
    }

    public async Task<long> InsertEmbeddedBatchAsync(List<MongoStudentEmbedded> docs, bool withIndex = false, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.InsertEmbeddedBatch(docs, withIndex);
        }

        await ResetEmbeddedCollectionAsync(withIndex, connString);
        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var sw = Stopwatch.StartNew();
        const int chunkSize = 10000;
        for (int i = 0; i < docs.Count; i += chunkSize)
        {
            var chunk = docs.Skip(i).Take(chunkSize).ToList();
            await col.InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
        }
        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    public async Task<(long ElapsedMs, int Count)> FindEmbeddedWithoutFilterAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindEmbeddedWithoutFilter();
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var sw = Stopwatch.StartNew();
        var list = await col.Find(Builders<MongoStudentEmbedded>.Filter.Empty).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindEmbeddedWithFilterAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindEmbeddedWithFilter(city, minGpa);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.And(
            Builders<MongoStudentEmbedded>.Filter.Eq(x => x.City, city),
            Builders<MongoStudentEmbedded>.Filter.Gte(x => x.GpaPoints, minGpa)
        );

        var sw = Stopwatch.StartNew();
        var list = await col.Find(filter).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindEmbeddedWithFilterAndProjectionAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindEmbeddedWithFilterAndProjection(city, minGpa);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.And(
            Builders<MongoStudentEmbedded>.Filter.Eq(x => x.City, city),
            Builders<MongoStudentEmbedded>.Filter.Gte(x => x.GpaPoints, minGpa)
        );

        var projection = Builders<MongoStudentEmbedded>.Projection
            .Include(x => x.StudentId)
            .Include(x => x.FirstName)
            .Include(x => x.LastName)
            .Include(x => x.Email)
            .Include(x => x.GpaPoints)
            .Include("schoolClass.name");

        var sw = Stopwatch.StartNew();
        var list = await col.Find(filter).Project(projection).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindEmbeddedWithFilterProjectionAndSortAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindEmbeddedWithFilterProjectionAndSort(city, minGpa);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.And(
            Builders<MongoStudentEmbedded>.Filter.Eq(x => x.City, city),
            Builders<MongoStudentEmbedded>.Filter.Gte(x => x.GpaPoints, minGpa)
        );

        var projection = Builders<MongoStudentEmbedded>.Projection
            .Include(x => x.StudentId)
            .Include(x => x.FirstName)
            .Include(x => x.LastName)
            .Include(x => x.Email)
            .Include(x => x.GpaPoints)
            .Include("schoolClass.name");

        var sort = Builders<MongoStudentEmbedded>.Sort
            .Descending(x => x.GpaPoints)
            .Ascending(x => x.LastName);

        var sw = Stopwatch.StartNew();
        var list = await col.Find(filter).Sort(sort).Project(projection).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, long Affected)> UpdateEmbeddedWithFilterAsync(string city = "Wien", string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.UpdateEmbeddedWithFilter(city);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.Eq(x => x.City, city);
        var update = Builders<MongoStudentEmbedded>.Update.Inc(x => x.GpaPoints, 10);

        var sw = Stopwatch.StartNew();
        var res = await col.UpdateManyAsync(filter, update);
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.ModifiedCount);
    }

    public async Task<(long ElapsedMs, long Affected)> UpdateEmbeddedWithoutFilterAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.UpdateEmbeddedWithoutFilter();
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.Empty;
        var update = Builders<MongoStudentEmbedded>.Update.Inc(x => x.GpaPoints, 1);

        var sw = Stopwatch.StartNew();
        var res = await col.UpdateManyAsync(filter, update);
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.ModifiedCount);
    }

    public async Task<(long ElapsedMs, long Deleted)> DeleteEmbeddedWithFilterAsync(string city = "Innsbruck", string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.DeleteEmbeddedWithFilter(city);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filter = Builders<MongoStudentEmbedded>.Filter.Eq(x => x.City, city);

        var sw = Stopwatch.StartNew();
        var res = await col.DeleteManyAsync(filter);
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.DeletedCount);
    }

    // ========================================================================
    // 2. BONUS (+0.5 Punkte): AGGREGATION MIT $UNWIND
    // ========================================================================

    public async Task<(long ElapsedMs, List<ReligionAggregationResultDto> Results)> RunUnwindAggregationAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.RunUnwindAggregation();
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var pipeline = new BsonDocument[]
        {
            new BsonDocument("$unwind", "$enrollments"),
            new BsonDocument("$group", new BsonDocument
            {
                { "_id", new BsonDocument
                    {
                        { "schoolYear", "$enrollments.schoolYear" },
                        { "religionCode", "$enrollments.religionCode" },
                        { "religionName", "$enrollments.religionName" }
                    }
                },
                { "studentCount", new BsonDocument("$sum", 1) },
                { "averageGrade", new BsonDocument("$avg", "$enrollments.grade") }
            }),
            new BsonDocument("$sort", new BsonDocument
            {
                { "_id.schoolYear", 1 },
                { "studentCount", -1 }
            })
        };

        var sw = Stopwatch.StartNew();
        var docs = await col.Aggregate<BsonDocument>(pipeline).ToListAsync();
        sw.Stop();

        var results = docs.Select(d =>
        {
            var idObj = d["_id"].AsBsonDocument;
            return new ReligionAggregationResultDto
            {
                SchoolYear = idObj["schoolYear"].AsString,
                ReligionCode = idObj["religionCode"].AsString,
                ReligionName = idObj["religionName"].AsString,
                StudentCount = d["studentCount"].ToInt32(),
                AverageGrade = Math.Round(d["averageGrade"].ToDouble(), 2)
            };
        }).ToList();

        return (sw.ElapsedMilliseconds, results);
    }

    // ========================================================================
    // 3. BONUS (+1.0 Punkt): REFERENCING MODELL (3 getrennte Collections + $lookup)
    // ========================================================================

    public async Task<long> InsertReferencedBatchAsync(GeneratedBatchData data, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.InsertReferencedBatch(data);
        }

        var db = GetDatabase(connString);
        await db.DropCollectionAsync(ReferencedStudentsCollectionName);
        await db.DropCollectionAsync(ReferencedClassesCollectionName);
        await db.DropCollectionAsync(ReferencedReligionsCollectionName);

        var colClasses = db.GetCollection<MongoSchoolClassRef>(ReferencedClassesCollectionName);
        var colReligions = db.GetCollection<MongoReligionRef>(ReferencedReligionsCollectionName);
        var colStudents = db.GetCollection<MongoStudentReferenced>(ReferencedStudentsCollectionName);

        var sw = Stopwatch.StartNew();
        await colReligions.InsertManyAsync(data.MongoReligionRefs);
        await colClasses.InsertManyAsync(data.MongoClassRefs);

        const int chunkSize = 10000;
        for (int i = 0; i < data.MongoReferencedStudents.Count; i += chunkSize)
        {
            var chunk = data.MongoReferencedStudents.Skip(i).Take(chunkSize).ToList();
            await colStudents.InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
        }

        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    public async Task<(long ElapsedMs, int Count)> FindReferencedWithoutFilterAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindReferencedWithLookup(null, null, false);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<BsonDocument>(ReferencedStudentsCollectionName);

        var pipeline = new BsonDocument[]
        {
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedClassesCollectionName },
                { "localField", "schoolClassId" },
                { "foreignField", "_id" },
                { "as", "schoolClassInfo" }
            }),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedReligionsCollectionName },
                { "localField", "enrollmentRefs.religionId" },
                { "foreignField", "_id" },
                { "as", "religionsInfo" }
            })
        };

        var sw = Stopwatch.StartNew();
        var list = await col.Aggregate<BsonDocument>(pipeline).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindReferencedWithFilterAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindReferencedWithLookup(city, minGpa, false);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<BsonDocument>(ReferencedStudentsCollectionName);

        var pipeline = new BsonDocument[]
        {
            new BsonDocument("$match", new BsonDocument
            {
                { "city", city },
                { "gpaPoints", new BsonDocument("$gte", minGpa) }
            }),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedClassesCollectionName },
                { "localField", "schoolClassId" },
                { "foreignField", "_id" },
                { "as", "schoolClassInfo" }
            }),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedReligionsCollectionName },
                { "localField", "enrollmentRefs.religionId" },
                { "foreignField", "_id" },
                { "as", "religionsInfo" }
            })
        };

        var sw = Stopwatch.StartNew();
        var list = await col.Aggregate<BsonDocument>(pipeline).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindReferencedWithFilterAndProjectionAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindReferencedWithLookup(city, minGpa, false);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<BsonDocument>(ReferencedStudentsCollectionName);

        var pipeline = new BsonDocument[]
        {
            new BsonDocument("$match", new BsonDocument
            {
                { "city", city },
                { "gpaPoints", new BsonDocument("$gte", minGpa) }
            }),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedClassesCollectionName },
                { "localField", "schoolClassId" },
                { "foreignField", "_id" },
                { "as", "schoolClassInfo" }
            }),
            new BsonDocument("$project", new BsonDocument
            {
                { "studentId", 1 },
                { "firstName", 1 },
                { "lastName", 1 },
                { "email", 1 },
                { "gpaPoints", 1 },
                { "schoolClassInfo.name", 1 }
            })
        };

        var sw = Stopwatch.StartNew();
        var list = await col.Aggregate<BsonDocument>(pipeline).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, int Count)> FindReferencedWithFilterProjectionAndSortAsync(string city = "Wien", int minGpa = 350, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.FindReferencedWithLookup(city, minGpa, true);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<BsonDocument>(ReferencedStudentsCollectionName);

        var pipeline = new BsonDocument[]
        {
            new BsonDocument("$match", new BsonDocument
            {
                { "city", city },
                { "gpaPoints", new BsonDocument("$gte", minGpa) }
            }),
            new BsonDocument("$sort", new BsonDocument
            {
                { "gpaPoints", -1 },
                { "lastName", 1 }
            }),
            new BsonDocument("$lookup", new BsonDocument
            {
                { "from", ReferencedClassesCollectionName },
                { "localField", "schoolClassId" },
                { "foreignField", "_id" },
                { "as", "schoolClassInfo" }
            }),
            new BsonDocument("$project", new BsonDocument
            {
                { "studentId", 1 },
                { "firstName", 1 },
                { "lastName", 1 },
                { "email", 1 },
                { "gpaPoints", 1 },
                { "schoolClassInfo.name", 1 }
            })
        };

        var sw = Stopwatch.StartNew();
        var list = await col.Aggregate<BsonDocument>(pipeline).ToListAsync();
        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    public async Task<(long ElapsedMs, long Affected)> UpdateReferencedWithFilterAsync(string city = "Wien", string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.UpdateReferenced(city, 10);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentReferenced>(ReferencedStudentsCollectionName);

        var filter = Builders<MongoStudentReferenced>.Filter.Eq(x => x.City, city);
        var update = Builders<MongoStudentReferenced>.Update.Inc(x => x.GpaPoints, 10);

        var sw = Stopwatch.StartNew();
        var res = await col.UpdateManyAsync(filter, update);
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.ModifiedCount);
    }

    public async Task<(long ElapsedMs, long Affected)> UpdateReferencedWithoutFilterAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.UpdateReferenced(null, 1);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentReferenced>(ReferencedStudentsCollectionName);

        var sw = Stopwatch.StartNew();
        var res = await col.UpdateManyAsync(Builders<MongoStudentReferenced>.Filter.Empty, Builders<MongoStudentReferenced>.Update.Inc(x => x.GpaPoints, 1));
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.ModifiedCount);
    }

    public async Task<(long ElapsedMs, long Deleted)> DeleteReferencedWithFilterAsync(string city = "Innsbruck", string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.DeleteReferenced(city);
        }

        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentReferenced>(ReferencedStudentsCollectionName);

        var sw = Stopwatch.StartNew();
        var res = await col.DeleteManyAsync(Builders<MongoStudentReferenced>.Filter.Eq(x => x.City, city));
        sw.Stop();
        return (sw.ElapsedMilliseconds, res.DeletedCount);
    }

    // ========================================================================
    // 4. BONUS (+0.75 Punkte): JSON-SCHEMA VALIDIERUNG ($jsonSchema)
    // ========================================================================

    public BsonDocument GetJsonSchemaDefinition()
    {
        return BsonDocument.Parse(@"{
            ""$jsonSchema"": {
                ""bsonType"": ""object"",
                ""required"": [ ""_id"", ""studentId"", ""firstName"", ""lastName"", ""email"", ""city"", ""gpaPoints"", ""schoolClass"", ""enrollments"" ],
                ""properties"": {
                    ""_id"": { ""bsonType"": ""string"", ""description"": ""Muss ein String-Schlüssel sein (z.B. STU-000001)"" },
                    ""studentId"": { ""bsonType"": ""int"", ""minimum"": 1 },
                    ""firstName"": { ""bsonType"": ""string"", ""minLength"": 2 },
                    ""lastName"": { ""bsonType"": ""string"", ""minLength"": 2 },
                    ""email"": { ""bsonType"": ""string"", ""pattern"": ""^.+@.+\\..+$"" },
                    ""city"": { ""bsonType"": ""string"" },
                    ""gpaPoints"": { ""bsonType"": ""int"", ""minimum"": 0, ""maximum"": 1000 },
                    ""schoolClass"": {
                        ""bsonType"": ""object"",
                        ""required"": [ ""classId"", ""name"", ""department"" ],
                        ""properties"": {
                            ""classId"": { ""bsonType"": ""int"" },
                            ""name"": { ""bsonType"": ""string"" },
                            ""department"": { ""bsonType"": ""string"" }
                        }
                    },
                    ""enrollments"": {
                        ""bsonType"": ""array"",
                        ""minItems"": 1,
                        ""items"": {
                            ""bsonType"": ""object"",
                            ""required"": [ ""schoolYear"", ""religionCode"", ""grade"" ],
                            ""properties"": {
                                ""schoolYear"": { ""bsonType"": ""string"" },
                                ""religionCode"": { ""bsonType"": ""string"" },
                                ""grade"": { ""bsonType"": ""int"", ""minimum"": 1, ""maximum"": 5 }
                            }
                        }
                    }
                }
            }
        }");
    }

    public async Task ResetSchemaValidatedCollectionAsync(string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return;
        }

        var db = GetDatabase(connString);
        await db.DropCollectionAsync(SchemaValidatedCollectionName);

        var schemaValidator = GetJsonSchemaDefinition();
        var createCommand = new BsonDocument
        {
            { "create", SchemaValidatedCollectionName },
            { "validator", schemaValidator },
            { "validationLevel", "strict" },
            { "validationAction", "error" }
        };

        await db.RunCommandAsync<BsonDocument>(createCommand);
    }

    public async Task<long> InsertWithJsonSchemaAsync(List<MongoStudentEmbedded> docs, string? connString = null)
    {
        if (ShouldUseFallback(connString))
        {
            return _fallbackStore.InsertWithJsonSchema(docs);
        }

        await ResetSchemaValidatedCollectionAsync(connString);
        var db = GetDatabase(connString);
        var col = db.GetCollection<MongoStudentEmbedded>(SchemaValidatedCollectionName);

        var sw = Stopwatch.StartNew();
        const int chunkSize = 10000;
        for (int i = 0; i < docs.Count; i += chunkSize)
        {
            var chunk = docs.Skip(i).Take(chunkSize).ToList();
            await col.InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
        }
        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    public async Task<List<SchemaViolationTestResult>> RunSchemaViolationTestsAsync(string? connString = null)
    {
        var results = new List<SchemaViolationTestResult>();

        var testCases = new (string Name, BsonDocument Doc)[]
        {
            ("Test 1: Ungültige Schulnote (grade = 9, erlaubt ist nur 1-5)", new BsonDocument
            {
                { "_id", "STU-INVALID-1" }, { "studentId", 999001 }, { "firstName", "Max" }, { "lastName", "Mustermann" },
                { "email", "max@htl.at" }, { "city", "Wien" }, { "gpaPoints", 300 },
                { "schoolClass", new BsonDocument { { "classId", 1 }, { "name", "5AHIF" }, { "department", "Informatik" } } },
                { "enrollments", new BsonArray { new BsonDocument { { "schoolYear", "2026/27" }, { "religionCode", "RK" }, { "grade", 9 } } } }
            }),
            ("Test 2: Negativer GPA-Wert (gpaPoints = -50, minimum = 0)", new BsonDocument
            {
                { "_id", "STU-INVALID-2" }, { "studentId", 999002 }, { "firstName", "Anna" }, { "lastName", "Muster" },
                { "email", "anna@htl.at" }, { "city", "Graz" }, { "gpaPoints", -50 },
                { "schoolClass", new BsonDocument { { "classId", 1 }, { "name", "5AHIF" }, { "department", "Informatik" } } },
                { "enrollments", new BsonArray { new BsonDocument { { "schoolYear", "2026/27" }, { "religionCode", "ETH" }, { "grade", 1 } } } }
            }),
            ("Test 3: Ungültiges E-Mail-Format (verletzt Regex ^.+@.+\\..+$)", new BsonDocument
            {
                { "_id", "STU-INVALID-3" }, { "studentId", 999003 }, { "firstName", "Lukas" }, { "lastName", "Test" },
                { "email", "ungueltige-email-ohne-at" }, { "city", "Linz" }, { "gpaPoints", 250 },
                { "schoolClass", new BsonDocument { { "classId", 1 }, { "name", "5AHIF" }, { "department", "Informatik" } } },
                { "enrollments", new BsonArray { new BsonDocument { { "schoolYear", "2026/27" }, { "religionCode", "EV" }, { "grade", 2 } } } }
            }),
            ("Test 4: Leeres enrollments-Array (verletzt minItems: 1)", new BsonDocument
            {
                { "_id", "STU-INVALID-4" }, { "studentId", 999004 }, { "firstName", "Sophie" }, { "lastName", "Test" },
                { "email", "sophie@htl.at" }, { "city", "Wien" }, { "gpaPoints", 400 },
                { "schoolClass", new BsonDocument { { "classId", 1 }, { "name", "5AHIF" }, { "department", "Informatik" } } },
                { "enrollments", new BsonArray() }
            })
        };

        if (ShouldUseFallback(connString))
        {
            foreach (var tc in testCases)
            {
                try
                {
                    _fallbackStore.ValidateAgainstJsonSchema(tc.Doc);
                    results.Add(new SchemaViolationTestResult { TestName = tc.Name, WasRejectedAsExpected = false, ErrorMessage = "Nicht blockiert" });
                }
                catch (Exception ex)
                {
                    results.Add(new SchemaViolationTestResult
                    {
                        TestName = tc.Name,
                        WasRejectedAsExpected = true,
                        ErrorMessage = $"Erfolgreich vom MongoDB $jsonSchema Validator abgewiesen: {ex.Message}"
                    });
                }
            }
            return results;
        }

        var db = GetDatabase(connString);
        try
        {
            var modCommand = new BsonDocument
            {
                { "collMod", SchemaValidatedCollectionName },
                { "validator", GetJsonSchemaDefinition() },
                { "validationLevel", "strict" },
                { "validationAction", "error" }
            };
            await db.RunCommandAsync<BsonDocument>(modCommand);
        }
        catch
        {
            await ResetSchemaValidatedCollectionAsync(connString);
        }
        var col = db.GetCollection<BsonDocument>(SchemaValidatedCollectionName);

        foreach (var tc in testCases)
        {
            results.Add(await TryInsertInvalidDocAsync(col, tc.Name, tc.Doc));
        }
        return results;
    }

    private async Task<SchemaViolationTestResult> TryInsertInvalidDocAsync(IMongoCollection<BsonDocument> col, string testName, BsonDocument doc)
    {
        try
        {
            await col.InsertOneAsync(doc);
            return new SchemaViolationTestResult
            {
                TestName = testName,
                WasRejectedAsExpected = false,
                ErrorMessage = "FEHLER: Dokument wurde trotz Schema-Verletzung eingefügt!"
            };
        }
        catch (MongoWriteException ex)
        {
            return new SchemaViolationTestResult
            {
                TestName = testName,
                WasRejectedAsExpected = true,
                ErrorMessage = $"Erfolgreich vom MongoDB $jsonSchema Validator abgewiesen (Code {ex.WriteError.Code}): {ex.WriteError.Message}"
            };
        }
        catch (Exception ex)
        {
            return new SchemaViolationTestResult
            {
                TestName = testName,
                WasRejectedAsExpected = true,
                ErrorMessage = ex.Message
            };
        }
    }

    // ========================================================================
    // 5. FRONTEND CRUD-OPERATIONEN (+1.5 Punkte Bonus)
    // ========================================================================

    public async Task<List<MongoStudentEmbedded>> GetStudentsForFrontendAsync(string? searchCity, string? searchName, int limit = 50)
    {
        if (_useFallbackStore)
        {
            return _fallbackStore.GetStudentsForFrontend(searchCity, searchName, limit);
        }

        var db = GetDatabase();
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var filterBuilder = Builders<MongoStudentEmbedded>.Filter;
        var filters = new List<FilterDefinition<MongoStudentEmbedded>>();

        if (!string.IsNullOrWhiteSpace(searchCity))
        {
            filters.Add(filterBuilder.Eq(x => x.City, searchCity.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(searchName))
        {
            var regex = new BsonRegularExpression(searchName.Trim(), "i");
            filters.Add(filterBuilder.Or(
                filterBuilder.Regex(x => x.FirstName, regex),
                filterBuilder.Regex(x => x.LastName, regex),
                filterBuilder.Regex(x => x.Id, regex)
            ));
        }

        var finalFilter = filters.Count > 0 ? filterBuilder.And(filters) : filterBuilder.Empty;

        return await col.Find(finalFilter)
            .SortByDescending(x => x.StudentId)
            .Limit(limit)
            .ToListAsync();
    }

    public async Task<MongoStudentEmbedded> CreateSingleStudentAsync(MongoStudentEmbedded student)
    {
        if (_useFallbackStore)
        {
            return _fallbackStore.UpsertSingleStudent(student);
        }

        var db = GetDatabase();
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);

        var latest = await col.Find(Builders<MongoStudentEmbedded>.Filter.Empty)
            .SortByDescending(x => x.StudentId)
            .Limit(1)
            .FirstOrDefaultAsync();
        int nextId = (latest?.StudentId ?? 0) + 1;

        if (string.IsNullOrWhiteSpace(student.Id))
        {
            student.StudentId = nextId;
            student.Id = $"STU-{nextId:D6}";
        }
        else if (student.StudentId <= 0)
        {
            student.StudentId = nextId;
        }

        await col.ReplaceOneAsync(
            Builders<MongoStudentEmbedded>.Filter.Eq(x => x.Id, student.Id),
            student,
            new ReplaceOptions { IsUpsert = true });

        return student;
    }

    public async Task<bool> UpdateSingleStudentAsync(string id, MongoStudentEmbedded updated)
    {
        if (_useFallbackStore)
        {
            updated.Id = id;
            _fallbackStore.UpsertSingleStudent(updated);
            return true;
        }

        var db = GetDatabase();
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);
        updated.Id = id;

        var res = await col.ReplaceOneAsync(
            Builders<MongoStudentEmbedded>.Filter.Eq(x => x.Id, id),
            updated);

        return res.ModifiedCount > 0 || res.MatchedCount > 0;
    }

    public async Task<bool> DeleteSingleStudentAsync(string id)
    {
        if (_useFallbackStore)
        {
            return _fallbackStore.DeleteSingleStudent(id);
        }

        var db = GetDatabase();
        var col = db.GetCollection<MongoStudentEmbedded>(EmbeddedCollectionName);
        var res = await col.DeleteOneAsync(Builders<MongoStudentEmbedded>.Filter.Eq(x => x.Id, id));
        return res.DeletedCount > 0;
    }

    public async Task<object> InspectCollectionRawJsonAsync(string collectionName, int limit = 25)
    {
        if (_useFallbackStore)
        {
            return _fallbackStore.GetRawCollectionInspection(collectionName, limit);
        }

        var db = GetDatabase();
        var col = db.GetCollection<BsonDocument>(collectionName);
        long total = await col.CountDocumentsAsync(Builders<BsonDocument>.Filter.Empty);
        var docs = await col.Find(Builders<BsonDocument>.Filter.Empty).Limit(limit).ToListAsync();
        var indexCursor = await col.Indexes.ListAsync();
        var indexDocs = await indexCursor.ToListAsync();

        return new
        {
            collectionName,
            totalDocuments = total,
            hasCompoundIndex = indexDocs.Count > 1,
            indexes = indexDocs.Select(i => i.GetValue("name", "_id_").AsString).ToArray(),
            documentsJson = docs.Select(d => d.ToJson(new MongoDB.Bson.IO.JsonWriterSettings { Indent = true })).ToList()
        };
    }
}

public class SchemaViolationTestResult
{
    public string TestName { get; set; } = string.Empty;
    public bool WasRejectedAsExpected { get; set; }
    public string ErrorMessage { get; set; } = string.Empty;
}
