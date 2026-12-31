namespace EduVerse.Infrastructure.MySql;

/// <summary>
/// Who hears about a new parent-teacher message, shared by every place that writes one.
/// Only people who may read the conversation are notified, and never its author.
/// Parameters: @t, @c, @thread, @actor, @title, @body.
/// </summary>
public static class ConversationNotifications
{
    public const string InsertSql = """
        INSERT INTO learning_notifications(id,tenant_id,campus_id,recipient_subject,source_id,title,body,delivered_utc)
        SELECT UUID(),@t,@c,member.subject_id,@thread,@title,LEFT(@body,1000),UTC_TIMESTAMP(6)
        FROM (
            -- The parent this conversation is with.
            SELECT link.subject_id AS subject_id
            FROM learning_parent_threads thread
            JOIN student_guardians g ON g.tenant_id=thread.tenant_id AND g.campus_id=thread.campus_id
              AND g.id=thread.guardian_id AND g.student_id=thread.student_id
            JOIN student_portal_links link ON link.tenant_id=thread.tenant_id AND link.campus_id=thread.campus_id
              AND link.student_id=thread.student_id AND link.relationship_code='PARENT'
            JOIN identity_users parent ON parent.id=link.subject_id
              AND parent.email_normalized=UPPER(TRIM(g.contact_email))
            WHERE thread.tenant_id=@t AND thread.campus_id=@c AND thread.id=@thread
            UNION
            -- Teachers timetabled for the student's class.
            SELECT slot.teacher_subject_id
            FROM learning_parent_threads thread
            JOIN student_enrollments e ON e.tenant_id=thread.tenant_id AND e.campus_id=thread.campus_id
              AND e.student_id=thread.student_id AND e.status='ACTIVE'
            JOIN academic_timetable_slots slot ON slot.tenant_id=e.tenant_id AND slot.campus_id=e.campus_id
              AND slot.class_item_id=e.academic_item_id AND slot.academic_year_id=e.academic_year_id
              AND slot.is_active=1
            WHERE thread.tenant_id=@t AND thread.campus_id=@c AND thread.id=@thread
            UNION
            -- Administrators who have written in this conversation.
            SELECT m.author_subject
            FROM learning_parent_messages m
            JOIN tenant_memberships author ON author.tenant_id=m.tenant_id
              AND author.subject_id=m.author_subject AND author.role_code='ADMIN'
            WHERE m.tenant_id=@t AND m.campus_id=@c AND m.thread_id=@thread
        ) recipient
        JOIN tenant_memberships member ON member.tenant_id=@t
          AND member.subject_id=recipient.subject_id AND member.is_active=1
        JOIN identity_users u ON u.id=member.subject_id AND u.is_active=1
        WHERE member.subject_id<>@actor
        """;
}
