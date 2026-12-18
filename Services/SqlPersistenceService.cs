using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MongoVsSqlProject.Data;
using MongoVsSqlProject.Models.Sql;

namespace MongoVsSqlProject.Services;

public class SqlPersistenceService
{
    private readonly IDbContextFactory<SchoolSqlDbContext> _contextFactory;

    public SqlPersistenceService(IDbContextFactory<SchoolSqlDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task ResetAndEnsureCreatedAsync()
    {
        await using var db = await _contextFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();

        // Schnelles Leeren aller 4 Tabellen in richtiger FK-Reihenfolge
        await db.ReligionEnrollments.ExecuteDeleteAsync();
        await db.Students.ExecuteDeleteAsync();
        await db.SchoolClasses.ExecuteDeleteAsync();
        await db.Religions.ExecuteDeleteAsync();
    }

    /// <summary>
    /// WRITE (Create) für 100 / 1.000 / 100.000 Schüler inkl. Klassen, Religionen & m:n Enrollments
    /// </summary>
    public async Task<long> InsertBatchAsync(GeneratedBatchData data)
    {
        await using var db = await _contextFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();

        await using var tx = await db.Database.BeginTransactionAsync();

        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(424242);");
        }

        await db.ReligionEnrollments.ExecuteDeleteAsync();
        await db.Students.ExecuteDeleteAsync();
        await db.SchoolClasses.ExecuteDeleteAsync();
        await db.Religions.ExecuteDeleteAsync();

        var sw = Stopwatch.StartNew();
        db.ChangeTracker.AutoDetectChangesEnabled = false;

        await db.Religions.AddRangeAsync(data.SqlReligions);
        await db.SchoolClasses.AddRangeAsync(data.SqlClasses);
        await db.SaveChangesAsync();

        // Chunked Insert für große Mengen (100.000+)
        const int chunkSize = 5000;
        for (int i = 0; i < data.SqlStudents.Count; i += chunkSize)
        {
            var studentChunk = data.SqlStudents.Skip(i).Take(chunkSize);
            await db.Students.AddRangeAsync(studentChunk);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        for (int i = 0; i < data.SqlEnrollments.Count; i += chunkSize)
        {
            var enrollChunk = data.SqlEnrollments.Skip(i).Take(chunkSize);
            await db.ReligionEnrollments.AddRangeAsync(enrollChunk);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        await tx.CommitAsync();
        sw.Stop();
        return sw.ElapsedMilliseconds;
    }

    /// <summary>
    /// 1. FIND ohne Filter (inkl. Joins auf Klasse & m:n Religionen)
    /// </summary>
    public async Task<(long ElapsedMs, int Count)> FindWithoutFilterAsync()
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        var list = await db.Students
            .AsNoTracking()
            .AsSplitQuery()
            .Include(s => s.SchoolClass)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Religion)
            .ToListAsync();

        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    /// <summary>
    /// 2. FIND mit Filter (z.B. City == "Wien" UND GpaPoints >= 350)
    /// </summary>
    public async Task<(long ElapsedMs, int Count)> FindWithFilterAsync(string city = "Wien", int minGpa = 350)
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        var list = await db.Students
            .AsNoTracking()
            .AsSplitQuery()
            .Include(s => s.SchoolClass)
            .Include(s => s.Enrollments)
                .ThenInclude(e => e.Religion)
            .Where(s => s.City == city && s.GpaPoints >= minGpa)
            .ToListAsync();

        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    /// <summary>
    /// 3. FIND mit Filter und Projektion (nur ausgewählte Felder für das Frontend)
    /// </summary>
    public async Task<(long ElapsedMs, int Count)> FindWithFilterAndProjectionAsync(string city = "Wien", int minGpa = 350)
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        var list = await db.Students
            .AsNoTracking()
            .Where(s => s.City == city && s.GpaPoints >= minGpa)
            .Select(s => new
            {
                s.Id,
                FullName = s.FirstName + " " + s.LastName,
                s.Email,
                s.GpaPoints,
                ClassName = s.SchoolClass != null ? s.SchoolClass.Name : ""
            })
            .ToListAsync();

        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    /// <summary>
    /// 4. FIND mit Filter, Projektion und Sortierung (Sortiert nach GpaPoints DESC, LastName ASC)
    /// </summary>
    public async Task<(long ElapsedMs, int Count)> FindWithFilterProjectionAndSortAsync(string city = "Wien", int minGpa = 350)
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        var list = await db.Students
            .AsNoTracking()
            .Where(s => s.City == city && s.GpaPoints >= minGpa)
            .OrderByDescending(s => s.GpaPoints)
            .ThenBy(s => s.LastName)
            .Select(s => new
            {
                s.Id,
                FullName = s.FirstName + " " + s.LastName,
                s.Email,
                s.GpaPoints,
                ClassName = s.SchoolClass != null ? s.SchoolClass.Name : ""
            })
            .ToListAsync();

        sw.Stop();
        return (sw.ElapsedMilliseconds, list.Count);
    }

