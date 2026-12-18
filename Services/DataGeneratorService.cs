using Bogus;
using MongoVsSqlProject.Models.Mongo;
using MongoVsSqlProject.Models.Sql;

namespace MongoVsSqlProject.Services;

public class GeneratedBatchData
{
    public List<SqlSchoolClass> SqlClasses { get; set; } = new();
    public List<SqlReligion> SqlReligions { get; set; } = new();
    public List<SqlStudent> SqlStudents { get; set; } = new();
    public List<SqlReligionEnrollment> SqlEnrollments { get; set; } = new();

    public List<MongoStudentEmbedded> MongoEmbeddedStudents { get; set; } = new();

    public List<MongoSchoolClassRef> MongoClassRefs { get; set; } = new();
    public List<MongoReligionRef> MongoReligionRefs { get; set; } = new();
    public List<MongoStudentReferenced> MongoReferencedStudents { get; set; } = new();
}

/// <summary>
/// SCHRITT 1 (Pflichtteil):
/// Skalierbarer Seed-Generator (Bogus) für 10 bis 100.000+ Datensätze.
/// Erzeugt deterministische Testdaten sowohl für das relationale Modell (4 Tabellen inkl. m:n)
/// als auch für MongoDB (Embedded & Referencing).
/// </summary>
public class DataGeneratorService
{
    private static readonly (int Id, string Code, string Name, string Teacher)[] PredefinedReligions =
    [
        (1, "RK", "Römisch-Katholisch", "Mag. Thomas Berger"),
        (2, "EV", "Evangelisch", "Mag. Sabine Lindner"),
        (3, "ISL", "Islamisch", "MMag. Karim Yilmaz"),
        (4, "ETH", "Ethik", "Dr. Claudia Hofer"),
        (5, "ORTH", "Orthodox", "Mag. Nikolaos Papadopoulos"),
        (6, "BUD", "Buddhistisch", "Mag. Lukas Chen")
    ];

    private static readonly string[] Departments = ["Informatik", "Medientechnik", "Elektronik", "Wirtschaftsingenieurwesen", "Biomedizin"];
    private static readonly string[] Cities = ["Wien", "Graz", "Linz", "Salzburg", "Innsbruck", "St. Pölten", "Wr. Neustadt", "Mödling"];
    private static readonly string[] SchoolYears = ["2024/25", "2025/26", "2026/27"];

