using System.Text;

namespace MongoVsSqlProject.Services;

public class BenchmarkOperationRow
{
    public string Operation { get; set; } = string.Empty;
    public long SqlMs { get; set; }
    public long MongoEmbeddedMs { get; set; }
    public long? MongoIndexedMs { get; set; }
    public long? MongoReferencedMs { get; set; }
    public long? MongoSchemaMs { get; set; }
    public long? MongoCloudMs { get; set; }
    public int AffectedOrReturnedCount { get; set; }
    public string Winner => SqlMs <= MongoEmbeddedMs ? "SQL" : "MongoDB";
}

public class ScaleBenchmarkResult
{
    public int Scale { get; set; }
    public List<BenchmarkOperationRow> Rows { get; set; } = new();
    public string ConsoleTableOutput { get; set; } = string.Empty;
}

public class FullBenchmarkReport
{
    public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
    public string VariantDescription { get; set; } = string.Empty;
    public List<ScaleBenchmarkResult> ScaleResults { get; set; } = new();
    public List<ReligionAggregationResultDto> SampleAggregationResults { get; set; } = new();
    public List<SchemaViolationTestResult> SchemaViolationTests { get; set; } = new();
    public string CombinedAsciiOutput { get; set; } = string.Empty;
}

public class BenchmarkRequestOptions
{
    public List<int> Scales { get; set; } = [100, 1000, 100000];
    public bool IncludeIndexComparison { get; set; } = true;
    public bool IncludeReferencingComparison { get; set; } = true;
    public bool IncludeUnwindAggregation { get; set; } = true;
    public bool IncludeJsonSchemaTests { get; set; } = true;
    public bool IncludeCloudComparison { get; set; } = false;
    public string? CloudConnectionString { get; set; }
}

/// <summary>
/// SCHRITT 3 (Pflichtteil) + ALLE ERWEITERTEN KOMPETENZEN (Bonuspunkte):
/// Führt die CRUD-Operationen nacheinander auf SQL und MongoDB in 3 Skalierungen (100 - 1.000 - 100.000) aus
/// und protokolliert detaillierte Laufzeiten sowie die Konsolen-Tabellen (wie in Beispielprint_Laufzeitvergleich.png).
/// </summary>
public class BenchmarkRunnerService
{
    private readonly DataGeneratorService _generator;
    private readonly SqlPersistenceService _sqlService;
    private readonly MongoPersistenceService _mongoService;

    public BenchmarkRunnerService(
        DataGeneratorService generator,
        SqlPersistenceService sqlService,
        MongoPersistenceService mongoService)
    {
        _generator = generator;
        _sqlService = sqlService;
        _mongoService = mongoService;
    }

    public async Task<FullBenchmarkReport> RunBenchmarkSuiteAsync(BenchmarkRequestOptions options)
    {
        var report = new FullBenchmarkReport
        {
            ExecutedAtUtc = DateTime.UtcNow,
            VariantDescription = BuildVariantSummary(options)
        };

        var asciiBuilder = new StringBuilder();

        foreach (int scale in options.Scales)
        {
            var scaleResult = new ScaleBenchmarkResult { Scale = scale };
            var data = _generator.GenerateData(scale);

            // ----------------------------------------------------------------
            // 1. WRITE (CREATE) - 100 / 1.000 / 100.000
            // ----------------------------------------------------------------
            long sqlCreateMs = await _sqlService.InsertBatchAsync(data);
            long mongoEmbedCreateMs = await _mongoService.InsertEmbeddedBatchAsync(data.MongoEmbeddedStudents, withIndex: false);

            long? mongoRefCreateMs = null;
            // Bei 100.000 dauert $lookup über unindizierte Collections extrem lange, daher Referencing optional oder mit Index
            if (options.IncludeReferencingComparison && scale <= 10000)
            {
                mongoRefCreateMs = await _mongoService.InsertReferencedBatchAsync(data);
            }

            long? mongoSchemaCreateMs = null;
            if (options.IncludeJsonSchemaTests)
            {
                mongoSchemaCreateMs = await _mongoService.InsertWithJsonSchemaAsync(data.MongoEmbeddedStudents);
            }

            var requestedCloud = options.CloudConnectionString?.Trim();
            bool requestedValid = !string.IsNullOrWhiteSpace(requestedCloud)
                && (requestedCloud.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase)
                    || requestedCloud.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase));
            string? cloudConn = requestedValid ? requestedCloud : _mongoService.GetAtlasConnectionString();