    /// <summary>
    /// UPDATE mit Filter (z.B. alle Schüler in Wien erhalten +10 GpaPoints)
    /// </summary>
    public async Task<(long ElapsedMs, int Affected)> UpdateWithFilterAsync(string city = "Wien")
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        int affected = await db.Students
            .Where(s => s.City == city)
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.GpaPoints, s => s.GpaPoints + 10));

        sw.Stop();
        return (sw.ElapsedMilliseconds, affected);
    }

    /// <summary>
    /// UPDATE ohne Filter (alle Schüler erhalten +1 GpaPoints)
    /// </summary>
    public async Task<(long ElapsedMs, int Affected)> UpdateWithoutFilterAsync()
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        int affected = await db.Students
            .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.GpaPoints, s => s.GpaPoints + 1));

        sw.Stop();
        return (sw.ElapsedMilliseconds, affected);
    }

    /// <summary>
    /// DELETE mit Filter (Lösche alle Schüler aus "Innsbruck" inkl. abhängiger m:n Enrollments)
    /// </summary>
    public async Task<(long ElapsedMs, int Deleted)> DeleteWithFilterAsync(string city = "Innsbruck")
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        // In SQL müssen Foreign Keys geprüft bzw. abhängige m:n Zeilen mitgelöscht werden
        int deleted = await db.Students
            .Where(s => s.City == city)
            .ExecuteDeleteAsync();

        sw.Stop();
        return (sw.ElapsedMilliseconds, deleted);
    }

    /// <summary>
    /// BONUS (+0.5 Punkte):
    /// Abfrage über die m:n Zwischentabelle gruppiert nach Religion & Schuljahr (Äquivalent zu Mongo $unwind + $group).
    /// "Wie viele Schüler besuchen welche Religion pro Schuljahr und wie ist der Notenschnitt?"
    /// </summary>
    public async Task<(long ElapsedMs, List<ReligionAggregationResultDto> Results)> RunReligionAggregationAsync()
    {
        var sw = Stopwatch.StartNew();
        await using var db = await _contextFactory.CreateDbContextAsync();

        var query = await db.ReligionEnrollments
            .AsNoTracking()
            .Include(e => e.Religion)
            .GroupBy(e => new { e.SchoolYear, ReligionCode = e.Religion!.Code, ReligionName = e.Religion.Name })
            .Select(g => new ReligionAggregationResultDto
            {
                SchoolYear = g.Key.SchoolYear,
                ReligionCode = g.Key.ReligionCode,
                ReligionName = g.Key.ReligionName,
                StudentCount = g.Count(),
                AverageGrade = g.Average(x => (double)x.Grade)
            })
            .OrderBy(r => r.SchoolYear)
            .ThenByDescending(r => r.StudentCount)
            .ToListAsync();

        foreach (var item in query)
        {
            item.AverageGrade = Math.Round(item.AverageGrade, 2);
        }

        sw.Stop();
        return (sw.ElapsedMilliseconds, query);
    }

    /// <summary>
    /// Datenbank-Inspektor für alle 4 relationalen SQL-Tabellen (zur Live-Demonstration im UI)
    /// </summary>
    public async Task<object> InspectSqlTablesAsync(int limit = 25)
    {
        await using var db = await _contextFactory.CreateDbContextAsync();

        int classCount = await db.SchoolClasses.CountAsync();
        int studentCount = await db.Students.CountAsync();
        int religionCount = await db.Religions.CountAsync();
        int enrollmentCount = await db.ReligionEnrollments.CountAsync();

        var classes = await db.SchoolClasses.AsNoTracking().OrderBy(c => c.Id).Take(limit).ToListAsync();
        var religions = await db.Religions.AsNoTracking().OrderBy(r => r.Id).Take(limit).ToListAsync();
        var students = await db.Students.AsNoTracking().OrderBy(s => s.Id).Take(limit)
            .Select(s => new { s.Id, s.FirstName, s.LastName, s.Email, s.City, s.GpaPoints, s.SchoolClassId })
            .ToListAsync();
        var enrollments = await db.ReligionEnrollments.AsNoTracking().OrderBy(e => e.Id).Take(limit)
            .Select(e => new { e.Id, e.StudentId, e.ReligionId, e.SchoolYear, e.Grade, e.IsSignedOff })
            .ToListAsync();

        return new
        {
            counts = new
            {
                schoolClasses = classCount,
                students = studentCount,
                religions = religionCount,
                religionEnrollments = enrollmentCount
            },
            schoolClasses = classes,
            religions = religions,
            students = students,
            religionEnrollments = enrollments
        };
    }
}

public class ReligionAggregationResultDto
{
    public string SchoolYear { get; set; } = string.Empty;
    public string ReligionCode { get; set; } = string.Empty;
    public string ReligionName { get; set; } = string.Empty;
    public int StudentCount { get; set; }
    public double AverageGrade { get; set; }
}
