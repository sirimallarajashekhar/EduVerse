using EduVerse.Contracts;
using MySqlConnector;

namespace EduVerse.Infrastructure.MySql;

public sealed partial class MySqlStudentStore
{
    public async Task<bool> LifecycleAsync(Guid tenant,Guid campus,Guid student,LifecycleCommand request,Guid actor,CancellationToken ct)
    {
        await using var db=Connect();await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        // Lock the student to serialize competing lifecycle transitions.
        string? status;
        await using(var check=new MySqlCommand("""
            SELECT status FROM students
            WHERE tenant_id=@tenant AND campus_id=@campus AND id=@student FOR UPDATE
            """,db,tx))
        {
            Add(check,("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)));
            status=await check.ExecuteScalarAsync(ct) as string;
        }
        if(status!="ACTIVE")return false;
        var training=await IsTraining(db,tx,tenant,ct);
        if(request.EnrollmentId is not null&&!training)
            throw new ArgumentException("Only training institutions can move or end a single enrollment.");
        // No enrollment means every active one, as schools and colleges expect.
        var active=new List<(Guid Item,Guid Year)>();
        await using(var read=new MySqlCommand("""
            SELECT academic_item_id,academic_year_id FROM student_enrollments
            WHERE tenant_id=@tenant AND campus_id=@campus AND student_id=@student AND status='ACTIVE'
              AND (@enrollment IS NULL OR id=@enrollment)
            ORDER BY created_utc DESC FOR UPDATE
            """,db,tx))
        {
            Add(read,("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)),
                ("@enrollment",request.EnrollmentId?.ToString("D")));
            await using var reader=await read.ExecuteReaderAsync(ct);
            while(await reader.ReadAsync(ct))active.Add((reader.GetGuid(0),reader.GetGuid(1)));
        }
        if(request.EnrollmentId is not null&&active.Count==0)return false;
        Guid? formerItem=request.EnrollmentId is null?null:active[0].Item;
        if(request.Action=="PROMOTE")
        {
            var placement=new EnrollmentCreate(request.AcademicYearId!.Value,request.AcademicItemId!.Value);
            if(!await ValidPlacement(db,tx,tenant,campus,placement,ct))return false;
            if(active.Count==0)return false;
            if(training&&active.Count>1)
                throw new ArgumentException("Choose which course or batch to move the student from.");
            formerItem=active[0].Item;
            if(training&&active[0]==(placement.AcademicItemId,placement.AcademicYearId))
                throw new ArgumentException("The student is already in this course or batch.");
            await using(var old=new MySqlCommand("""
                UPDATE student_enrollments SET status='PROMOTED',
                  enrollment_slot=IF(@training,id,enrollment_slot)
                WHERE tenant_id=@tenant AND campus_id=@campus AND student_id=@student AND status='ACTIVE'
                  AND (@enrollment IS NULL OR id=@enrollment)
                """,db,tx))
            {
                Add(old,("@training",training),("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)),
                    ("@enrollment",request.EnrollmentId?.ToString("D")));
                await old.ExecuteNonQueryAsync(ct);
            }
            await using(var added=new MySqlCommand("""
                INSERT INTO student_enrollments
                  (id,tenant_id,campus_id,student_id,academic_year_id,academic_item_id,enrollment_slot)
                VALUES (@id,@tenant,@campus,@student,@year,@item,@slot)
                """,db,tx))
            {
                Add(added,("@id",Id(Guid.NewGuid())),("@tenant",Id(tenant)),("@campus",Id(campus)),
                    ("@student",Id(student)),("@year",Id(placement.AcademicYearId)),("@item",Id(placement.AcademicItemId)),
                    ("@slot",EnrollmentSlot(training,placement.AcademicItemId)));
                await added.ExecuteNonQueryAsync(ct);
            }
        }
        else
        {
            if(request.Action=="TRANSFER")
            {
                if(request.TargetCampusId is not Guid destination||destination==campus||
                   !await ActiveCampus(db,tx,tenant,destination,ct))return false;
            }
            // Ending one course leaves the student active in the others.
            if(request.EnrollmentId is null)
            {
                await using var update=new MySqlCommand("""
                UPDATE students SET status=@status WHERE tenant_id=@tenant AND campus_id=@campus AND id=@student
                """,db,tx);
                Add(update,("@status",request.Action=="TRANSFER"?"TRANSFERRED":"WITHDRAWN"),
                    ("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)));
                await update.ExecuteNonQueryAsync(ct);
            }
            await using(var enrollments=new MySqlCommand("""
                UPDATE student_enrollments SET status=@status,
                  enrollment_slot=IF(@training,id,enrollment_slot)
                WHERE tenant_id=@tenant AND campus_id=@campus AND student_id=@student AND status='ACTIVE'
                  AND (@enrollment IS NULL OR id=@enrollment)
                """,db,tx))
            {
                Add(enrollments,("@training",training),("@enrollment",request.EnrollmentId?.ToString("D")),
                    ("@status",request.Action=="TRANSFER"?"TRANSFERRED":"WITHDRAWN"),
                    ("@tenant",Id(tenant)),("@campus",Id(campus)),("@student",Id(student)));
                await enrollments.ExecuteNonQueryAsync(ct);
            }
        }
        await using(var audit=new MySqlCommand("""
            INSERT INTO student_lifecycle_events(id,tenant_id,campus_id,student_id,event_code,
              reason,old_item_id,new_item_id,target_campus_id,actor_id)
            VALUES(@id,@tenant,@campus,@student,@event,@reason,@old,@new,@target,@actor)
            """,db,tx))
        {
            Add(audit,("@id",Id(Guid.NewGuid())),("@tenant",Id(tenant)),("@campus",Id(campus)),
                ("@student",Id(student)),("@event",request.Action=="PROMOTE"?"PROMOTED":request.Action=="TRANSFER"?"TRANSFERRED":"WITHDRAWN"),
                ("@reason",request.Reason),("@old",formerItem?.ToString("D")),
                ("@new",request.AcademicItemId?.ToString("D")),("@target",request.TargetCampusId?.ToString("D")),
                ("@actor",Id(actor)));
            await audit.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return true;
    }
}
