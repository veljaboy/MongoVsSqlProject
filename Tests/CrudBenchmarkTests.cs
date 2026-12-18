using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MongoVsSqlProject.Data;
using MongoVsSqlProject.Services;
using Xunit;
using Xunit.Abstractions;

namespace MongoVsSqlProject.Tests;

public class SimpleDbContextFactory : IDbContextFactory<SchoolSqlDbContext>
{
    private readonly DbContextOptions<SchoolSqlDbContext> _options;

    public SimpleDbContextFactory(DbContextOptions<SchoolSqlDbContext> options)
    {
        _options = options;
    }

    public SchoolSqlDbContext CreateDbContext() => new SchoolSqlDbContext(_options);
}

public class CrudBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    public CrudBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Full_Crud_And_Bonus_Benchmark_Suite_Should_Execute_And_Track_Runtimes()
    {
        var configDict = new Dictionary<string, string?>
        {
            { "DatabaseSettings:MongoLocalConnection", "mongodb://localhost:27017" },
            { "DatabaseSettings:MongoDatabaseName", "SchoolComparisonTestDb" }
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(configDict).Build();

        var sqlOptions = new DbContextOptionsBuilder<SchoolSqlDbContext>()
            .UseSqlite("Data Source=unit_test_school.db")
            .Options;

        var generator = new DataGeneratorService();
        var sqlService = new SqlPersistenceService(new SimpleDbContextFactory(sqlOptions));
        var mongoService = new MongoPersistenceService(config);

        var (connected, msg) = await mongoService.CheckConnectionAsync();
        Assert.True(connected, $"MongoDB muss für den Test laufen: {msg}");

        var runner = new BenchmarkRunnerService(generator, sqlService, mongoService);

        var report = await runner.RunBenchmarkSuiteAsync(new BenchmarkRequestOptions
        {
            Scales = [100, 1000],
            IncludeIndexComparison = true,
            IncludeReferencingComparison = true,
            IncludeUnwindAggregation = true,
            IncludeJsonSchemaTests = true
        });

        _output.WriteLine(report.CombinedAsciiOutput);

        Assert.Equal(2, report.ScaleResults.Count);
        Assert.All(report.SchemaViolationTests, t => Assert.True(t.WasRejectedAsExpected, t.TestName));
    }
}
