using EduVerse.Contracts;
using MySqlConnector;

namespace EduVerse.Infrastructure.MySql;
public sealed partial class MySqlExamStore
{
 /// <summary>Ranks published results by percentage, because batches may sit papers with different totals.</summary>
 public async Task<IReadOnlyList<ExamRank>> RanksAsync(Guid tenant,Guid campus,Guid exam,CancellationToken ct)
 {
  var list=new List<ExamRank>();
  await using var db=Connect();await db.OpenAsync(ct);
  await using var cmd=new MySqlCommand("""
   SELECT RANK() OVER (ORDER BY r.percentage DESC) AS overall_rank,
     RANK() OVER (PARTITION BY en.academic_item_id ORDER BY r.percentage DESC) AS group_rank,
     r.enrollment_id,CONCAT(s.given_name,' ',s.family_name),s.admission_number,item.display_name,
     r.total_marks,r.maximum_marks,r.percentage
   FROM exam_result_publications r
   JOIN examinations e ON e.id=r.exam_id AND e.tenant_id=r.tenant_id AND e.campus_id=r.campus_id
   JOIN student_enrollments en ON en.id=r.enrollment_id AND en.tenant_id=r.tenant_id AND en.campus_id=r.campus_id
   JOIN students s ON s.id=en.student_id AND s.tenant_id=en.tenant_id AND s.campus_id=en.campus_id
   JOIN academic_catalog item ON item.id=en.academic_item_id AND item.tenant_id=en.tenant_id
     AND item.campus_id=en.campus_id
   WHERE r.tenant_id=@t AND r.campus_id=@c AND r.exam_id=@exam AND e.status='PUBLISHED'
   ORDER BY overall_rank,s.admission_number LIMIT 5000
   """,db);
  Add(cmd,("@t",Id(tenant)),("@c",Id(campus)),("@exam",Id(exam)));
  await using var r=await cmd.ExecuteReaderAsync(ct);
  while(await r.ReadAsync(ct))list.Add(new ExamRank(Convert.ToInt32(r.GetValue(0)),Convert.ToInt32(r.GetValue(1)),
   r.GetGuid(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetDecimal(6),r.GetDecimal(7),r.GetDecimal(8)));
  return list;
 }
}
