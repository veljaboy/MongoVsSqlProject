using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace MongoVsSqlProject.Models.Mongo;

/// <summary>
/// SCHRITT 2 (Pflichtteil - 1 Punkt):
/// MongoDB Embedded Modell ("Optimiert auf Frontend" - Schüler-Stammblatt mit eingebetteter Klasse
/// und eingebettetem Array der historisierten Religions-/Fachanmeldungen).
/// </summary>
public class MongoStudentEmbedded
{
    [BsonId]
    [BsonRepresentation(BsonType.String)]
    public string Id { get; set; } = string.Empty; // z.B. "STU-000001"

    [BsonElement("studentId")]
    public int StudentId { get; set; }

    [BsonElement("firstName")]
    public string FirstName { get; set; } = string.Empty;

    [BsonElement("lastName")]
    public string LastName { get; set; } = string.Empty;

    [BsonElement("email")]
    public string Email { get; set; } = string.Empty;

    [BsonElement("birthDate")]
    public DateTime BirthDate { get; set; }

    [BsonElement("city")]
    public string City { get; set; } = string.Empty;

    [BsonElement("gpaPoints")]
    public int GpaPoints { get; set; }

    [BsonElement("schoolClass")]
    public EmbeddedSchoolClassInfo SchoolClass { get; set; } = new();

    [BsonElement("enrollments")]
    public List<EmbeddedEnrollmentInfo> Enrollments { get; set; } = new();
}

public class EmbeddedSchoolClassInfo
{
    [BsonElement("classId")]
    public int ClassId { get; set; }

    [BsonElement("name")]
    public string Name { get; set; } = string.Empty;

    [BsonElement("department")]
    public string Department { get; set; } = string.Empty;

    [BsonElement("headTeacher")]
    public string HeadTeacher { get; set; } = string.Empty;

    [BsonElement("roomNumber")]
    public int RoomNumber { get; set; }
}

public class EmbeddedEnrollmentInfo
{
    [BsonElement("schoolYear")]
    public string SchoolYear { get; set; } = string.Empty;

    [BsonElement("religionCode")]
    public string ReligionCode { get; set; } = string.Empty;

    [BsonElement("religionName")]
    public string ReligionName { get; set; } = string.Empty;

    [BsonElement("teacherName")]
    public string TeacherName { get; set; } = string.Empty;

    [BsonElement("grade")]
    public int Grade { get; set; }

    [BsonElement("isSignedOff")]
    public bool IsSignedOff { get; set; }
}

// ============================================================================
// BONUS (+1.0 Punkt): Veränderte Version des Modells mit REFERENCING
// Statt alles einzubetten, werden SchoolClass und Religion in eigene
// Collections ausgelagert und über IDs referenziert ($lookup beim Lesen).
// ============================================================================

public class MongoSchoolClassRef
{
    [BsonId]
    public int Id { get; set; }

    [BsonElement("name")]
    public string Name { get; set; } = string.Empty;

    [BsonElement("department")]
    public string Department { get; set; } = string.Empty;

    [BsonElement("headTeacher")]
    public string HeadTeacher { get; set; } = string.Empty;

    [BsonElement("roomNumber")]
    public int RoomNumber { get; set; }
}

public class MongoReligionRef
{
    [BsonId]
    public int Id { get; set; }

    [BsonElement("code")]
    public string Code { get; set; } = string.Empty;

    [BsonElement("name")]
    public string Name { get; set; } = string.Empty;

    [BsonElement("teacherName")]
    public string TeacherName { get; set; } = string.Empty;
}

public class MongoStudentReferenced
{
    [BsonId]
    [BsonRepresentation(BsonType.String)]
    public string Id { get; set; } = string.Empty;

    [BsonElement("studentId")]
    public int StudentId { get; set; }

    [BsonElement("firstName")]
    public string FirstName { get; set; } = string.Empty;

    [BsonElement("lastName")]
    public string LastName { get; set; } = string.Empty;

    [BsonElement("email")]
    public string Email { get; set; } = string.Empty;

    [BsonElement("birthDate")]
    public DateTime BirthDate { get; set; }

    [BsonElement("city")]
    public string City { get; set; } = string.Empty;

    [BsonElement("gpaPoints")]
    public int GpaPoints { get; set; }

    /// <summary>
    /// Referenz auf MongoSchoolClassRef.Id (Normalized / Referencing)
    /// </summary>
    [BsonElement("schoolClassId")]
    public int SchoolClassId { get; set; }

    /// <summary>
    /// Referenzen auf ReligionId + Metadaten der Anmeldung
    /// </summary>
    [BsonElement("enrollmentRefs")]
    public List<ReferencedEnrollmentItem> EnrollmentRefs { get; set; } = new();
}

public class ReferencedEnrollmentItem
{
    [BsonElement("religionId")]
    public int ReligionId { get; set; }

    [BsonElement("schoolYear")]
    public string SchoolYear { get; set; } = string.Empty;

    [BsonElement("grade")]
    public int Grade { get; set; }

    [BsonElement("isSignedOff")]
    public bool IsSignedOff { get; set; }
}
