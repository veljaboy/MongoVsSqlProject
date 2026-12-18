using Microsoft.EntityFrameworkCore;
using MongoVsSqlProject.Models.Sql;

namespace MongoVsSqlProject.Data;

public class SchoolSqlDbContext : DbContext
{
    public SchoolSqlDbContext(DbContextOptions<SchoolSqlDbContext> options) : base(options)
    {
    }

    public DbSet<SqlSchoolClass> SchoolClasses => Set<SqlSchoolClass>();
    public DbSet<SqlStudent> Students => Set<SqlStudent>();
    public DbSet<SqlReligion> Religions => Set<SqlReligion>();
    public DbSet<SqlReligionEnrollment> ReligionEnrollments => Set<SqlReligionEnrollment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<SqlSchoolClass>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Name);
        });

        modelBuilder.Entity<SqlStudent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.SchoolClass)
                  .WithMany(c => c.Students)
                  .HasForeignKey(e => e.SchoolClassId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SqlReligion>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.Code);
        });

        modelBuilder.Entity<SqlReligionEnrollment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Student)
                  .WithMany(s => s.Enrollments)
                  .HasForeignKey(e => e.StudentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Religion)
                  .WithMany(r => r.Enrollments)
                  .HasForeignKey(e => e.ReligionId)
                  .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
