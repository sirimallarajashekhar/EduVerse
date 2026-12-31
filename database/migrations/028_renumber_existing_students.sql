-- Gives students registered before migration 027 a short numeric admission number, in the order they
-- were registered, using the year they were registered (India time). Only generated EV- numbers change.
-- Back up first and stop the application while this runs. Safe to run again: it finds nothing left to do.

-- Old and new numbers, so receipts and documents that show the old number can still be matched.
CREATE TABLE IF NOT EXISTS admission_number_changes (
 tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 student_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
 old_number VARCHAR(40) NOT NULL,
 new_number VARCHAR(40) NOT NULL,
 changed_utc DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
 UNIQUE KEY uq_admission_change_old (tenant_id,old_number),
 CONSTRAINT fk_admission_change_student FOREIGN KEY (student_id) REFERENCES students(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

START TRANSACTION;

-- Continue after any numbers already issued for the same institution and year.
INSERT INTO admission_number_changes(tenant_id,student_id,old_number,new_number)
SELECT n.tenant_id,n.id,n.admission_number,
       CONCAT(n.admission_year,LPAD(n.running,GREATEST(4,CHAR_LENGTH(n.running)),'0'))
FROM (
  SELECT s.tenant_id,s.id,s.admission_number,s.admission_year,
         COALESCE(c.last_number,0)+ROW_NUMBER() OVER (
           PARTITION BY s.tenant_id,s.admission_year ORDER BY s.created_utc,s.id) AS running
  FROM (SELECT tenant_id,id,admission_number,created_utc,
               YEAR(created_utc + INTERVAL 330 MINUTE) AS admission_year
        FROM students WHERE admission_number REGEXP '^EV-[0-9A-F]{32}$') s
  LEFT JOIN admission_number_counters c
    ON c.tenant_id=s.tenant_id AND c.admission_year=s.admission_year
) n;

UPDATE students s
JOIN admission_number_changes c ON c.student_id=s.id AND c.old_number=s.admission_number
SET s.admission_number=c.new_number;

-- The next new student follows the last number used above.
INSERT INTO admission_number_counters(tenant_id,admission_year,last_number)
SELECT u.tenant_id,u.admission_year,u.highest FROM (
  SELECT tenant_id,CAST(LEFT(new_number,4) AS UNSIGNED) AS admission_year,
         MAX(CAST(SUBSTRING(new_number,5) AS UNSIGNED)) AS highest
  FROM admission_number_changes GROUP BY tenant_id,admission_year
) u
ON DUPLICATE KEY UPDATE last_number=GREATEST(last_number,u.highest);

INSERT INTO schema_migrations(version) VALUES ('028_renumber_existing_students')
ON DUPLICATE KEY UPDATE version=VALUES(version);

COMMIT;
