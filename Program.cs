using Microsoft.EntityFrameworkCore;
using MongoVsSqlProject.Data;
using MongoVsSqlProject.Models.Mongo;
using MongoVsSqlProject.Services;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true);

// SQL DbContext konfigurieren (Standard: SQLite lokal ohne Zusatzsetup, optional PostgreSQL via Docker)
var sqlProvider = builder.Configuration["DatabaseSettings:SqlProvider"] ?? "Sqlite";
builder.Services.AddDbContextFactory<SchoolSqlDbContext>(options =>
{
    if (sqlProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase))
    {
        var pgConn = builder.Configuration["DatabaseSettings:PostgresConnection"];
        options.UseNpgsql(pgConn, npgsql => npgsql.CommandTimeout(300));
    }
    else
    {
        var sqliteConn = builder.Configuration["DatabaseSettings:SqliteConnection"] ?? "Data Source=school_comparison.db";
        options.UseSqlite(sqliteConn);
    }
});

builder.Services.AddSingleton<DataGeneratorService>();
builder.Services.AddSingleton<SqlPersistenceService>();
builder.Services.AddSingleton<MongoPersistenceService>();
builder.Services.AddSingleton<BenchmarkRunnerService>();

var app = builder.Build();

// Initialer Startup-Check & Auto-Seeding von 100 Schülern, damit das Dashboard sofort Daten zeigt (im CLI-Benchmark-Modus übersprungen)
if (!args.Contains("--cli-benchmark"))
{
    using var startupScope = app.Services.CreateScope();
    var mongoSvc = startupScope.ServiceProvider.GetRequiredService<MongoPersistenceService>();
    var sqlSvc = startupScope.ServiceProvider.GetRequiredService<SqlPersistenceService>();
    var genSvc = startupScope.ServiceProvider.GetRequiredService<DataGeneratorService>();

    var (_, msg) = await mongoSvc.CheckConnectionAsync();
    Console.WriteLine($"[Startup] {msg}");

    var initialBatch = genSvc.GenerateData(100);
    await sqlSvc.InsertBatchAsync(initialBatch);
    await mongoSvc.InsertEmbeddedBatchAsync(initialBatch.MongoEmbeddedStudents, withIndex: true);
    await mongoSvc.InsertReferencedBatchAsync(initialBatch);
    await mongoSvc.InsertWithJsonSchemaAsync(initialBatch.MongoEmbeddedStudents);

    // EF Core Query-Compilation Warmup beim Serverstart ausführen, damit beim ersten Klick im UI kein Cold-Start-Jitter von 200ms auftritt
    await sqlSvc.RunReligionAggregationAsync();
    await mongoSvc.RunUnwindAggregationAsync();
    Console.WriteLine("[Startup] 100 Schüler-Dokumente initial in alle SQL-Tabellen & MongoDB-Collections geladen & Query-Cache aufgewärmt.");
}

app.UseDefaultFiles();
app.UseStaticFiles();

// ============================================================================
// REST API ENDPOINTS FÜR FRONTEND (+1.5 Punkte) & K6 LASTTESTS
// ============================================================================

app.MapGet("/api/status", async (MongoPersistenceService mongo, SqlPersistenceService sql) =>
{
    var (isConnected, msg) = await mongo.CheckConnectionAsync();
    return Results.Ok(new
    {
        mongoConnected = isConnected,
        mongoMessage = msg,
        mongoConnectionString = mongo.GetCurrentConnectionString(),
        mongoAtlasConnection = mongo.GetAtlasConnectionString()
    });
});

app.MapPost("/api/config/mongo-connection", async (MongoConnectionUpdateDto dto, MongoPersistenceService mongo) =>
{
    mongo.SetConnectionString(dto.ConnectionString);
    var (isConnected, msg) = await mongo.CheckConnectionAsync();
    return Results.Ok(new { mongoConnected = isConnected, mongoMessage = msg, connectionString = mongo.GetCurrentConnectionString() });
});

// 1. Seed-Endpoint zum schnellen Befüllen von SQL & MongoDB
app.MapPost("/api/seed/{count:int}", async (int count, DataGeneratorService gen, SqlPersistenceService sql, MongoPersistenceService mongo) =>
{
    int safeCount = Math.Clamp(count, 10, 100000);
    var batch = gen.GenerateData(safeCount);
    long sqlMs = await sql.InsertBatchAsync(batch);
    long mongoMs = await mongo.InsertEmbeddedBatchAsync(batch.MongoEmbeddedStudents, withIndex: true);
    if (safeCount <= 10000)
    {
        await mongo.InsertReferencedBatchAsync(batch);
    }
    await mongo.InsertWithJsonSchemaAsync(batch.MongoEmbeddedStudents);

    return Results.Ok(new
    {
        seededCount = safeCount,
        sqlInsertMs = sqlMs,
        mongoInsertMs = mongoMs
    });
});

