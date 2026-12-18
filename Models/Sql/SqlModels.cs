using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace MongoVsSqlProject.Models.Sql;

/// <summary>
/// Tabelle 1: Schulklasse (1:n zu Schüler)
/// </summary>
public class SqlSchoolClass
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    [Required]
    [MaxLength(20)]
    public string Name { get; set; } = string.Empty; // z.B. "5AHIF", "4BHIF"

    [Required]
    [MaxLength(100)]
    public string Department { get; set; } = string.Empty; // z.B. "Informatik"

    [Required]
    [MaxLength(100)]
    public string HeadTeacher { get; set; } = string.Empty;

    public int RoomNumber { get; set; }

    public List<SqlStudent> Students { get; set; } = new();
}

/// <summary>
/// Tabelle 2: Schüler (n:1 zu Schulklasse, m:n zu Religion/Fach über SqlReligionEnrollment)
/// </summary>
public class SqlStudent
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    [Required]
    [MaxLength(80)]
    public string FirstName { get; set; } = string.Empty;

    [Required]
    [MaxLength(80)]
    public string LastName { get; set; } = string.Empty;

    [Required]
    [MaxLength(150)]
    public string Email { get; set; } = string.Empty;

    public DateTime BirthDate { get; set; }

    [Required]
    [MaxLength(60)]
    public string City { get; set; } = string.Empty;

    public int GpaPoints { get; set; } // Notendurchschnitt-Punkte (z.B. 100 - 500)

    public int SchoolClassId { get; set; }

    [ForeignKey(nameof(SchoolClassId))]
    public SqlSchoolClass? SchoolClass { get; set; }

    public List<SqlReligionEnrollment> Enrollments { get; set; } = new();
}

/// <summary>
/// Tabelle 3: Religion / Wahlpflichtfach (1:n zu SqlReligionEnrollment -> m:n mit Schüler)
/// </summary>
public class SqlReligion
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Id { get; set; }

    [Required]
    [MaxLength(50)]
    public string Code { get; set; } = string.Empty; // z.B. "RK", "EV", "ISL", "ETH", "ORTH"

    [Required]
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty; // z.B. "Römisch-Katholisch", "Ethik"

    [Required]
    [MaxLength(100)]
    public string TeacherName { get; set; } = string.Empty;

    public List<SqlReligionEnrollment> Enrollments { get; set; } = new();
}

/// <summary>
/// Tabelle 4: m:n Zwischentabelle (Historisierte Religions-/Fachanmeldung pro Schuljahr mit Note)
/// </summary>
public class SqlReligionEnrollment
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int StudentId { get; set; }

    [ForeignKey(nameof(StudentId))]
    public SqlStudent? Student { get; set; }

    public int ReligionId { get; set; }

    [ForeignKey(nameof(ReligionId))]
    public SqlReligion? Religion { get; set; }

    [Required]
    [MaxLength(20)]
    public string SchoolYear { get; set; } = string.Empty; // z.B. "2024/25", "2025/26", "2026/27"

    public int Grade { get; set; } // Note 1 - 5

    public bool IsSignedOff { get; set; }
}