            long? mongoCloudCreateMs = null;
            bool runCloudForThisScale = options.IncludeCloudComparison
                                        && !string.IsNullOrWhiteSpace(cloudConn)
                                        && scale <= 10000; // Schutz vor Atlas Free-Tier Quota-Limit bei 100k
            if (runCloudForThisScale)
            {
                mongoCloudCreateMs = await _mongoService.InsertEmbeddedBatchAsync(
                    data.MongoEmbeddedStudents,
                    withIndex: false,
                    connString: cloudConn);
            }

            // ----------------------------------------------------------------
            // 2. 4x FIND (Ohne Filter | Filter | Filter+Projektion | Filter+Projektion+Sort)
            // ----------------------------------------------------------------
            var sqlFind1 = await _sqlService.FindWithoutFilterAsync();
            var mongoFind1 = await _mongoService.FindEmbeddedWithoutFilterAsync();

            var sqlFind2 = await _sqlService.FindWithFilterAsync("Wien", 350);
            var mongoFind2 = await _mongoService.FindEmbeddedWithFilterAsync("Wien", 350);

            var sqlFind3 = await _sqlService.FindWithFilterAndProjectionAsync("Wien", 350);
            var mongoFind3 = await _mongoService.FindEmbeddedWithFilterAndProjectionAsync("Wien", 350);

            var sqlFind4 = await _sqlService.FindWithFilterProjectionAndSortAsync("Wien", 350);
            var mongoFind4 = await _mongoService.FindEmbeddedWithFilterProjectionAndSortAsync("Wien", 350);

            // Optional: Referencing Reads ($lookup)
            long? refFind1 = null, refFind2 = null, refFind3 = null, refFind4 = null;
            if (options.IncludeReferencingComparison && scale <= 10000)
            {
                refFind1 = (await _mongoService.FindReferencedWithoutFilterAsync()).ElapsedMs;
                refFind2 = (await _mongoService.FindReferencedWithFilterAsync("Wien", 350)).ElapsedMs;
                refFind3 = (await _mongoService.FindReferencedWithFilterAndProjectionAsync("Wien", 350)).ElapsedMs;
                refFind4 = (await _mongoService.FindReferencedWithFilterProjectionAndSortAsync("Wien", 350)).ElapsedMs;
            }

            // Optional: Cloud Reads
            long? cloudFind1 = null, cloudFind2 = null, cloudFind3 = null, cloudFind4 = null;
            if (runCloudForThisScale)
            {
                cloudFind1 = (await _mongoService.FindEmbeddedWithoutFilterAsync(cloudConn)).ElapsedMs;
                cloudFind2 = (await _mongoService.FindEmbeddedWithFilterAsync("Wien", 350, cloudConn)).ElapsedMs;
                cloudFind3 = (await _mongoService.FindEmbeddedWithFilterAndProjectionAsync("Wien", 350, cloudConn)).ElapsedMs;
                cloudFind4 = (await _mongoService.FindEmbeddedWithFilterProjectionAndSortAsync("Wien", 350, cloudConn)).ElapsedMs;
            }

