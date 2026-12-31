-- Student discount percentage. A student without a row pays the full fee (0%).
CREATE TABLE finance_student_discounts (
 tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 campus_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 student_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 discount_percent DECIMAL(5,2) NOT NULL DEFAULT 0,
 reason VARCHAR(160) NOT NULL DEFAULT '',
 updated_by VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
 updated_utc DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6) ON UPDATE CURRENT_TIMESTAMP(6),
 PRIMARY KEY (tenant_id,campus_id,student_id),
 CONSTRAINT fk_discount_student FOREIGN KEY(tenant_id,campus_id,student_id) REFERENCES students(tenant_id,campus_id,id),
 CONSTRAINT fk_discount_actor FOREIGN KEY(tenant_id,updated_by) REFERENCES tenant_memberships(tenant_id,subject_id),
 CONSTRAINT chk_discount_percent CHECK(discount_percent BETWEEN 0 AND 100)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- A fee billed every month to the active students of one class, course or batch.
CREATE TABLE finance_monthly_plans (
 id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
 tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 campus_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 fee_structure_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 academic_item_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 first_month DATE NOT NULL,
 last_month DATE NOT NULL,
 due_day TINYINT UNSIGNED NOT NULL,
 is_active BOOLEAN NOT NULL DEFAULT TRUE,
 created_by VARCHAR(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
 created_utc DATETIME(6) NOT NULL DEFAULT CURRENT_TIMESTAMP(6),
 KEY ix_monthly_plan_scope(tenant_id,campus_id,is_active),
 CONSTRAINT fk_monthly_fee FOREIGN KEY(tenant_id,campus_id,fee_structure_id) REFERENCES finance_fee_structures(tenant_id,campus_id,id),
 CONSTRAINT fk_monthly_item FOREIGN KEY(tenant_id,campus_id,academic_item_id) REFERENCES academic_catalog(tenant_id,campus_id,id),
 CONSTRAINT fk_monthly_actor FOREIGN KEY(tenant_id,created_by) REFERENCES tenant_memberships(tenant_id,subject_id),
 CONSTRAINT chk_monthly_range CHECK(first_month<=last_month),
 CONSTRAINT chk_monthly_due CHECK(due_day BETWEEN 1 AND 28)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- Empty for one-off fees, YYYY-MM for a monthly bill. The key stops a month being billed twice.
ALTER TABLE finance_student_charges
 ADD COLUMN billing_month CHAR(7) CHARACTER SET ascii COLLATE ascii_bin NOT NULL DEFAULT '',
 ADD UNIQUE KEY uq_charge_period(tenant_id,campus_id,enrollment_id,fee_structure_id,billing_month),
 DROP INDEX uq_charge_assignment;

INSERT INTO schema_migrations(version) VALUES ('026_monthly_fees_and_discounts')
ON DUPLICATE KEY UPDATE version=VALUES(version);