    public GeneratedBatchData GenerateData(int studentCount, int seed = 42)
    {
        Randomizer.Seed = new Random(seed);
        var rand = new Random(seed);

        var result = new GeneratedBatchData();

        // 1. Religionen / Wahlpflichtfächer (Stammdaten)
        foreach (var rel in PredefinedReligions)
        {
            result.SqlReligions.Add(new SqlReligion
            {
                Id = rel.Id,
                Code = rel.Code,
                Name = rel.Name,
                TeacherName = rel.Teacher
            });

            result.MongoReligionRefs.Add(new MongoReligionRef
            {
                Id = rel.Id,
                Code = rel.Code,
                Name = rel.Name,
                TeacherName = rel.Teacher
            });
        }

        // 2. Schulklassen (ca. 1 Klasse pro 25 Schüler, mind. 10, max. 400)
        int classCount = Math.Clamp(studentCount / 25, 10, 400);
        var classFaker = new Faker("de");
        for (int c = 1; c <= classCount; c++)
        {
            int gradeLevel = ((c - 1) % 5) + 1;
            char section = (char)('A' + ((c - 1) % 6));
            string dept = Departments[(c - 1) % Departments.Length];
            string className = $"{gradeLevel}{section}HIF-{c:D3}";
            string headTeacher = $"Prof. {classFaker.Name.FirstName()} {classFaker.Name.LastName()}";
            int room = 100 + c;

            result.SqlClasses.Add(new SqlSchoolClass
            {
                Id = c,
                Name = className,
                Department = dept,
                HeadTeacher = headTeacher,
                RoomNumber = room
            });

            result.MongoClassRefs.Add(new MongoSchoolClassRef
            {
                Id = c,
                Name = className,
                Department = dept,
                HeadTeacher = headTeacher,
                RoomNumber = room
            });
        }

        // Fast arrays for fast generation of 100,000 records
        string[] firstNames = ["Lukas", "Anna", "Maximilian", "Sophie", "Felix", "Marie", "Jakob", "Lena", "David", "Sarah", "Tobias", "Hannah", "Jonas", "Laura", "Paul", "Julia", "Elias", "Katharina", "Alexander", "Leon"];
        string[] lastNames = ["Gruber", "Huber", "Bauer", "Wagner", "Müller", "Pichler", "Steiner", "Moser", "Mayer", "Hofer", "Leitner", "Berger", "Fuchs", "Eder", "Fischer", "Schmid", "Winkler", "Weber", "Schwarz", "Maier"];

        result.SqlStudents.Capacity = studentCount;
        result.SqlEnrollments.Capacity = studentCount * 3;
        result.MongoEmbeddedStudents.Capacity = studentCount;
        result.MongoReferencedStudents.Capacity = studentCount;

        for (int i = 1; i <= studentCount; i++)
        {
            string fName = firstNames[rand.Next(firstNames.Length)];
            string lName = lastNames[rand.Next(lastNames.Length)];
            string city = Cities[rand.Next(Cities.Length)];
            int gpa = rand.Next(100, 501);
            DateTime birthDate = new DateTime(2006 + (i % 5), (i % 12) + 1, (i % 28) + 1, 0, 0, 0, DateTimeKind.Utc);
            string email = $"{fName.ToLowerInvariant()}.{lName.ToLowerInvariant()}{i}@htl-dbi.at";

            var assignedClass = result.SqlClasses[(i - 1) % classCount];
            string docId = $"STU-{i:D6}";

            var sqlStudent = new SqlStudent
            {
                Id = i,
                FirstName = fName,
                LastName = lName,
                Email = email,
                BirthDate = birthDate,
                City = city,
                GpaPoints = gpa,
                SchoolClassId = assignedClass.Id
            };
            result.SqlStudents.Add(sqlStudent);

            var embeddedEnrollments = new List<EmbeddedEnrollmentInfo>(3);
            var referencedEnrollments = new List<ReferencedEnrollmentItem>(3);

            // Jeder Schüler hat 2 bis 3 historisierte Einträge (m:n zu Religion/Fach über die Schuljahre)
            int enrollmentCount = (i % 2 == 0) ? 3 : 2;
            int baseRelIndex = rand.Next(PredefinedReligions.Length);

            for (int y = 0; y < enrollmentCount; y++)
            {
                // Manche Schüler wechseln im letzten Jahr auf Ethik
                int relIdx = (y == 2 && i % 5 == 0) ? 3 : baseRelIndex;
                var rel = PredefinedReligions[relIdx];
                int grade = rand.Next(1, 6);
                bool signedOff = grade <= 4;
                string year = SchoolYears[y];

                result.SqlEnrollments.Add(new SqlReligionEnrollment
                {
                    StudentId = i,
                    ReligionId = rel.Id,
                    SchoolYear = year,
                    Grade = grade,
                    IsSignedOff = signedOff
                });

                embeddedEnrollments.Add(new EmbeddedEnrollmentInfo
                {
                    SchoolYear = year,
                    ReligionCode = rel.Code,
                    ReligionName = rel.Name,
                    TeacherName = rel.Teacher,
                    Grade = grade,
                    IsSignedOff = signedOff
                });

                referencedEnrollments.Add(new ReferencedEnrollmentItem
                {
                    ReligionId = rel.Id,
                    SchoolYear = year,
                    Grade = grade,
                    IsSignedOff = signedOff
                });
            }

            result.MongoEmbeddedStudents.Add(new MongoStudentEmbedded
            {
                Id = docId,
                StudentId = i,
                FirstName = fName,
                LastName = lName,
                Email = email,
                BirthDate = birthDate,
                City = city,
                GpaPoints = gpa,
                SchoolClass = new EmbeddedSchoolClassInfo
                {
                    ClassId = assignedClass.Id,
                    Name = assignedClass.Name,
                    Department = assignedClass.Department,
                    HeadTeacher = assignedClass.HeadTeacher,
                    RoomNumber = assignedClass.RoomNumber
                },
                Enrollments = embeddedEnrollments
            });

            result.MongoReferencedStudents.Add(new MongoStudentReferenced
            {
                Id = docId,
                StudentId = i,
                FirstName = fName,
                LastName = lName,
                Email = email,
                BirthDate = birthDate,
                City = city,
                GpaPoints = gpa,
                SchoolClassId = assignedClass.Id,
                EnrollmentRefs = referencedEnrollments
            });
        }

        return result;
    }
}