            // Optional: Index-Vergleich (+1.0 Punkt) - Jetzt Index auf Embedded setzen und Reads erneut messen!
            long? idxCreateMs = null, idxFind1 = null, idxFind2 = null, idxFind3 = null, idxFind4 = null;
            if (options.IncludeIndexComparison)
            {
                await _mongoService.CreateIndexesOnEmbeddedAsync();
                idxFind1 = (await _mongoService.FindEmbeddedWithoutFilterAsync()).ElapsedMs;
                idxFind2 = (await _mongoService.FindEmbeddedWithFilterAsync("Wien", 350)).ElapsedMs;
                idxFind3 = (await _mongoService.FindEmbeddedWithFilterAndProjectionAsync("Wien", 350)).ElapsedMs;
                idxFind4 = (await _mongoService.FindEmbeddedWithFilterProjectionAndSortAsync("Wien", 350)).ElapsedMs;
            }

            // ----------------------------------------------------------------
            // 3. BONUS (+0.5 Punkte): AGGREGATION MIT $UNWIND vs. SQL GROUP BY JOIN
            // ----------------------------------------------------------------
            long? sqlAggMs = null, mongoUnwindMs = null;
            if (options.IncludeUnwindAggregation)
            {
                var sqlAgg = await _sqlService.RunReligionAggregationAsync();
                var mongoAgg = await _mongoService.RunUnwindAggregationAsync();
                sqlAggMs = sqlAgg.ElapsedMs;
                mongoUnwindMs = mongoAgg.ElapsedMs;

                if (report.SampleAggregationResults.Count == 0)
                {
                    report.SampleAggregationResults = mongoAgg.Results;
                }
            }

            // ----------------------------------------------------------------
            // 4. 2x UPDATE (1x mit Filter, 1x ohne Filter)
            // ----------------------------------------------------------------
            if (options.IncludeIndexComparison)
            {
                await _mongoService.DropIndexesOnEmbeddedAsync();
            }

            var sqlUpdFilter = await _sqlService.UpdateWithFilterAsync("Wien");
            var mongoUpdFilter = await _mongoService.UpdateEmbeddedWithFilterAsync("Wien");

            var sqlUpdAll = await _sqlService.UpdateWithoutFilterAsync();
            var mongoUpdAll = await _mongoService.UpdateEmbeddedWithoutFilterAsync();

            long? idxUpdFilter = null, idxUpdAll = null;
            if (options.IncludeIndexComparison)
            {
                await _mongoService.CreateIndexesOnEmbeddedAsync();
                idxUpdFilter = (await _mongoService.UpdateEmbeddedWithFilterAsync("Wien")).ElapsedMs;
                idxUpdAll = (await _mongoService.UpdateEmbeddedWithoutFilterAsync()).ElapsedMs;
            }

            long? refUpdFilter = null, refUpdAll = null;
            if (options.IncludeReferencingComparison && scale <= 10000)
            {
                refUpdFilter = (await _mongoService.UpdateReferencedWithFilterAsync("Wien")).ElapsedMs;
                refUpdAll = (await _mongoService.UpdateReferencedWithoutFilterAsync()).ElapsedMs;
            }

            long? cloudUpdFilter = null, cloudUpdAll = null;
            if (runCloudForThisScale)
            {
                cloudUpdFilter = (await _mongoService.UpdateEmbeddedWithFilterAsync("Wien", cloudConn)).ElapsedMs;
                cloudUpdAll = (await _mongoService.UpdateEmbeddedWithoutFilterAsync(cloudConn)).ElapsedMs;
            }

            // ----------------------------------------------------------------
            // 5. 1x DELETE mit Filter (City == "Innsbruck")
            // ----------------------------------------------------------------
            if (options.IncludeIndexComparison)
            {
                await _mongoService.DropIndexesOnEmbeddedAsync();
            }

            var sqlDel = await _sqlService.DeleteWithFilterAsync("Innsbruck");
            var mongoDel = await _mongoService.DeleteEmbeddedWithFilterAsync("Innsbruck");

            long? refDel = null;
            if (options.IncludeReferencingComparison && scale <= 10000)
            {
                refDel = (await _mongoService.DeleteReferencedWithFilterAsync("Innsbruck")).ElapsedMs;
            }

            long? cloudDel = null;
            if (runCloudForThisScale)
            {
                cloudDel = (await _mongoService.DeleteEmbeddedWithFilterAsync("Innsbruck", cloudConn)).ElapsedMs;
            }