// 2. Benchmark-Steuerung (Alle Pflicht- & Bonus-Varianten)
app.MapPost("/api/benchmark/run", async (BenchmarkRequestOptions options, BenchmarkRunnerService runner) =>
{
    if (options.Scales == null || options.Scales.Count == 0)
    {
        options.Scales = [100, 1000];
    }
    var report = await runner.RunBenchmarkSuiteAsync(options);
    return Results.Ok(report);
});

// 3. Einzeln abrufbare Bonus-Tests (Aggregation $unwind & $jsonSchema Violations)
app.MapPost("/api/bonus/unwind-aggregation", async (SqlPersistenceService sql, MongoPersistenceService mongo) =>
{
    var sqlRes = await sql.RunReligionAggregationAsync();
    var mongoRes = await mongo.RunUnwindAggregationAsync();

    return Results.Ok(new
    {
        sqlElapsedMs = sqlRes.ElapsedMs,
        mongoElapsedMs = mongoRes.ElapsedMs,
        results = mongoRes.Results
    });
});

app.MapPost("/api/bonus/schema-violations", async (MongoPersistenceService mongo) =>
{
    var testResults = await mongo.RunSchemaViolationTestsAsync();
    return Results.Ok(new
    {
        schemaJson = mongo.GetJsonSchemaDefinition().ToString(),
        tests = testResults
    });
});

// 4. CRUD-Endpoints auf die MongoDB Embedded-Struktur für das Frontend (+1.5 Punkte)
app.MapGet("/api/mongo/students", async (string? city, string? search, int? limit, MongoPersistenceService mongo) =>
{
    var list = await mongo.GetStudentsForFrontendAsync(city, search, limit ?? 50);
    return Results.Ok(list);
});

app.MapPost("/api/mongo/students", async (MongoStudentEmbedded student, MongoPersistenceService mongo) =>
{
    var created = await mongo.CreateSingleStudentAsync(student);
    return Results.Ok(created);
});

app.MapPut("/api/mongo/students/{id}", async (string id, MongoStudentEmbedded student, MongoPersistenceService mongo) =>
{
    bool ok = await mongo.UpdateSingleStudentAsync(id, student);
    return ok ? Results.Ok(student) : Results.NotFound();
});

app.MapDelete("/api/mongo/students/{id}", async (string id, MongoPersistenceService mongo) =>
{
    bool ok = await mongo.DeleteSingleStudentAsync(id);
    return ok ? Results.Ok(new { deletedId = id }) : Results.NotFound();
});

// 5. DB-Inspektor Endpoints (Live-Ansicht der 4 SQL-Tabellen & aller 5 MongoDB-Collections im Roh-JSON-Format)
app.MapGet("/api/inspector/sql", async (int? limit, SqlPersistenceService sql) =>
{
    var data = await sql.InspectSqlTablesAsync(limit ?? 25);
    return Results.Ok(data);
});

app.MapGet("/api/inspector/mongo/{collectionName}", async (string collectionName, int? limit, MongoPersistenceService mongo) =>
{
    var data = await mongo.InspectCollectionRawJsonAsync(collectionName, limit ?? 25);
    return Results.Ok(data);
});

// CLI-Modus: Wenn `dotnet run -- --cli-benchmark` aufgerufen wird, läuft der Test direkt im Terminal
if (args.Contains("--cli-benchmark"))
{
    using var scope = app.Services.CreateScope();
    var runner = scope.ServiceProvider.GetRequiredService<BenchmarkRunnerService>();
    Console.WriteLine("Starte CLI Benchmark (SQL vs. MongoDB)...");
    await runner.RunBenchmarkSuiteAsync(new BenchmarkRequestOptions
    {
        Scales = [100, 1000, 100000],
        IncludeIndexComparison = true,
        IncludeReferencingComparison = true,
        IncludeUnwindAggregation = true,
        IncludeJsonSchemaTests = true
    });
    return;
}

app.Run();

public record MongoConnectionUpdateDto(string ConnectionString);
