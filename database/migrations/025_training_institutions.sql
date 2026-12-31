-- Private tuition, coaching and training centres (abacus, IIT-JEE and similar) as an institution type.
-- Requires MySQL 8.0.16 or later, like the CHECK constraints in earlier migrations.
ALTER TABLE tenants DROP CHECK chk_tenant_kind;
ALTER TABLE tenants ADD CONSTRAINT chk_tenant_kind
  CHECK (kind IN ('School','College','Mixed','Training'));

ALTER TABLE institution_registration_requests DROP CHECK chk_registration_kind;
ALTER TABLE institution_registration_requests ADD CONSTRAINT chk_registration_kind
  CHECK (institution_kind IN ('School','College','Mixed','Training'));

-- Schools and colleges keep one enrolment per student and year (slot is empty).
-- Training centres use the batch or course as the slot, so a student can join several.
-- An ended training enrolment uses its own id, which lets the student rejoin the same batch.
ALTER TABLE student_enrollments
  ADD COLUMN enrollment_slot CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '',
  ADD UNIQUE KEY uq_enrollment_student_slot (tenant_id,student_id,academic_year_id,enrollment_slot),
  DROP INDEX uq_enrollment_student_year;

-- Attendance is recorded per enrolment, so a student in two batches can be marked in both on one day.
ALTER TABLE student_attendance
  ADD UNIQUE KEY uq_enrollment_attendance (tenant_id,campus_id,enrollment_id,attendance_date,attendance_key),
  ADD KEY ix_attendance_student (tenant_id,campus_id,student_id,attendance_date),
  DROP INDEX uq_student_attendance;

-- Negative marking: an assessment may allow marks below zero, down to min_marks. The default keeps zero.
ALTER TABLE exam_assessments
  ADD COLUMN min_marks DECIMAL(8,2) NOT NULL DEFAULT 0,
  ADD CONSTRAINT chk_assessment_min_marks CHECK (min_marks<=0 AND min_marks>=-max_marks);

-- The lower limit depends on the assessment, so the API enforces it; the database keeps the absent rule.
ALTER TABLE exam_student_marks DROP CHECK exam_student_marks_chk_1;
ALTER TABLE exam_student_marks ADD CONSTRAINT chk_marks_absent
  CHECK ((is_absent=TRUE AND marks IS NULL) OR (is_absent=FALSE AND marks IS NOT NULL));

INSERT INTO schema_migrations(version) VALUES ('025_training_institutions')
ON DUPLICATE KEY UPDATE version=VALUES(version);