            // Falls Index-Vergleich aktiv: Insert & Delete MIT gesetztem Index messen
            long? idxDelMs = null;
            if (options.IncludeIndexComparison)
            {
                idxCreateMs = await _mongoService.InsertEmbeddedBatchAsync(data.MongoEmbeddedStudents, withIndex: true);
                idxDelMs = (await _mongoService.DeleteEmbeddedWithFilterAsync("Innsbruck")).ElapsedMs;
            }

            // Rows befüllen
            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "CREATE (Batch Write)",
                SqlMs = sqlCreateMs,
                MongoEmbeddedMs = mongoEmbedCreateMs,
                MongoIndexedMs = idxCreateMs,
                MongoReferencedMs = mongoRefCreateMs,
                MongoSchemaMs = mongoSchemaCreateMs,
                MongoCloudMs = mongoCloudCreateMs,
                AffectedOrReturnedCount = scale
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "FIND 1: Ohne Filter",
                SqlMs = sqlFind1.ElapsedMs,
                MongoEmbeddedMs = mongoFind1.ElapsedMs,
                MongoIndexedMs = idxFind1,
                MongoReferencedMs = refFind1,
                MongoCloudMs = cloudFind1,
                AffectedOrReturnedCount = mongoFind1.Count
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "FIND 2: Mit Filter (City & GPA)",
                SqlMs = sqlFind2.ElapsedMs,
                MongoEmbeddedMs = mongoFind2.ElapsedMs,
                MongoIndexedMs = idxFind2,
                MongoReferencedMs = refFind2,
                MongoCloudMs = cloudFind2,
                AffectedOrReturnedCount = mongoFind2.Count
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "FIND 3: Filter + Projektion",
                SqlMs = sqlFind3.ElapsedMs,
                MongoEmbeddedMs = mongoFind3.ElapsedMs,
                MongoIndexedMs = idxFind3,
                MongoReferencedMs = refFind3,
                MongoCloudMs = cloudFind3,
                AffectedOrReturnedCount = mongoFind3.Count
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "FIND 4: Filter + Projektion + Sort",
                SqlMs = sqlFind4.ElapsedMs,
                MongoEmbeddedMs = mongoFind4.ElapsedMs,
                MongoIndexedMs = idxFind4,
                MongoReferencedMs = refFind4,
                MongoCloudMs = cloudFind4,
                AffectedOrReturnedCount = mongoFind4.Count
            });

            if (options.IncludeUnwindAggregation && sqlAggMs.HasValue && mongoUnwindMs.HasValue)
            {
                scaleResult.Rows.Add(new BenchmarkOperationRow
                {
                    Operation = "BONUS: Aggregation ($unwind vs JOIN)",
                    SqlMs = sqlAggMs.Value,
                    MongoEmbeddedMs = mongoUnwindMs.Value,
                    AffectedOrReturnedCount = report.SampleAggregationResults.Count
                });
            }

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "UPDATE 1: Mit Filter (City='Wien')",
                SqlMs = sqlUpdFilter.ElapsedMs,
                MongoEmbeddedMs = mongoUpdFilter.ElapsedMs,
                MongoIndexedMs = idxUpdFilter,
                MongoReferencedMs = refUpdFilter,
                MongoCloudMs = cloudUpdFilter,
                AffectedOrReturnedCount = (int)mongoUpdFilter.Affected
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "UPDATE 2: Ohne Filter (Alle)",
                SqlMs = sqlUpdAll.ElapsedMs,
                MongoEmbeddedMs = mongoUpdAll.ElapsedMs,
                MongoIndexedMs = idxUpdAll,
                MongoReferencedMs = refUpdAll,
                MongoCloudMs = cloudUpdAll,
                AffectedOrReturnedCount = (int)mongoUpdAll.Affected
            });

            scaleResult.Rows.Add(new BenchmarkOperationRow
            {
                Operation = "DELETE: Mit Filter (City='Innsbruck')",
                SqlMs = sqlDel.ElapsedMs,
                MongoEmbeddedMs = mongoDel.ElapsedMs,
                MongoIndexedMs = idxDelMs,
                MongoReferencedMs = refDel,
                MongoCloudMs = cloudDel,
                AffectedOrReturnedCount = (int)mongoDel.Deleted
            });

            // Konsolen-Screenshot-Format (wie Beispielprint_Laufzeitvergleich(1).png vom Lehrer)
            long avgSqlRead = (sqlFind1.ElapsedMs + sqlFind2.ElapsedMs + sqlFind3.ElapsedMs + sqlFind4.ElapsedMs) / 4;
            long avgMongoRead = (mongoFind1.ElapsedMs + mongoFind2.ElapsedMs + mongoFind3.ElapsedMs + mongoFind4.ElapsedMs) / 4;
            long totalSqlUpdate = sqlUpdFilter.ElapsedMs + sqlUpdAll.ElapsedMs;
            long totalMongoUpdate = mongoUpdFilter.ElapsedMs + mongoUpdAll.ElapsedMs;

            var tableSb = new StringBuilder();
            tableSb.AppendLine($"{scale}:");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine("|        | SQL     | Mongo   |");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine($"| CREATE | {sqlCreateMs,5}ms | {mongoEmbedCreateMs,5}ms |");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine($"| READ   | {avgSqlRead,5}ms | {avgMongoRead,5}ms |");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine($"| UPDATE | {totalSqlUpdate,5}ms | {totalMongoUpdate,5}ms |");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine($"| DELETE | {sqlDel.ElapsedMs,5}ms | {mongoDel.ElapsedMs,5}ms |");
            tableSb.AppendLine("--------------------------------");
            tableSb.AppendLine($"Count: {mongoFind2.Count}");

            scaleResult.ConsoleTableOutput = tableSb.ToString();
            asciiBuilder.AppendLine(scaleResult.ConsoleTableOutput);
            Console.WriteLine(scaleResult.ConsoleTableOutput);

            report.ScaleResults.Add(scaleResult);
        }

        // Negativ-Tests für JSON-Schema (+0.75 Punkte)
        if (options.IncludeJsonSchemaTests)
        {
            report.SchemaViolationTests = await _mongoService.RunSchemaViolationTestsAsync();
        }

        // Zum Abschluss: Sinnvollen Grundbestand (100 Schüler) in der Embedded Collection belassen,
        // damit man im Frontend sofort Daten sieht und CRUD-Buttons testen kann.
        var defaultFrontendData = _generator.GenerateData(100);
        await _sqlService.InsertBatchAsync(defaultFrontendData);
        await _mongoService.InsertEmbeddedBatchAsync(defaultFrontendData.MongoEmbeddedStudents, withIndex: true);
        await _mongoService.InsertReferencedBatchAsync(defaultFrontendData);
        await _mongoService.InsertWithJsonSchemaAsync(defaultFrontendData.MongoEmbeddedStudents);

        report.CombinedAsciiOutput = asciiBuilder.ToString();
        return report;
    }

    private static string BuildVariantSummary(BenchmarkRequestOptions opts)
    {
        var parts = new List<string> { "Pflichtteil (SQL vs. Mongo Embedded)" };
        if (opts.IncludeIndexComparison) parts.Add("Mongo Index (+1.0 Pkt)");
        if (opts.IncludeReferencingComparison) parts.Add("Mongo Referencing (+1.0 Pkt)");
        if (opts.IncludeUnwindAggregation) parts.Add("$unwind Aggregation (+0.5 Pkt)");
        if (opts.IncludeJsonSchemaTests) parts.Add("$jsonSchema & Violation Tests (+0.75 Pkt)");
        if (opts.IncludeCloudComparison) parts.Add("MongoDB Atlas Cloud (+0.5 Pkt)");
        return string.Join(" | ", parts);
    }
}
